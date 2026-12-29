using System.Collections;
using System.Globalization;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Strings;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>How a copy's value differs from the one in the copy it is compared with.</summary>
public enum CellState
{
    /// <summary>Nothing to compare: the column is the first copy or can't be read, or neither copy has the value.</summary>
    None,
    Same,
    /// <summary>A partial copy leaves the field out, so the earlier value stays.</summary>
    Kept,
    Changed,
    /// <summary>The copy compared with doesn't have it.</summary>
    Added,
    /// <summary>Only the copy compared with has it.</summary>
    Missing,
    /// <summary>A list with the same entries in another order.</summary>
    Reordered,
    /// <summary>One of the two values can't be read, or is past the size limit.</summary>
    NotCompared,
}

/// <summary>Lines up the trees of a record's copies into rows with one cell per copy. sf-mod-check's comparison
/// (DeepCompare) says which values are equal; this only finds the values that belong side by side.</summary>
/// <param name="against">for each copy, the one it is compared with, or -1</param>
/// <param name="madeUp">the nodes that show Mutagen's default for a field no copy holds</param>
/// <param name="textOf">a node's cell</param>
sealed class CompareRows(int[] against, HashSet<TreeNode> madeUp, Func<TreeNode, IReadOnlyList<TextPart>> textOf, CancellationToken cancel)
{
    /// <summary>A node of one copy's tree, and what it was made from.</summary>
    public sealed record Item(TreeNode Node, object? Value);

    // conflict's settings without the padding members, which the trees leave out too (as TriageDetail has them)
    static readonly DeepCompare Values = new()
    {
        EqualsFirst = true, WalkValueTypeLists = true, IgnorePadding = true, SelectProperties = FieldCompare.NestedProperties,
    };

    // what tells a list's entries apart: one of these members, else a link (a component's item)
    static readonly string[] Keys = ["ID", "Index", "Stage", "Name", "EditorID", "ScriptName"];

    int Count => against.Length;

    /// <summary>How many texts of each copy aren't in its plugin's Strings files, in the rows made so far.</summary>
    public int[] NoText { get; } = new int[against.Length];

    /// <summary>Stands in a copy for a text that isn't in the Strings files: the copy has one, and nobody knows which.</summary>
    public static Item NotInStrings(string name) => new(new TreeNode { Name = name, Text = NotInStringsText }, FieldValue.Unreadable);
    const string NotInStringsText = "(not in the Strings files)";

    /// <param name="cells">the row's node in each copy, or null</param>
    /// <param name="known">a state that needs no comparing, for each copy, or null</param>
    /// <param name="cut">the copies whose tree of this field is short (past the size limit)</param>
    public FieldRow Row(string name, Item?[] cells, CellState?[] known, bool[] cut)
    {
        cancel.ThrowIfCancellationRequested();
        var states = new CellState[Count];
        for (int c = 0; c < Count; c++)
        {
            states[c] = State(cells, known[c], cut, c);
            if (cells[c] is { Node.Text: NotInStringsText } none && none.Value == FieldValue.Unreadable) NoText[c]++;
        }

        var below = cells.Select(Children).ToArray();
        var children = new List<FieldRow>();
        if (below.Any(b => b.Count > 0))
        {
            var list = cells.Any(c => c?.Node.IsList == true);
            var knownBelow = states.Select((s, c) => s switch
            {
                CellState.Same or CellState.Kept => s,
                CellState.NotCompared when below[c].Count == 0 || below[against[c]].Count == 0 => s,
                _ => (CellState?)null,
            }).ToArray();
            foreach (var row in LineUp(below, list ? ListKeys(below) : below.Select(Names).ToArray()))
                children.Add(Row(list ? $"[{children.Count.ToString(CultureInfo.InvariantCulture)}]" : row.First(i => i != null)!.Node.Name, row, knownBelow, cut));
            for (int c = 0; list && c < Count; c++)
                if (states[c] == CellState.Changed && !cut[c] && !cut[against[c]] && children.All(r => r.States[c] is CellState.Same or CellState.None))
                    states[c] = CellState.Reordered;
        }
        return new(name, cells.Select(c => c == null ? [] : textOf(c.Node)).ToList(), children) { States = states };
    }

    CellState State(Item?[] cells, CellState? known, bool[] cut, int column)
    {
        var mine = cells[column];
        if (known is { } k) return mine == null && k != CellState.NotCompared ? CellState.None : k;
        if (against[column] < 0) return CellState.None;
        var other = cells[against[column]];
        if (mine?.Value == FieldValue.Unreadable || other?.Value == FieldValue.Unreadable) return CellState.NotCompared;
        if (mine == null) return other == null ? CellState.None : cut[column] ? CellState.NotCompared : CellState.Missing;
        if (other == null) return cut[against[column]] ? CellState.NotCompared : CellState.Added;
        try
        {
            if (Values.Eq(other.Value, mine.Value, 0)) return CellState.Same;
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return CellState.NotCompared; }
        // a default isn't a value the copy holds
        return (madeUp.Contains(mine.Node), madeUp.Contains(other.Node)) switch
        {
            (true, false) => CellState.Missing,
            (false, true) => CellState.Added,
            _ => CellState.Changed,
        };
    }

    /// <summary>The nodes under one, each with its own value.</summary>
    static List<Item> Children(Item? item)
    {
        // find's code calls an entry empty when all it holds is a text that isn't in the Strings files
        if (item == null || (item.Node.Children == null && item.Node.Text != "(empty)")) return [];
        var nodes = item.Node.Children ?? [];
        if (item.Value is IEnumerable list) return nodes.Zip(list.Cast<object?>(), (n, v) => new Item(n, v)).ToList();
        var fields = item.Value == null ? [] : FieldCompare.NestedProperties(item.Value.GetType());
        var items = nodes.Select(n =>
        {
            try { return new Item(n, fields.First(p => Misread.NameOf(p) == n.Name).GetValue(item.Value)); }
            catch (Exception e) when (Fatal.Recoverable(e)) { return new Item(n, FieldValue.Unreadable); }
        }).ToList();
        // the tree has no node for these
        items.AddRange(fields.Where(p => typeof(ITranslatedStringGetter).IsAssignableFrom(p.PropertyType) && !nodes.Exists(n => n.Name == Misread.NameOf(p))
            && RecordTrees.TextMissing(() => (ITranslatedStringGetter?)p.GetValue(item.Value))).Select(p => NotInStrings(Misread.NameOf(p))));
        return items;
    }

    static string[] Names(List<Item> items) => Numbered(items.Select(i => i.Node.Name));

    /// <summary>The same text again gets a number, so that the second one lines up with the second one.</summary>
    static string[] Numbered(IEnumerable<string> keys)
    {
        var seen = new Dictionary<string, int>();
        return keys.Select(k =>
        {
            seen[k] = seen.GetValueOrDefault(k) + 1;
            return seen[k] == 1 ? k : $"{k}#{seen[k]}";
        }).ToArray();
    }

    /// <summary>A key for each entry of each copy's list: the link itself in a list of links, else the first member that
    /// every entry has and that no list repeats. Null when there is none.</summary>
    static string[][]? ListKeys(List<Item>[] lists)
    {
        var all = lists.SelectMany(l => l).Select(i => i.Value).ToList();
        if (all.All(v => v is IFormLinkGetter)) return lists.Select(l => Numbered(l.Select(i => LinkKey((IFormLinkGetter)i.Value!)))).ToArray();
        if (all.Any(v => v == null || v == FieldValue.Unreadable || v is string || v.GetType().IsValueType)) return null;
        var type = all[0]!.GetType();
        foreach (var name in Keys.Where(k => type.GetProperty(k) != null)
                     .Concat(FieldCompare.NestedProperties(type).Where(p => typeof(IFormLinkGetter).IsAssignableFrom(p.PropertyType)).Select(p => p.Name)))
        {
            var keys = lists.Select(l => l.Select(i => KeyText(i.Value!, name)).ToArray()).ToArray();
            if (keys.All(l => !l.Contains(null) && l.Distinct().Count() == l.Length)) return keys!;
        }
        return null;
    }

    /// <summary>A plugin may spell its master's name in other letters: SFBGS00D.esm says starfield.esm.</summary>
    static string LinkKey(IFormLinkGetter link) => link.FormKey.ToString().ToUpperInvariant();

    static string? KeyText(object entry, string name)
    {
        try
        {
            return entry.GetType().GetProperty(name)?.GetValue(entry) switch
            {
                string { Length: > 0 } s => s,
                IFormLinkGetter { IsNull: false } link => LinkKey(link),
                { } v when v.GetType().IsPrimitive || v.GetType().IsEnum => Convert.ToString(v, CultureInfo.InvariantCulture),
                _ => null,
            };
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    /// <summary>One row per entry, each copy's entries in their own order as far as the copies agree on it. Entries with
    /// the same key belong together. Without keys, equal entries do, and then a changed one with the one that stands in
    /// its place.</summary>
    IEnumerable<Item?[]> LineUp(List<Item>[] copies, string[][]? keys)
    {
        var rows = new LinkedList<Item?[]>();
        var byKey = new Dictionary<string, LinkedListNode<Item?[]>>();
        for (int c = 0; c < copies.Length; c++)
        {
            var items = copies[c];
            var found = new LinkedListNode<Item?[]>?[items.Count];
            var taken = new HashSet<LinkedListNode<Item?[]>>();
            if (keys != null)
                for (int i = 0; i < items.Count; i++) found[i] = byKey.GetValueOrDefault(keys[c][i]);
            else if (rows.Count > 0)
            {
                var free = new Dictionary<int, List<LinkedListNode<Item?[]>>>();
                for (var r = rows.First; r != null; r = r.Next)
                {
                    var hash = Values.Hash(Latest(r.Value, c).Value, 0);
                    (free.TryGetValue(hash, out var same) ? same : free[hash] = []).Add(r);
                }
                for (int i = 0; i < items.Count; i++)
                    if (free.GetValueOrDefault(Values.Hash(items[i].Value, 0)) is { } same
                        && same.FindIndex(r => Equal(Latest(r.Value, c).Value, items[i].Value)) is >= 0 and var at)
                    {
                        taken.Add(found[i] = same[at]);
                        same.RemoveAt(at);
                    }
            }
            LinkedListNode<Item?[]>? last = null;
            for (int i = 0; i < items.Count; i++)
            {
                if (keys == null && found[i] == null && (last == null ? rows.First : last.Next) is { } next && next.Value[c] == null && taken.Add(next))
                    found[i] = next;
                if (found[i] == null)
                {
                    var row = new Item?[copies.Length];
                    found[i] = last == null ? rows.AddFirst(row) : rows.AddAfter(last, row);
                    if (keys != null) byKey[keys[c][i]] = found[i]!;
                }
                last = found[i]!;
                last.Value[c] = items[i];
            }
        }
        return rows;
    }

    /// <summary>The entry a row stands for when a copy looks for its own: the one of the copy it is compared with.</summary>
    Item Latest(Item?[] row, int column) =>
        (against[column] >= 0 ? row[against[column]] : null) ?? row.Last(i => i != null)!;

    static bool Equal(object? a, object? b)
    {
        try { return Values.Eq(a, b, 0); }
        catch (Exception e) when (Fatal.Recoverable(e)) { return false; }
    }
}

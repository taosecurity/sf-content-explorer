using System.Globalization;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>One plugin's copy of the record.</summary>
/// <param name="Plugin">the file's name, safe to print</param>
/// <param name="Winner">the copy the game uses</param>
/// <param name="Partial">a partial form: a field it leaves out keeps the earlier value</param>
/// <param name="Read">false when the copy can't be read: its cells are empty and mean nothing</param>
/// <param name="ComparedWith">the column its cells are compared with, or null for the copy the record starts from</param>
/// <param name="Cleaned">the plugin's cleaned copy, right after the plugin's own; the load order doesn't have it</param>
/// <param name="Removed">cleaning removed the record, so the column shows the copy before the plugin's</param>
public sealed record CompareColumn(string Plugin, bool Winner, bool Partial, bool Read, int? ComparedWith, bool Cleaned = false, bool Removed = false);

/// <summary>Every copy of a record side by side, safe to print: one column per plugin in load order, so the record's own
/// plugin comes first and the winner last. A column shows the record as it is when the load order ends there. Each row
/// has its States set.</summary>
public sealed record CompareView(FormKey Key, string Title, IReadOnlyList<CompareColumn> Columns,
                                 IReadOnlyList<FieldRow> Rows, IReadOnlyList<string> Problems);

public sealed partial class ContentSession
{
    // one copy's tree, and where its values come from
    sealed class Column
    {
        public required int Plugin;
        public required RecordCopy Copy;
        public Dictionary<string, CompareRows.Item> Fields = [];
        public Dictionary<string, FieldValue> Values = [];
        public Dictionary<TreeNode, int> Cut = [];
        /// <summary>The subrecords by type, a partial copy's left-out types from the copy before it.</summary>
        public Dictionary<string, (List<RawField> Fields, bool Kept)> Raw = [];
        public bool Read, RawRead;
        /// <summary>As in CompareColumn.</summary>
        public bool Cleaned, Removed;
    }

    /// <summary>All copies of the record lined up, or null when the load order has no such record. A copy is compared with
    /// the one it was built on, as <c>sf-mod-check find --versions</c> picks it (the latest earlier copy among its masters),
    /// and with the first copy when it has none. An open cleaned copy is compared with its plugin's own. Subrecords
    /// Mutagen has no code for are compared by their bytes. Throws
    /// OperationCanceledException when cancel is asked for or the session is closed.</summary>
    public CompareView? Compare(FormKey key, CancellationToken cancel = default)
    {
        lock (reading)
        {
            cancel.ThrowIfCancellationRequested(); // asked for while another read held the lock
            ThrowIfClosed();
            if (Index.Find(key) is not { } entry) return null;
            var problems = new List<string>();
            var madeUp = new HashSet<TreeNode>();
            var heading = new HashSet<TreeNode>();   // EditorID and Name: plain text, never a link
            var columns = new List<Column>();
            foreach (var copy in entry.Copies)
            {
                cancel.ThrowIfCancellationRequested();
                columns.Add(ReadColumn(entry, copy, columns.LastOrDefault(c => c.Read), madeUp, heading, problems));
            }
            var clean = CleanedColumn(entry, columns, madeUp, heading, problems);
            // the same line comes from each column over the copy, with and without what it means there
            problems = problems.Distinct().ToList();
            problems.RemoveAll(p => problems.Exists(q => q.Length > p.Length && q.StartsWith(p, StringComparison.Ordinal)));

            string NameOf(int column) => SafeText.OneLine(loadOrder.Plugins[columns[column].Plugin].FileName) + (columns[column].Cleaned ? cleaned!.Label : "");
            for (int c = 0; c < columns.Count; c++)
                if (!columns[c].Read && columns.Skip(c + 1).Any(l => l.Read))
                    problems.Add($"{NameOf(c)} can't be compared, so a later copy that was built on it is compared with an earlier one");

            problems.AddRange(ComponentsMissing(entry, "shown or compared", anyCopy: true).Select(InRaw));
            problems.AddRange(NotUsedInAnyCopy(ReadCopies(entry, [])));

            var against = ComparedWith(entry, columns, problems);
            if (clean != null)
            {
                var own = columns.FindLastIndex(c => c.Plugin == clean.Plugin);
                columns.Insert(own + 1, clean);
                var moved = against.Select(a => a > own ? a + 1 : a).ToList();
                moved.Insert(own + 1, clean.Read && columns[own].Read ? own : -1);
                against = [.. moved];
            }
            var winner = columns.FindLastIndex(c => !c.Cleaned);
            var rows = new CompareRows(against, madeUp, node => heading.Contains(node) ? [new(node.Text ?? "")] : Cell(node, madeUp), cancel);
            var list = new List<FieldRow>();
            foreach (var name in FieldOrder(columns))
            {
                var cells = columns.Select(c => c.Fields.GetValueOrDefault(name)).ToArray();
                var known = columns.Select(c => c.Read && c.Values.TryGetValue(name, out var v) && v.Kept ? CellState.Kept : (CellState?)null).ToArray();
                var left = cells.Select((c, i) => c == null ? 0 : columns[i].Cut.GetValueOrDefault(c.Node)).ToArray();
                var row = rows.Row(name, cells, known, left.Select(l => l > 0).ToArray());
                if (left.Any(l => l > 0))
                    row = row with
                    {
                        Children = [.. row.Children, new(NotShown, left.Select(l => l > 0 ? NotShownText(l) : []).ToList(), [])
                            // the field's own state counts these too; when it changed, nobody knows whether these did
                            { States = left.Select((l, i) => l == 0 ? CellState.None : row.States[i] is CellState.Changed ? CellState.NotCompared : row.States[i]).ToList() }],
                    };
                list.Add(row);
            }
            list.AddRange(NotDecoded(columns, against, cancel));
            for (int c = 0; c < columns.Count; c++)
                if (rows.NoText[c] > 0) problems.Add(NoTexts(NameOf(c), rows.NoText[c]) + " or compared");
            return new(key, Heading(entry).Title,
                columns.Select((c, i) => new CompareColumn(NameOf(i), i == winner, c.Copy.IsPartial, c.Read, against[i] < 0 ? null : against[i], c.Cleaned, c.Removed)).ToList(),
                list, problems);
        }
    }

    static string NoTexts(string plugin, int count) =>
        string.Create(CultureInfo.InvariantCulture, $"{plugin}: {count:N0} of its texts aren't in its Strings files, so they can't be shown");

    /// <summary>The column of the open cleaned copy, or null when its plugin doesn't hold the record. When cleaning removed
    /// the record, it has the values of the copy before the plugin's, which the game then uses.</summary>
    Column? CleanedColumn(RecordEntry entry, List<Column> columns, HashSet<TreeNode> madeUp, HashSet<TreeNode> heading, List<string> problems)
    {
        if (cleaned == null || columns.FindIndex(c => c.Plugin == cleaned.Plugin) is not (>= 0 and var own)) return null;
        var before = columns.Take(own).LastOrDefault(c => c.Read);
        if (cleaned.Find(entry.FormKey) is { } copy) return ReadColumn(entry, copy, before, madeUp, heading, problems);
        return before == null ? null : new()
        {
            Plugin = cleaned.Plugin, Copy = before.Copy, Fields = before.Fields, Cut = before.Cut, Read = true, RawRead = before.RawRead,
            // what a partial copy keeps is compared here too: the plugin's own may have had another value
            Values = before.Values.ToDictionary(v => v.Key, v => v.Value with { Kept = false }),
            Raw = before.Raw.ToDictionary(r => r.Key, r => (r.Value.Fields, false)),
            Cleaned = true, Removed = true,
        };
    }

    Column ReadColumn(RecordEntry entry, RecordCopy copy, Column? before, HashSet<TreeNode> madeUp,
        HashSet<TreeNode> heading, List<string> problems)
    {
        var column = new Column { Plugin = copy.Plugin, Copy = copy, Cleaned = copy.Cleaned };
        var plugin = SafeText.OneLine(loadOrder.Plugins[copy.Plugin].FileName) + (copy.Cleaned ? cleaned!.Label : "");
        RecordCopy? instead = copy.Cleaned ? copy : null;
        try
        {
            var unread = new List<string>();
            var tree = trees.ByField(entry, copy.Plugin, unread, madeUp, column.Values, instead);
            problems.AddRange(unread);
            if (tree is not { } t) return column;
            var copies = ReadCopies(entry, [], copy.Plugin, instead);
            var rec = copies[^1].Rec;
            // these two are in the heading of sf-mod-check's tree, not among its fields
            foreach (var (name, value, own) in new[]
                     { ("EditorID", FindCommand.GameEditorId(copies), rec.EditorID), ("Name", FindCommand.GameName(copies), FindCommand.NameOf(rec)) })
            {
                column.Values[name] = new(value, string.IsNullOrEmpty(own) && copy.IsPartial);
                if (name == "Name" && RecordTrees.TextMissing(() => (rec as ITranslatedNamedGetter)?.Name))
                {
                    column.Values[name] = new(FieldValue.Unreadable, false);
                    column.Fields[name] = CompareRows.NotInStrings(name);
                    continue;
                }
                if (string.IsNullOrEmpty(value)) continue;
                var node = new TreeNode { Name = name, Text = SafeText.OneLine(value) };
                heading.Add(node);
                column.Fields[name] = new(node, value);
            }
            // a partial quest's script data is a QuestAdapter, and DeepCompare calls lists of two classes unequal
            var asOneClass = entry.Copies.Any(c => c.IsPartial);
            foreach (var node in t.Nodes)
            {
                var value = column.Values[node.Name].Value;
                column.Fields[node.Name] = new(node, asOneClass && value is IQuestAdapterGetter scripts ? scripts.DeepCopy() : value);
            }
            foreach (var (name, value) in column.Values)
                if (value.Value is ITranslatedStringGetter text && !column.Fields.ContainsKey(name) && RecordTrees.TextMissing(() => text))
                    column.Fields[name] = CompareRows.NotInStrings(name);
            column.Cut = t.Cut;
            column.Read = true;
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            problems.Add(SafeText.OneLine($"{plugin}: its copy can't be shown: {RecordReader.Reason(e)}"));
            column.Fields.Clear();
            return column;
        }

        var read = Read(entry.FormKey, copy, out var why);
        var stored = copy.Cleaned ? cleaned!.Raw(copy, read, why) : raw.Read(copy, read, why);
        if (stored.Problem != null)
        {
            problems.Add(SafeText.OneLine($"{plugin}: its subrecords can't be compared by their bytes: {stored.Problem}"));
            return column;
        }
        column.RawRead = true;
        foreach (var group in stored.Fields.GroupBy(f => f.Type)) column.Raw[group.Key] = (group.ToList(), false);
        if (copy.IsPartial && before != null)
            foreach (var (type, held) in before.Raw) column.Raw.TryAdd(type, (held.Fields, true));
        return column;
    }

    /// <summary>For each column, the one to compare it with, or -1: sf-mod-check says what a copy was built on.</summary>
    int[] ComparedWith(RecordEntry entry, List<Column> columns, List<string> problems)
    {
        var against = Enumerable.Repeat(-1, columns.Count).ToArray();
        var copies = ReadCopies(entry, []).Where(r => columns.Exists(c => c.Read && c.Plugin == r.Plugin.Index)).ToList();
        if (copies.Select(c => c.Rec.GetType()).Distinct().Count() > 1)
        {
            problems.Add("The copies have different record types, so they aren't compared.");
            return against;
        }
        // What a copy was built on comes from the plugins alone. With the copies themselves it would also write out every
        // changed value, which takes 20 seconds for the game's navmesh map.
        var same = new Keyword(entry.FormKey, StarfieldRelease.Starfield);
        var versions = RecordVersions.Compare(entry.FormKey, copies.Select(c => (c.Plugin, (IMajorRecordGetter)same)).ToList(), loadOrder.Plugins, out _);
        int ColumnOf(int plugin) => columns.FindIndex(c => c.Plugin == plugin);
        var first = versions.FirstOrDefault(v => v.Role != null);
        foreach (var v in versions.Where(v => v != first))
            against[ColumnOf(v.Index)] = ColumnOf((v.BuiltOn == null ? first : versions.Find(b => b.Plugin == v.BuiltOn))!.Index);
        return against;
    }

    /// <summary>The names of all columns' fields, in the order the record's type has them.</summary>
    static List<string> FieldOrder(List<Column> columns)
    {
        var names = new List<string> { "EditorID", "Name" };
        foreach (var column in columns)
        {
            var at = 1;
            foreach (var name in column.Values.Keys)
            {
                if (names.IndexOf(name) is >= 0 and var known) at = Math.Max(at, known);
                else names.Insert(++at, name);
            }
        }
        return names.Where(n => columns.Exists(c => c.Fields.ContainsKey(n))).ToList();
    }

    /// <summary>A row for each subrecord of a type that Mutagen has no code for in one of the copies.</summary>
    static IEnumerable<FieldRow> NotDecoded(List<Column> columns, int[] against, CancellationToken cancel)
    {
        var rows = new CompareRows(against, [], node => [new(node.Text ?? "")], cancel);
        var cut = columns.Select(c => !c.RawRead).ToArray();   // nothing is known to be missing there
        foreach (var type in columns.SelectMany(c => c.Raw.Values).SelectMany(r => r.Fields).Where(f => !f.Decoded).Select(f => f.Type).Distinct().ToList())
        {
            var held = columns.Select(c => c.Raw.GetValueOrDefault(type)).ToArray();
            // a partial copy that has none of the type changes nothing about it, also where the copy before it has none
            var known = columns.Select((c, i) => held[i].Kept || (c.RawRead && c.Copy.IsPartial && held[i].Fields == null) ? CellState.Kept : (CellState?)null).ToArray();
            for (int i = 0; i < held.Max(h => h.Fields?.Count ?? 0); i++)
            {
                var label = SafeText.OneLine(type) + (i == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $" [{i + 1}]"));
                var cells = held.Select(h => h.Fields?.ElementAtOrDefault(i) is not { } f ? null : new CompareRows.Item(new TreeNode
                {
                    Name = label, Text = string.Create(CultureInfo.InvariantCulture, $"({f.Data.Length} bytes) {SafeText.OneLine(f.Preview)}"),
                }, f.Data.ToArray())).ToArray();
                yield return rows.Row($"{label} (not decoded)", cells, known, cut);
            }
        }
    }
}

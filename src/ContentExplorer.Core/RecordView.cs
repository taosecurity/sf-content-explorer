using System.Globalization;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>A piece of a value's text; Link is set on a piece that names a record of the load order. NotInFile is set on
/// the note after a default that Mutagen gives for a field no copy the game uses holds.</summary>
public sealed record TextPart(string Text, FormKey? Link = null, bool NotInFile = false);

/// <summary>One field of the record view.</summary>
/// <param name="Name">the field's name, or "[0]" for a list's entry</param>
/// <param name="Cells">the value in each of the view's columns, in pieces; no pieces for a field that only holds others</param>
/// <param name="Children">the fields or entries under it</param>
public sealed record FieldRow(string Name, IReadOnlyList<IReadOnlyList<TextPart>> Cells, IReadOnlyList<FieldRow> Children)
{
    /// <summary>In a CompareView, how each cell differs from the copy its column is compared with; else empty.</summary>
    public IReadOnlyList<CellState> States { get; init; } = [];
    /// <summary>Whether a copy changes this row or one under it, or may do so (a value that couldn't be compared).</summary>
    public bool Differs => States.Any(s => s is not (CellState.None or CellState.Same or CellState.Kept)) || Children.Any(c => c.Differs);
}

/// <summary>A record as the window shows it, safe to print.</summary>
/// <param name="Title">type, FormID, EditorID and name</param>
/// <param name="Sources">which plugins hold the record</param>
/// <param name="Columns">one heading per value column: the plugin whose record the column shows</param>
/// <param name="Problems">what couldn't be read, one line each</param>
public sealed record RecordView(FormKey Key, string Title, string Sources, IReadOnlyList<string> Columns,
                                IReadOnlyList<FieldRow> Rows, IReadOnlyList<string> Problems)
{
    /// <summary>What Compare says of each column, when the view has every copy side by side; else empty.</summary>
    public IReadOnlyList<CompareColumn> Compared { get; init; } = [];
}

// The record view: the same tree as the search walks, as the game uses the record.
public sealed partial class ContentSession
{
    /// <summary>The record as the window shows it: every copy side by side (Compare), or View when there is only one and
    /// its plugin has no cleaned copy open.
    /// Null and what it throws are as for View.</summary>
    public RecordView? ViewCopies(FormKey key, CancellationToken cancel = default)
    {
        if (Index.Find(key) is not { } entry || (entry.Copies.Count == 1 && entry.Winner.Plugin != cleaned?.Plugin)) return View(key, cancel);
        return Compare(key, cancel) is not { } all ? null
            : new(key, all.Title, Sources(entry), all.Columns.Select(c => c.Plugin).ToList(), all.Rows, all.Problems) { Compared = all.Columns };
    }

    string Sources(RecordEntry entry)
    {
        var plugins = entry.Copies.Select(c => SafeText.OneLine(loadOrder.Plugins[c.Plugin].FileName)).ToList();
        return plugins.Count == 1 ? $"Only in {plugins[0]}" : $"In {string.Join(", ", plugins)} (the last one wins)";
    }

    /// <summary>The record as the game uses it, in one column, or null when the load order has no such record. Throws
    /// OperationCanceledException when cancel is asked for or the session is closed. Safe to run beside Search and Raw.</summary>
    public RecordView? View(FormKey key, CancellationToken cancel = default)
    {
        lock (reading)
        {
            cancel.ThrowIfCancellationRequested(); // asked for while another read held the lock
            ThrowIfClosed();
            if (Index.Find(key) is not { } entry) return null;
            var (formId, editorId, name, title) = Heading(entry);

            var rows = new List<FieldRow>();
            var problems = new List<string>();
            var madeUp = new HashSet<TreeNode>();
            try
            {
                if (trees.ByField(entry, entry.Winner.Plugin, problems, madeUp) is { } tree)
                {
                    foreach (var (label, value) in new[] { ("EditorID", editorId), ("Name", name) })
                        if (!string.IsNullOrEmpty(value)) rows.Add(Leaf(label, [new(value)]));
                    rows.AddRange(tree.Nodes.Select(n => Row(n, tree.Cut, madeUp)));
                    var copies = ReadCopies(entry, []);
                    problems.AddRange(ComponentsMissing(entry, "shown").Select(InRaw));
                    problems.AddRange(NotUsed(copies));
                    if (RecordTrees.TextsMissing(copies) is > 0 and var missing)
                        problems.Add(NoTexts(SafeText.OneLine(loadOrder.Plugins[entry.Winner.Plugin].FileName), missing));
                }
                else if (problems.Count == 0) problems.Add("Its winning copy can't be read.");
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                problems.Add(SafeText.OneLine($"{formId} can't be shown: {RecordReader.Reason(e)}"));
            }
            return new(key, title, Sources(entry), [SafeText.OneLine(loadOrder.Plugins[entry.Winner.Plugin].FileName)], rows, problems);
        }
    }

    /// <summary>A line of ComponentsMissing as the window says it.</summary>
    static string InRaw(string line) => $"T{line[1..]}. The Raw tab has its data";

    /// <summary>One line for each script value that a partial copy of a quest sets and the game doesn't use: no field shows it.</summary>
    static IEnumerable<string> NotUsed(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies) =>
        RecordTrees.Unused(copies).Select(u => NotUsed(copies[u.Copy].Plugin, u.Value));

    static string NotUsed(PluginInfo plugin, UnusedValue value) =>
        $"{SafeText.OneLine(plugin.FileName)}: {value.Holds} isn't shown, because the game doesn't use this script property value of a partial form; {value.Instead}";

    /// <summary>The same for the compare grid, which has a column for every copy: also the values in a partial copy that a later
    /// whole copy overrides. When that one has the same value, the partial copy's column still shows another.</summary>
    static IEnumerable<string> NotUsedInAnyCopy(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        if (PartialQuest.Of(copies, PartialQuest.Say) is not { } quest) yield break;
        var giver = SafeText.OneLine(quest.PluginOf(quest.ValuesFrom(copies.Count - 1)));
        for (int i = 1; i < copies.Count; i++)
        {
            foreach (var value in quest.Unused(i)) yield return NotUsed(copies[i].Plugin, value);
            var said = quest.Unused(i).Select(v => (v.Script, v.Property)).ToHashSet();
            foreach (var value in PartialQuest.Of(copies[..(i + 1)], PartialQuest.Say)?.Unused(i) ?? [])
                if (!said.Contains((value.Script, value.Property)))
                    yield return $"{SafeText.OneLine(copies[i].Plugin.FileName)}: {value.Holds} isn't shown in its column, because the game doesn't use this script property value of a partial form; {giver}'s later full copy has the same";
        }
    }

    static (string FormId, string? EditorId, string? Name, string Title) Heading(RecordEntry entry)
    {
        var formId = RecordList.IdOf(entry);
        var (editorId, name) = (SafeText.OneLine(entry.EditorId), SafeText.OneLine(entry.Name));
        return (formId, editorId, name, string.Join("  ", new[] { SafeText.OneLine(entry.Type), formId, editorId, name }.Where(s => !string.IsNullOrEmpty(s))));
    }

    static FieldRow Leaf(string name, IReadOnlyList<TextPart> parts) => new(name, [parts], []);

    FieldRow Row(TreeNode node, Dictionary<TreeNode, int> cut, HashSet<TreeNode> madeUp)
    {
        var children = node.Children?.Select(c => Row(c, cut, madeUp)).ToList() ?? [];
        if (cut.TryGetValue(node, out var left)) children.Add(Leaf(NotShown, NotShownText(left)));
        return new(node.Name, [Cell(node, madeUp)], children);
    }

    const string NotShown = "(not shown)";

    static IReadOnlyList<TextPart> NotShownText(int left) =>
        [new(string.Create(CultureInfo.InvariantCulture, $"{left:N0} more value(s) are past the size limit"))];

    IReadOnlyList<TextPart> Cell(TreeNode node, HashSet<TreeNode> madeUp)
    {
        if (!madeUp.Contains(node)) return Parts(node.Text);
        // Mutagen can fail on a field that isn't there: that says nothing more
        var text = node.Text?.StartsWith("(unreadable", StringComparison.Ordinal) == true ? null : node.Text;
        return [.. Parts(text), new(string.IsNullOrEmpty(text) ? "(not in the file)" : " (not in the file)", NotInFile: true)];
    }

    /// <summary>The value in pieces, so that each link to a record of the load order can be followed. Text in quotes is a
    /// string from the plugin, never a link.</summary>
    IReadOnlyList<TextPart> Parts(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        if (text[0] == '"') return [new(text)];
        var parts = new List<TextPart>();
        var done = 0;
        foreach (System.Text.RegularExpressions.Match m in Link.Matches(text))
        {
            if (!FormKey.TryFactory(m.Groups[1].Value, out var key) || Index.Find(key) is not { } target) continue;
            var start = m.Index;
            var label = $"{target.EditorId} "; // the EditorID before the FormKey is part of the link
            if (target.EditorId != null && text.AsSpan(done, start - done).EndsWith(label, StringComparison.Ordinal)) start -= label.Length;
            if (start > done) parts.Add(new(SafeText.OneLine(text[done..start])));
            done = m.Index + m.Length;
            parts.Add(new(SafeText.OneLine(text[start..done]), key));
        }
        if (done < text.Length) parts.Add(new(SafeText.OneLine(text[done..])));
        return parts;
    }
}

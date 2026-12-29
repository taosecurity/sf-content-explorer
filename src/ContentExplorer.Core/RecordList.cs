using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>One line of the record list: a type's heading or a record.</summary>
public abstract record ListRow(string Type);

/// <summary>A record type's heading.</summary>
/// <param name="Count">how many records of the type the list holds, shown or not</param>
public sealed record TypeHeader(string Type, int Count, bool Open) : ListRow(Type)
{
    public string Text => $"{(Open ? "▾" : "▸")} {Type}  ({Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)})";
}

/// <summary>A record as the list shows it, safe to print.</summary>
/// <param name="Row">the record's row in the index</param>
/// <param name="FormId">the game's FormID, or the FormKey when the load order gives none</param>
public record RecordLine(int Row, string Type, string FormId, string? EditorId, string? Name) : ListRow(Type)
{
    /// <summary>What a clean preview found about the record, or null.</summary>
    public CleanMark? Mark { get; init; }
}

/// <summary>A record that points at another one, as the Referenced by list shows it, safe to print.</summary>
/// <param name="In">the record it sits in (RecordEntry.In): type, then EditorID or FormID; null for none</param>
/// <param name="Winner">the plugin whose copy wins</param>
public sealed record ReferenceLine(int Row, string Type, string FormId, string? EditorId, string? Name, string? In, string Winner)
    : RecordLine(Row, Type, FormId, EditorId, Name);

/// <summary>Records under a heading per type, types by their code, records in index order. Only the headings and the row
/// numbers are kept: a record's line is read when it is asked for, so a list of millions costs only what is looked at.
/// The headings start closed.</summary>
public sealed class RecordList : LazyList<ListRow>
{
    sealed class Group(string type, int[] rows)
    {
        public readonly string Type = type;
        public readonly int[] Rows = rows;   // ascending
        public bool Open;
        public int Start;                    // the heading's place in the list
    }

    readonly Group[] groups;
    readonly Func<int, RecordLine> read;

    /// <summary>rows are the index rows to list, ascending (null: every row).</summary>
    public RecordList(int records, Func<int, string> typeOf, Func<int, RecordLine> read, IReadOnlyList<int>? rows = null)
    {
        this.read = read;
        var byType = new Dictionary<string, List<int>>();
        var total = rows?.Count ?? records;
        for (int i = 0; i < total; i++)
        {
            var row = rows?[i] ?? i;
            var type = typeOf(row);
            if (!byType.TryGetValue(type, out var list)) byType[type] = list = [];
            list.Add(row);
        }
        Records = total;
        groups = byType.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new Group(t.Key, t.Value.ToArray())).ToArray();
        Place();
    }

    /// <summary>The records of an index, or those at the given rows of it.</summary>
    /// <param name="mark">asked for a record's mark each time its line is read</param>
    public static RecordList Of(RecordIndex index, IReadOnlyList<int>? rows = null, Func<int, CleanMark?>? mark = null) => new(index.Count, index.TypeOf, row =>
    {
        var entry = index[row];
        return new(row, SafeText.OneLine(entry.Type), IdOf(entry), SafeText.OneLine(entry.EditorId), SafeText.OneLine(entry.Name)) { Mark = mark?.Invoke(row) };
    }, rows);

    /// <summary>The records that point at one (ReferenceIndex.To), as ReferenceLines, with every heading open.</summary>
    public static RecordList OfReferences(RecordIndex index, IReadOnlyList<RecordEntry> records)
    {
        var list = new RecordList(index.Count, index.TypeOf, row =>
        {
            var entry = index[row];
            string? inside = null;
            if (entry.In is { } key)
                inside = index.Find(key) is { } holder
                    ? $"{SafeText.OneLine(holder.Type)} {(holder.EditorId is { } id ? SafeText.OneLine(id) : IdOf(holder))}"
                    : SafeText.OneLine(key.ToString());
            return new ReferenceLine(row, SafeText.OneLine(entry.Type), IdOf(entry), SafeText.OneLine(entry.EditorId), SafeText.OneLine(entry.Name),
                inside, SafeText.OneLine(index.PluginName(entry.Winner.Plugin)));
        }, records.Select(r => r.Row).ToArray());
        list.OpenAll();
        return list;
    }

    internal static string IdOf(RecordEntry entry) => entry.FormId ?? SafeText.OneLine(entry.FormKey.ToString());

    /// <summary>How many records the list holds, under open and closed headings.</summary>
    public int Records { get; }
    /// <summary>The index rows of every record the list holds, under open and closed headings, ascending.</summary>
    public IReadOnlyList<int> AllRows()
    {
        var rows = groups.SelectMany(g => g.Rows).ToArray();
        Array.Sort(rows);
        return rows;
    }

    public override ListRow this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            var group = HeadingOf(groups, static h => h.Start, index);
            return index == group.Start ? Header(group) : read(group.Rows[index - group.Start - 1]);
        }
    }

    /// <summary>Opens or closes a type's heading and returns the heading's place, or -1 when the list has no such type.</summary>
    public int SetOpen(string type, bool open)
    {
        if (Find(type) is not { } group) return -1;
        if (group.Open != open)
        {
            group.Open = open;
            Place();
            Refresh();
        }
        return group.Start;
    }

    /// <summary>Opens every heading, with one change notice for all of them.</summary>
    public void OpenAll()
    {
        foreach (var g in groups) g.Open = true;
        Place();
        Refresh();
    }

    public override int IndexOf(ListRow line)
    {
        if (Find(line.Type) is not { } group) return -1;
        if (line is TypeHeader) return group.Start;
        if (line is not RecordLine record || !group.Open) return -1;
        var at = Array.BinarySearch(group.Rows, record.Row);
        return at < 0 ? -1 : group.Start + 1 + at;
    }

    Group? Find(string type) => Array.Find(groups, g => g.Type == type);
    static TypeHeader Header(Group g) => new(SafeText.OneLine(g.Type), g.Rows.Length, g.Open);

    void Place()
    {
        int at = 0;
        foreach (var g in groups)
        {
            g.Start = at;
            at += 1 + (g.Open ? g.Rows.Length : 0);
        }
        Count = at;
    }
}

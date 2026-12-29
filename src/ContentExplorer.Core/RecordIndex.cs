using System.Buffers.Binary;
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>How far opening has come. Done and Total are bytes while records are read, and records while names are.</summary>
public readonly record struct IndexProgress(string Phase, string Plugin, long Done, long Total);

/// <summary>One plugin's copy of a record, as its header is stored in the file.</summary>
/// <param name="Plugin">the plugin's place in the load order</param>
/// <param name="Type">the record type (MISC)</param>
/// <param name="Flags">the header flags as stored, with the partial-form and compressed ones the tree hides</param>
/// <param name="Offset">where the record header starts in the file</param>
/// <param name="Size">the size of the record's data as stored</param>
/// <param name="EditorId">this copy's own EditorID, or null</param>
/// <param name="Name">this copy's own name, or null</param>
public readonly record struct RecordCopy(int Plugin, string Type, uint Flags, long Offset, uint Size,
                                         string? EditorId, string? Name)
{
    public bool IsPartial => (Flags & RecordIndex.PartialForm) != 0;
    public bool IsCompressed => (Flags & SfModCheck.Flags.Compressed) != 0;
    public bool IsDeleted => (Flags & SfModCheck.Flags.Deleted) != 0;

    /// <summary>The record this one sits under in the file: a cell's reference has the cell, a worldspace's cell the
    /// worldspace, a quest's topic, response or scene the quest. Null for any other record.</summary>
    internal ulong? Parent { get; init; }
    /// <summary>The copy holds its type's name field, and the type has a name in Mutagen.</summary>
    internal bool HasName { get; init; }
    /// <summary>The copy holds a name, but Mutagen can't read the copy, or a translated plugin's text isn't found, so Name
    /// is null.</summary>
    internal bool NameUnread { get; init; }
    /// <summary>The copy is in the file that cleaning wrote (CleanedCopy), not in the plugin itself.</summary>
    internal bool Cleaned { get; init; }
}

/// <summary>A plugin of the load order that couldn't be opened.</summary>
/// <param name="Before">how many of the open plugins come before it</param>
/// <param name="Style">null when its header can't be read</param>
sealed record LeftOutPlugin(string Name, int Before, Style? Style);

/// <summary>A record of the load order: every copy of it, and what the game shows for it.</summary>
public readonly struct RecordEntry
{
    readonly RecordIndex index;
    readonly int row;

    internal RecordEntry(RecordIndex index, int row) => (this.index, this.row) = (index, row);

    /// <summary>The record's row in the index.</summary>
    internal int Row => row;
    public FormKey FormKey => index.KeyOf(row);
    /// <summary>The FormID the game and its console show (0A001234, FD02ABCD, FE00A123), or null when the plugin has no
    /// place in the game's numbering, comes after one of its style that couldn't be opened, or only chosen plugins are
    /// open: the numbers come from the whole load order.</summary>
    public string? FormId => index.GameFormId(row);
    /// <summary>The copies in load order; the last one wins.</summary>
    public IReadOnlyList<RecordCopy> Copies => index.CopiesOf(row);
    public RecordCopy Winner => index.CopyAt(row, index.CopyCount(row) - 1);
    public string Type => Winner.Type;
    /// <summary>The record this one is in: a reference's cell, an outside cell's worldspace, a dialogue line's topic, a
    /// topic's or scene's quest. Null for any other record.</summary>
    public FormKey? In => index.HolderOf(row);
    /// <summary>The EditorID as the game uses it: a partial winning copy without one keeps the earlier copy's.</summary>
    public string? EditorId => AsUsed(static c => c.EditorId);
    /// <summary>The name as the game shows it, by the same rule.</summary>
    public string? Name => AsUsed(static c => c.Name);
    /// <summary>The game shows a name that can't be read here.</summary>
    internal bool NameUnread => AsUsed(static c => c.NameUnread ? "\0" : c.Name) == "\0"; // no name read from a file has this character as it is

    /// <summary>The rule of FindCommand.GameEditorId and GameName, on the indexed values: those need every copy read by
    /// Mutagen, which a list of millions of rows can't wait for. A test compares the two.</summary>
    string? AsUsed(Func<RecordCopy, string?> value)
    {
        // no list of the copies: the filter asks this of every row
        var type = Type;
        for (int i = index.CopyCount(row) - 1; i >= 0; i--)
        {
            var copy = index.CopyAt(row, i);
            if (copy.Type != type) return null;   // a FormKey reused as another type
            if (value(copy) is { Length: > 0 } v) return v;
            if (!copy.IsPartial) return null;
        }
        return null;
    }
}

/// <summary>Every record of a load order, from the record headers in the files, so a record Mutagen can't read is still
/// listed. Rows are in load order of the plugin that adds the record, then by its number there.</summary>
public sealed class RecordIndex
{
    internal const uint PartialForm = 0x4000;
    const int CheckEvery = 4096;
    const uint Edid = 0x44494445, Full = 0x4C4C5546, Nnam = 0x4D414E4E, Xxxx = 0x58585858;   // "EDID", "FULL", "NNAM", "XXXX" as stored

    /// <summary>The record types Mutagen gives a name to.</summary>
    static readonly HashSet<string> NamedTypes = typeof(IStarfieldModGetter).Assembly.GetTypes()
        .Where(t => t.IsInterface && typeof(IMajorRecordGetter).IsAssignableFrom(t) && typeof(ITranslatedNamedGetter).IsAssignableFrom(t))
        .SelectMany(t => Checker.SigsOf(t) ?? []).ToHashSet();

    /// <summary>The field that holds a type's name: NNAM in gameplay options and their groups, FULL in the others.</summary>
    static uint NameField(string type) => type is "GPOF" or "GPOG" ? Nnam : Full;

    readonly LoadOrderSetup loadOrder;
    readonly bool whole;                                 // not only chosen plugins and their masters
    readonly IReadOnlyList<PluginInfo> read;             // the plugins whose records are listed
    readonly List<ModKey> files = [];                    // a record's own plugin, by the number in its key's upper half
    readonly Dictionary<ModKey, int> fileNumbers = [];
    readonly string?[] formIdStarts;                     // per plugin: what its records' game FormIDs start with
    // per style: the first number that isn't known, and the plugin that couldn't be opened and may have taken it
    readonly Dictionary<Style, (int From, string Plugin)> doubt = [];
    readonly List<string> problems = [];
    readonly int[] counts;
    RecordCopy[] copies = [];
    int[] order = [];        // copies grouped by record, each group in load order
    int[] starts = [];       // where each row's group starts in order, then the end
    ulong[] keys = [];       // each row's key, ascending
    readonly Dictionary<int, ulong> topics = [];   // a dialogue line's topic, by the line's place in copies
    readonly int[] firsts;   // where each plugin's records start in copies

    RecordIndex(LoadOrderSetup loadOrder, bool whole, IReadOnlyList<LeftOutPlugin> leftOut, int? only)
    {
        (this.loadOrder, this.whole) = (loadOrder, whole);
        read = only is { } one ? [loadOrder.Plugins[one]] : loadOrder.Plugins;
        counts = new int[loadOrder.Plugins.Count];
        firsts = new int[loadOrder.Plugins.Count];
        formIdStarts = whole ? GameNumbers(loadOrder.Plugins, leftOut) : new string?[loadOrder.Plugins.Count];
        foreach (var p in loadOrder.Plugins) FileNumber(p.Mod.ModKey);
    }

    /// <summary>How many records the load order has (a record several plugins hold counts once).</summary>
    public int Count => keys.Length;
    public RecordEntry this[int row] => (uint)row < (uint)keys.Length ? new(this, row) : throw new ArgumentOutOfRangeException(nameof(row));
    /// <summary>How many records a plugin holds.</summary>
    public int CountIn(int plugin) => counts[plugin];
    /// <summary>The records a plugin holds, with its copy of each, in file order: a cell's references and a quest's
    /// topics come one after another, which is the fast way to read them.</summary>
    public IEnumerable<(RecordEntry Entry, RecordCopy Copy)> In(int plugin)
    {
        var first = firsts[plugin];   // copies has the plugins one after another, each in file order
        var rows = new int[counts[plugin]];
        for (int row = 0; row < keys.Length; row++)
            for (int i = starts[row]; i < starts[row + 1]; i++)
                if (order[i] - first is >= 0 and var at && at < rows.Length) rows[at] = row;
        return rows.Select((row, i) => (this[row], copies[first + i]));
    }
    /// <summary>What couldn't be read, one line per plugin.</summary>
    public IReadOnlyList<string> Problems => problems;
    /// <summary>How many of Problems are record groups that Mutagen can't read.</summary>
    internal int UnreadGroups { get; private set; }

    public RecordEntry? Find(FormKey key) => fileNumbers.TryGetValue(key.ModKey, out var file) ? Find(Key(file, key.ID)) : null;

    /// <summary>The record the game's console means by a FormID, or null with the reason.</summary>
    public RecordEntry? FindGameFormId(uint formId, out string? why)
    {
        if (!whole)
        {
            why = "only chosen plugins are open, and the game's FormIDs depend on the whole load order. Use the FormKey (01295A:Starfield.esm)";
            return null;
        }
        var (style, number) = (formId >> 24) switch
        {
            0xFE => (Style.Light, (formId >> 12) & 0xFFF),
            0xFD => (Style.Medium, (formId >> 16) & 0xFF),
            var top => (Style.Full, top),
        };
        if (formId >> 24 != 0xFF && doubt.TryGetValue(style, out var d) && number >= d.From)
        {
            why = $"{SafeText.OneLine(d.Plugin)} couldn't be opened, so which plugin has this number isn't known. Use the FormKey (01295A:Starfield.esm)";
            return null;
        }
        if (FindCommand.FromConsoleId(formId, loadOrder.Plugins, out why) is not { } key) return null;
        if (Find(key) is { } found) return found;
        why = $"{key.ModKey.FileName} has no record {key.ID:X6}";
        return null;
    }

    /// <summary>The records with this EditorID, in any letter case.</summary>
    public IEnumerable<RecordEntry> FindEditorId(string editorId) =>
        Enumerable.Range(0, Count).Select(row => this[row]).Where(e => string.Equals(e.EditorId, editorId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The winning copy's type, without making the list of copies: a list of millions asks for every row.</summary>
    internal string TypeOf(int row) => copies[order[starts[row + 1] - 1]].Type;
    internal int CopyCount(int row) => starts[row + 1] - starts[row];
    internal RecordCopy CopyAt(int row, int i) => copies[order[starts[row] + i]];
    /// <summary>A copy's place among its plugin's records, in file order (see In).</summary>
    internal int PlaceInPlugin(int row, int i)
    {
        var at = order[starts[row] + i];
        return at - firsts[copies[at].Plugin];
    }
    /// <summary>The record this one is in, by its last whole copy: a partial copy stays where that one put it.</summary>
    internal FormKey? HolderOf(int row)
    {
        int i = CopyCount(row) - 1;
        while (i > 0 && CopyAt(row, i).IsPartial) i--;
        var at = order[starts[row] + i];
        return topics.TryGetValue(at, out var topic) ? ToFormKey(topic) : copies[at].Parent is { } parent ? ToFormKey(parent) : null;
    }
    /// <summary>How many dialogue lines a copy of a topic has in its file, where they come right after it.</summary>
    internal int LinesUnder(int row, int i)
    {
        int at = order[starts[row] + i], end = at + 1;
        while (topics.TryGetValue(end, out var topic) && topic == keys[row]) end++;
        return end - at - 1;
    }
    /// <summary>The place in the load order of the plugin a record belongs to. The plugins got the first file numbers;
    /// a number past them is a plugin that isn't open.</summary>
    internal int OwnPlugin(int row) => (int)(keys[row] >> 32);
    internal int PluginCount => loadOrder.Plugins.Count;
    internal string PluginName(int plugin) => loadOrder.Plugins[plugin].FileName;
    internal FormKey KeyOf(int row) => ToFormKey(keys[row]);
    internal FormKey ToFormKey(ulong key) => new(files[(int)(key >> 32)], (uint)key);
    internal ulong ToKey(FormKey key) => Key(fileNumbers[key.ModKey], key.ID);
    internal RecordEntry? Find(ulong key) => Array.BinarySearch(keys, key) is >= 0 and var row ? new(this, row) : null;

    internal IReadOnlyList<RecordCopy> CopiesOf(int row)
    {
        var list = new RecordCopy[starts[row + 1] - starts[row]];
        for (int i = 0; i < list.Length; i++) list[i] = copies[order[starts[row] + i]];
        return list;
    }

    internal string? GameFormId(int row)
    {
        var file = (int)(keys[row] >> 32);
        if (file >= formIdStarts.Length || formIdStarts[file] is not { } start) return null;
        return start + ((uint)keys[row]).ToString("X8")[start.Length..];
    }

    /// <summary>The plugins whose own records have no game FormID, so that a list shows their FormKeys, which are longer.</summary>
    public IEnumerable<string> PluginsWithoutFormIds => files.Where((_, i) => i >= formIdStarts.Length || formIdStarts[i] == null).Select(f => f.FileName.String);

    static ulong Key(int file, uint local) => ((ulong)file << 32) | local;

    int FileNumber(ModKey file)
    {
        if (fileNumbers.TryGetValue(file, out var n)) return n;
        files.Add(file);
        return fileNumbers[file] = files.Count - 1;
    }

    /// <summary>Per plugin, the first digits of its records' game FormIDs: the other direction of
    /// FindCommand.FromConsoleId, with the same counting. Null past the last number the game has, and after a plugin of
    /// the style that couldn't be opened: whether the game counts that one isn't known.</summary>
    string?[] GameNumbers(List<PluginInfo> plugins, IReadOnlyList<LeftOutPlugin> leftOut)
    {
        var styles = plugins.Select(p => StyleInGame(p.FileName, p.Path) ?? Style.Full).ToList();
        foreach (var style in Enum.GetValues<Style>())
        {
            if (leftOut.Where(l => l.Style == null || l.Style == style).MinBy(l => l.Before) is not { } first) continue;
            var from = styles.Take(first.Before).Count(s => s == style);
            doubt[style] = (from, first.Name);
            if (styles.Count(s => s == style) - from is > 0 and var after)
                problems.Add($"{SafeText.OneLine(first.Name)} couldn't be opened, and whether the game counts it isn't known, so the game FormIDs of the "
                             + $"{after} {style.ToString().ToLowerInvariant()} plugin(s) after it aren't shown (FormKeys are)");
        }
        var counted = new Dictionary<Style, int>();
        return styles.Select(style =>
        {
            var n = counted[style] = counted.GetValueOrDefault(style, -1) + 1;
            if (doubt.TryGetValue(style, out var d) && n >= d.From) return null;
            return style switch
            {
                Style.Light => n < 0x1000 ? $"FE{n:X3}" : null,
                Style.Medium => n < 0x100 ? $"FD{n:X2}" : null,
                _ => n < 0xFD ? $"{n:X2}" : null,
            };
        }).ToArray();
    }

    /// <summary>The style the game gives a plugin, or null when its header can't be read.</summary>
    internal static Style? StyleInGame(string name, string path)
    {
        if (name.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)) return Style.Light;
        try { return RawHeader.Read(path)?.Style; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    /// <summary>Reads every plugin's record headers and EditorIDs, then the names. Throws OperationCanceledException
    /// when cancel is asked for.</summary>
    /// <param name="only">the one plugin whose records to list, or null for all</param>
    internal static RecordIndex Build(LoadOrderSetup loadOrder, bool whole, IReadOnlyList<LeftOutPlugin> leftOut, RecordReader reader,
        IProgress<IndexProgress>? progress, CancellationToken cancel, int? only = null)
    {
        var index = new RecordIndex(loadOrder, whole, leftOut, only);
        index.ReadHeaders(progress, cancel);
        index.ReadNames(reader, progress, cancel);
        index.CheckGroups(reader, cancel);
        return index;
    }

    /// <summary>Lists the record groups Mutagen can't open: their records are here, but have no fields to show.</summary>
    void CheckGroups(RecordReader reader, CancellationToken cancel)
    {
        foreach (var p in read)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var (type, reason) in reader.FailedGroups(p.Index))
                if (copies.Skip(firsts[p.Index]).Take(counts[p.Index]).Count(c => c.Type == type) is > 0 and var n)
                {
                    problems.Add($"{SafeText.OneLine(p.FileName)}: Mutagen can't read its {type} group ({reason}), so its {n} {type} record(s) have no name or fields here, only raw bytes");
                    UnreadGroups++;
                }
        }
    }

    void ReadHeaders(IProgress<IndexProgress>? progress, CancellationToken cancel)
    {
        var (styles, masters) = PatchSources.Styles(loadOrder);
        var found = new List<RecordCopy>();
        var foundKeys = new List<ulong>();
        var types = new Dictionary<string, string>();   // one string per record type, not per record
        var sizes = loadOrder.Plugins.Select(p => new FileInfo(p.Path).Length).ToList();
        long before = 0, total = sizes.Sum();
        foreach (var p in read)
        {
            progress?.Report(new("Reading records", p.FileName, before, total));
            cancel.ThrowIfCancellationRequested();
            var first = firsts[p.Index] = found.Count;
            try
            {
                using var file = new RawFile(p.Path);
                var ids = new IdMap(p.FileName, styles[p.FileName].Style,
                                    masters[p.FileName].Select(m => (m, styles.TryGetValue(m, out var s) ? s.Style : Style.Full)));
                ulong KeyOf(uint stored)
                {
                    var (name, local, _, _) = ids.DecodeAsRead(stored);
                    var (mod, style) = styles.TryGetValue(name, out var s) ? s : (ModKey.FromFileName(name), Style.Full);
                    return Key(FileNumber(mod), IdMap.Mask(local, style));
                }
                ulong? top = null;   // the last record that sits directly in its type's own group
                ulong? topic = null; // the last topic: its lines come right after it
                var walker = new RawWalker(file, deep: false, (_, _, _) => { });
                walker.OnRecord = rec =>
                {
                    if (found.Count % CheckEvery == 0)
                    {
                        progress?.Report(new("Reading records", p.FileName, before + rec.Offset, total));
                        cancel.ThrowIfCancellationRequested();
                    }
                    var key = KeyOf(rec.FormId);
                    ulong? parent = null;
                    if (walker.CurrentGroupType is 0 or null) top = key;
                    else if (walker.CurrentCell is { } cell) parent = KeyOf(cell);
                    else if (rec.Sig != "CELL") parent = top;
                    else if (walker.CurrentWorld is { } world) parent = KeyOf(world);
                    if (rec.Sig == "DIAL") topic = key;
                    else if (rec.Sig == "INFO" && topic is { } t) topics[found.Count] = t;
                    if (!types.TryGetValue(rec.Sig, out var type)) types[rec.Sig] = type = rec.Sig;
                    var (editorId, hasName) = Fields(file, rec, NamedTypes.Contains(type) ? NameField(type) : null);
                    found.Add(new(p.Index, type, rec.Flags, rec.Offset, rec.Size, editorId, null) { Parent = parent, HasName = hasName });
                    foundKeys.Add(key);
                };
                walker.Walk();
                if (walker.StoppedEarly is { } why)
                    problems.Add($"{SafeText.OneLine(p.FileName)} can't be read past a bad spot ({SafeText.OneLine(why)}), so records after it may be missing");
            }
            catch (Exception e) when (e is not OperationCanceledException && Fatal.Recoverable(e))
            {
                problems.Add($"{SafeText.OneLine(p.FileName)} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message)}), so some of its records are missing");
            }
            counts[p.Index] = found.Count - first;
            before += sizes[p.Index];
        }
        copies = found.ToArray();
        Group(foundKeys.ToArray());
    }

    /// <summary>Makes the rows. The files were read in load order, so a record's copies are too.</summary>
    void Group(ulong[] sorted)
    {
        order = Enumerable.Range(0, sorted.Length).ToArray();
        Array.Sort(sorted, order);
        var rowStarts = new List<int>();
        for (int i = 0; i < sorted.Length; i++)
            if (i == 0 || sorted[i] != sorted[i - 1]) rowStarts.Add(i);
        keys = rowStarts.Select(i => sorted[i]).ToArray();
        rowStarts.Add(sorted.Length);
        starts = rowStarts.ToArray();
        // the sort doesn't keep equal keys in the order they came
        for (int row = 0; row < keys.Length; row++)
            if (starts[row + 1] - starts[row] > 1) Array.Sort(order, starts[row], starts[row + 1] - starts[row]);
    }

    /// <summary>Names come from Mutagen, which finds a localized plugin's text.</summary>
    void ReadNames(RecordReader reader, IProgress<IndexProgress>? progress, CancellationToken cancel)
    {
        var rowOf = new int[copies.Length];
        for (int row = 0; row < keys.Length; row++)
            for (int i = starts[row]; i < starts[row + 1]; i++) rowOf[order[i]] = row;
        for (int i = 0; i < copies.Length; i++)
        {
            if (i % CheckEvery == 0)
            {
                progress?.Report(new("Reading names", loadOrder.Plugins[copies[i].Plugin].FileName, i, copies.Length));
                cancel.ThrowIfCancellationRequested();
            }
            // a record Mutagen can't read has no name here; its raw view shows the field
            if (copies[i].HasName)
            {
                var rec = reader.Read(this, keys[rowOf[i]], copies[i], out _);
                var name = rec == null ? null : FindCommand.NameOf(rec);
                copies[i] = copies[i] with { Name = name, NameUnread = name == null && (rec == null || RecordTrees.TextMissing(() => (rec as ITranslatedNamedGetter)?.Name)) };
            }
        }
    }

    /// <summary>A record's EditorID, and whether it holds the name field (null: don't look for one).</summary>
    static (string? EditorId, bool HasName) Fields(RawFile file, RawRecord rec, uint? nameField)
    {
        var data = file.Span(rec.Offset + 24, checked((int)rec.Size));
        if ((rec.Flags & Flags.Compressed) != 0)
        {
            if (Subrecords.Decompress(data, out _) is not { } unpacked) return (null, false);
            data = unpacked;
        }
        string? editorId = null;
        long next = 0;
        uint big = 0;   // an XXXX field gives the next field's size
        while (next + 6 <= data.Length)
        {
            var field = data[(int)next..];
            var type = BinaryPrimitives.ReadUInt32LittleEndian(field);
            if (type == Xxxx && field.Length >= 10)
            {
                big = BinaryPrimitives.ReadUInt32LittleEndian(field[6..]);
                next += 10;
                continue;
            }
            long size = big != 0 ? big : BinaryPrimitives.ReadUInt16LittleEndian(field[4..]);
            big = 0;
            if (6 + size > field.Length) break;
            if (type == Edid && editorId == null)
            {
                editorId = SafeText.OneLine(Encoding.UTF8.GetString(field.Slice(6, (int)size)).TrimEnd('\0'));
                if (nameField == null) break;
            }
            if (type == nameField) return (editorId, true);
            next += 6 + size;
        }
        return (editorId, false);
    }
}

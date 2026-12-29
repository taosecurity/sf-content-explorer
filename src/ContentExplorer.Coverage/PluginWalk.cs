using System.Diagnostics;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.Coverage;

/// <summary>What the walk found in one plugin; saved as one JSON file.</summary>
sealed class PluginReport
{
    /// <summary>Raise it when the walk or this layout changes, so older files are made again.</summary>
    public const int CurrentFormat = 2;

    public int Format { get; set; } = CurrentFormat;
    public string Plugin { get; set; } = "";
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public List<string> LoadOrder { get; set; } = [];
    /// <summary>The size and time of each file in LoadOrder: a tree can hold any plugin's fields and names.</summary>
    public List<FileStamp> Files { get; set; } = [];

    /// <summary>The records the index lists, and the record headers a separate count finds.</summary>
    public int Records { get; set; }
    public int HeadersCounted { get; set; }
    public int GroupsCounted { get; set; }
    /// <summary>The count in the plugin's own header. Mutagen writes records and groups there; Starfield's own plugins
    /// read so far hold one more than their records.</summary>
    public uint? CountInFile { get; set; }
    /// <summary>Why the index and the count differ; empty when they agree.</summary>
    public List<string> CountProblems { get; set; } = [];

    public int Trees { get; set; }
    public SortedDictionary<string, TypeCount> Types { get; set; } = new(StringComparer.Ordinal);
    public List<Finding> Findings { get; set; } = [];
    public double Seconds { get; set; }
    public long PeakWorkingSetMB { get; set; }
    public long PeakPrivateMB { get; set; }

    /// <summary>What must be explained or fixed, one line each.</summary>
    public IEnumerable<string> Failures() => CountProblems.Concat(
        Findings.Where(f => FindingKind.Failing.Contains(f.Kind)).Select(f => $"{f.Records.Count} {f.Type}: {f.Kind} ({f.Reason})"));
}

readonly record struct FileStamp(long Size, DateTime Modified);

sealed class TypeCount
{
    public int Records { get; set; }
    public int Fields { get; set; }
    public int NotDecoded { get; set; }
    public double TreeMs { get; set; }
    public double RawMs { get; set; }
    /// <summary>The record that took longest. The first tree that needs a link's name waits for every plugin's
    /// EditorIDs of that type, so this can be a wait and not the record itself.</summary>
    public double SlowestMs { get; set; }
    public string Slowest { get; set; } = "";
    public SortedDictionary<string, FieldCount> Signatures { get; set; } = new(StringComparer.Ordinal);
}

sealed class FieldCount
{
    public int Count { get; set; }
    public int NotDecoded { get; set; }
    /// <summary>How many come after a STOP field in a furniture or terminal record. Mutagen's parser ends at STOP there,
    /// so the "not decoded" mark can't see them.</summary>
    public int AfterStop { get; set; }
}

/// <summary>Records of one type with the same thing to say about them.</summary>
sealed class Finding
{
    public string Kind { get; set; } = "";
    public string Type { get; set; } = "";
    public string Reason { get; set; } = "";
    public List<string> Records { get; set; } = [];
}

static class FindingKind
{
    public const string Crash = "crash", NoTree = "no tree", EarlierCopy = "tree without an earlier copy's fields", ReadInPart = "tree, but not read to the end", Damaged = "damaged data",
        Unreadable = "unreadable value in the tree", TooMany = "tree cut at the node cap", TooDeep = "tree cut at the depth cap",
        EditorId = "EditorID differs from Mutagen's", Name = "name differs from Mutagen's";

    // The index takes its names from Mutagen too, so Name finds only a name field the index missed, not a wrong text.

    /// <summary>The kinds that fail a run. The others go in the coverage report.</summary>
    public static readonly HashSet<string> Failing = [Crash, NoTree, EarlierCopy, EditorId, Name];
}

/// <summary>Builds the tree and the raw view of every record copy in one plugin, in file order.</summary>
sealed class PluginWalk(ContentSession session, int plugin, TextWriter log)
{
    static readonly TimeSpan LogEvery = TimeSpan.FromSeconds(30);

    readonly PluginReport report = new();
    readonly Dictionary<(string Kind, string Type, string Reason), Finding> findings = [];

    public PluginReport Run()
    {
        var clock = Stopwatch.StartNew();
        var path = session.PathOf(plugin);
        report.Plugin = session.Plugins[plugin];
        report.Records = session.Index.CountIn(plugin);
        Count(path);
        var nextLog = LogEvery;
        int done = 0;
        foreach (var (entry, copy) in session.Index.In(plugin))
        {
            One(entry, copy);
            done++;
            if (clock.Elapsed < nextLog) continue;
            nextLog = clock.Elapsed + LogEvery;
            log.WriteLine($"  {report.Plugin}: {done:N0} of {report.Records:N0} records, {done / clock.Elapsed.TotalSeconds:N0} per second");
        }
        report.Findings = findings.Values.OrderBy(f => f.Kind, StringComparer.Ordinal).ThenBy(f => f.Type, StringComparer.Ordinal).ThenByDescending(f => f.Records.Count).ToList();
        report.Seconds = Math.Round(clock.Elapsed.TotalSeconds, 2);
        (report.PeakWorkingSetMB, report.PeakPrivateMB) = Memory.Peak();
        return report;
    }

    void Count(string path)
    {
        var headers = HeaderCount.Of(path);
        report.HeadersCounted = headers.Records;
        report.GroupsCounted = headers.Groups;
        report.CountInFile = RawHeader.Read(path)?.NumRecords;
        if (headers.Problem != null) report.CountProblems.Add($"counting the record headers: {headers.Problem}");
        var indexed = session.Index.In(plugin).GroupBy(r => r.Copy.Type).ToDictionary(g => g.Key, g => g.Count());
        foreach (var type in headers.Types.Keys.Union(indexed.Keys).Order(StringComparer.Ordinal))
            if (headers.Types.GetValueOrDefault(type) is var counted && indexed.GetValueOrDefault(type) is var listed && counted != listed)
                report.CountProblems.Add($"{SafeText.OneLine(type)}: the file has {counted} records and the index {listed}");
    }

    void One(RecordEntry entry, RecordCopy copy)
    {
        var key = entry.FormKey;
        if (!report.Types.TryGetValue(copy.Type, out var type)) report.Types[copy.Type] = type = new();
        type.Records++;
        try
        {
            var start = Stopwatch.GetTimestamp();
            var unread = new List<string>();
            var tree = session.TreeAt(entry, plugin, unread);
            var treeMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (tree is { } t)
            {
                report.Trees++;
                if (t.NotShown > 0) Note(FindingKind.TooMany, copy, $"more than {FindTree.MaxNodes} nodes", key);
                // a partial copy's tree takes the fields it leaves out from the earlier copies
                foreach (var line in unread) Note(FindingKind.EarlierCopy, copy, line, key);
                Look(t.Nodes, copy, key);
            }

            start = Stopwatch.GetTimestamp();
            var raw = session.Raw(key, copy);
            var rawMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            type.TreeMs += treeMs;
            type.RawMs += rawMs;
            if (treeMs + rawMs > type.SlowestMs) (type.SlowestMs, type.Slowest) = (treeMs + rawMs, key.ToString());
            if (tree == null) Note(FindingKind.NoTree, copy, raw.NotRead ?? "no reason given", key);
            else if (raw.NotRead != null) Note(FindingKind.ReadInPart, copy, raw.NotRead, key);
            if (raw.Problem != null) Note(FindingKind.Damaged, copy, raw.Problem, key);
            Fields(raw, type);

            if (session.Read(key, copy, out _) is not { } rec) return;
            if (SafeText.OneLine(rec.EditorID ?? "") != (copy.EditorId ?? "")) Note(FindingKind.EditorId, copy, "the index and Mutagen disagree", key);
            if ((FindCommand.NameOf(rec) ?? "") != (copy.Name ?? "")) Note(FindingKind.Name, copy, "the index and Mutagen disagree", key);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            Note(FindingKind.Crash, copy, RecordReader.Reason(e), key);
        }
    }

    static void Fields(RawView raw, TypeCount type)
    {
        bool stops = raw.Copy.Type is "FURN" or "TERM", stopped = false;
        foreach (var field in raw.Fields)
        {
            if (!type.Signatures.TryGetValue(field.Type, out var count)) type.Signatures[field.Type] = count = new();
            type.Fields++;
            count.Count++;
            if (!field.Decoded) { type.NotDecoded++; count.NotDecoded++; }
            if (stopped) count.AfterStop++;
            stopped |= stops && field.Type == "STOP";
        }
    }

    void Look(List<TreeNode> nodes, RecordCopy copy, FormKey key)
    {
        foreach (var node in nodes)
            if (node.Children != null) Look(node.Children, copy, key);
            else if (node.Text!.StartsWith("(unreadable:", StringComparison.Ordinal)) Note(FindingKind.Unreadable, copy, $"{node.Name}: {node.Text}", key);
            else if (node.Text.StartsWith("(deeper than", StringComparison.Ordinal)) Note(FindingKind.TooDeep, copy, node.Name, key);
    }

    void Note(string kind, RecordCopy copy, string reason, FormKey key)
    {
        if (!findings.TryGetValue((kind, copy.Type, reason), out var finding))
            findings[(kind, copy.Type, reason)] = finding = new() { Kind = kind, Type = copy.Type, Reason = reason };
        var id = key.ToString();
        if (finding.Records.Count == 0 || finding.Records[^1] != id) finding.Records.Add(id);
    }
}

static class Memory
{
    /// <summary>This process's highest memory use so far in MB: the working set (with the mapped plugin files) and its
    /// own memory.</summary>
    public static (long WorkingSet, long Private) Peak()
    {
        using var me = Process.GetCurrentProcess();
        return (me.PeakWorkingSet64 >> 20, me.PeakPagedMemorySize64 >> 20);
    }
}

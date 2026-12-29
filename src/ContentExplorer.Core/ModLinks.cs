using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.Core;

// The links between records and files as the window lists them, in both directions, and triage's findings by file. Every
// text from the mod goes through SafeText.OneLine.

/// <summary>A file that a record names, as one line.</summary>
/// <param name="File">the mod's file the line leads to, or null when the mod has none</param>
public sealed record NamedFileLine(string Text, ModFile? File)
{
    /// <summary>Whether a click opens the file.</summary>
    public bool Opens => File != null;
    /// <summary>The first line: whether the file is there, its kind and its path.</summary>
    public string Head => Text.Split('\n')[0];
    /// <summary>The second line: where the file is, or why it isn't there.</summary>
    public string Where => Text[(Head.Length + 1)..].Trim();
    public override string ToString() => Text;
}

/// <summary>A record that names a file, as one line.</summary>
public sealed record NamingRecordLine(FormKey Record, string Text)
{
    public override string ToString() => Text;
}

/// <summary>The files one record names.</summary>
/// <param name="From">which copy of the record was read, and what couldn't be</param>
public sealed record RecordFiles(string From, IReadOnlyList<NamedFileLine> Lines);

public sealed partial class ModContents
{
    static string Word(FileState state) => state switch
    {
        FileState.Found => "found",
        FileState.NotLoaded => "NOT LOADED",
        FileState.Missing => "MISSING",
        _ => "not checked",
    };

    /// <summary>The files a record of the open load order names, each with whether it is there: read from the mod's own
    /// copy, or the winning one when the mod has none. Null when the load order has no such record. It can take seconds,
    /// and waits while triage runs. Throws as WhereAre does.</summary>
    public RecordFiles? FilesOf(FormKey key, IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        if (Session is not { } session || session.Index.Find(key) is not { } record) return null;
        var copies = record.Copies;
        var copy = record.Winner;
        if (Source != ModSource.Game)
            for (int i = copies.Count - 1; i >= 0; i--)
                if (IsOwn(session.Plugins[copies[i].Plugin]))
                {
                    copy = copies[i];
                    break;
                }
        var named = LinksOf(record, copy, out var why);
        var answers = WhereAre(named, progress, cancel);
        var plugin = SafeText.OneLine(session.Plugins[copy.Plugin]);
        var from = why != null ? $"The copy in {plugin} can't be read ({SafeText.OneLine(why)}), so the files it names aren't listed."
            : named.Count == 0 ? $"The copy in {plugin} names no file that is looked for." : $"Named by the copy in {plugin}:";
        if (why == null && copy.IsPartial) from += " It is a partial copy, so only what it holds itself is listed.";
        return new(from, named.Zip(answers, (l, a) => new NamedFileLine(
            $"{Word(a.State)}  {l.Kind}  {l.Path}\n    {a.Text}", l.Files.Count == 0 ? null : Loaded(l) ?? l.Files[0])).ToList());
    }

    /// <summary>The records that name a file, one line each. None when NamedBy has none, or wasn't looked for.</summary>
    public IReadOnlyList<NamingRecordLine> NamingRecords(ModFile file) =>
        NamedBy(file)?.GroupBy(l => l.Record.FormKey).Select(g =>
        {
            var link = g.First();
            var id = SafeText.OneLine(link.Record.EditorId) is { Length: > 0 } e ? "  " + e : "";
            return new NamingRecordLine(g.Key, $"{link.Copy.Type}  {link.Record.FormId ?? g.Key.ToString()}{id}  ({string.Join(", ", g.Select(l => l.Kind).Distinct())})");
        }).ToList() ?? [];
}

/// <summary>Triage's findings, for the files and the lines of the tree.</summary>
public static class ModFindings
{
    static string Line(ModFinding f) => $"    {(f.Look ? "LOOK" : "NOTE")}  {f.Text}";

    /// <summary>For each file with findings, LOOK if one of them is, else NOTE.</summary>
    public static IReadOnlyDictionary<ModFile, string> Marks(ModTriage triage) =>
        triage.Findings.Where(f => f.On != null).GroupBy(f => f.On!).ToDictionary(g => g.Key, g => g.Any(f => f.Look) ? "LOOK" : "NOTE");

    /// <summary>The findings on one file, or a line that says it has none.</summary>
    public static IReadOnlyList<string> On(ModTriage triage, ModFile file)
    {
        var lines = triage.Findings.Where(f => f.On == file).Select(Line).ToList();
        return lines.Count == 0 ? ["Triage has no finding on this file."] : ["Triage's findings on this file:", .. lines];
    }

    /// <summary>The findings that are on no file that can be picked: about a folder, an archive (a heading in the tree), the
    /// whole mod, or a file that wasn't read.</summary>
    public static IReadOnlyList<string> Elsewhere(ModTriage triage)
    {
        var lines = triage.Findings.Where(f => f.On is not { } file || file.Archive == null && file.Path.EndsWith(".ba2", StringComparison.Ordinal))
            .Select(f => f.File.Length == 0 ? Line(f) : $"{Line(f)}  [{f.File}]").ToList();
        return lines.Count == 0 ? [] : ["Findings about a folder, an archive or the whole mod:", .. lines];
    }
}

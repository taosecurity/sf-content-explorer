using System.Globalization;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>One line of the mod's file tree: a heading that opens and closes, or a file.</summary>
/// <param name="Key">which heading it is, or which one a file is under</param>
/// <param name="Depth">how far it is indented</param>
public abstract record ModRow(string Key, int Depth)
{
    protected string Indent => new(' ', Depth * 4);
}

/// <param name="Label">safe to print</param>
public sealed record ModHeading(string Key, int Depth, string Label, bool Open) : ModRow(Key, Depth)
{
    public string Text => $"{Indent}{(Open ? "▾" : "▸")} {Label}";

    // An open and a closed heading are the same line: the list control finds what it has selected by this. When they
    // weren't, it kept each heading that was opened by a click, and selected them all again at the next refresh.
    public bool Equals(ModHeading? other) => other?.Key == Key;
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);
}

/// <param name="At">its place under the heading</param>
/// <param name="Name">the file's path, safe to print</param>
/// <param name="Detail">its size, how it is stored and, outside its archive's own heading, where it is</param>
public sealed record ModLine(string Key, int Depth, int At, string Name, string Detail) : ModRow(Key, Depth)
{
    /// <summary>The winner column: a word, or "" when no load order was compared or there is nothing to win.</summary>
    public string Win { get; init; } = "";
    /// <summary>The whole answer behind Win.</summary>
    public string WinText { get; init; } = "";
    public string Text => Indent + Name;
    public string Tip => WinText.Length == 0 ? $"{Name}\n{Detail}" : $"{Name}\n{Detail}\n{WinText}";
}

/// <summary>A mod's files under five headings: Plugins, Archives (each opens to the files in it), Loose files, Scripts and
/// Binaries. A script or binary is listed under its own heading and also where it is: loose, or in its archive. Every
/// heading starts closed, and a file's line is made only when it is asked for.</summary>
public sealed class ModTree : LazyList<ModRow>
{
    sealed class Node(string key, int depth, string label, ModFile[] files, bool sayWhere)
    {
        public readonly string Key = key, Label = label;
        public readonly int Depth = depth;
        public readonly ModFile[] Files = files;
        public readonly bool SayWhere = sayWhere;   // the heading doesn't say which archive holds a file
        public List<Node> Children = [];
        public bool Open;
        public int Start = -1;                      // the heading's place, or -1 when it isn't in the list
    }

    readonly List<Node> groups;
    readonly Dictionary<string, Node> byKey = new(StringComparer.Ordinal);
    List<Node> shown = [];   // the headings now in the list, in order
    IReadOnlyDictionary<ModFile, string> marks = new Dictionary<ModFile, string>();

    IReadOnlyDictionary<ModFile, FileWinner> winners = new Dictionary<ModFile, FileWinner>();

    /// <summary>Fills the winner column of these files, and empties it for all others.</summary>
    public void ShowWinners(IReadOnlyDictionary<ModFile, FileWinner> answers)
    {
        winners = answers;
        Refresh();
    }

    static string Word(WinState state) => state switch
    {
        WinState.Wins => "wins",
        WinState.Overwritten => "overwritten",
        WinState.Uncertain => "uncertain",
        WinState.NotThere => "not there",
        _ => "",
    };

    /// <summary>Puts a word (LOOK or NOTE) before the detail of each of these files.</summary>
    public void Mark(IReadOnlyDictionary<ModFile, string> words)
    {
        marks = words;
        Refresh();
    }

    public ModTree(ModContents mod) : this(mod.Files, mod.Archives, mod.Source == ModSource.Game) { }

    internal ModTree(IReadOnlyList<ModFile> files, IReadOnlyList<ModArchive> archives, bool game)
    {
        var loose = files.Where(f => f.Archive == null).ToArray();
        var isArchive = archives.Select(a => a.Path).ToHashSet(StringComparer.Ordinal);
        var packed = files.Where(f => f.Archive != null).ToLookup(f => f.Archive!, StringComparer.Ordinal);
        var nothing = game ? "nothing in this load order loads it" : "nothing in the mod loads it";
        var inside = archives.Select((a, i) =>
        {
            var held = packed[a.Path].ToArray();
            var count = held.Length == 0 ? "no files listed" : Number(held.Length);
            var loads = a.LoadedBy is { } by ? $"loaded by {SafeText.OneLine(by)}" : nothing;
            return new Node("a" + i.ToString(CultureInfo.InvariantCulture), 1, $"{a.Path}  ({count}), {loads}", held, false);
        }).ToList();
        var plugins = loose.Where(f => ArchiveInput.IsPluginName(f.Path)).ToArray();
        var others = loose.Where(f => !ArchiveInput.IsPluginName(f.Path) && !isArchive.Contains(f.Path)).ToArray();
        var scripts = files.Where(ModDetails.IsScript).ToArray();
        var binaries = files.Where(ModDetails.IsBinary).ToArray();
        groups =
        [
            Group("plugins", "Plugins", plugins, false),
            new Node("archives", 0, $"Archives  ({Number(inside.Count)})", [], false) { Children = inside },
            Group("loose", "Loose files", others, false),
            Group("scripts", "Scripts", scripts, true),
            Group("binaries", "Binaries", binaries, true),
        ];
        foreach (var node in groups.Concat(inside)) byKey.Add(node.Key, node);
        Place();
    }

    static Node Group(string key, string name, ModFile[] files, bool sayWhere) => new(key, 0, $"{name}  ({Number(files.Length)})", files, sayWhere);

    static string Number(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    static string Detail(ModFile file, bool sayWhere)
    {
        var size = file.Size is { } bytes ? $"{Number(bytes)} {(bytes == 1 ? "byte" : "bytes")}" : "size unknown";
        if (file.Archive == null) return sayWhere ? $"loose, {size}" : size;
        var stored = file.Compressed switch { true => "compressed", false => "stored", null => "can't be read" };
        return $"{(sayWhere ? $"in {file.Archive}, " : "")}{stored}, {size}";
    }

    public override ModRow this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            var node = HeadingOf(shown, static h => h.Start, index);
            if (index == node.Start) return new ModHeading(node.Key, node.Depth, node.Label, node.Open);
            var at = index - node.Start - 1;
            var file = node.Files[at];
            var detail = Detail(file, node.SayWhere);
            var won = winners.GetValueOrDefault(file);
            return new ModLine(node.Key, node.Depth + 1, at, file.Path, marks.TryGetValue(file, out var mark) ? $"{mark}, {detail}" : detail)
            {
                Win = won == null ? "" : Word(won.State), WinText = won?.Text ?? "",
            };
        }
    }

    /// <summary>The file a line of this tree shows.</summary>
    public ModFile FileOf(ModLine line) => byKey[line.Key].Files[line.At];

    /// <summary>Whether a line is under a heading, also in an archive under Archives.</summary>
    public bool IsUnder(ModLine line, ModHeading heading) => line.Key == heading.Key || byKey[heading.Key].Children.Contains(byKey[line.Key]);

    public override int IndexOf(ModRow line)
    {
        if (!byKey.TryGetValue(line.Key, out var node) || node.Start < 0) return -1;
        if (line is ModHeading) return node.Start;
        return line is ModLine file && node.Open && file.At < node.Files.Length ? node.Start + 1 + file.At : -1;
    }

    /// <summary>Opens or closes a heading and returns its place, or -1 when it isn't in the list. An archive's heading is in
    /// the list only while Archives is open.</summary>
    public int SetOpen(string key, bool open)
    {
        if (!byKey.TryGetValue(key, out var node) || node.Start < 0) return -1;
        if (node.Open != open)
        {
            node.Open = open;
            Place();
            Refresh();
        }
        return node.Start;
    }

    void Place()
    {
        foreach (var node in shown) node.Start = -1;
        shown = groups.SelectMany(g => g.Open ? [g, .. g.Children] : new List<Node> { g }).ToList();
        int at = 0;
        foreach (var node in shown)
        {
            node.Start = at;
            at += 1 + (node.Open ? node.Files.Length : 0);
        }
        Count = at;
    }
}

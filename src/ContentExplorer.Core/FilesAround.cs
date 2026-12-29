using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>The files the game loads beside an open mod's own: the archives of its masters and the ones an INI file lists,
/// the loose files in the Data folder, and the material databases. Each archive's names are read once per search and only
/// the wanted ones are kept, because the game's list has 1.8 million. Which copy wins isn't told here (FileContest does).</summary>
sealed class FilesAround
{
    readonly AssetIndex loose;   // loose files, and the material databases: archives aren't in it
    readonly List<AssetIndex.LoadedArchive> archives;
    readonly HashSet<string> official;
    readonly string data;
    readonly IReadOnlyList<string> dirs;
    readonly Dictionary<string, string?> places = new(StringComparer.Ordinal);   // a path looked for, and where it is
    readonly HashSet<string> gaps = [];

    /// <param name="plugins">the plugins whose archives load, without the mod's own</param>
    /// <param name="dirs">the folders for archives and loose files, the first that has a file wins</param>
    /// <param name="own">the names of the archives the mod lists itself, which aren't searched here</param>
    /// <param name="noData">why data isn't the game's folder, or null when it may be</param>
    public FilesAround(IReadOnlyList<string> plugins, IReadOnlyList<string> dirs, string data, IReadOnlyList<string> inis, IReadOnlySet<string> own, string? noData)
    {
        this.dirs = dirs;
        this.data = CommandLineOf.FullPath(data);
        loose = AssetIndex.Build([], dirs, [], "en");
        // English voices, as sf-mod-check takes them when it isn't told another language
        var index = AssetIndex.Build(plugins, dirs, inis, "en", names: false);
        var games = VanillaIndex.OfficialArchives(data);
        official = games.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (loaded, unreadable) = PluginArchives.InLoadOrder(index, plugins, inis, official);
        archives = loaded.Where(a => !own.Contains(Ba2Names.Normalize(Path.GetFileName(a.Path)))).ToList();
        foreach (var (archive, _) in unreadable) Unreadable(archive);
        if (games.Count == 0) gaps.Add(noData ?? $"none of the game's archives is in {SafeText.OneLine(this.data)}");
    }

    /// <summary>What wasn't read, one part of a sentence each. With one of these, a file that isn't found may still be there.</summary>
    public IReadOnlyCollection<string> Gaps => gaps;

    void Unreadable(string archive) => gaps.Add($"{SafeText.OneLine(archive)} can't be read");

    /// <summary>A material database of the mod's own: a loose file, or the entry of an archive.</summary>
    public void AddDatabase(string file, string? entry) => loose.AddCdb(file, entry);

    /// <summary>A voice file's path with a * for the voice type, or null for any other path.</summary>
    static string? AnyVoice(string path) => path.StartsWith(@"sound\voice\", StringComparison.Ordinal) && path.Split('\\') is { Length: 5 } p ? $@"sound\voice\{p[2]}\*\{p[4]}" : null;

    /// <summary>A plugin's loose voice files, as AnyVoice names them.</summary>
    IEnumerable<(string Any, string File)> LooseVoices(string plugin)
    {
        var all = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 };
        IEnumerable<string> found = dirs.Where(Directory.Exists);
        foreach (var name in (string[])["sound", "voice", plugin, "*"]) found = found.SelectMany(d => Directory.EnumerateDirectories(d, name, all));
        return found.SelectMany(d => Directory.EnumerateFiles(d, "*", all)).Select(f => ($@"sound\voice\{plugin}\*\{Path.GetFileName(f).ToLowerInvariant()}", f));
    }

    /// <summary>Looks for the paths that weren't looked for yet. In a voice file's path, a * stands for any voice type. A
    /// stopped search keeps nothing.</summary>
    public void Search(IEnumerable<string> paths, IProgress<IndexProgress>? progress, CancellationToken cancel)
    {
        var found = paths.Where(p => !places.ContainsKey(p)).Distinct(StringComparer.Ordinal).ToDictionary(p => p, _ => (string?)null, StringComparer.Ordinal);
        if (found.Count == 0) return;
        var anyVoice = found.Keys.Where(p => p.Contains('*') && AnyVoice(p) == p).ToList();
        for (int i = 0; i < archives.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var (file, type, why) = archives[i];
            var name = Path.GetFileName(file);
            progress?.Report(new("Looking for files", SafeText.OneLine(name), i, archives.Count));
            try
            {
                foreach (var entry in Ba2Names.Read(file))
                {
                    if (type == "GNRL" && entry.EndsWith(".cdb", StringComparison.Ordinal)) loose.AddCdb(file, entry);
                    if (!FileContest.IsServed(type, entry)) continue;
                    foreach (var path in (string?[])[entry, anyVoice.Count > 0 ? AnyVoice(entry) : null])
                        if (path != null && found.ContainsKey(path))
                            found[path] = official.Contains(name) ? $"in the game's archive {SafeText.OneLine(name)}" : $"in the archive {SafeText.OneLine(name)}, {SafeText.OneLine(why)}";
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Unreadable(name); }
        }
        foreach (var path in found.Keys.Where(p => found[p] == null).ToList())
            if (!path.Contains('*') && loose.LoosePath(path) is { } file) found[path] = LooseIn(file);
        foreach (var plugin in anyVoice.Where(p => found[p] == null).Select(p => p.Split('\\')[2]).Distinct().ToList())
            foreach (var (any, file) in LooseVoices(plugin))
                if (found.TryGetValue(any, out var place) && place == null) found[any] = LooseIn(file);
        foreach (var (path, place) in found) places[path] = place;
    }

    // a data folder without the game's archives may be the plugin's own, standing in for one that isn't known
    string LooseIn(string file) => official.Count > 0 && file.StartsWith(data + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        ? "loose in the game's Data folder" : $"loose, as {SafeText.OneLine(file)}";

    /// <summary>Where a path that was searched for is, in words, or null when it is nowhere.</summary>
    public string? PlaceOf(string path) => places[path];

    /// <summary>Whether a material database holds the material; null when none could be read, and why says so.</summary>
    public bool? InDatabase(string material, out string? why)
    {
        var held = loose.InCdb(material);
        why = held == null ? SafeText.OneLine(loose.CdbProblem) : null;
        return held;
    }
}

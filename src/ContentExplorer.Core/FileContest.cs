using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>What becomes of one file of a mod in a load order.</summary>
public enum WinState
{
    /// <summary>The game uses this copy.</summary>
    Wins,
    /// <summary>The load order has this copy, and the game uses another one.</summary>
    Overwritten,
    /// <summary>The load order has this copy, but it isn't known whether the game uses it. The text says why.</summary>
    Uncertain,
    /// <summary>The load order doesn't have this copy: the mod isn't in it, or another version is.</summary>
    NotThere,
    /// <summary>Nothing to win: a plugin, an archive, or a file the game can't reach.</summary>
    NoContest,
}

/// <summary>Which copy of a file the game uses.</summary>
/// <param name="Text">the answer in words, with the copy that wins or the ones this copy overwrites</param>
/// <param name="Winner">the copy that wins, as sf-mod-check's ba2 find marks it: an archive's name, or a loose file's full
/// path. Null when there is none, or for NoContest. For Uncertain it is the likely one.</param>
public sealed record FileWinner(WinState State, string Text, string? Winner)
{
    public string? Winner { get; } = SafeText.OneLine(Winner);
}

/// <summary>The answers for a mod's files, in the order they were asked for.</summary>
/// <param name="Notes">what limits the answers, one line each</param>
public sealed record ModWinners(IReadOnlyList<FileWinner> Files, IReadOnlyList<string> Notes);

/// <summary>The copies of some file names in an open load order, and which one wins, by the rules of sf-mod-check's ba2
/// find: a loose file in the first folder that has it, else the last loaded archive that holds it. ba2 find also counts
/// archives that only carry a plugin's name, which the game doesn't open (PluginArchives). Each archive's names are
/// read once, and only the wanted ones are kept.</summary>
sealed class FileContest
{
    readonly AssetIndex index;
    readonly List<AssetIndex.LoadedArchive> archives;   // in load order: a later one wins
    readonly List<(string Archive, string Why)> unreadable;   // archives that load, and whose type can't be read either
    readonly Dictionary<string, int> placeOf = new(StringComparer.Ordinal);   // an archive's name, normalized
    readonly Dictionary<string, List<int>> held = new(StringComparer.Ordinal);   // a wanted name, and the archives with it
    readonly Dictionary<int, string> unread = [];   // an archive whose names can't be read
    readonly HashSet<string> official;
    readonly string data;
    readonly bool looseReplaces;

    /// <param name="language">of the voice archives: English, as sf-mod-check takes it when it isn't told another one</param>
    public FileContest(ContentSession order, IReadOnlyList<string> inis, IEnumerable<string> wanted, IProgress<IndexProgress>? progress, CancellationToken cancel, string language = "en")
    {
        data = CommandLineOf.FullPath(order.DataDir);
        index = AssetIndex.Build(order.Plugins, order.AssetDirs, inis, language, names: false);
        looseReplaces = AssetIndex.LooseFilesReplaceArchives(inis);
        official = VanillaIndex.OfficialArchives(data).ToHashSet(StringComparer.OrdinalIgnoreCase);
        (archives, unreadable) = PluginArchives.InLoadOrder(index, order.Plugins, inis, official);
        foreach (var name in wanted) held.TryAdd(name, []);
        for (int i = 0; i < archives.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var (file, type, _) = archives[i];
            placeOf[Ba2Names.Normalize(Path.GetFileName(file))] = i;
            progress?.Report(new("Looking for other copies", NameOf(i), i, archives.Count));
            try
            {
                foreach (var name in Ba2Names.Read(file))
                    if (IsServed(type, name) && held.TryGetValue(name, out var at) && (at.Count == 0 || at[^1] != i)) at.Add(i);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { unread[i] = SafeText.OneLine(e.Message); }
        }
    }

    /// <summary>The game takes only textures from a texture archive.</summary>
    internal static bool IsServed(string type, string name) => type != "DX10" || name.EndsWith(".dds", StringComparison.Ordinal);

    string NameOf(int archive) => SafeText.OneLine(Path.GetFileName(archives[archive].Path));

    /// <summary>The archives that should load and can't be read, with the reason.</summary>
    public IEnumerable<(string Archive, string Why)> Unread =>
        unreadable.Select(u => (SafeText.OneLine(u.Archive), SafeText.OneLine(u.Why))).Concat(unread.Select(u => (NameOf(u.Key), u.Value)));

    /// <summary>The file the load order loads for an archive's name, or null.</summary>
    public string? ArchiveFile(string name) => placeOf.TryGetValue(name, out var at) ? archives[at].Path : null;

    /// <summary>Whether and why the load order loads an archive.</summary>
    public string ArchiveText(string name) => placeOf.TryGetValue(name, out var at) ? $"loaded, {SafeText.OneLine(archives[at].Why)}" : NotLoaded(name);

    string NotLoaded(string name) =>
        unreadable.Any(u => Ba2Names.Normalize(u.Archive) == name) ? "this load order's copy of the archive can't be read"
        : index.Skipped.Any(s => Ba2Names.Normalize(s.Archive) == name && s.Why.StartsWith("voices for another language", StringComparison.Ordinal)) ? "the archive holds voices of another language, and English is assumed"
        : "this load order doesn't load the archive";

    /// <summary>The loose copies of a name, the one that wins first.</summary>
    List<string> LooseCopies(string path)
    {
        if (AssetIndex.OddPart(path) || path.Contains(':') || path.Split('\\').Contains("..")) return [];
        return index.LooseDirs.Select(d => index.LooseFile(d, path)).OfType<string>().ToList();
    }

    string LooseName(string file) => file.StartsWith(data + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        ? "the loose file in the Data folder" : $"the loose file {SafeText.OneLine(file)}";

    string ArchiveName(int archive) => (official.Contains(Path.GetFileName(archives[archive].Path)) ? "the game's copy in " : "the copy in ") + NameOf(archive);

    /// <summary>The answer for a file in one of the mod's archives.</summary>
    /// <param name="archive">the archive's name, normalized</param>
    public FileWinner Archived(string path, string archive)
    {
        var (packed, loose) = (held[path], LooseCopies(path));
        if (!placeOf.TryGetValue(archive, out var mine)) return Elsewhere(NotLoaded(archive), packed, loose);
        if (!IsServed(archives[mine].Type, path)) return Elsewhere("the game takes only .dds files from a texture archive", packed, loose);
        if (unread.ContainsKey(mine)) return Elsewhere("this load order's copy of the archive can't be read", packed, loose);
        if (!packed.Contains(mine)) return Elsewhere($"the {NameOf(mine)} of this load order doesn't hold it, so it is another version", packed, loose);
        var last = packed[^1];
        if (loose.Count > 0 && looseReplaces) return new(WinState.Overwritten, $"overwritten by {LooseName(loose[0])}", loose[0]);
        if (last != mine)
            return new(WinState.Overwritten, $"overwritten by {ArchiveName(last)}" + (loose.Count > 0 ? $", or by {LooseName(loose[0])}" : ""), loose.FirstOrDefault() ?? NameOf(last));
        if (loose.Count > 0) return new(WinState.Uncertain, $"overwritten by {LooseName(loose[0])}, or not: {LooseRule}", loose[0]);
        return Best(packed[..^1].Select(ArchiveName), NameOf(mine), Hiding(mine));
    }

    /// <summary>The answer for a loose file of the mod.</summary>
    /// <param name="file">where the mod has it</param>
    public FileWinner Loose(string path, string file)
    {
        var (packed, loose) = (held[path], LooseCopies(path));
        if (loose.Count == 0) return Elsewhere("this load order has no loose file of this name", packed, loose);
        int mine = -1;
        for (int i = 0; i < loose.Count && mine < 0; i++)
        {
            if (Same(file, loose[i]) is not { } same) return new(WinState.Uncertain, $"{LooseName(loose[i])} can't be compared with the mod's, so it isn't known whose it is", loose[0]);
            if (same) mine = i;
        }
        if (mine < 0) return Elsewhere("the loose file of this name has other contents, so it is another mod's or another version", packed, loose);
        if (mine > 0) return new(WinState.Overwritten, $"overwritten by {LooseName(loose[0])}", loose[0]);
        if (packed.Count > 0 && !looseReplaces) return new(WinState.Uncertain, $"overwrites {ArchiveName(packed[^1])}, or not: {LooseRule}", loose[0]);
        // without the INI settings, a copy in an archive that can't be read could win over the loose one
        return Best(packed.Select(ArchiveName).Concat(loose.Skip(1).Select(LooseName)), loose[0], looseReplaces ? [] : Hiding(-1));
    }

    const string LooseRule = "a loose file replaces an archive's copy only when an INI file sets bInvalidateOlderFiles=1 and an empty sResourceDataDirsFinal= under [Archive], and the INI files read don't";

    /// <summary>The archives that can't be read and may load after this one.</summary>
    List<string> Hiding(int archive) => unreadable.Select(u => SafeText.OneLine(u.Archive)).Concat(unread.Keys.Where(i => i > archive).Select(NameOf)).ToList();

    static FileWinner Best(IEnumerable<string> beaten, string winner, List<string> hiding)
    {
        var over = beaten.ToList();
        var text = over.Count == 0 ? "the only copy in this load order" : $"overwrites {string.Join(" and ", over)}";
        return hiding.Count == 0 ? new(WinState.Wins, text, winner)
            : new(WinState.Uncertain, $"{text}, as far as can be read: {string.Join(" and ", hiding)} can't be read and may hold a copy that wins", winner);
    }

    /// <summary>The load order doesn't have the mod's copy. Says why, and what the game uses.</summary>
    FileWinner Elsewhere(string why, List<int> packed, List<string> loose)
    {
        var uses = loose.Count == 0 ? packed.Count == 0 ? "No copy of the file was found there" : $"The game uses {ArchiveName(packed[^1])}"
            : $"The game uses {LooseName(loose[0])}" + (packed.Count > 0 && !looseReplaces ? $" or {ArchiveName(packed[^1])}" : "");
        return new(WinState.NotThere, $"not in this load order: {why}. {uses}", loose.FirstOrDefault() ?? (packed.Count > 0 ? NameOf(packed[^1]) : null));
    }

    /// <summary>Whether two files are one, or have the same contents. Null when one can't be read.</summary>
    internal static bool? Same(string a, string b)
    {
        if (Path.GetFullPath(a).Equals(Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return true;
        try
        {
            using var x = File.OpenRead(a);
            using var y = File.OpenRead(b);
            return AssetUse.SameBytes(x, y);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

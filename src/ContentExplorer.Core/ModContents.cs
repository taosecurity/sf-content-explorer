using System.Globalization;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Starfield.Assets;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>What a mod was opened from.</summary>
public enum ModSource
{
    /// <summary>A .zip, .7z or .rar.</summary>
    Download,
    /// <summary>A folder with one mod, as a mod manager keeps it.</summary>
    Folder,
    /// <summary>One plugin, with the archives beside it that carry its name.</summary>
    Plugin,
    /// <summary>The game: its own plugins in an open load order, and its archives.</summary>
    Game,
}

/// <summary>One file of a mod.</summary>
/// <param name="Path">where it is in the mod, or inside its archive, in lower case with backslashes</param>
/// <param name="Archive">the Path of the mod's BA2 that holds it, or null for a loose file</param>
public sealed record ModFile(string Path, string? Archive)
{
    /// <summary>Its size in bytes, unpacked, or null when it can't be read.</summary>
    public long? Size { get; init; }
    /// <summary>For a file in a BA2: whether it is stored compressed. Null for a loose file, or when it can't be read.</summary>
    public bool? Compressed { get; init; }
    /// <summary>The path the game asks for, as stored, or null for a file it can't reach: one outside the folder the
    /// plugins are in, or in a BA2 that isn't beside them.</summary>
    internal string? DataPath { get; init; }
}

/// <summary>A BA2 of the mod.</summary>
/// <param name="Path">its own Path in Files</param>
/// <param name="LoadedBy">the plugin beside it that the game loads it with, by its name (PluginArchives). Null when the mod
/// has none: then only another mod's plugin or an INI file can load it. For the game's own archive also the INI file
/// that lists it, and null means that this load order doesn't load it (another language's voices, for one).</param>
public sealed record ModArchive(string Path, string? LoadedBy);

/// <summary>A record of the mod names a file.</summary>
/// <param name="Record">the record</param>
/// <param name="Copy">the mod's copy of it, which holds the name</param>
/// <param name="Kind">script, model, texture, material, animation, voice, or lip (the lip animation beside a voice file)</param>
/// <param name="Path">the file under the Data folder, in lower case with backslashes. A * in it stands for any voice type:
/// the dialogue line doesn't say who speaks it, so one voice file is enough</param>
/// <param name="Files">the mod's files with this path; none when the mod lacks it (it may be the game's)</param>
public sealed record ModLink(RecordEntry Record, RecordCopy Copy, string Kind, string Path, IReadOnlyList<ModFile> Files);

/// <summary>Whether a file that a record names is there.</summary>
public enum FileState
{
    /// <summary>The mod has it, or the game loads it with the mod: from an archive, loose, or in a material database.</summary>
    Found,
    /// <summary>It is only in an archive that nothing in the mod (or, for the game, in this load order) loads.</summary>
    NotLoaded,
    /// <summary>It is in none of the places the game looks in.</summary>
    Missing,
    /// <summary>It wasn't found, but that can't be called missing. The text says why.</summary>
    NotChecked,
}

/// <summary>Where the file of a ModLink is.</summary>
/// <param name="Text">the place or the reason, in words</param>
public sealed record FileAnswer(FileState State, string Text);

/// <summary>One line of sf-mod-check's triage. It says where to look, and is no verdict on the mod.</summary>
/// <param name="Look">worth a person's look (LOOK); otherwise information (NOTE)</param>
/// <param name="Section">the part of triage it comes from: Files, Replaces vanilla, Menu files (SWF), Plugins, Scripts or Binaries</param>
/// <param name="File">what it is about, as triage names it: a file, "archive:file", a folder ending in a backslash, or
/// nothing when it is about the whole mod</param>
/// <param name="On">the mod's file it is about, or null for a folder, the whole mod, or a file that wasn't read</param>
public sealed record ModFinding(bool Look, string Section, string File, string Text, ModFile? On);

/// <summary>What triage says about a mod.</summary>
/// <param name="Findings">every finding, in triage's order</param>
/// <param name="Incomplete">the parts that stopped early, one line each. Without them the findings may lack something.</param>
public sealed record ModTriage(IReadOnlyList<ModFinding> Findings, IReadOnlyList<string> Incomplete)
{
    /// <summary>Triage's tables as they are, with the mod's text in them (see ModDetails).</summary>
    internal IReadOnlyList<TriageTable> Tables { get; init; } = [];
    /// <summary>The temp folder triage worked in, when it couldn't be deleted (see ModContents.LeftBehind). When triage ends
    /// with an exception, LeftBehindBy names it.</summary>
    public string? LeftBehind { get; init; }
}

/// <summary>An open mod: its files, its plugins with their masters, and which record names which file. A download is
/// unpacked, by triage's guarded unpacker, into a temp folder that Dispose deletes. A folder or a plugin is read where it
/// is. Names in an archive are only compared, never used as a path to open. The game itself is opened by OpenGame, and its
/// records aren't joined to its files (see Joined).</summary>
public sealed partial class ModContents : IDisposable
{
    readonly string? temp;   // a download's
    readonly TriageContext mod;
    readonly List<(string Path, string Name)> plugins;   // in mod.Files, and the file's name as it is on disk
    readonly string? dataFolder;   // the plugins' folder in the mod, or null when there isn't just one
    readonly List<ModFile> files = [];
    readonly List<ModArchive> archives = [];
    readonly List<ModLink> links = [];
    readonly List<string> problems = [];
    ILookup<string, ModFile> byDataPath = Enumerable.Empty<ModFile>().ToLookup(f => "");
    ILookup<ModFile, ModLink>? namedBy;
    readonly List<string> unread = [];   // the mod's archives whose files aren't listed
    readonly Dictionary<FormKey, VoicedLine> lines = [];   // the dialogue lines sf-mod-check looks for voice files of
    readonly Dictionary<int, string> linesUnread = [];   // a plugin of the mod whose lines aren't in it, and why
    ILookup<uint, ModFile>? voices;   // voice and lip files, by the number in their names
    HashSet<string>? voiced;   // the plugins they are for
    IReadOnlyList<string>? inis;   // null: the game's own and the user's
    FilesAround? around;
    bool closed;

    // in the lock, before anything is read
    void ThrowIfClosed()
    {
        if (closed) throw new OperationCanceledException("The mod was closed.");
    }
    static readonly Lock OneTriage = new();   // sf-mod-check keeps the state of a comparison in static fields

    ModContents(ModSource source, string? temp, TriageContext mod)
    {
        (Source, this.temp, this.mod) = (source, temp, mod);
        plugins = mod.Files.Where(ArchiveInput.IsPluginName).Select(p => (p, NameOnDisk(mod.Full(p)))).ToList();
        var folders = plugins.Select(p => FolderOf(p.Path)).Distinct().ToList();
        dataFolder = folders.Count == 1 ? folders[0] : null;
        problems.AddRange(mod.Skipped.Select(s => $"{SafeText.OneLine(s.File)}: " + (s.Why is TriageCommand.LinkWhy or TriageCommand.LinkReachedWhy
            ? "not listed, because it is a link (symlink or junction) or behind one. Open the folder it points to" : s.Why)));
        if (folders.Count > 1)
            problems.Add($"No records are shown, because the plugins are in {folders.Count} folders ({string.Join(", ", folders.Select(f => f == "" ? "the top folder" : SafeText.OneLine(f)))}), "
                         + $"as in an installer with options. {(source == ModSource.Download ? "Unpack it and open" : "Open")} the folder you would install, or one plugin");
    }

    public ModSource Source { get; }
    /// <summary>The full path of the download, folder or plugin that was opened.</summary>
    internal string InputPath => Path.GetFullPath(mod.InputPath);
    /// <summary>The mod's own folder, where nothing is written, or null when no folder was opened.</summary>
    internal string? OwnFolder => Source == ModSource.Folder ? mod.Root : null;
    /// <summary>The mod's plugins and their masters. Null for a mod without a plugin, with plugins in several folders, or
    /// with plugins that can't be opened, as when a master isn't there (Problems says so). For the game, the session OpenGame was given, which Dispose leaves open.</summary>
    public ContentSession? Session { get; private set; }
    /// <summary>Every file, with those inside the mod's BA2s, by path. For a plugin: only itself and its archives, because
    /// nothing says whose the loose files around it are. For the game: its open plugins and its archives, for the same
    /// reason.</summary>
    public IReadOnlyList<ModFile> Files => files;
    /// <summary>The mod's BA2s, by path, also one that can't be read.</summary>
    public IReadOnlyList<ModArchive> Archives => archives;
    /// <summary>Whether Links and NamedBy were made. Not for the game: reading all its records takes over ten minutes. Ask
    /// LinksOf for one record of it.</summary>
    public bool Joined => Source != ModSource.Game;
    /// <summary>Every file a record of the mod names, record by record. Both directions are read from this one list. Empty
    /// when not Joined.</summary>
    public IReadOnlyList<ModLink> Links => links;

    /// <summary>The game's Data folder that the mod is compared with.</summary>
    public string DataDir => mod.DataDir;

    /// <summary>What couldn't be read, one line each.</summary>
    public IReadOnlyList<string> Problems => problems;

    /// <summary>After Dispose: the temp folder, when another program (a virus scanner) holds a file in it and it couldn't
    /// be deleted.</summary>
    public string? LeftBehind { get; private set; }

    /// <summary>The records that name a file. None doesn't mean the file is unused: a script, a mesh, a material or the
    /// game itself may name it. Null when not Joined: the records that name it weren't looked for.</summary>
    public IEnumerable<ModLink>? NamedBy(ModFile file) =>
        !Joined ? null : (namedBy ??= links.SelectMany(l => l.Files, (link, f) => (link, f)).ToLookup(x => x.f, x => x.link))[file];

    /// <summary>NamedBy in words, one line for any file: how many records name it, or why none does. It says only what is
    /// known: which kinds of name aren't looked for, and that other things than the mod's records may use the file.</summary>
    public string NamedByText(ModFile file)
    {
        var game = Source == ModSource.Game;
        // with plugins in several folders no file has a DataPath: then only what loads an archive is known
        if (file.Archive == null && ArchiveInput.IsPluginName(file.Path)) return "a plugin. It holds records, and none names it";
        if (archives.FirstOrDefault(a => file.Archive == null && a.Path == file.Path) is { } archive)
            return "an archive. Records name the files in it, not the archive. " + (archive.LoadedBy is { } by ? $"{SafeText.OneLine(by)} loads it"
                : file.DataPath?.Contains('\\') == true || file.DataPath == null && dataFolder != null ? "It isn't at the top of the Data folder, where the game looks for archives"
                : game ? "Nothing in this load order loads it" : "None of the mod's plugins loads it, so only another plugin or an INI file can" + (NamedAfter(archive.Path) is { } plugin ? $". With {SafeText.OneLine(plugin)} {PluginArchives.Rule}" : ""));
        if (!Joined) return "not looked for, because reading all the game's records takes too long";
        if (Session == null && plugins.Count > 0) return $"not looked for, because the mod's plugins {(dataFolder == null ? "are in several folders" : "couldn't be opened")}";
        if (NamedBy(file)!.Select(l => l.Record.FormKey).Distinct().Count() is > 0 and var count) return count == 1 ? "1 record names it" : string.Create(CultureInfo.InvariantCulture, $"{count:N0} records name it");
        if (file.DataPath == null) return $"{OutOfReach(file)}, so no record can lead to it";
        // one whose master isn't there is left out, and the others open
        var closed = plugins.Where(p => Session?.Plugins.Contains(p.Name, StringComparer.OrdinalIgnoreCase) == false).Select(p => SafeText.OneLine(p.Name)).ToList();
        var notRead = closed.Count > 0 ? $"the records of {string.Join(" and ", closed)}, which couldn't be opened" : "";
        if (VoiceNumber(file) != null && file.DataPath.Split('\\')[2] is var speaker && ArchiveInput.IsPluginName(speaker) && !IsOwn(speaker))
            return $"{(file.DataPath.EndsWith(".wem", StringComparison.Ordinal) ? "a voice file" : "a lip animation")} for a line of {SafeText.OneLine(speaker)}, as its folder says. "
                   + "Loaded after that plugin's own file of this name, it replaces it. No record of the mod was found that names it" + (notRead == "" ? "" : $". Not looked for: {notRead}");
        const string others = "A record of the game or of another mod, a script, a mesh, a material or the game itself may use it";
        if (Session == null) return $"The mod has no plugin, so it has no records. {others}";
        return $"No record of the mod was found that names it. {others}. Not looked for: {(notRead == "" ? "" : notRead + ", ")}a record's sounds, faces, material swaps and animation folders";
    }

    static string OutOfReach(ModFile file) =>
        file.Archive == null ? "outside the folder the plugins are in" : "in an archive that isn't at the top of the Data folder, where the game looks for archives";

    /// <summary>The files one copy of a record names, read now. It works for every source. A partial copy names only what it
    /// holds itself. When the copy can't be read, why says so and the list is empty. Throws OperationCanceledException when
    /// the session is closed.</summary>
    public IReadOnlyList<ModLink> LinksOf(RecordEntry record, RecordCopy copy, out string? why)
    {
        why = null;
        return Session?.FilesNamed(record.FormKey, copy, out why)
            .SelectMany(n => n.Kind == "voice" ? VoiceLinks(record, copy, n.Path) : [LinkTo(record, copy, n.Kind, n.Path)]).ToList() ?? [];
    }

    ModLink LinkTo(RecordEntry record, RecordCopy copy, string kind, string path) => new(record, copy, kind, SafeText.OneLine(path), byDataPath[path].ToList());

    /// <summary>What a line's conditions say about its speakers (ReleaseVoice.Line).</summary>
    /// <param name="Types">the voice types that each need a file. None: one file in any voice type is enough.</param>
    /// <param name="UnknownSpeaker">a speaker has no voice type of its own</param>
    sealed record VoicedLine(List<string> Types, bool UnknownSpeaker);

    /// <summary>The line as sf-mod-check looks for its voice files, or null when it doesn't: see NotLookedFor.</summary>
    VoicedLine? LineOf(RecordEntry record, RecordCopy copy) => IsAddedBy(record, copy) ? lines.GetValueOrDefault(record.FormKey) : null;

    bool IsAddedBy(RecordEntry record, RecordCopy copy) => PluginOf(record).Equals(Session!.Plugins[copy.Plugin], StringComparison.OrdinalIgnoreCase);

    static string PluginOf(RecordEntry record) => record.FormKey.ModKey.FileName.String;

    static string VoiceFolder(RecordEntry record) => $@"sound\voice\{PluginOf(record).ToLowerInvariant()}\";

    /// <summary>The voice files of one response of a dialogue line, and the lip animation beside each. The number is their
    /// file name. A lip animation is looked for only where the mod has the voice file.</summary>
    IEnumerable<ModLink> VoiceLinks(RecordEntry record, RecordCopy copy, string number)
    {
        var folder = VoiceFolder(record);
        var there = Voices()[uint.Parse(number, NumberStyles.HexNumber, CultureInfo.InvariantCulture)].Where(f => f.DataPath!.StartsWith(folder, StringComparison.Ordinal)).ToList();
        var types = LineOf(record, copy)?.Types ?? [];
        if (types.Count > 0)
            foreach (var type in types) yield return LinkTo(record, copy, "voice", $@"{folder}{type}\{number}.wem");
        else
            yield return new(record, copy, "voice", SafeText.OneLine($@"{folder}*\{number}.wem"), there.Where(f => f.DataPath!.EndsWith(".wem", StringComparison.Ordinal)).ToList());
        foreach (var type in there.Select(f => f.DataPath!.Split('\\')[3]).Distinct().Where(t => types.Count == 0 || types.Contains(t)))
            yield return LinkTo(record, copy, "lip", $@"{folder}{type}\{number}.ffxanim");
    }

    /// <summary>The number in the name of a voice file or lip animation, or null for any other file.</summary>
    static uint? VoiceNumber(ModFile f) =>
        f.DataPath?.StartsWith(@"sound\voice\", StringComparison.Ordinal) == true && f.DataPath.Count(c => c == '\\') == 4
        && (f.DataPath.EndsWith(".wem", StringComparison.Ordinal) || f.DataPath.EndsWith(".ffxanim", StringComparison.Ordinal))
        && RelPath.FileNameWithoutExtension(f.DataPath) is { Length: 8 } name && uint.TryParse(name, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var n) ? n : null;

    ILookup<uint, ModFile> Voices() =>
        voices ??= files.Select(f => (File: f, Number: VoiceNumber(f))).Where(x => x.Number != null).ToLookup(x => x.Number!.Value, x => x.File);

    /// <summary>Says for each link where its file is: in the mod, in the files the game loads beside it (its masters'
    /// archives, those an INI file lists, loose files in the Data folder, material databases), missing, or not checked.
    /// The first call reads the names in the game's archives, which takes seconds, and answers for all Links at once. For
    /// a plugin, the loose files beside it count too. sf-mod-check doesn't look for animation files, so one that isn't
    /// found is "not checked". Throws SessionException when a folder can't be listed, and OperationCanceledException when
    /// the mod is closed or cancel is asked for.</summary>
    public IReadOnlyList<FileAnswer> WhereAre(IReadOnlyList<ModLink> named, IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        lock (mod)
        {
            ThrowIfClosed();
            if (named.Count == 0) return [];   // always so without a session
            try
            {
                around ??= Around();
                around.Search(named.Concat(links).Where(l => Loaded(l) == null).Select(l => l.Path), progress, cancel);
                return named.Select(Answer).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new SessionException($"the game's files can't be listed: {SafeText.OneLine(e.Message)}", e);
            }
        }
    }

    /// <summary>Why the game's files can't be looked in when no Data folder was given or found on Linux, else null.</summary>
    string? NoDataFolder => !OperatingSystem.IsWindows() && mod.DataDir == DataFolder.Default ? $"the game's Data folder isn't known ({ContentSession.LinuxFix})" : null;

    FilesAround Around()
    {
        // a download's or folder's own files are all in Files, and a link in it isn't followed
        var own = Source is ModSource.Download or ModSource.Folder ? Path.GetDirectoryName(mod.Full(plugins[0].Path)) : null;
        var made = new FilesAround(Session!.Plugins.Where(p => Source == ModSource.Game || !IsOwn(p)).ToList(),
            Session.AssetDirs.Where(d => own == null || Path.GetRelativePath(own, d) != ".").ToList(), Session.DataDir,
            inis ?? AssetIndex.DefaultInis(Session.DataDir, []), archives.Select(a => RelPath.FileName(a.Path)!).ToHashSet(StringComparer.Ordinal), NoDataFolder);
        foreach (var f in files.Where(f => f.DataPath?.EndsWith(".cdb", StringComparison.Ordinal) == true && (f.Archive == null || LoaderOf(f) != null)))
            made.AddDatabase(mod.Full(f.Archive ?? f.Path), f.Archive == null ? null : f.DataPath);
        return made;
    }

    bool IsOwn(string plugin) => plugins.Any(own => own.Name.Equals(plugin, StringComparison.OrdinalIgnoreCase));

    string? LoaderOf(ModFile file) => archives.First(a => a.Path == file.Archive).LoadedBy;

    /// <summary>The mod's file that the game can load for a link, a loose one first, or null. A voice file that one of the
    /// mod's languages lacks doesn't count.</summary>
    ModFile? Loaded(ModLink link) => LanguagesWithout(link).Count > 0 ? null
        : link.Files.FirstOrDefault(f => f.Archive == null) ?? link.Files.LastOrDefault(f => LoaderOf(f) != null);

    /// <summary>The plugin's voice archives ("Foo - Voices_de.ba2", one per language) without a voice file that the line
    /// needs, or without the lip animation for one they have. By sf-mod-check's rule each language is checked on its own, and
    /// a file that is loose or in another archive counts for all of them.</summary>
    List<string> LanguagesWithout(ModLink link)
    {
        if (link.Kind is not ("voice" or "lip") || LineOf(link.Record, link.Copy) == null) return [];
        var plugin = PluginOf(link.Record);
        var start = $"{Path.GetFileNameWithoutExtension(plugin).ToLowerInvariant()} - voices_";
        var languages = archives.Where(a => plugin.Equals(a.LoadedBy, StringComparison.OrdinalIgnoreCase)
                                            && RelPath.FileName(a.Path).StartsWith(start, StringComparison.Ordinal) && !unread.Contains(a.Path)).Select(a => a.Path).ToList();
        bool Has(IEnumerable<ModFile> held, string language) => held.Any(f => f.Archive == null || f.Archive == language || LoaderOf(f) != null && !languages.Contains(f.Archive));
        var voice = link.Kind == "lip" ? byDataPath[Path.ChangeExtension(link.Path, ".wem")].ToList() : null;
        return languages.Where(l => !Has(link.Files, l) && (voice == null || Has(voice, l))).ToList();
    }

    /// <summary>Why a voice file or lip animation that isn't found can't be called missing, or null when it can.</summary>
    string? NotLookedFor(ModLink link)
    {
        if (LineOf(link.Record, link.Copy) != null)
        {
            voiced ??= files.Where(f => f.DataPath?.StartsWith(@"sound\voice\", StringComparison.Ordinal) == true).Select(f => f.DataPath!.Split('\\')[2]).ToHashSet(StringComparer.Ordinal);
            return voiced.Contains(PluginOf(link.Record).ToLowerInvariant()) || LanguagesWithout(link).Count > 0 || unread.Count > 0 || mod.Skipped.Count > 0 ? null   // an archive that can't be read, or a file that isn't listed, may hold them
                : "The mod has no voice files for this plugin, so its dialogue may be meant to have subtitles only";
        }
        if (Source == ModSource.Game) return "Who speaks a line isn't looked up for the game's own dialogue";
        if (linesUnread.TryGetValue(link.Copy.Plugin, out var why)) return $"Who speaks the line isn't known, because {why}";
        return IsAddedBy(link.Record, link.Copy) ? "sf-mod-check doesn't look for the voice of a player's line, or of one that uses another line's dialogue"
            : $"The line is from {SafeText.OneLine(PluginOf(link.Record))}, and sf-mod-check looks only for the voices of lines a plugin adds itself";
    }

    string VoiceMissing(ModLink link)
    {
        var without = link.Files.Count > 0 ? LanguagesWithout(link) : [];
        var where = without.Count > 0 ? $"not in {string.Join(" or ", without)}, but in {string.Join(" and ", link.Files.Select(f => f.Archive).Distinct())}" : "not in the mod, nor in the files the game loads with it";
        return where + (link.Kind == "lip" ? ". The line plays, but the lips don't move"
            : $". The line is silent {(link.Path.Contains('*') ? "in every voice" : "for that voice type")}") + (without.Count > 0 ? " in that language" : "") + UnknownSpeaker(link);
    }

    string UnknownSpeaker(ModLink link) => link.Kind == "voice" && LineOf(link.Record, link.Copy)?.UnknownSpeaker == true
        ? ". One of the line's speakers has no voice type of its own, so the file for that speaker is not checked" : "";

    FileAnswer Answer(ModLink link)
    {
        var game = Source == ModSource.Game;
        if (Loaded(link) is { } file)
            return new(FileState.Found, (file.Archive == null ? "in the mod, as a loose file" : $"in the {(game ? "game" : "mod")}'s archive {file.Archive}") + UnknownSpeaker(link));
        if (around!.PlaceOf(link.Path) is { } place) return new(FileState.Found, (game ? place : $"not in the mod, but {place}") + UnknownSpeaker(link));
        string? noDatabase = null;
        if (link.Kind == "material" && around.InDatabase(link.Path, out noDatabase) == true) return new(FileState.Found, "in a material database, where the game keeps most materials");
        if (link.Files.Count > 0 && LanguagesWithout(link).Count == 0)
            return new(FileState.NotLoaded, $"only in the archive {link.Files[0].Archive}, which {(game ? "nothing in this load order" : "none of the mod's plugins")} loads"
                                            + (game ? "" : ". The game finds it only if another plugin or an INI file loads that archive"));
        if (link.Kind == "animation") return new(FileState.NotChecked, "not found. The rules for animation files aren't known well enough to call it missing");
        var voice = link.Kind is "voice" or "lip";
        if (voice && NotLookedFor(link) is { } reason) return new(FileState.NotChecked, $"not found. {reason}");
        var gaps = unread.Select(a => $"{a} can't be read").Concat(around.Gaps).ToList();
        if (mod.Skipped.Count > 0) gaps.Add("some of the mod's files aren't listed");
        if (noDatabase != null) gaps.Add(noDatabase);
        gaps.AddRange(Session!.MastersOf(link.Copy.Plugin).Where(m => !Session.Plugins.Contains(m, StringComparer.OrdinalIgnoreCase)).Select(m => $"the master {SafeText.OneLine(m)} isn't open"));
        if (gaps.Count > 0) return new(FileState.NotChecked, $"not found, but {string.Join(", and ", gaps)}");
        if (voice) return new(FileState.Missing, VoiceMissing(link));
        return new(FileState.Missing, (game ? "not in the game's files, nor in those of the open plugins" : "not in the mod, nor in the files the game loads with it") + Before(link));
    }

    /// <summary>For a missing file: that the copy this one overrides names it too, so this plugin didn't bring it in.</summary>
    string Before(ModLink link)
    {
        var before = link.Record.Copies.TakeWhile(c => c.Plugin < link.Copy.Plugin)
            .LastOrDefault(c => Session!.FilesNamed(link.Record.FormKey, c, out _).Any(n => n.Kind == link.Kind && SafeText.OneLine(n.Path) == link.Path));
        return before == default ? "" : $". The record's copy in {SafeText.OneLine(Session!.Plugins[before.Plugin])} names it too";
    }

    /// <summary>Says for each of the mod's files whether the game uses it in an open load order, by the rules of
    /// sf-mod-check's ba2 find, without the archives the game doesn't open (PluginArchives). The load order's own copies are
    /// looked at: its archive of the same name counts as the mod's, and so does a loose file with the same contents. It reads the names in all the archives the load order loads, once
    /// per call, which takes seconds, so ask for many files at once (but not for all of the game's, over a million). Throws
    /// SessionException when a folder can't be listed, and OperationCanceledException when the mod is closed or cancel is
    /// asked for.</summary>
    /// <param name="named">files of this mod</param>
    /// <param name="order">the load order, which stays the caller's</param>
    /// <param name="iniFiles">as in OpenGame</param>
    public ModWinners Winners(IReadOnlyList<ModFile> named, ContentSession order, IReadOnlyList<string>? iniFiles = null, IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        lock (mod)
        {
            ThrowIfClosed();
            try
            {
                var contest = new FileContest(order, iniFiles ?? AssetIndex.DefaultInis(order.DataDir, []), named.Where(f => f.DataPath != null).Select(f => f.DataPath!), progress, cancel);
                var answers = new List<FileWinner>();
                foreach (var file in named)
                {
                    cancel.ThrowIfCancellationRequested();
                    progress?.Report(new("Comparing copies", file.Path, answers.Count, named.Count));
                    answers.Add(WinnerOf(file, order, contest));
                }
                return new(answers, [.. LimitsOf(order), .. contest.Unread.Select(u => $"{u.Archive} can't be read ({u.Why}), so a copy in it isn't seen"), .. OtherVersions(contest)]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new SessionException($"the load order's files can't be listed: {SafeText.OneLine(e.Message)}", e);
            }
        }
    }

    FileWinner WinnerOf(ModFile file, ContentSession order, FileContest contest)
    {
        if (file.DataPath is not { } path)
            return new(WinState.NoContest, plugins.Count > 0 && dataFolder == null ? "not known, because the mod's plugins are in several folders" : $"{OutOfReach(file)}, so the game can't use it", null);
        if (file.Archive != null) return contest.Archived(path, Ba2Names.Normalize(RelPath.FileName(file.Archive)));
        if (path.Contains('\\')) return contest.Loose(path, mod.Full(file.Path));
        if (ArchiveInput.IsPluginName(path))
            return new(WinState.NoContest, $"a plugin. {(order.Plugins.Contains(path, StringComparer.OrdinalIgnoreCase) ? "It is in this load order, and each of its records has its own winner" : "It isn't in this load order")}", null);
        return path.EndsWith(".ba2", StringComparison.Ordinal) ? new(WinState.NoContest, $"an archive: {contest.ArchiveText(path)}", null) : contest.Loose(path, mod.Full(file.Path));
    }

    /// <summary>What a load order can't tell about winners.</summary>
    static IEnumerable<string> LimitsOf(ContentSession order)
    {
        if (!order.IsWhole) yield return "Only some plugins and their masters are open, not a load order, so other mods' copies aren't seen";
        // the two that sf-mod-check's ba2 find counts as left out
        foreach (var problem in order.Problems.Where(p => p.Contains(", plugin skipped", StringComparison.Ordinal) || p.Contains(": listed but not found in ", StringComparison.Ordinal)))
            yield return $"Its archives are left out, and one may hold a copy that wins: {SafeText.OneLine(problem)}";
        if (order.ProfileFiles.Count > 0) yield return "The Mod Organizer 2 profile's own INI files aren't read, and they can change which archives load and whether a loose file replaces an archive's copy";
    }

    /// <summary>The mod's archives whose copy in the load order has another size. One the game can't reach where it is (in an
    /// options folder) has no answers.</summary>
    IEnumerable<string> OtherVersions(FileContest contest)
    {
        var reached = files.Where(f => f.Archive == null && f.DataPath?.Contains('\\') == false).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        return archives.Where(a => reached.Contains(a.Path)).Select(a => (a.Path, There: contest.ArchiveFile(Ba2Names.Normalize(RelPath.FileName(a.Path)))))
            .Where(a => a.There != null && SizeOf(mod.Full(a.Path)) != SizeOf(a.There))
            .Select(a => $"The load order has another version of {a.Path} (its size differs), and the answers for the files in it are about that one");
    }

    /// <summary>Runs sf-mod-check's triage on the open mod: the same sections as its command, on the same list of files, so
    /// both say the same. It reads the game's plugins and archives, which can take a minute. Nothing of the mod is run.
    /// Written are only triage's caches (under LearnedCache.Root), and a temp folder that is deleted at the end (LeftBehind names one that
    /// stays). One runs at a time, and Dispose waits for it. Throws SessionException for the game itself, and OperationCanceledException when the mod is
    /// closed or cancel is asked for (looked at between two sections).</summary>
    public ModTriage Triage(IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        if (Source == ModSource.Game) throw new SessionException("triage looks over a mod, not the game itself. Open a mod's download, folder or plugin");
        lock (OneTriage)
        lock (mod)
        {
            ThrowIfClosed();
            var work = TempFolder.Create();
            try
            {
                var run = new TriageContext
                {
                    Options = mod.Options, Kind = mod.Kind, InputPath = mod.InputPath, Root = mod.Root, Files = mod.Files, DataPrefix = mod.DataPrefix,
                    DataDir = mod.DataDir, Skipped = mod.Skipped, CaseKept = mod.CaseKept, Work = work, Report = new(),
                };
                for (int i = 0; i < TriageCommand.Sections.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var (name, section) = TriageCommand.Sections[i];
                    progress?.Report(new("Triage", name, i, TriageCommand.Sections.Count));
                    try { run.Report.Findings.AddRange(section(run)); }
                    catch (Exception e) when (Fatal.Recoverable(e)) { run.Report.Incomplete.Add($"{name}: stopped early ({e.GetType().Name}: {e.Message})"); }
                }
                var named = new Dictionary<string, ModFile>(StringComparer.Ordinal);
                foreach (var f in files) named.TryAdd(f.Archive == null ? f.Path : $"{f.Archive}:{f.Path}", f);
                var result = new ModTriage(run.Report.Findings.Select(f => (f, File: SafeText.OneLine(f.File)))
                    .Select(x => new ModFinding(x.f.Level == TriageLevel.Look, x.f.Section, x.File, ThisAppsOption(SafeText.OneLine(x.f.Text)), named.GetValueOrDefault(x.File))).ToList(),
                    run.Report.Incomplete.Select(i => SafeText.OneLine(i)!).ToList()) { Tables = run.Report.Tables };
                return result with { LeftBehind = TempFolder.Delete(work) };
            }
            catch (Exception e)
            {
                if (TempFolder.Delete(work) is { } left) e.Data[nameof(LeftBehind)] = left;
                throw;
            }
        }
    }

    /// <summary>A finding of the triage command, with its --game option and the folder given with it, which this app doesn't
    /// have, changed to --data.</summary>
    static string ThisAppsOption(string text) => text
        .Replace("Give --game \"<the game's folder>\" to compare.", "To compare, start again with --data \"<the game's Data folder>\".", StringComparison.Ordinal)
        .Replace("(give --game)", "(to compare, start again with --data)", StringComparison.Ordinal)
        .Replace("which is neither in the mod nor in the given game folder:",
                 "which isn't in the mod, and no game was found to look for it in (start again with --data \"<the game's Data folder>\"):", StringComparison.Ordinal);

    /// <summary>The game as a source: the official plugins of an open load order, and every official archive in its Data
    /// folder with the plugin or INI file that loads it. The session stays the caller's. Throws SessionException when the
    /// load order has none of the game's plugins or the Data folder can't be listed.</summary>
    /// <param name="inis">the INI files that list archives, a later one over an earlier one (null: the game's Starfield.ini
    /// and the user's StarfieldCustom.ini)</param>
    public static ModContents OpenGame(ContentSession session, IReadOnlyList<string>? inis = null, IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        var data = session.DataDir;
        var official = session.Plugins.Where(Checker.IsOfficial).Select(Ba2Names.Normalize).ToList();
        if (official.Count == 0) throw new SessionException("none of the game's own plugins is in this load order, so the game's files can't be listed. Open one with Starfield.esm");
        inis ??= AssetIndex.DefaultInis(data, []);
        try
        {
            var archives = VanillaIndex.OfficialArchives(data);
            var game = new ModContents(ModSource.Game, null, new TriageContext
            {
                Options = new(), Kind = TriageInputKind.Folder, InputPath = data, Root = data, DataDir = data, DataPrefix = "", Work = "", Report = new(),
                Files = [.. official, .. archives.Select(Ba2Names.Normalize)],
            }) { Session = session, inis = inis };
            if (archives.Count == 0) game.problems.Add($"None of the game's archives is in {SafeText.OneLine(data)}, so only its plugins are listed");
            // English voices, as sf-mod-check takes them when it isn't told another language
            var loaded = AssetIndex.Build(session.Plugins, [data], inis, "en", names: false).ArchivesInLoadOrder().Select(a => Ba2Names.Normalize(Path.GetFileName(a.Path))).ToHashSet();
            var listedIn = AssetIndex.IniArchives(inis).ToLookup(a => Ba2Names.Normalize(a.Name), a => Path.GetFileName(a.Ini));
            game.ListFiles(a => loaded.Contains(a) ? game.NamedAfter(a) ?? listedIn[a].FirstOrDefault() : null, progress, cancel);
            return game;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new SessionException($"the game's files can't be listed: {SafeText.OneLine(e.Message)}", e);
        }
    }

    /// <summary>Opens a mod: a download, a folder or a plugin. where says where its plugins' masters are (DataDir,
    /// MastersDirs). Throws SessionException when it can't be opened, and OperationCanceledException when cancel is asked
    /// for; either way nothing is left behind, unless another program holds an unpacked file (LeftBehindBy names the
    /// folder then).</summary>
    public static ModContents Open(string path, SessionInput where, IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        var shown = SafeText.OneLine(TriageCommand.Shown(path));
        path = Path.GetFullPath(path);
        TriageInputKind kind;
        if (Directory.Exists(path))
        {
            if (TriageCommand.FindData(path) != null) throw new SessionException($"{shown} is the game's own folder. Open the load order for the game, or give one mod's folder");
            // as triage does: the game's loose files (its videos) can't be told from a mod's
            var inGame = TriageCommand.InstallCheck(path, where.DataDir ?? DataFolder.Default);
            if (inGame != false) throw new SessionException(inGame == true ? $"{shown} is inside the game's install. Give the mod's own folder, its download, or one plugin"
                : $"{shown} can't be checked against the game's install. Copy the mod to a plain folder such as C:\\Mods\\SomeMod and try again");
            kind = TriageInputKind.Folder;
        }
        else if (!File.Exists(path)) throw new SessionException($"{shown}: no such file or folder");
        else kind = TriageCommand.KindOf(path) ?? throw new SessionException($"{shown} isn't a mod download (.zip, .7z or .rar), a mod's folder or a plugin");
        var source = kind switch { TriageInputKind.Folder => ModSource.Folder, TriageInputKind.Plugin => ModSource.Plugin, _ => ModSource.Download };
        var temp = source == ModSource.Download ? TempFolder.Create() : null;
        ModContents? mod = null;
        try
        {
            progress?.Report(new(temp != null ? "Unpacking" : "Listing files", shown, 0, 0));
            mod = new(source, temp, Gather(kind, path, shown, temp, where, cancel));
            if (mod.dataFolder != null)
            {
                var folder = Path.GetDirectoryName(mod.mod.Full(mod.plugins[0].Path))!;
                try
                {
                    mod.Session = ContentSession.Open(where with { Plugins = mod.plugins.Select(p => Path.Combine(folder, p.Name)).ToList() }, progress, cancel);
                    mod.Session.TempDir = temp;
                    mod.Session.ModDir = mod.OwnFolder;
                    mod.problems.AddRange(mod.Session.Problems);
                }
                catch (SessionException e) { mod.problems.Add($"No records are shown: {e.Message}"); } // a patch for a mod that isn't there still has files
            }
            mod.ListFiles(mod.LoadedBy, null, cancel);
            if (mod.Session is { } session) mod.Join(session, progress, cancel);
            return mod;
        }
        catch (Exception e)
        {
            if (Close(mod?.Session, temp) is { } left) e.Data[nameof(LeftBehind)] = left;
            throw;
        }
    }

    /// <summary>After Open or Triage threw this: the temp folder, when it couldn't be deleted (see LeftBehind).</summary>
    public static string? LeftBehindBy(Exception e) => e.Data[nameof(LeftBehind)] as string;

    /// <summary>The mod's files as triage lists them: links aren't followed, and an archive goes through its guards.</summary>
    static TriageContext Gather(TriageInputKind kind, string path, string shown, string? temp, SessionInput where, CancellationToken cancel)
    {
        var skipped = new List<(string File, string Why)>();
        var caseKept = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var (root, files) = TriageCommand.Gather(kind, path, temp == null ? "" : Path.Combine(temp, "mod"), skipped, caseKept, _ =>
            {
                cancel.ThrowIfCancellationRequested(); // asked before each file of a download
                return true;
            });
            var mod = new TriageContext
            {
                Options = new(), Kind = kind, InputPath = path, Root = root, Files = files, DataDir = where.DataDir ?? DataFolder.Default,
                DataPrefix = files.Count > 0 && files.All(f => f.StartsWith(@"data\", StringComparison.Ordinal)) ? @"data\" : "",
                Work = temp ?? "", Report = new(), Skipped = skipped, CaseKept = caseKept,
            };
            mod.SetAsideLinked();
            return mod;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            cancel.ThrowIfCancellationRequested(); // sf-mod-check says of a stopped .7z or .rar that it can't be read
            throw new SessionException($"{shown} can't be opened: {SafeText.OneLine(e.Message).TrimEnd('.', ' ')}.", e);
        }
    }

    static string FolderOf(string path) => RelPath.DirectoryName(path) ?? "";

    /// <summary>The file's name in its own spelling: triage lists names in lower case.</summary>
    static string NameOnDisk(string file) => Path.GetFileName(Directory.EnumerateFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file)).FirstOrDefault() ?? file);

    /// <summary>The path the game would ask for, or null when it can't reach the file. The plugins' folder is what the game
    /// sees as Data; without a plugin, triage's rule for wrapper folders says.</summary>
    string? DataPath(string path) =>
        plugins.Count == 0 ? TriageFiles.GamePath(mod, path)
        : dataFolder == null ? null
        : dataFolder == "" ? path
        : path.StartsWith(dataFolder + '\\', StringComparison.Ordinal) ? path[(dataFolder.Length + 1)..] : null;

    /// <summary>The plugin whose name an archive carries. "Foo - Patch - Main.ba2" belongs to "Foo - Patch.esm" when
    /// "Foo.esm" is there too.</summary>
    string? NamedAfter(string archive) => PluginsNamedIn(archive).FirstOrDefault();

    /// <summary>The plugin the game loads an archive of the mod with.</summary>
    string? LoadedBy(string archive) => PluginsNamedIn(archive).FirstOrDefault(p => PluginArchives.IsLoadedWith(p, RelPath.FileName(archive)));

    IEnumerable<string> PluginsNamedIn(string archive) => plugins
        .Where(p => FolderOf(p.Path) == FolderOf(archive)
                    && RelPath.FileName(archive).StartsWith(RelPath.FileNameWithoutExtension(p.Path) + " - ", StringComparison.Ordinal))
        .OrderByDescending(p => p.Path.Length).Select(p => p.Name);

    void ListFiles(Func<string, string?> loadedBy, IProgress<IndexProgress>? progress, CancellationToken cancel)
    {
        for (int i = 0; i < mod.Files.Count; i++)
        {
            var file = mod.Files[i];
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new("Listing files", SafeText.OneLine(file), i, mod.Files.Count));
            var (path, full, dataPath) = (SafeText.OneLine(file), mod.Full(file), DataPath(file));
            files.Add(new(path, null) { DataPath = dataPath, Size = SizeOf(full) });
            if (!file.EndsWith(".ba2", StringComparison.Ordinal)) continue;
            archives.Add(new(path, loadedBy(file)));
            try
            {
                var loads = dataPath?.Contains('\\') == false;   // the game looks for archives beside the plugins only
                files.AddRange(Entries(full, path).Select(e => new ModFile(SafeText.OneLine(e.Name), path)
                    { DataPath = loads ? e.Name : null, Size = e.Size, Compressed = e.Size == null ? null : e.Compressed }));
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                problems.Add($"{path} can't be read ({RecordReader.Reason(e)}), so the files in it aren't listed");
                unread.Add(path);
            }
        }
        files.Sort((a, b) => (string.CompareOrdinal(a.Path, b.Path), string.CompareOrdinal(a.Archive, b.Archive)) switch { (0, var x) => x, (var x, _) => x });
        byDataPath = files.Where(f => f.DataPath != null).ToLookup(f => f.DataPath!);
    }

    static long? SizeOf(string file)
    {
        try { return new FileInfo(file).Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    List<TriageFiles.ArchiveEntry> Entries(string file, string path)
    {
        try { return TriageFiles.ReadEntries(file); }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            var names = Ba2Names.Read(file); // fails as ReadEntries did when the names can't be read either
            problems.Add($"{path}: only the names of the files in it can be read ({RecordReader.Reason(e)}), and the game may not read it either");
            return names.Select(n => new TriageFiles.ArchiveEntry(n, null, false)).ToList();
        }
    }

    void Join(ContentSession session, IProgress<IndexProgress>? progress, CancellationToken cancel)
    {
        for (int p = 0; p < session.Plugins.Count; p++)
        {
            var plugin = session.Plugins[p];
            if (!IsOwn(plugin)) continue;   // a master
            ReadLines(session, p, progress);
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new("Joining records and files", plugin, 0, session.Index.CountIn(p)));
            foreach (var (entry, copy) in session.Index.In(p))
            {
                cancel.ThrowIfCancellationRequested();
                // the mod's own copy, even a partial form: a field it leaves out names nothing of the mod's
                links.AddRange(LinksOf(entry, copy, out var why));
                if (why != null) problems.Add($"{SafeText.OneLine(plugin)}: {copy.Type} {entry.FormKey} can't be read ({why}), so the files it names aren't listed");
            }
        }
    }

    /// <summary>Which of a plugin's dialogue lines need which voice files, from sf-mod-check's own reading. It opens the
    /// plugin and its masters once more, so only a plugin with dialogue is asked.</summary>
    void ReadLines(ContentSession session, int p, IProgress<IndexProgress>? progress)
    {
        var plugin = session.Plugins[p];
        var own = new Dictionary<string, FormKey>(StringComparer.Ordinal);
        foreach (var (entry, _) in session.Index.In(p).Where(r => r.Copy.Type == "INFO" && IsAddedBy(r.Entry, r.Copy))) own[entry.FormKey.ToString()] = entry.FormKey;   // a damaged plugin may hold one twice
        if (own.Count == 0) return;
        progress?.Report(new("Reading dialogue", plugin, 0, own.Count));
        // It names a line "EditorID (FormKey)", or "FormKey". Its EditorID may differ from the index's, because it reads a letter
        // outside ASCII in another way. The FormKeys of one plugin's lines all have the same length.
        var length = own.Keys.First().Length;
        FormKey KeyOf(string label) => own[label.EndsWith(')') ? label[^(length + 1)..^1] : label];
        try
        {
            var file = session.PathOf(p);
            if (ReleaseVoice.Lines(file, session.DataDir, [Path.GetDirectoryName(file)!, .. session.SearchedDirs]) is not { } read) linesUnread[p] = "one of the plugin's masters isn't installed";
            else foreach (var line in read) lines[KeyOf(line.Info)] = new(line.VoiceTypes, line.UnknownSpeaker);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            linesUnread[p] = $"the plugin's dialogue can't be read ({RecordReader.Reason(e)})";
            problems.Add($"{SafeText.OneLine(plugin)}: {linesUnread[p]}, so its voice files aren't checked");
        }
    }

    /// <summary>The files a record names, by sf-mod-check's rules, and the animation files, which it doesn't look for. For a
    /// dialogue line's voice, only the number that is the file's name: VoiceLinks makes the paths. Not among them: a
    /// record's face and sound files, whose names the game works out, and the names inside a reflection block (REFL, as in a
    /// material swap), which Mutagen gives as bytes.</summary>
    internal static IEnumerable<(string Kind, string Path)> Named(IMajorRecordGetter rec)
    {
        foreach (var s in Assets.Scripts(rec)) yield return ("script", Assets.PexPath(s));
        foreach (var m in Assets.Models(rec)) yield return ("model", m);
        foreach (var other in Assets.TexturesAndMaterials(rec)) yield return other;
        var animations = rec is IIdleAnimationGetter idle ? [idle.BehaviorGraph, idle.AnimationFile] : new List<string?>();
        // Mutagen has no interface shared by the records with components, and it names this one's fields only by their
        // signatures: the root animation graph, the rig, a folder of animations (CNAM, left out) and the response file,
        // which the game keeps in meshes\responses
        if (rec.GetType().GetProperty("Components")?.GetValue(rec) is IEnumerable<IAComponentGetter> components)
            foreach (var graph in components.OfType<IAnimationGraphComponentGetter>())
            {
                animations.AddRange([graph.ANAM, graph.BNAM]);
                if (!string.IsNullOrWhiteSpace(graph.DNAM)) animations.Add(AssetFiles.DataRel(graph.DNAM, @"meshes\responses"));
            }
        if (rec is IAssetLinkContainerGetter holder)
            animations.AddRange(holder.EnumerateListedAssetLinks().Where(l => l.AssetTypeInstance is StarfieldRigAssetType or StarfieldAnimationTextAssetType).Select(l => l.GivenPath));
        if (rec is IDialogResponsesGetter line)
            foreach (var response in line.Responses.Where(r => r.WEMFile != 0)) yield return ("voice", (response.WEMFile & 0xFFFFFF).ToString("x8"));
        foreach (var a in animations)
            if (!string.IsNullOrWhiteSpace(a)) yield return ("animation", AssetFiles.DataRel(a, "meshes"));
    }

    public void Dispose()
    {
        lock (mod)
        {
            if (closed) return;
            closed = true;
            if (Source != ModSource.Game) LeftBehind = Close(Session, temp);
        }
    }

    /// <summary>Closes the session and deletes a download's temp folder. Returns the folder when it can't be deleted.</summary>
    static string? Close(ContentSession? session, string? temp)
    {
        session?.Dispose();
        return temp == null ? null : TempFolder.Delete(temp);
    }
}

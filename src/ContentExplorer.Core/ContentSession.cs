using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>What to open. Give one of Plugins, Mo2 or PluginsTxt; with none, the game's own Plugins.txt.</summary>
public sealed record SessionInput
{
    /// <summary>The game's Data folder (null: MO2's game path, or Steam's usual folder).</summary>
    public string? DataDir { get; init; }
    /// <summary>A Plugins.txt: the whole load order it lists, with the files the game always loads.</summary>
    public string? PluginsTxt { get; init; }
    /// <summary>A Mod Organizer 2 instance folder, and the profile (null: the selected one).</summary>
    public string? Mo2 { get; init; }
    public string? Mo2Profile { get; init; }
    /// <summary>Plugin files: only these and their masters.</summary>
    public IReadOnlyList<string> Plugins { get; init; } = [];
    /// <summary>More folders to look for the masters of Plugins in.</summary>
    public IReadOnlyList<string> MastersDirs { get; init; } = [];

    /// <summary>A Mod Organizer 2 folder: the instance (its selected profile opens), or one of its profile folders.</summary>
    public static SessionInput ForMo2Folder(string dir)
    {
        var full = CommandLineOf.FullPath(dir);
        if (Path.GetDirectoryName(full) is { } profiles
            && Path.GetFileName(profiles).Equals("profiles", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(profiles) is { } instance && File.Exists(Path.Combine(instance, "ModOrganizer.ini")))
            return new() { Mo2 = instance, Mo2Profile = Path.GetFileName(full) };
        return new() { Mo2 = full };
    }
}

/// <summary>Nothing could be opened; the message says why.</summary>
public sealed class SessionException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>What an outside program printed before it failed, one line each.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];
}

/// <summary>An open load order and its records. Files are opened only for reading, and other programs can read them at
/// the same time.</summary>
public sealed partial class ContentSession : IDisposable
{
    readonly LoadOrderInput input;
    readonly LoadOrderSetup loadOrder;
    readonly RecordReader reader;
    readonly RawReader raw;
    readonly RecordTrees trees;
    readonly Lazy<Dictionary<string, ILookup<FormKey, ReadRepair.UnknownComponent>>> unknownComponents;
    CleanedCopy? cleaned;
    readonly List<string> problems = [];
    string? madeFrom; // in place of the load order's source, for a plugin rebuilt in a temp folder
    bool ownsTempDir;
    readonly List<string> onlyPlugins; // the chosen plugins when only those and their masters are open, else empty

    ContentSession(LoadOrderInput input, LoadOrderSetup loadOrder, IReadOnlyList<string> chosen, IProgress<IndexProgress>? progress, CancellationToken cancel)
    {
        var whole = chosen.Count == 0;
        this.input = input;
        onlyPlugins = chosen.Select(p => Path.GetFileName(p)).ToList();
        this.loadOrder = loadOrder;
        reader = new(loadOrder);
        raw = new(loadOrder);
        stamps = Stamps(loadOrder);
        Index = RecordIndex.Build(loadOrder, whole, whole ? CouldNotOpen(input, loadOrder) : [], reader, progress, cancel);
        trees = new(this);
        unknownComponents = new(() => FindCommand.UnknownComponents(loadOrder.Plugins));
        problems.AddRange(input.LeftOut.Select(l => $"{l.Input} left out: {l.Why}"));
        // the read warnings also name the records Mutagen can't read (LoadOrderSetup.NotRead)
        problems.AddRange(loadOrder.Problems.Concat(loadOrder.Plugins.SelectMany(p => p.ReadWarnings.Select(w => SafeText.OneLine($"{p.FileName}: {w}")))));
        problems.AddRange(Index.Problems);
    }

    /// <summary>The components of a record that Mutagen doesn't know, with the plugins that have each, as find names them:
    /// they are in no field and no tree.</summary>
    /// <param name="marks">also those that are only an empty mark, without which a record is still whole</param>
    internal List<(string Component, List<string> Plugins)> ComponentsNotRead(FormKey key, IEnumerable<string> plugins, bool marks = true) =>
        plugins.SelectMany(p => (unknownComponents.Value.GetValueOrDefault(p)?[key] ?? []).Where(u => marks || !u.IsMark).Select(u => u.Name).Distinct().Select(n => (Name: n, Plugin: p)))
            .GroupBy(x => x.Name, x => x.Plugin, StringComparer.Ordinal).Select(g => (g.Key, g.ToList())).ToList();

    /// <summary>One line for each component that is missing from the record as the game uses it, so from the copies from the
    /// last whole one on, or from any copy.</summary>
    /// <param name="what">what the component isn't: "shown"</param>
    IEnumerable<string> ComponentsMissing(RecordEntry entry, string what, bool anyCopy = false)
    {
        var from = entry.Copies.Count - 1;
        while (from > 0 && (anyCopy || entry.Copies[from].IsPartial)) from--;
        return ComponentsNotRead(entry.FormKey, entry.Copies.Skip(from).Select(c => loadOrder.Plugins[c.Plugin].FileName), marks: false).Select(c =>
            $"the component {SafeText.OneLine(c.Component)} in {string.Join(", ", c.Plugins.Select(p => SafeText.OneLine(p)))} isn't {what}, because Mutagen doesn't know it");
    }

    /// <summary>The plugins LoadOrderSetup skipped, which it names only in its problem lines, and where they belong.</summary>
    static List<LeftOutPlugin> CouldNotOpen(LoadOrderInput input, LoadOrderSetup loadOrder)
    {
        var listed = input.Order().Listed;
        var open = loadOrder.Plugins;
        var ships = open.FindIndex(p => LoadOrderSetup.IsBlueprint(p.FileName));   // these load last
        if (ships < 0) ships = open.Count;
        int Before(string name)
        {
            if (LoadOrderSetup.IsBlueprint(name)) return ships;
            if (LoadOrderSetup.IsOfficial(name)) return 0;   // its place among the game's own files isn't known here
            var earlier = listed.TakeWhile(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return open[..ships].FindLastIndex(p => p.Official || earlier.Contains(p.FileName)) + 1;
        }
        string PathOf(string name) => PluginDirs(input).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists) ?? "";
        return loadOrder.Problems.Where(p => p.Contains(", plugin skipped", StringComparison.Ordinal))
            .Select(p => p[..p.IndexOf(": ", StringComparison.Ordinal)])
            .Select(name => new LeftOutPlugin(name, Before(name), RecordIndex.StyleInGame(name, PathOf(name)))).ToList();
    }

    /// <summary>The folders a plugin is looked up in, the first that has it wins.</summary>
    static IEnumerable<string> PluginDirs(LoadOrderInput input) => input.OverDirs.Append(input.PluginDir);
    /// <summary>The folders for archives and loose files, the first that has a file wins.</summary>
    internal IReadOnlyList<string> AssetDirs => input.AssetDirs;
    internal IReadOnlyList<string> SearchedDirs => PluginDirs(input).Select(Path.TrimEndingDirectorySeparator).ToList();

    /// <summary>The open plugins' file names, in load order.</summary>
    public IReadOnlyList<string> Plugins => loadOrder.Plugins.Select(p => p.FileName).ToList();
    /// <summary>Where the load order came from.</summary>
    public string Source => madeFrom ?? loadOrder.OrderSource;
    /// <summary>The files of the Mod Organizer 2 profile that say what loads, each with what it is: nothing may write over
    /// them. Empty without a profile.</summary>
    public IReadOnlyList<(string Path, string What)> ProfileFiles => ProfileDir is not { } dir ? [] :
        ((string[])["modlist.txt", "plugins.txt", "loadorder.txt", "archives.txt", "lockedorder.txt"]).Select(n => (Path.Combine(dir, n), $"the Mod Organizer 2 profile's {n}")).ToList();
    /// <summary>The Mod Organizer 2 profile's folder, also when only its Plugins.txt was opened: modlist.txt is beside it.</summary>
    string? ProfileDir => input.Mo2?.ProfileDir
        ?? (Path.GetDirectoryName(input.PluginsTxt) is { } dir && File.Exists(Path.Combine(dir, "modlist.txt")) ? dir : null);
    /// <summary>The place in Plugins of the plugin that was opened with its masters, or null when there isn't just one.</summary>
    public int? ChosenPlugin => onlyPlugins.Count == 1 && loadOrder.Plugins.FindIndex(p => p.FileName.Equals(onlyPlugins[0], StringComparison.OrdinalIgnoreCase)) is >= 0 and var at ? at : null;
    /// <summary>Whether a load order is open, and not just some plugins with their masters.</summary>
    internal bool IsWhole => onlyPlugins.Count == 0;
    /// <summary>What a tool needs to read the same load order: its Mod Organizer 2 folder and profile, or its Plugins.txt
    /// when it has none. Null when no load order is open.</summary>
    internal string? WholePluginsTxt => IsWhole ? input.PluginsTxt : null;
    internal (string Folder, string Profile)? WholeMo2 => IsWhole && input.Mo2 is { } mo2 ? (Path.GetFullPath(mo2.Instance), mo2.Profile) : null;
    /// <summary>The fix for what Problems lists; empty when it lists nothing.</summary>
    public string ProblemsFix
    {
        get
        {
            var unread = loadOrder.Plugins.Sum(p => p.ReadWarnings.Count) + Index.UnreadGroups;
            return string.Join(" ", new[]
            {
                problems.Count > unread ? "Install or enable a missing plugin, then open again. Reinstall a file that can't be read, or run sf-mod-check check on it for the details." : null,
                unread > 0 ? "Some records can't be read in full. Mutagen, the library that reads plugins, doesn't know every kind of value yet, so the plugin itself can be fine. The Raw tab shows such a record's data." : null,
            }.OfType<string>());
        }
    }

    /// <summary>What was left out or couldn't be read, one line each.</summary>
    public IReadOnlyList<string> Problems => problems;
    public RecordIndex Index { get; }

    /// <summary>The fix when no Data folder is known on Linux, where Steam's usual folder (a Windows path) names nothing.</summary>
    internal const string LinuxFix = "on Linux, start again with --data \"<the game's Data folder>\"";

    /// <summary>Opens a load order and indexes its records. Throws SessionException when nothing can be opened, and
    /// OperationCanceledException when cancel is asked for; either way no file stays open.</summary>
    public static ContentSession Open(SessionInput what, IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        if (what.Plugins.FirstOrDefault(ArchiveInput.IsArchive) is { } archive)
            throw new SessionException($"{SafeText.OneLine(Path.GetFileName(archive))} is an archive. Unpack it and give the plugin file.");
        // LoadOrderInput prints advice of its own for these two, with options that this program doesn't have
        if (what is { MastersDirs.Count: > 0, Plugins.Count: 0 })
            throw new SessionException("--masters-dir says where the masters of a --plugin are, so give --plugin \"<plugin file>\" with it. A whole load order needs no --masters-dir.");
        if (what.PluginsTxt is { } list && VortexOrder.IsExport(list))
            throw new SessionException($"{SafeText.OneLine(list)} is a Vortex export, not a Plugins.txt. Deploy your mods in Vortex, and give the game's own Plugins.txt or none.");
        if (!OperatingSystem.IsWindows() && what is { DataDir: null, Mo2: null, Plugins.Count: 0 })
            throw new SessionException("there is no usual place for the game on Linux. Start again with --data \"<the game's Data folder>\" and --plugins \"<its Plugins.txt>\"; the README says where Proton keeps that file.");
        TextsOnLinux.Prepare();
        var input = new LoadOrderInput(allowPlugin: true, command: ProductInfo.Name, manyPlugins: true);
        LoadOrderSetup? loadOrder = null;
        try
        {
            Set(input, what);
            if (!input.Resolve(out var why))
            {
                if (input.LeftOut.Count > 0) why = string.Join("; ", input.LeftOut.Select(l => $"{l.Input}: {l.Why}"));
                else if (Mo2Problem(what) is { } problem) throw new SessionException($"the MO2 profile can't be used: {SafeText.OneLine(problem)}");
                // LoadOrderInput names the file only in the terminal
                else if (why == "a plugin header can't be read" && what.Plugins is [var one])
                    why = $"the plugin header of {Path.GetFileName(one)}, or that of one of its masters, can't be read. sf-mod-check check says more about a damaged plugin";
                else if (!OperatingSystem.IsWindows() && what.DataDir == null && why.StartsWith("the Data folder ", StringComparison.Ordinal))
                    throw new SessionException($"{SafeText.OneLine(why)}. O{LinuxFix[1..]}.");
                throw new SessionException($"{SafeText.OneLine(why)}. Check the paths given, and that every master is in the Data folder or beside its plugin.");
            }
            cancel.ThrowIfCancellationRequested();
            loadOrder = input.Build();
            if (loadOrder.Plugins.Count == 0)
                throw new SessionException($"no plugin could be opened from {SafeText.OneLine(loadOrder.OrderSource)}: {string.Join("; ", loadOrder.Problems.DefaultIfEmpty("it lists none"))}");
            return new(input, loadOrder, what.Plugins, progress, cancel);
        }
        catch (Exception e)
        {
            Close(input, loadOrder);
            if (e is IOException or UnauthorizedAccessException)
                throw new SessionException($"the load order can't be read: {SafeText.OneLine(e.Message)}", e);
            throw;
        }
    }

    /// <summary>What is wrong with the MO2 folder or profile, or null. LoadOrderInput prints this only to the terminal.</summary>
    static string? Mo2Problem(SessionInput what)
    {
        if (what.Mo2 == null) return null;
        try { return Mo2Profile.Read(what.Mo2, what.Mo2Profile, out var error) == null ? error : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return e.Message; }
    }

    static void Set(LoadOrderInput input, SessionInput what)
    {
        void Option(string name, string? value)
        {
            if (value == null) return;
            int i = 0;
            if (input.TryOption([name, value], ref i, "") != true)
                throw new SessionException($"\"{SafeText.OneLine(value)}\" isn't a path or a profile name");
        }
        Option("--data", what.DataDir);
        Option("--plugins", what.PluginsTxt);
        Option("--mo2", what.Mo2);
        Option("--profile", what.Mo2Profile);
        foreach (var p in what.Plugins) Option("--plugin", p);
        foreach (var d in what.MastersDirs) Option("--masters-dir", d);
    }

    /// <summary>One copy as Mutagen reads it, or null with the reason.</summary>
    internal IMajorRecordGetter? Read(FormKey key, in RecordCopy copy, out string? why) =>
        copy.Cleaned ? cleaned!.Read(key, copy, out why) : reader.Read(Index, Index.ToKey(key), copy, out why);

    /// <summary>Opens a new copy of an open plugin, which a tool wrote, in the place where a cleaned copy is shown: beside the
    /// plugin, until another one is opened. Throws SessionException when it can't.</summary>
    /// <param name="original">the open plugin's path</param>
    public void OpenBeside(string original, string file, CancellationToken cancel = default)
    {
        var name = SafeText.OneLine(Path.GetFileName(original));
        var plugin = loadOrder.Plugins.FindIndex(p => ToolFinder.PathComparer.Equals(p.Path, original));
        if (plugin < 0) throw new SessionException($"{SafeText.OneLine(original)} isn't open now. Open it first.");
        // the records of its own carry the file's name, so under another name none of them would match
        if (!Path.GetFileName(file).Equals(loadOrder.Plugins[plugin].FileName, StringComparison.OrdinalIgnoreCase))
            throw new SessionException($"{SafeText.OneLine(file)} can't be shown beside {name}, because it has another file name.");
        try { OpenCleaned(plugin, file, cancel, " (new copy)"); }
        catch (Exception e) when (Fatal.Recoverable(e) && e is not OperationCanceledException)
        {
            throw new SessionException($"{SafeText.OneLine(file)} can't be shown beside {name} ({RecordReader.Reason(e)}).", e);
        }
    }

    /// <summary>Opens the copy of a plugin that cleaning wrote. Until another one is opened, ViewCopies and Compare show it
    /// beside the plugin; nothing else does. Throws OperationCanceledException when cancel is asked for or the session is
    /// closed.</summary>
    internal void OpenCleaned(int plugin, string file, CancellationToken cancel, string label = " (cleaned)")
    {
        lock (reading) // Dispose waits for this: the copy is read with the masters that are open here
        {
            cancel.ThrowIfCancellationRequested();
            ThrowIfClosed();
            var opened = new CleanedCopy(loadOrder, plugin, file, label, cancel);
            cleaned?.Dispose();
            cleaned = opened;
        }
    }

    /// <summary>The record's copies as Mutagen reads them, in load order, up to a plugin. unread gets one line per copy it
    /// can't read, from the last whole copy on: the game takes nothing from the copies under that one. When a later copy
    /// can be read, the line says that values may be wrong: they come from under the gap.</summary>
    /// <param name="instead">the cleaned copy that takes the place of the last one, or null</param>
    internal List<(PluginInfo Plugin, IMajorRecordGetter Rec)> ReadCopies(RecordEntry entry, List<string> unread, int upTo = int.MaxValue, RecordCopy? instead = null)
    {
        var read = new List<(PluginInfo, IMajorRecordGetter)>();
        var failed = new List<string>();
        foreach (var stored in entry.Copies.TakeWhile(c => c.Plugin <= upTo))
        {
            var copy = stored.Plugin == instead?.Plugin ? instead.Value : stored;
            if (!copy.IsPartial) failed.Clear();
            if (Read(entry.FormKey, copy, out var why) is { } rec) read.Add((copy.Cleaned ? cleaned!.Info : loadOrder.Plugins[copy.Plugin], rec));
            else failed.Add($"{SafeText.OneLine(loadOrder.Plugins[copy.Plugin].FileName)}: {copy.Type} {entry.FormKey} can't be read ({why})");
        }
        var last = entry.Copies.LastOrDefault(c => c.Plugin <= upTo);
        var shown = failed.Count > 0 && read.Count > 0 && read[^1].Item1.Index == last.Plugin;   // else there is no tree
        unread.AddRange(shown ? failed.Select(f => $"{f}. The game takes values from it, so some values here may be wrong") : failed);
        return read;
    }

    /// <summary>The record's tree as the game uses it (a partial winning copy's left-out fields come from the earlier
    /// copies), or null when the load order has no such record or its winning copy can't be read. unread gets one line
    /// per copy that can't be read and whose fields the tree needs. notShown counts the values left out of a tree that is too big (FindTree's cap).</summary>
    public JsonObject? Tree(FormKey key, List<string> unread, out int notShown) => trees.Json(key, unread, out notShown);

    /// <summary>The tree as one plugin's copy leaves the record, before any later copy (see RecordTrees.Nodes).</summary>
    internal (List<TreeNode> Nodes, int NotShown)? TreeAt(RecordEntry entry, int plugin, List<string> unread) => trees.Nodes(entry, plugin, unread);

    /// <summary>The files one copy of a record names, each once (see ModContents.Named). None, with the reason, when the copy
    /// can't be read. Throws OperationCanceledException when the session is closed.</summary>
    internal List<(string Kind, string Path)> FilesNamed(FormKey key, in RecordCopy copy, out string? why)
    {
        lock (reading)
        {
            ThrowIfClosed();
            var rec = Read(key, copy, out why);
            try { return rec == null ? [] : ModContents.Named(rec).Distinct().ToList(); }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                why = RecordReader.Reason(e);
                return [];
            }
        }
    }

    internal string PathOf(int plugin) => loadOrder.Plugins[plugin].Path;

    internal IReadOnlyList<string> MastersOf(int plugin) => loadOrder.Plugins[plugin].Masters;

    /// <summary>The opened plugin is in this temp folder, which Dispose deletes.</summary>
    internal void OwnTempDir(string temp, string source) => (TempDir, ownsTempDir, madeFrom) = (temp, true, source);

    /// <summary>After Dispose: the session's own temp folder, when another program (a virus scanner) holds a file in it and
    /// it couldn't be deleted.</summary>
    public string? LeftBehind { get; private set; }

    /// <summary>One copy of the record straight from its plugin file, with each subrecord Mutagen has no code for marked.
    /// It never fails for a damaged record: the view says what is wrong.</summary>
    public RawView Raw(FormKey key, in RecordCopy copy, CancellationToken cancel = default)
    {
        lock (reading)
        {
            cancel.ThrowIfCancellationRequested(); // asked for while another read held the lock
            ObjectDisposedException.ThrowIf(disposed, typeof(ContentSession));
            var read = Read(key, copy, out var why);
            return raw.Read(copy, read, why);
        }
    }

    public void Dispose()
    {
        lock (reading)
        {
            if (disposed) return;
            disposed = true;
            raw.Dispose();
            cleaned?.Dispose();
            Close(input, loadOrder);
            if (ownsTempDir) LeftBehind = TempFolder.Delete(TempDir!);
        }
    }

    static void Close(LoadOrderInput input, LoadOrderSetup? loadOrder)
    {
        foreach (var p in loadOrder?.Plugins ?? []) p.Mod.Dispose();
        input.Dispose();
    }
}

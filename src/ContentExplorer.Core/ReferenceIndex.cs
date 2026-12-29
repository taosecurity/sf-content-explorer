using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>The records that point at one record.</summary>
/// <param name="Records">those that do as the game uses them</param>
/// <param name="OnlyInOverridden">those that do only in a copy a later plugin overrides without the link</param>
public sealed record References(IReadOnlyList<RecordEntry> Records, IReadOnlyList<RecordEntry> OnlyInOverridden);

/// <summary>Who points at whom in a whole load order, by the rules of sf-mod-check's find --refs: a link counts for the
/// record that holds it, not for the cell or quest around that one; a partial copy adds to the links under it, but not the
/// script property values of a partial quest, which the game doesn't use; and a copy that can't be read changes nothing.</summary>
public sealed class ReferenceIndex
{
    readonly RecordIndex index;
    readonly Dictionary<ModKey, int> files = [];
    readonly ulong[] targets;   // ascending: the place in files, then the record's number
    readonly int[] starts;      // where each target's records start, then the end
    readonly int[] rows;        // the record's row in the index, or ~row when only an overridden copy has the link

    /// <summary>How many plugins were read; the others came from the cache.</summary>
    public int PluginsRead { get; }
    /// <summary>How many copies of records have links that couldn't all be read.</summary>
    public int UnreadableCopies { get; }
    /// <summary>What went wrong with the cache, one line each. The answers are complete all the same.</summary>
    public IReadOnlyList<string> Problems { get; }
    /// <summary>How many links the index holds, one per record and target.</summary>
    public int Count => rows.Length;

    /// <param name="partialQuests">by row, the quests with script values that the game doesn't use: the links the quest has
    /// after each plugin's copy that can be read</param>
    internal ReferenceIndex(RecordIndex index, IReadOnlyList<PluginLinks> plugins, int pluginsRead, IReadOnlyList<string> problems,
        IReadOnlyDictionary<int, Dictionary<int, HashSet<FormKey>>> partialQuests)
    {
        (this.index, PluginsRead, Problems) = (index, pluginsRead, problems);
        UnreadableCopies = plugins.Sum(p => p.Unreadable.Count);
        var fileMaps = plugins.Select(p => p.Files.Select(FileNumber).ToArray()).ToArray();
        var links = plugins.Sum(p => p.TargetIds.Length);   // no more than these: later copies repeat some
        var found = new List<ulong>(links);
        var foundRows = new List<int>(links);
        IEnumerable<ulong> Links(int plugin, int place)
        {
            var (p, map) = (plugins[plugin], fileMaps[plugin]);
            for (int n = p.Starts[place]; n < p.Starts[place + 1]; n++) yield return ((ulong)map[p.TargetFiles[n]] << 32) | p.TargetIds[n];
        }
        for (int row = 0; row < index.Count; row++)
        {
            if (index.CopyCount(row) == 1)   // almost every record; its links are all different
            {
                foreach (var target in Links(index.CopyAt(row, 0).Plugin, index.PlaceInPlugin(row, 0)))
                {
                    found.Add(target);
                    foundRows.Add(row);
                }
                continue;
            }
            HashSet<ulong> now = [], ever = [];
            var quest = partialQuests.GetValueOrDefault(row);
            for (int i = 0; i < index.CopyCount(row); i++)
            {
                var copy = index.CopyAt(row, i);
                if (quest != null)
                {
                    if (quest.TryGetValue(copy.Plugin, out var after)) now = after.Select(l => ((ulong)FileNumber(l.ModKey) << 32) | l.ID).ToHashSet();
                    ever.UnionWith(now);
                    continue;
                }
                var place = index.PlaceInPlugin(row, i);
                if (!copy.IsPartial && !plugins[copy.Plugin].Unreadable.Contains(place)) now = [];
                now.UnionWith(Links(copy.Plugin, place));
                ever.UnionWith(now);
            }
            foreach (var target in ever)
            {
                found.Add(target);
                foundRows.Add(now.Contains(target) ? row : ~row);
            }
        }
        rows = foundRows.ToArray();
        var all = found.ToArray();
        Array.Sort(all, rows);
        var first = new List<int>();
        for (int i = 0; i < all.Length; i++)
            if (i == 0 || all[i] != all[i - 1]) first.Add(i);
        targets = first.Select(i => all[i]).ToArray();
        first.Add(all.Length);
        starts = first.ToArray();
    }

    int FileNumber(ModKey file)
    {
        if (!files.TryGetValue(file, out var n)) files[file] = n = files.Count;
        return n;
    }

    /// <summary>The records that point at this one, which the load order may lack. Both lists are in the index's order.</summary>
    public References To(FormKey key)
    {
        if (!files.TryGetValue(key.ModKey, out var file)
            || Array.BinarySearch(targets, ((ulong)file << 32) | key.ID) is not (>= 0 and var at)) return new([], []);
        var group = rows[starts[at]..starts[at + 1]];
        RecordEntry[] Entries(IEnumerable<int> of) => of.Order().Select(row => index[row]).ToArray();
        return new(Entries(group.Where(r => r >= 0)), Entries(group.Where(r => r < 0).Select(r => ~r)));
    }
}

/// <summary>The links of one plugin's records, as its own copies hold them. A record's place is its place in the file.</summary>
/// <param name="Files">the plugins the links lead to</param>
/// <param name="Starts">where each record's links start, then the end</param>
/// <param name="TargetFiles">each link's place in Files</param>
/// <param name="TargetIds">each link's record number there</param>
/// <param name="Unreadable">the places of the records whose links couldn't all be read</param>
sealed record PluginLinks(ModKey[] Files, int[] Starts, ushort[] TargetFiles, uint[] TargetIds, IReadOnlySet<int> Unreadable)
{
    /// <summary>Raise it when what is read, or the file's layout, changes between two versions of the app.</summary>
    const int Format = 1;

    /// <summary>Everything the links depend on: the plugin file, how its masters are numbered, and what read them.</summary>
    public static string Key(PluginInfo plugin, long size, DateTime writtenUtc, IReadOnlyDictionary<string, Style> styles)
    {
        var lines = plugin.Masters.Select(m => $"{m} {(styles.TryGetValue(m, out var s) ? s : Style.Full)}")
            .Prepend($"{plugin.FileName} {styles[plugin.FileName]} {size} {writtenUtc.Ticks}").Prepend($"{ProductInfo.Version} {Format}");
        return string.Join("\n", lines);
    }

    /// <summary>One file per plugin file, so that a changed plugin's links replace its old ones.</summary>
    public static string CacheFile(string dir, string pluginPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(pluginPath))))[..12];
        return Path.Combine(dir, $"{Path.GetFileName(pluginPath)}.{hash}.links");
    }

    /// <summary>The links from a cache file, or null when there is none, it is damaged, or it has another key.</summary>
    public static PluginLinks? Load(string file, string key, int records)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        const int Hash = SHA256.HashSizeInBytes;
        if (bytes.Length < Hash || !SHA256.HashData(bytes.AsSpan(Hash)).AsSpan().SequenceEqual(bytes.AsSpan(0, Hash))) return null;
        using var from = new BinaryReader(new MemoryStream(bytes, Hash, bytes.Length - Hash));
        if (from.ReadString() != key) return null;
        var files = new ModKey[from.ReadInt32()];
        for (int i = 0; i < files.Length; i++) files[i] = ModKey.FromFileName(from.ReadString());
        T[] Values<T>() where T : unmanaged
        {
            var values = new T[from.ReadInt32()];
            from.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
            return values;
        }
        var links = new PluginLinks(files, Values<int>(), Values<ushort>(), Values<uint>(), Values<int>().ToHashSet());
        return links.Starts.Length == records + 1 ? links : null;
    }

    /// <summary>Writes a temporary file and renames it, so a crash can't leave half a file.</summary>
    public void Save(string file, string key)
    {
        using var bytes = new MemoryStream();
        using var to = new BinaryWriter(bytes);
        to.Write(key);
        to.Write(Files.Length);
        foreach (var f in Files) to.Write(f.FileName.String);
        void Values<T>(T[] values) where T : unmanaged
        {
            to.Write(values.Length);
            to.Write(MemoryMarshal.AsBytes(values.AsSpan()));
        }
        Values(Starts);
        Values(TargetFiles);
        Values(TargetIds);
        Values(Unreadable.ToArray());
        to.Flush();
        var data = bytes.GetBuffer().AsSpan(0, (int)bytes.Length);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = $"{file}.{Environment.ProcessId}.tmp"; // two windows may save the same plugin's links
        try
        {
            using (var stream = File.Create(temp))
            {
                stream.Write(SHA256.HashData(data));
                stream.Write(data);
            }
            File.Move(temp, file, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}

// Reading the links of a load order.
public sealed partial class ContentSession
{
    // each plugin file's size and time from before its records were read: a file can be replaced while it is open
    readonly List<(long Size, DateTime WrittenUtc)> stamps;

    /// <summary>The temp folder of an unpacked download or a rebuilt plugin, or null. It has another name each time, so its plugins aren't cached.</summary>
    internal string? TempDir { get; set; }

    /// <summary>The folder of the open mod that the plugins are in, or null. Nothing is written into it (OutputFolder).</summary>
    public string? ModDir { get; internal set; }

    static List<(long, DateTime)> Stamps(LoadOrderSetup loadOrder) =>
        loadOrder.Plugins.Select(p => new FileInfo(p.Path)).Select(f => (f.Length, f.LastWriteTimeUtc)).ToList();

    /// <summary>Whether a plugin's file is another one than when it was opened.</summary>
    internal bool FileChanged(int plugin) => new FileInfo(PathOf(plugin)) is var now && (!now.Exists || (now.Length, now.LastWriteTimeUtc) != stamps[plugin]);

    /// <summary>Reads who points at whom in the whole load order, on the calling thread. Plugins that haven't changed since
    /// an earlier run come from cacheDir (null: no cache). Throws OperationCanceledException when cancel is asked for or the
    /// session is closed; the plugins read by then are in the cache. Safe to run beside View, Search and Raw.</summary>
    public ReferenceIndex ReadReferences(string? cacheDir, IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        var styles = new Dictionary<string, Style>(StringComparer.OrdinalIgnoreCase);
        List<IdMap> ids;
        lock (reading) // the headers are read from the files
        {
            ThrowIfClosed();
            foreach (var p in loadOrder.Plugins) styles.TryAdd(p.FileName, PerkActivityLinks.StyleOf(p.Mod));
            ids = loadOrder.Plugins.Select(p => PerkActivityLinks.IdsFor(p, styles)).ToList();
        }
        var links = new List<PluginLinks>();
        string? cacheProblem = null;
        int read = 0;
        long done = 0, total = loadOrder.Plugins.Sum(p => (long)Index.CountIn(p.Index));
        foreach (var p in loadOrder.Plugins)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new("Reading links", p.FileName, done, total));
            var (size, written) = stamps[p.Index];
            var key = PluginLinks.Key(p, size, written, styles);
            var file = cacheDir == null || (TempDir != null && p.Path.StartsWith(TempDir, StringComparison.Ordinal)) ? null : PluginLinks.CacheFile(cacheDir, p.Path);
            if (file == null || PluginLinks.Load(file, key, Index.CountIn(p.Index)) is not { } own)
            {
                own = ReadLinks(p, ids[p.Index], n => progress?.Report(new("Reading links", p.FileName, done + n, total)), cancel);
                read++;
                try { if (file != null) own.Save(file, key); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    cacheProblem ??= SafeText.OneLine($"The links can't be saved in {cacheDir}, so they are read again next time ({e.Message}). Check that the folder can be written to.");
                }
            }
            links.Add(own);
            done += Index.CountIn(p.Index);
        }
        progress?.Report(new("Sorting links", "", total, total));
        var partialQuests = new Dictionary<int, Dictionary<int, HashSet<FormKey>>>();
        for (int row = 0; row < Index.Count; row++)
        {
            if (Index.CopyCount(row) == 1 || Index.TypeOf(row) != "QUST" || !Index[row].Copies.Skip(1).Any(c => c.IsPartial)) continue;
            cancel.ThrowIfCancellationRequested();
            if (LinksOfPartialQuest(Index[row], ids) is { } after) partialQuests[row] = after;
        }
        cancel.ThrowIfCancellationRequested();
        return new(Index, links, read, cacheProblem == null ? [] : [cacheProblem], partialQuests);
    }

    /// <summary>The links a quest has after each of its copies, by the copy's plugin, when a partial copy holds script property
    /// values that the game doesn't use; else null, because each copy's own links are then right. As RecordRefs.Scan does it:
    /// the attached scripts' values come from the copy that PartialQuest names, and the other links of a partial copy add to
    /// the earlier ones. A copy that can't be read has no entry.</summary>
    internal Dictionary<int, HashSet<FormKey>>? LinksOfPartialQuest(RecordEntry entry, IReadOnlyList<IdMap> ids)
    {
        lock (reading)
        {
            ThrowIfClosed();
            var copies = ReadCopies(entry, []);
            if (PartialQuest.Of(copies, PartialQuest.Say) is not { } quest) return null;
            var after = new Dictionary<int, HashSet<FormKey>>();
            HashSet<FormKey> values = [], others = [];
            for (int i = 0; i < copies.Count; i++)
            {
                var (plugin, rec) = copies[i];
                try
                {
                    var held = (rec as IQuestGetter)?.VirtualMachineAdapter is { } scripts
                        ? ScriptStructLinks.OfAttached(scripts).CountBy(l => (l.FormKey, l.Type)).ToDictionary() : [];
                    var rest = OwnLinks(rec, ids[plugin.Index]).CountBy(l => (l.FormKey, l.Type))
                        .Where(l => l.Value > held.GetValueOrDefault(l.Key)).Select(l => l.Key.FormKey).ToHashSet();
                    if (FieldCompare.IsPartial(rec)) rest.UnionWith(others);
                    others = rest;
                    if (quest.GivesRest(i)) values = quest.Used(i) is { } used ? ScriptStructLinks.OfAttached(used).Select(l => l.FormKey).ToHashSet() : [];
                    after[plugin.Index] = others.Union(values).Where(l => l != entry.FormKey).ToHashSet();
                }
                catch (Exception e) when (Fatal.Recoverable(e)) { }
            }
            return after;
        }
    }

    PluginLinks ReadLinks(PluginInfo plugin, IdMap ids, Action<int> report, CancellationToken cancel)
    {
        const int ReportEvery = 4096;
        var files = new List<ModKey>();
        var numbers = new Dictionary<ModKey, ushort>();
        var starts = new List<int>(Index.CountIn(plugin.Index) + 1);
        var targetFiles = new List<ushort>();
        var targetIds = new List<uint>();
        var unreadable = new HashSet<int>();
        foreach (var (entry, copy) in Index.In(plugin.Index))
        {
            if (starts.Count % ReportEvery == 0) report(starts.Count);
            cancel.ThrowIfCancellationRequested();
            var own = new HashSet<FormKey>();   // not one for all: clearing it takes as long as its biggest record did
            lock (reading) // per record, as in Search: a view waits for one record, not for the plugin
            {
                ThrowIfClosed();
                if (!AddLinks(entry.FormKey, copy, ids, own)) unreadable.Add(starts.Count);
            }
            starts.Add(targetIds.Count);
            foreach (var target in own)
            {
                if (!numbers.TryGetValue(target.ModKey, out var n))
                {
                    numbers[target.ModKey] = n = checked((ushort)files.Count);
                    files.Add(target.ModKey);
                }
                targetFiles.Add(n);
                targetIds.Add(target.ID);
            }
        }
        starts.Add(targetIds.Count);
        return new(files.ToArray(), starts.ToArray(), targetFiles.ToArray(), targetIds.ToArray(), unreadable);
    }

    /// <summary>Adds what the copy itself points at, by the same three readers as RecordRefs.Scan; false when they can't
    /// all be read.</summary>
    bool AddLinks(FormKey key, in RecordCopy copy, IdMap ids, HashSet<FormKey> to)
    {
        if (Read(key, copy, out _) is not { } rec) return false;
        try
        {
            foreach (var link in OwnLinks(rec, ids))
                if (link.FormKey != key) to.Add(link.FormKey);
            return true;
        }
        catch (Exception e) when (Fatal.Recoverable(e)) { return false; }
    }

    /// <summary>Not the links of the records under a cell, worldspace, quest or topic: those have copies of their own.</summary>
    static IEnumerable<IFormLinkGetter> OwnLinks(IMajorRecordGetter rec, IdMap ids) =>
        rec.EnumerateFormLinks(iterateNestedRecords: false).Concat(ScriptStructLinks.Of(rec)).Concat(PerkActivityLinks.Of(rec, ids)).Where(l => !l.IsNull);
}

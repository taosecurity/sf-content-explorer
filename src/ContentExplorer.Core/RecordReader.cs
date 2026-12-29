using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>Gets Mutagen's view of one plugin's copy of a record without reading the rest of the plugin: a record in its
/// type's own group is looked up there, a cell in its worldspace (or among the interior cells), and any other record in
/// the cell or quest it sits under.</summary>
sealed class RecordReader(LoadOrderSetup loadOrder)
{
    sealed class Children
    {
        public readonly Dictionary<FormKey, IMajorRecordGetter> Records = [];
        /// <summary>Why the reading stopped early, or null.</summary>
        public string? Stopped;
    }

    sealed class OpenPlugin(PluginInfo info)
    {
        /// <summary>The groups by record type, and why each type's group that can't be opened failed.</summary>
        public readonly Lazy<(Dictionary<string, IGroupGetter> Open, Dictionary<string, string> Failed)> Groups = new(() => GroupsOf(info.Mod));
        public readonly Lazy<Children> InteriorCells = new(() => Collect(info.Mod.Cells.Records.SelectMany(b => b.SubBlocks).SelectMany(b => b.Cells)));
        public readonly Dictionary<ulong, Children> WorldCells = [];
        // the last cell or quest asked for: its records are usually asked for one after another
        public (ulong Key, Children Children)? Last;
    }

    readonly OpenPlugin[] plugins = loadOrder.Plugins.Select(p => new OpenPlugin(p)).ToArray();
    readonly Lock gate = new();

    /// <summary>The reason for a record that opening left out: it doesn't say what is wrong with it.</summary>
    internal const string CantRead = "Mutagen can't read this record";

    /// <summary>The record types whose group in this plugin Mutagen can't open, with the reason.</summary>
    public IReadOnlyDictionary<string, string> FailedGroups(int plugin)
    {
        lock (gate) return plugins[plugin].Groups.Value.Failed;
    }

    /// <summary>The copy as Mutagen reads it, or null with the reason.</summary>
    public IMajorRecordGetter? Read(RecordIndex index, ulong key, in RecordCopy copy, out string? why)
    {
        lock (gate)
        {
            if (!ReadRepair.LeftOutOf(loadOrder.Plugins[copy.Plugin].Mod).Contains(index.ToFormKey(key))) return TryLook(index, key, copy, out why);
            why = CantRead;
            return null;
        }
    }

    IMajorRecordGetter? TryLook(RecordIndex index, ulong key, in RecordCopy copy, out string? why)
    {
        try
        {
            var found = Look(index, plugins[copy.Plugin], index.ToFormKey(key), copy, out why);
            if (found == null) why ??= "Mutagen doesn't list this record";
            return found;
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            why = Reason(e);
            return null;
        }
    }

    IMajorRecordGetter? Look(RecordIndex index, OpenPlugin plugin, FormKey key, in RecordCopy copy, out string? why)
    {
        why = null;
        Children among;
        if (copy.Parent is not { } parent)
        {
            if (copy.Type != "CELL")
            {
                var (open, failed) = plugin.Groups.Value;
                if (open.TryGetValue(copy.Type, out var group)) return group.ContainsKey(key) ? group[key] : null;
                why = failed.TryGetValue(copy.Type, out var reason) ? $"Mutagen can't read the plugin's {copy.Type} group ({reason})"
                    : $"Mutagen has no code for {SafeText.OneLine(copy.Type)} records";
                return null;
            }
            among = plugin.InteriorCells.Value;
        }
        else if (copy.Type == "CELL")
        {
            if (!plugin.WorldCells.TryGetValue(parent, out var cells))
            {
                if (ReadParent(index, parent, copy.Plugin, out why) is not IWorldspaceGetter world) return null;
                plugin.WorldCells[parent] = cells = Collect((world.TopCell is { } top ? new[] { top } : [])
                    .Concat(world.SubCells.SelectMany(b => b.Items).SelectMany(b => b.Items)));
            }
            among = cells;
        }
        else
        {
            if (plugin.Last is not { } last || last.Key != parent)
            {
                if (ReadParent(index, parent, copy.Plugin, out why) is not IMajorRecordGetterEnumerable holder) return null;
                plugin.Last = last = (parent, Collect(holder.EnumerateMajorRecords()));
            }
            among = last.Children;
        }
        if (among.Records.TryGetValue(key, out var found)) return found;
        why = among.Stopped;
        return null;
    }

    /// <summary>The record another sits under. One that Mutagen can't read is there too, with its EditorID only: ReadRepair
    /// keeps it so that the records under it can be read.</summary>
    IMajorRecordGetter? ReadParent(RecordIndex index, ulong parent, int plugin, out string? why)
    {
        foreach (var copy in index.Find(parent)?.Copies ?? [])
            if (copy.Plugin == plugin)
            {
                var found = TryLook(index, parent, copy, out why);
                if (found == null) why = $"the record it sits under ({index.ToFormKey(parent)}) can't be read: {why}";
                return found;
            }
        why = $"the plugin has no copy of the record it sits under ({index.ToFormKey(parent)})";
        return null;
    }

    static Children Collect(IEnumerable<IMajorRecordGetter> records)
    {
        var all = new Children();
        try { foreach (var r in records) all.Records.TryAdd(r.FormKey, r); }
        catch (Exception e) when (Fatal.Recoverable(e)) { all.Stopped = Reason(e); }
        return all;
    }

    internal static string Reason(Exception e) => $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}";

    /// <summary>Mutagen's groups by the record types they hold. One that can't be opened doesn't stop the others.</summary>
    internal static (Dictionary<string, IGroupGetter> Open, Dictionary<string, string> Failed) GroupsOf(IStarfieldModGetter mod)
    {
        var open = new Dictionary<string, IGroupGetter>();
        var failed = new Dictionary<string, string>();
        foreach (var p in typeof(IStarfieldModGetter).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!typeof(IGroupGetter).IsAssignableFrom(p.PropertyType)) continue;
            IEnumerable<string> types = p.Name switch
            {
                // the two groups whose Mutagen type is a family of types, with no record type of its own
                nameof(IStarfieldModGetter.GameSettings) => ["GMST"],
                nameof(IStarfieldModGetter.ObjectModifications) => ["OMOD"],
                _ => Checker.SigsOf(p.PropertyType.GetGenericArguments()[0]) ?? [],
            };
            try
            {
                var group = (IGroupGetter)p.GetValue(mod, BindingFlags.DoNotWrapExceptions, null, null, null)!;
                foreach (var type in types) open.TryAdd(type, group);
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                foreach (var type in types) failed.TryAdd(type, Reason(e));
            }
        }
        return (open, failed);
    }
}

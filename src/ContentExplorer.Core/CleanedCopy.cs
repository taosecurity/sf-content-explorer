using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>The copy of one open plugin that cleaning or another tool wrote. It has the plugin's file name, and a load order holds a name
/// once, so it stands beside the load order: read with the masters that are open already, and never a part of it.</summary>
sealed class CleanedCopy : IDisposable
{
    readonly PluginInfo info;
    readonly RecordReader reader;
    readonly RawReader raw;
    readonly RecordIndex index; // of the copy's records only

    /// <summary>The plugin's place in the load order.</summary>
    public int Plugin => info.Index;
    public PluginInfo Info => info;
    /// <summary>What stands after the plugin's name over the copy's column.</summary>
    public string Label { get; }

    public CleanedCopy(LoadOrderSetup loadOrder, int plugin, string file, string label, CancellationToken cancel)
    {
        Label = label;
        var original = loadOrder.Plugins[plugin];
        var styles = new LoadOrder<IModMasterStyledGetter>(loadOrder.Plugins.Where(p => p != original).Select(p => (IModMasterStyledGetter)p.Mod));
        // a localized plugin's text stays beside the original
        var mod = ReadRepair.Open(file, Clean.StreamParams(original.Path, new BinaryReadParameters { MasterFlagsLookup = styles }), out _);
        try
        {
            info = original with { Mod = mod, Masters = LoadOrderSetup.ModHeaderMasters(file), Path = file };
            var with = new LoadOrderSetup();
            with.Plugins.AddRange(loadOrder.Plugins.Select(p => p == original ? info : p));
            reader = new(with);
            raw = new(with);
            index = RecordIndex.Build(with, whole: false, [], reader, null, cancel, only: plugin);
        }
        catch
        {
            raw?.Dispose();
            mod.Dispose();
            throw;
        }
    }

    /// <summary>The copy's record, marked as Cleaned, or null when cleaning removed it.</summary>
    public RecordCopy? Find(FormKey key) => index.Find(key) is { } entry ? entry.Winner with { Cleaned = true } : null;

    public IMajorRecordGetter? Read(FormKey key, in RecordCopy copy, out string? why) => reader.Read(index, index.ToKey(key), copy, out why);

    public RawView Raw(in RecordCopy copy, IMajorRecordGetter? read, string? why) => raw.Read(copy, read, why);

    public void Dispose()
    {
        raw.Dispose();
        info.Mod.Dispose();
    }
}

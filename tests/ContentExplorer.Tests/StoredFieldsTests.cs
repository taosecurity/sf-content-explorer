using System.Reflection;
using System.Text;
using ContentExplorer.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Tests;

/// <summary>Whether a value is in the file, asked of every record class Mutagen has.</summary>
public sealed class StoredFieldsTests
{
    // What an empty record shows without a mark. In the group header, worked out by Mutagen, or never shown (PhaseLength):
    private static readonly string[] NotFields =
    [
        "BendableSpline.DNAMDataTypeState", "Climate.PhaseLength", "DialogTopic.Unknown", "MagicEffect.DATADataTypeState", "ProjectedDecal.DATADataTypeState",
        "Quest.QuestSubGroupTriggerSpecs", "Quest.Unknown", "Static.DNAMDataTypeState",
    ];
    // Fields that Mutagen keeps no trace of: their 0 can be a default.
    private static readonly string[] NoAnswer =
    [
        "Cell.NumTraversalFluffBytes", "LeveledItem.ChanceNone", "LeveledNpc.ChanceNone", "LeveledPackIn.ChanceNone",
        "LeveledSpaceCell.ChanceNone", "Package.DataInputVersion", "PlacedObject.NumTraversalFluffBytes",
        "Weather.CloudTextures", "Weather.Clouds",
    ];

    [Fact]
    public void No_value_of_an_empty_record_passes_for_a_stored_one()
    {
        using var order = new SessionTests.Order();
        var meta = ParsingMeta.Factory(new BinaryReadParameters { MasterFlagsLookup = new LoadOrder<IModMasterStyledGetter>() },
            GameRelease.Starfield, new ModPath(ModKey.FromFileName("SeBase.esm"), order.PluginFile("SeBase.esm")));
        var (classes, marked) = (0, 0);
        List<string> unmarked = [], held = [], unreadable = [], failed = [];
        foreach (var type in typeof(StarfieldMod).Assembly.GetTypes()
                     .Where(t => t.Name.EndsWith("BinaryOverlay") && !t.IsAbstract && typeof(IMajorRecordGetter).IsAssignableFrom(t)))
        {
            var name = type.Name.Replace("BinaryOverlay", "");
            var factory = type.GetMethods(BindingFlags.Static | BindingFlags.Public)
                .Single(m => m.Name == name + "Factory" && m.GetParameters()[0].ParameterType == typeof(ReadOnlyMemorySlice<byte>));
            var package = System.Activator.CreateInstance(factory.GetParameters()[1].ParameterType,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { meta }, null);
            object record;
            try { record = factory.Invoke(null, [new ReadOnlyMemorySlice<byte>(Empty(type)), package, default(TypedParseParams)])!; }
            catch (TargetInvocationException) { failed.Add(name); continue; }
            classes++;
            foreach (var field in FieldCompare.Fields(type).Where(p => p.Name is not ("MajorRecordFlagsRaw" or "IsDeleted")))
            {
                var holds = StoredFields.Holds(record, field);
                if (holds == true) held.Add($"{name}.{field.Name}");
                try
                {
                    FindTree.LeafText(field.GetValue(record), null, out var leftOut);
                    if (leftOut) continue;
                    if (holds == false) marked++;
                    else unmarked.Add($"{name}.{field.Name}");
                }
                catch (TargetInvocationException)
                {
                    if (holds != false) unreadable.Add($"{name}.{field.Name}"); // the view says "(unreadable: ...)", not a value
                }
            }
        }
        Assert.Empty(held);
        Assert.Equal(NotFields.Concat(NoAnswer).Order(StringComparer.Ordinal), unmarked.Order(StringComparer.Ordinal));
        Assert.All(unreadable, f => Assert.Matches(@"Modification\.|^ColorRecord\.|^Note\.Data$", f));
        Assert.Equal(["AimOpticalSightMarker", "Projectile"], failed.Order(StringComparer.Ordinal)); // Mutagen can't read these when empty
        Assert.True(classes >= 200 && marked >= 850, $"{classes} classes, {marked} marked values");
    }

    /// <summary>Public members of Mutagen's reading classes that the record's definition doesn't have. A new Mutagen version
    /// that adds or drops one fails here.</summary>
    [Fact]
    public void Members_that_are_no_fields_of_the_record_are_known()
    {
        var types = typeof(StarfieldMod).Assembly.GetTypes().Where(t => t.Name.EndsWith("BinaryOverlay") && !t.IsAbstract).ToList();
        var records = types.Where(t => typeof(IMajorRecordGetter).IsAssignableFrom(t)).ToList();
        var known = new Dictionary<string, string[]>
        {
            ["Climate"] = ["PhaseLength"], ["Quest"] = ["QuestSubGroupTriggerSpecs"], ["Weather"] = ["CloudTextures"],
        };
        Assert.Equal(known.SelectMany(k => k.Value.Select(f => $"{k.Key}.{f}")).Order(StringComparer.Ordinal),
            records.SelectMany(t => FieldCompare.Fields(t).Where(p => !RecordTrees.IsField(t, p.Name)).Select(p => $"{t.Name.Replace("BinaryOverlay", "")}.{p.Name}")).Order(StringComparer.Ordinal));
        // inside a record's fields these are left as they are: none of the 15 waters and 502 perks of Starfield.esm shows one
        Assert.Equal(["PerkScriptFragments.FileName", "WaterNoiseProperties.AmplitudeScale", "WaterNoiseProperties.NoiseFalloff", "WaterNoiseProperties.UvScale"], types.Except(records).Where(t => !typeof(IModGetter).IsAssignableFrom(t))
            .SelectMany(t => FieldCompare.NestedProperties(t).Where(p => !t.GetInterfaces().Any(i => i.GetProperty(p.Name) != null)).Select(p => $"{t.Name.Replace("BinaryOverlay", "")}.{p.Name}")).Order(StringComparer.Ordinal));
    }

    private static byte[] Empty(Type overlay)
    {
        var type = (Checker.SigsOf(overlay.Assembly.GetType(overlay.FullName!.Replace("BinaryOverlay", ""))!) ?? []).FirstOrDefault("NONE");
        return [.. Encoding.ASCII.GetBytes(type), .. new byte[8], .. BitConverter.GetBytes(0x800u), .. new byte[4], .. BitConverter.GetBytes((ushort)555), 0, 0];
    }
}

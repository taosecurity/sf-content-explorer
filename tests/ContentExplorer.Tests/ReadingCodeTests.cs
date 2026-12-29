using BuildKit;
using ContentExplorer.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;

namespace ContentExplorer.Tests;

/// <summary>What sf-mod-check's reading code gives under another name than Mutagen's, takes from two copies, sets aside or
/// leaves out: the app shows it, or says that it doesn't.</summary>
public sealed class ReadingCodeTests
{
    private static string[] Texts(FieldRow row) => row.Cells.Select(c => string.Concat(c.Select(p => p.Text))).ToArray();

    private static string Export(ContentSession session, FormKey key, ExportFormat format)
    {
        var to = new StringWriter();
        RecordExport.Write(session, [session.Index.Find(key)!.Value.Row], format, "", to);
        return to.ToString();
    }

    /// <summary>A field of the record that sf-mod-check gives another name than Mutagen does.</summary>
    [Fact]
    public void A_renamed_field_is_in_the_view_the_grid_the_search_and_the_exports()
    {
        using var order = new SessionTests.Order();
        Condition If(float value) => new ConditionFloat { Data = new GetRandomPercentConditionData(), ComparisonValue = value };
        var key = CompareTests.Copies(order, b =>
        {
            var quest = b.Quests.AddNew("Co_Quest");
            quest.UnusedConditions = [If(41)];
            return quest;
        }, m => m.Quests, (_, copy) => copy.UnusedConditions!.Add(If(42)));
        using var session = order.Open();

        Assert.Equal(2, session.View(key)!.Rows.Single(r => r.Name == "StoryManagerConditions").Children.Count);
        var row = session.Compare(key)!.Rows.Single(r => r.Name == "StoryManagerConditions");
        Assert.Equal([CellState.None, CellState.Changed], row.States);
        Assert.Equal([CellState.None, CellState.Added], row.Children[1].States);
        var hits = new List<SearchHit>();
        session.Search("GetRandomPercent", b => hits.AddRange(b.Hits));
        Assert.Contains("StoryManagerConditions[0]", Assert.Single(hits).Found);
        Assert.Contains("    StoryManagerConditions: (2 entries)", Export(session, key, ExportFormat.Text));
        var json = System.Text.Json.Nodes.JsonNode.Parse(Export(session, key, ExportFormat.Json))!["matches"]![0]!;
        Assert.All(["fields", "entries", "tree"], part => Assert.NotNull(json[part]!["StoryManagerConditions"]));
    }

    /// <summary>CoBase.esm has a quest with a script and a value for it, and Co1.esm a partial copy that adds a second
    /// script, sets another value for the first, which the game doesn't use, and gives a value that no whole copy sets.</summary>
    /// <param name="later">the values of the first script in a whole copy after them, Co2.esm, or none</param>
    private static FormKey PartialQuest(SessionTests.Order order, params (string Name, int Value)[] later) => CompareTests.Copies(order, b =>
    {
        var quest = b.Quests.AddNew("Co_Quest");
        quest.VirtualMachineAdapter = new() { Scripts = [Script("Co_First", ("Count", 10))] };
        return quest;
    }, m => m.Quests, new Action<StarfieldMod, Quest>[]
    {
        (_, copy) =>
        {
            copy.MajorRecordFlagsRaw = 0x4000;
            copy.VirtualMachineAdapter = new() { Scripts = [Script("Co_First", ("Count", 20)), Script("Co_Second", ("Other", 30))] };
        },
        (_, copy) => copy.VirtualMachineAdapter = new() { Scripts = [Script("Co_First", later), Script("Co_Second")] },
    }[..(later.Length > 0 ? 2 : 1)]);

    private static ScriptEntry Script(string name, params (string Name, int Value)[] values) =>
        new() { Name = name, Properties = [.. values.Select(v => new ScriptIntProperty { Name = v.Name, Data = v.Value })] };

    /// <summary>The scripts of a partial quest come from its own copy, and their values from the last whole one.</summary>
    [Fact]
    public void The_script_data_of_a_partial_quest_is_shown_and_compared()
    {
        using var order = new SessionTests.Order();
        var key = PartialQuest(order);
        using var session = order.Open();
        static FieldRow Scripts(IReadOnlyList<FieldRow> rows) => rows.Single(r => r.Name == "VirtualMachineAdapter").Children.Single(r => r.Name == "Scripts");
        static FieldRow Values(FieldRow script) => script.Children.Single(r => r.Name == "Properties");

        var scripts = Scripts(session.View(key)!.Rows);
        Assert.Equal(["Co_First", "Co_Second"], scripts.Children.Select(s => Texts(s.Children.Single(r => r.Name == "Name"))[0].Trim('"')));
        Assert.Equal(["10"], Texts(Values(scripts.Children[0]).Children[0].Children.Single(r => r.Name == "Data")));

        // what is the same in both copies isn't marked
        scripts = Scripts(session.Compare(key)!.Rows);
        Assert.Equal([CellState.None, CellState.Same], scripts.Children[0].States);
        Assert.Equal([CellState.None, CellState.Added], scripts.Children[1].States);
        Assert.DoesNotContain("unreadable", Export(session, key, ExportFormat.Text));
        var hits = new List<SearchHit>();
        session.Search("Co_Second", b => hits.AddRange(b.Hits));
        Assert.Equal(key, session.Index[Assert.Single(hits).Row].FormKey);
    }

    /// <summary>sf-mod-check gives the script data of a partial quest as another class than a whole copy's, when the partial
    /// copy sets a value that the game doesn't use.</summary>
    [Fact]
    public void The_lists_a_partial_quest_leaves_alone_are_the_same_in_the_grid()
    {
        using var order = new SessionTests.Order();
        var key = CompareTests.Copies(order, b =>
        {
            var quest = b.Quests.AddNew("Co_Quest");
            quest.VirtualMachineAdapter = new()
            {
                Script = Script("Co_Fragments", ("Count", 10)),
                Fragments = [new() { Stage = 10, ScriptName = "Co_Fragments", FragmentName = "Fragment_1" }, new() { Stage = 20, ScriptName = "Co_Fragments", FragmentName = "Fragment_2" }],
                Aliases = [new() { Property = new() { Name = "Co_Alias" }, Scripts = [Script("Co_OnAlias", ("Count", 1))] }],
                Scripts = [Script("Co_First", ("Count", 10)), Script("Co_Second", ("Count", 20))],
            };
            return quest;
        }, m => m.Quests, (_, copy) =>
        {
            copy.MajorRecordFlagsRaw = 0x4000;
            copy.VirtualMachineAdapter!.Script!.Properties.Add(new ScriptIntProperty { Name = "Other", Data = 30 });
            copy.VirtualMachineAdapter.Scripts[0] = Script("Co_First", ("Count", 99)); // the game stays with 10
        });
        using var session = order.Open();
        var data = session.Compare(key)!.Rows.Single(r => r.Name == "VirtualMachineAdapter");
        CellState State(string name) => data.Children.Single(r => r.Name == name).States[1];
        Assert.Equal(CellState.Changed, data.States[1]);
        Assert.Equal(CellState.Changed, State("Script"));
        Assert.Equal((CellState.Same, CellState.Same, CellState.Same), (State("Fragments"), State("Aliases"), State("Scripts")));
    }

    /// <summary>Three fields that Mutagen reads from the wrong place, and sf-mod-check from the right one. The max rank and
    /// the offset are the two bytes that Mutagen calls Unknown2.</summary>
    [Fact]
    public void An_object_mod_shows_its_class_name_max_rank_and_level_tier_scaled_offset()
    {
        using var order = new SessionTests.Order();
        var key = CompareTests.Copies(order, b =>
        {
            var sight = new WeaponModification(b) { EditorID = "Co_Sight", Unknown2 = 0x0503 };
            b.ObjectModifications.Add(sight);
            return (AObjectModification)sight;
        }, m => m.ObjectModifications, (_, copy) => copy.Unknown2 = 0x0504);
        using var session = order.Open();
        string? Shown(string name) => Texts(session.View(key)!.Rows.Single(r => r.Name == name)).Single();
        Assert.Equal(("\"TESObjectWEAP_InstanceData\"", "4", "5"), (Shown("DataName"), Shown("MaxRank"), Shown("LevelTierScaledOffset")));
        var view = session.Compare(key)!;
        Assert.Equal([CellState.None, CellState.Changed], view.Rows.Single(r => r.Name == "MaxRank").States);
        Assert.Equal([CellState.None, CellState.Same], view.Rows.Single(r => r.Name == "LevelTierScaledOffset").States);
        Assert.Contains("    MaxRank: 4", Export(session, key, ExportFormat.Text));
    }

    /// <summary>In a location's enable points, the name Ref is one field in Mutagen and another one in the tree.</summary>
    [Fact]
    public void A_renamed_nested_field_is_compared_with_itself()
    {
        using var order = new SessionTests.Order();
        LocationCellEnablePoint Point(FormKey reference, FormKey parent)
        {
            var point = new LocationCellEnablePoint();
            point.Actor.SetTo(reference);
            point.Ref.SetTo(parent);
            return point;
        }
        var key = CompareTests.Copies(order, b =>
        {
            var place = b.Locations.AddNew("Co_Place");
            place.AddedEnablePointReferences = [Point(order.InsideRef, order.InsideRef)];
            return place;
        }, m => m.Locations, (_, copy) => copy.AddedEnablePointReferences = [Point(order.InsideRef, order.OutsideRef)]);
        using var session = order.Open();
        var point = Assert.Single(session.Compare(key)!.Rows.Single(r => r.Name == "AddedEnablePointReferences").Children);
        FieldRow Under(string name) => point.Children.Single(r => r.Name == name);
        Assert.Equal([CellState.None, CellState.Same], Under("Ref").States);
        Assert.Equal([CellState.None, CellState.Changed], Under("EnableParent").States);
        Assert.Equal([$"[{order.InsideRef}]", $"[{order.OutsideRef}]"], Texts(Under("EnableParent")));
    }

    /// <summary>The value the author set is in no field, so the window and the exports name it.</summary>
    [Fact]
    public void A_script_value_the_game_does_not_use_is_named()
    {
        using var order = new SessionTests.Order();
        var key = PartialQuest(order);
        using var session = order.Open();
        const string Why = " isn't shown, because the game doesn't use this script property value of a partial form; ";
        string[] lines =
        [
            $"Co1.esm: Co_First.Count = 20{Why}the game has 10 from CoBase.esm",
            $"Co1.esm: Co_Second.Other = 30{Why}no full copy sets it, so the script's own default stays",
        ];
        Assert.Equal(lines, session.View(key)!.Problems);
        Assert.Equal(lines, session.Compare(key)!.Problems);
        var text = Export(session, key, ExportFormat.Text);
        Assert.Contains("  not used by the game: Co_First.Count = 20, a script property value of the partial form in Co1.esm; the game has 10 from CoBase.esm, and the export shows that", text);
        Assert.Contains("  not used by the game: Co_Second.Other = 30, ", text);
        Assert.Contains("\"unusedScriptProperties\"", Export(session, key, ExportFormat.Json));
    }

    /// <summary>The partial copy has a column of its own under the whole copy that wins, and its column shows 10, the value the
    /// game has without the later copy.</summary>
    [Theory]
    [InlineData(40, "Co1.esm: Co_First.Count = 20 isn't shown, because the game doesn't use this script property value of a partial form; the game has 40 from Co2.esm")]
    [InlineData(20, "Co1.esm: Co_First.Count = 20 isn't shown in its column, because the game doesn't use this script property value of a partial form; Co2.esm's later full copy has the same")]
    public void The_grid_names_a_script_value_the_game_does_not_use_when_a_later_whole_copy_wins(int later, string line)
    {
        using var order = new SessionTests.Order();
        var key = PartialQuest(order, ("Count", later));
        using var session = order.Open();
        var problems = session.Compare(key)!.Problems;
        Assert.Contains(line, problems);
        Assert.Contains("Co1.esm: Co_Second.Other = 30 isn't shown, because the game doesn't use this script property value of a partial form; no full copy sets it, so the script's own default stays", problems);
        Assert.Equal(2, problems.Count);
        Assert.Empty(session.View(key)!.Problems); // the record as the game uses it has nothing of the partial copy
    }

    /// <summary>find cuts these, and then names its own option that shows them whole, which the app doesn't have.</summary>
    [Fact]
    public void The_JSON_cuts_no_field_and_names_no_option_of_find()
    {
        using var order = new SessionTests.Order();
        var list = CompareTests.Copies(order, b =>
        {
            var all = b.FormLists.AddNew("Co_List");
            for (int i = 0; i < 2100; i++) all.Items.Add(order.Misc.ToLink<IStarfieldMajorRecordGetter>());
            return all;
        }, m => m.FormLists);
        using var session = order.Open();
        var json = System.Text.Json.Nodes.JsonNode.Parse(Export(session, list, ExportFormat.Json))!;
        Assert.Equal(2100, json["matches"]![0]!["entries"]!["Items"]!.AsArray().Count);
        Assert.Equal("complete", (string?)json["result"]);
        // nor when the tree itself is cut, which the problems say
        var was = FindTree.MaxNodes;
        try
        {
            FindTree.MaxNodes = 100;
            var cut = Export(session, list, ExportFormat.Json);
            Assert.Contains("of its values are left out", cut);
            Assert.DoesNotContain("--max", cut);
        }
        finally { FindTree.MaxNodes = was; }
    }

    /// <summary>CoBase.esm has a ship with two components, one of a kind that Mutagen doesn't know, and Co1.esm a copy.</summary>
    /// <param name="flags">of the copy, which has the component too when it is there</param>
    private static FormKey Ship(SessionTests.Order order, bool inCopy, int flags = 0, string component = "BejMadeUp_Component")
    {
        var key = CompareTests.Copies(order, b =>
        {
            var ship = b.GenericBaseForms.AddNew("Co_Ship");
            ship.Components.Add(new FullNameComponent { Name = "Made-up ship" });
            return ship;
        }, m => m.GenericBaseForms, (_, copy) => copy.MajorRecordFlagsRaw = flags);
        foreach (var plugin in inCopy ? new[] { "CoBase.esm", "Co1.esm" } : ["CoBase.esm"])
            order.Change(plugin, "Co_Ship", fields =>
            {
                var all = fields.ToList();
                var at = all.FindLastIndex(f => f.Type == "BFCE") + 1;
                Assert.True(at > 0, "the ship has a component");
                all.InsertRange(at, [("BFCB", [.. System.Text.Encoding.ASCII.GetBytes(component), 0]), ("BFCE", [])]);
                return all;
            });
        return key;
    }

    /// <summary>The record is read without the component, so the window says that it isn't whole.</summary>
    [Fact]
    public void A_component_Mutagen_does_not_know_is_named_in_the_view_the_grid_and_the_search()
    {
        using var order = new SessionTests.Order();
        var key = Ship(order, inCopy: true);
        using var session = order.Open();
        Assert.Equal(["The component BejMadeUp_Component in Co1.esm isn't shown, because Mutagen doesn't know it. The Raw tab has its data"], session.View(key)!.Problems);
        Assert.Equal(["The component BejMadeUp_Component in CoBase.esm, Co1.esm isn't shown or compared, because Mutagen doesn't know it. The Raw tab has its data"], session.Compare(key)!.Problems);
        var missed = new List<string>();
        session.Search("no such text", b => missed.AddRange(b.NotSearched));
        Assert.EndsWith("Co_Ship: the component BejMadeUp_Component in Co1.esm isn't searched, because Mutagen doesn't know it", Assert.Single(missed));
    }

    /// <summary>A ship from the ship builder has this component. It holds nothing, so the record is whole without it.</summary>
    [Fact]
    public void An_empty_mark_that_Mutagen_does_not_know_leaves_the_record_whole()
    {
        using var order = new SessionTests.Order();
        var key = Ship(order, inCopy: true, component: "BGSCustomShipForm");
        using var session = order.Open();
        Assert.Empty(session.View(key)!.Problems);
        Assert.Empty(session.Compare(key)!.Problems);
        var missed = new List<string>();
        session.Search("no such text", b => missed.AddRange(b.NotSearched));
        Assert.Empty(missed);
        Assert.Contains("\"complete\"", Export(session, key, ExportFormat.Json));
        // the export names it, as find does
        Assert.Contains("not read: the component BGSCustomShipForm in ", Export(session, key, ExportFormat.Text));
    }

    /// <summary>A whole copy without the component is the record as the game uses it. A partial copy leaves the earlier one in use.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0x4000, 1)]
    public void A_component_only_an_earlier_copy_has_counts_when_the_game_uses_that_copy(int flags, int problems)
    {
        using var order = new SessionTests.Order();
        var key = Ship(order, inCopy: false, flags);
        using var session = order.Open();
        Assert.Equal(problems, session.View(key)!.Problems.Count);
        Assert.Contains(problems == 0 ? "\"complete\"" : "\"incomplete\"", Export(session, key, ExportFormat.Json));
        Assert.Contains("in CoBase.esm isn't shown or compared", Assert.Single(session.Compare(key)!.Problems));
    }

    [Fact]
    public void The_upper_flags_of_a_projectile_are_shown()
    {
        using var order = new SessionTests.Order();
        var key = CompareTests.Copies(order, b =>
        {
            var shot = b.Projectiles.AddNew("Co_Shot");
            shot.Type = Projectile.TypeEnum.Beam;
            return shot;
        }, m => m.Projectiles);
        using var session = order.Open();
        Assert.Equal([((int)Projectile.TypeEnum.Beam).ToString()], Texts(session.View(key)!.Rows.Single(r => r.Name == "UpperFlags")));
        Assert.Contains("    UpperFlags: 4", Export(session, key, ExportFormat.Text));
    }
}

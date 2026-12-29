using System.Text;
using BuildKit;
using ContentExplorer.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Tests;

/// <summary>Opening a load order and its record index, on made-up plugins.</summary>
public class SessionTests
{
    /// <summary>In load order: SeBase.esm (full: a named misc item with a keyword, a quest with a topic, a response and
    /// a scene, an interior cell and a worldspace, each cell with a reference, a game setting and a named weapon mod,
    /// whose Mutagen types are families of types), SeMedium.esm (medium), SeLight.esm
    /// (light), SePatch.esm (full), whose copy of the misc item is a partial form with a new value only.</summary>
    internal sealed class Order : Sandbox
    {
        public string Data => Path.Combine(Dir, "Data");
        public string PluginsTxt => Path.Combine(Dir, "Plugins.txt");
        public string PluginFile(string name) => Path.Combine(Data, name);
        public FormKey Setting, WeaponMod, Misc, Quest, Topic, Response, Scene, Inside, InsideRef, World, Outside, OutsideRef, Persistent, Medium, Light;

        static readonly WriteOptions Write = new() { GapCheck = false, FixEffects = false };

        public Order()
        {
            Directory.CreateDirectory(Data);
            var b = Plugin.New("SeBase.esm", PluginStyle.Full, "test", "made-up base");
            var keyword = b.Keywords.AddNew("Se_Keyword");
            var misc = b.MiscItems.AddNew("Se_Misc");
            misc.Name = "Made-up part";
            misc.Value = 25;
            misc.Keywords = [keyword.ToLink<IKeywordGetter>()];
            Misc = misc.FormKey;

            var quest = b.Quests.AddNew("Se_Quest");
            quest.Name = "Made-up quest";
            var topic = new DialogTopic(b) { EditorID = "Se_Topic", Name = "Made-up topic" };
            var response = new DialogResponses(b);
            topic.Responses.Add(response);
            var scene = new Scene(b) { EditorID = "Se_Scene" };
            quest.DialogTopics.Add(topic);
            quest.Scenes.Add(scene);
            (Quest, Topic, Response, Scene) = (quest.FormKey, topic.FormKey, response.FormKey, scene.FormKey);

            PlacedObject Ref() => new(b) { Base = misc.ToNullableLink<IPlaceableObjectGetter>() };
            var inside = new Cell(b) { EditorID = "Se_Inside", Name = "Made-up room" };
            var insideRef = Ref();
            inside.Temporary.Add(insideRef);
            b.Cells.Records.Add(new CellBlock
            {
                BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
                SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [inside] }],
            });
            var world = b.Worldspaces.AddNew("Se_World");
            var persistent = new Cell(b) { EditorID = "Se_Persistent" };
            world.TopCell = persistent;
            var outside = new Cell(b) { EditorID = "Se_Outside" };
            var outsideRef = Ref();
            outside.Temporary.Add(outsideRef);
            world.SubCells.Add(new WorldspaceBlock
            {
                GroupType = GroupTypeEnum.ExteriorCellBlock,
                Items = [new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = [outside] }],
            });
            (Inside, InsideRef, World, Persistent) = (inside.FormKey, insideRef.FormKey, world.FormKey, persistent.FormKey);
            (Outside, OutsideRef) = (outside.FormKey, outsideRef.FormKey);
            var setting = new GameSettingFloat(b) { EditorID = "fSeSetting", Data = 1.5f };
            b.GameSettings.Add(setting);
            var weaponMod = new WeaponModification(b) { EditorID = "Se_WeaponMod", Name = "Made-up sight" };
            b.ObjectModifications.Add(weaponMod);
            (Setting, WeaponMod) = (setting.FormKey, weaponMod.FormKey);
            Save(b);

            var medium = Plugin.New("SeMedium.esm", PluginStyle.Medium, "test", "made-up medium plugin");
            Medium = medium.MiscItems.AddNew("Se_MediumMisc").FormKey;
            Save(medium);
            var light = Plugin.New("SeLight.esm", PluginStyle.Light, "test", "made-up light plugin");
            Light = light.MiscItems.AddNew("Se_LightMisc").FormKey;
            Save(light);

            var patch = Plugin.New("SePatch.esm", PluginStyle.Full, "test", "made-up patch");
            patch.MiscItems.Add(new MiscItem(Misc, StarfieldRelease.Starfield) { Value = 40, MajorRecordFlagsRaw = 0x4000 });
            patch.MiscItems.Add(new MiscItem(Light, StarfieldRelease.Starfield) { EditorID = "Se_LightRenamed", Value = 3 });
            patch.MiscItems.Add(new MiscItem(Medium, StarfieldRelease.Starfield) { EditorID = "Se_MediumRenamed", Value = 3 });
            Save(patch);
            Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SePatch.esm");
        }

        public void Save(StarfieldMod mod)
        {
            using var g = new GameData(Data);
            foreach (var f in Directory.EnumerateFiles(Data, "*.esm").Order()) g.Open(Path.GetFileName(f));
            PluginWriter.Write(mod, Data, g, Write);
        }

        public void Activate(params string[] names) => File.WriteAllLines(PluginsTxt, names.Select(n => "*" + n));

        /// <summary>Changes the fields of the one record in a plugin whose data holds this text, and adds header flags.</summary>
        public void Change(string plugin, string text, Func<List<(string Type, byte[] Data)>, IEnumerable<(string Type, byte[] Data)>> fields, uint addFlags = 0) =>
            ChangeBody(plugin, text, body => PluginEdit.PackFields(fields(Subrecords.Parse(body, out _))), addFlags);

        public void ChangeBody(string plugin, string text, Func<byte[], byte[]> body, uint addFlags = 0)
        {
            var file = PluginFile(plugin);
            var bytes = File.ReadAllBytes(file);
            var found = PluginEdit.Layout(bytes).Records.Single(r => Encoding.UTF8.GetString(PluginEdit.Body(bytes, r)).Contains(text));
            var header = bytes[..(24 + BitConverter.ToInt32(bytes, 4))];
            File.WriteAllBytes(file, PluginEdit.Rewrite(bytes, header, (rec, _) => rec.Offset != found.Offset ? null
                : new PluginEdit.RecordChange(rec.FormId, body) { Flags = rec.Flags | addFlags }));
        }

        /// <summary>Makes a plugin a translated one, whose file has a number in place of each text of the record that holds
        /// this text. It gets no Strings files.</summary>
        public void Localize(string plugin, string text, int number)
        {
            Change(plugin, text, fields => fields.Select(f => f.Type is "FULL" or "DESC" or "ITXT" ? (f.Type, BitConverter.GetBytes(number)) : f));
            var bytes = File.ReadAllBytes(PluginFile(plugin));
            bytes[8] |= (byte)Flags.Localized;
            File.WriteAllBytes(PluginFile(plugin), bytes);
        }

        public ContentSession Open(IProgress<IndexProgress>? progress = null, CancellationToken cancel = default) =>
            ContentSession.Open(new() { DataDir = Data, PluginsTxt = PluginsTxt }, progress, cancel);
    }

    [Fact]
    public void Every_record_is_listed_with_its_game_FormID_and_plugins()
    {
        using var order = new Order();
        using var session = order.Open();
        Assert.Empty(session.Problems);
        Assert.Equal(["SeBase.esm", "SeMedium.esm", "SeLight.esm", "SePatch.esm"], session.Plugins);

        var medium = session.Index.Find(order.Medium)!.Value;
        var light = session.Index.Find(order.Light)!.Value;
        var misc = session.Index.Find(order.Misc)!.Value;
        Assert.Equal($"00{order.Misc.ID:X6}", misc.FormId);
        Assert.Equal($"FD00{order.Medium.ID:X4}", medium.FormId);
        Assert.Equal($"FE000{order.Light.ID:X3}", light.FormId);
        Assert.Equal([0, 3], misc.Copies.Select(c => c.Plugin));
        Assert.Equal([1, 3], medium.Copies.Select(c => c.Plugin));
        Assert.Equal([2, 3], light.Copies.Select(c => c.Plugin));
        Assert.Equal("Se_LightRenamed", light.EditorId);
        Assert.Equal("Se_MediumRenamed", medium.EditorId);
        Assert.Equal(order.Light, session.Index.FindEditorId("se_lightrenamed").Single().FormKey);
        Assert.Empty(session.Index.FindEditorId("Se_LightMisc"));

        // the FormIDs shown lead back to their records by sf-mod-check's own console rule
        for (int row = 0; row < session.Index.Count; row++)
        {
            var entry = session.Index[row];
            Assert.Equal(entry.FormKey, session.Index.FindGameFormId(Convert.ToUInt32(entry.FormId, 16), out _)!.Value.FormKey);
        }
        Assert.Null(session.Index.FindGameFormId(0xFE005800, out var why));
        Assert.Contains("light plugins", why);
        Assert.Null(session.Index.FindGameFormId(0x00FFFFFF, out why));
        Assert.Equal("SeBase.esm has no record FFFFFF", why);
        Assert.Null(session.Index.Find(FormKey.Factory("000800:Other.esm")));
    }

    /// <summary>What the index lists is what a full read of each plugin gives, record by record: the count, EditorID,
    /// name and flags. One record at a time gives the same record as the full read (cells, references, topics too).</summary>
    [Fact]
    public void The_index_matches_a_full_read_of_every_plugin()
    {
        using var order = new Order();
        using var session = order.Open();
        var loadOrder = LoadOrderSetup.Build(order.Data, order.PluginsTxt);
        try
        {
            foreach (var p in loadOrder.Plugins)
            {
                var all = p.Mod.EnumerateMajorRecords().ToList();
                Assert.Equal(all.Count, session.Index.CountIn(p.Index));
                foreach (var rec in all)
                {
                    var copy = session.Index.Find(rec.FormKey)!.Value.Copies.Single(c => c.Plugin == p.Index);
                    Assert.Equal(rec.EditorID, copy.EditorId);
                    Assert.Equal(FindCommand.NameOf(rec), copy.Name);
                    Assert.Equal((uint)rec.MajorRecordFlagsRaw, copy.Flags);
                    var one = session.Read(rec.FormKey, copy, out var why);
                    Assert.Null(why);
                    Assert.Equal((rec.GetType(), rec.FormKey), (one!.GetType(), one.FormKey));
                }
            }
        }
        finally { foreach (var p in loadOrder.Plugins) p.Mod.Dispose(); }

        foreach (var (key, type) in new[]
        {
            (order.Setting, "GMST"), (order.WeaponMod, "OMOD"), (order.Quest, "QUST"), (order.Topic, "DIAL"), (order.Response, "INFO"), (order.Scene, "SCEN"), (order.World, "WRLD"),
            (order.Inside, "CELL"), (order.Persistent, "CELL"), (order.Outside, "CELL"), (order.InsideRef, "REFR"), (order.OutsideRef, "REFR"),
        })
            Assert.Equal(type, session.Index.Find(key)!.Value.Type);
        Assert.Equal("Made-up sight", session.Index.Find(order.WeaponMod)!.Value.Name);
        Assert.Equal("Made-up room", session.Index.Find(order.Inside)!.Value.Name);
        Assert.Equal("Made-up topic", session.Index.Find(order.Topic)!.Value.Name);
    }

    /// <summary>Rule T2: a partial winning copy keeps the earlier EditorID, name and fields, and the index shows the
    /// flags the tree hides.</summary>
    [Fact]
    public void A_partial_winner_keeps_what_it_leaves_out()
    {
        using var order = new Order();
        using var session = order.Open();
        var misc = session.Index.Find(order.Misc)!.Value;
        Assert.True(misc.Winner.IsPartial);
        Assert.Null(misc.Winner.EditorId);
        Assert.Null(misc.Winner.Name);
        Assert.Equal("Se_Misc", misc.EditorId);
        Assert.Equal("Made-up part", misc.Name);

        var unread = new List<string>();
        var copies = session.ReadCopies(misc, unread);
        Assert.Equal(FindCommand.GameEditorId(copies), misc.EditorId);
        Assert.Equal(FindCommand.GameName(copies), misc.Name);
        var tree = session.Tree(order.Misc, unread, out _)!.ToJsonString();
        Assert.Empty(unread);
        Assert.Contains("Se_Keyword", tree);
        Assert.Contains("40", tree);
        Assert.DoesNotContain("25", tree);

        // a full winning copy without a name has none
        Assert.False(session.Index.Find(order.Light)!.Value.Winner.IsPartial);
        Assert.Null(session.Index.Find(order.Light)!.Value.Name);
    }

    [Fact]
    public void A_plugin_with_a_missing_master_is_left_out_and_named()
    {
        using var order = new Order();
        File.Delete(order.PluginFile("SeLight.esm"));   // a master of SePatch.esm
        using (var session = order.Open())
        {
            Assert.Equal(["SeBase.esm", "SeMedium.esm"], session.Plugins);
            Assert.Contains(session.Problems, p => p.Contains("SePatch.esm") && p.Contains("SeLight.esm"));
            Assert.Equal("Se_Misc", session.Index.Find(order.Misc)!.Value.EditorId);
        }
        var alone = Assert.Throws<SessionException>(() =>
            ContentSession.Open(new() { DataDir = order.Data, Plugins = [order.PluginFile("SePatch.esm")] }));
        Assert.Contains("SeLight.esm", alone.Message);
    }

    [Fact]
    public void Chosen_plugins_open_with_their_masters_only()
    {
        using var order = new Order();
        using (var one = ContentSession.Open(new() { DataDir = order.Data, Plugins = [order.PluginFile("SeLight.esm")] }))
        {
            Assert.Equal(["SeLight.esm"], one.Plugins);
            Assert.Equal(1, one.Index.Count);
        }
        using (var patch = ContentSession.Open(new() { DataDir = order.Data, Plugins = [order.PluginFile("SePatch.esm")] }))
        {
            Assert.Equal(["SeBase.esm", "SeLight.esm", "SeMedium.esm", "SePatch.esm"], patch.Plugins.Order());
            // the game numbers them by the whole load order, which isn't open
            Assert.Null(patch.Index.Find(order.Light)!.Value.FormId);
            Assert.Null(patch.Index.FindGameFormId(0xFE000000 | order.Light.ID, out var why));
            Assert.Contains("whole load order", why);
        }

        // two plugins, their masters in another folder
        var mods = Directory.CreateDirectory(Path.Combine(order.Dir, "Mods")).FullName;
        foreach (var n in new[] { "SePatch.esm", "SeLight.esm" }) File.Move(order.PluginFile(n), Path.Combine(mods, n));
        using var two = ContentSession.Open(new()
        {
            DataDir = mods, MastersDirs = [order.Data], Plugins = [Path.Combine(mods, "SeLight.esm"), Path.Combine(mods, "SePatch.esm")],
        });
        Assert.Equal("SePatch.esm", two.Plugins[^1]);
        Assert.Equal(4, two.Plugins.Count);
        Assert.Equal("Se_LightRenamed", two.Index.Find(order.Light)!.Value.EditorId);
    }

    [Fact]
    public void A_Mod_Organizer_profile_gives_the_order_and_the_mod_folders()
    {
        using var order = new Order();
        var mo2 = Path.Combine(order.Dir, "MO2");
        var mod = Directory.CreateDirectory(Path.Combine(mo2, "mods", "Made-up patch")).FullName;
        File.Move(order.PluginFile("SePatch.esm"), Path.Combine(mod, "SePatch.esm"));
        var profile = Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Default")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\nselected_profile=Default\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "+Made-up patch\n");
        File.Move(order.PluginsTxt, Path.Combine(profile, "plugins.txt"));
        using var session = ContentSession.Open(new() { DataDir = order.Data, Mo2 = mo2 });
        Assert.Contains("SePatch.esm", session.Plugins);
        Assert.Contains("Default", session.Source);
        Assert.Equal("Se_LightRenamed", session.Index.Find(order.Light)!.Value.EditorId);
    }

    /// <summary>The winning copy has an empty BFCB field, which Mutagen 0.55.0 can't read. The record stays listed, and
    /// the earlier copy doesn't pass for the winning one.</summary>
    [Fact]
    public void A_record_Mutagen_cannot_read_is_listed_and_gives_no_tree()
    {
        using var order = new Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));

        using var damaged = order.Open();
        var entry = damaged.Index.Find(order.Light)!.Value;
        Assert.Equal([2, 3], entry.Copies.Select(c => c.Plugin));
        Assert.Equal("Se_LightRenamed", entry.EditorId);
        var unread = new List<string>();
        Assert.Null(damaged.Tree(order.Light, unread, out _));
        Assert.Contains("SePatch.esm: MISC", Assert.Single(unread));
        Assert.Single(damaged.Problems, p => p.Contains("SePatch.esm"));   // said once
        Assert.NotNull(damaged.Tree(order.Misc, [], out _));
    }

    /// <summary>A quest, worldspace or cell Mutagen can't read doesn't take the records under it along.</summary>
    [Theory]
    [InlineData("Se_Quest", "QUST")]
    [InlineData("Se_World", "WRLD")]
    [InlineData("Se_Inside", "CELL")]
    public void Records_under_one_Mutagen_cannot_read_still_open(string damaged, string type)
    {
        using var order = new Order();
        order.Change("SeBase.esm", damaged, fields => fields.Append(("BFCB", [])));
        using var session = order.Open();
        Assert.Single(session.Problems, p => p.Contains(damaged));
        foreach (var (entry, copy) in session.Index.In(0))
        {
            var read = session.Read(entry.FormKey, copy, out var why);
            if (copy.EditorId == damaged) Assert.Equal((type, null, "Mutagen can't read this record"), (copy.Type, read, why));
            else Assert.Equal((entry.FormKey, null), (read?.FormKey, why));
        }
        Assert.Equal("Made-up topic", session.Index.Find(order.Topic)!.Value.Name);
    }

    /// <summary>The second misc item has the first one's FormID, so Mutagen can't open the group of misc items. The
    /// weapon still reads, and the reason is Mutagen's own.</summary>
    [Fact]
    public void A_damaged_group_does_not_take_the_others_along()
    {
        using var order = new Order();
        var mod = Plugin.New("SeTwice.esm", PluginStyle.Full, "test", "made-up plugin");
        var misc = mod.MiscItems.AddNew("Se_One");
        mod.MiscItems.AddNew("Se_Two");
        var weapon = mod.Weapons.AddNew("Se_Gun");
        order.Save(mod);
        order.Activate("SeTwice.esm");
        var file = order.PluginFile("SeTwice.esm");
        var bytes = File.ReadAllBytes(file);
        var records = PluginEdit.Layout(bytes).Records.ToList();
        Array.Copy(bytes, (int)records[0].Offset + 12, bytes, (int)records[1].Offset + 12, 4);
        File.WriteAllBytes(file, bytes);
        using var session = order.Open();
        Assert.NotNull(session.Read(weapon.FormKey, session.Index.Find(weapon.FormKey)!.Value.Winner, out _));
        Assert.Null(session.Read(misc.FormKey, session.Index.Find(misc.FormKey)!.Value.Winner, out var why));
        Assert.StartsWith("Mutagen can't read the plugin's MISC group (", why);
        Assert.DoesNotContain("TargetInvocation", why);
    }

    /// <summary>The session names the group when it opens: until a record is picked, nothing else would say that its
    /// fields are missing.</summary>
    [Fact]
    public void A_group_Mutagen_cannot_open_is_a_problem_at_opening()
    {
        using var order = new Order();
        var mod = Plugin.New("SeTwice.esm", PluginStyle.Full, "test", "made-up plugin");
        mod.MiscItems.AddNew("Se_One");
        mod.MiscItems.AddNew("Se_Two");
        mod.Weapons.AddNew("Se_Gun");
        order.Save(mod);
        order.Activate("SeTwice.esm");
        var file = order.PluginFile("SeTwice.esm");
        var bytes = File.ReadAllBytes(file);
        var records = PluginEdit.Layout(bytes).Records.ToList();
        Array.Copy(bytes, (int)records[0].Offset + 12, bytes, (int)records[1].Offset + 12, 4);
        File.WriteAllBytes(file, bytes);
        using var session = order.Open();
        var problem = Assert.Single(session.Problems);
        Assert.StartsWith("SeTwice.esm: Mutagen can't read its MISC group (", problem);
        Assert.Contains("2 MISC record(s)", problem);
        Assert.StartsWith("Some records can't be read in full. Mutagen", session.ProblemsFix); // and nothing about installing or reinstalling a file
    }

    /// <summary>The game numbers plugins of each style in load order. Whether it counts one that couldn't be opened isn't
    /// known here, so the plugins of that style after it get no game FormID, and those before it and of other styles do.</summary>
    [Fact]
    public void No_game_FormID_is_guessed_after_a_plugin_that_could_not_be_opened()
    {
        using var order = new Order();
        var late = Plugin.New("SeLate.esm", PluginStyle.Light, "test", "made-up light plugin");
        var after = late.MiscItems.AddNew("Se_LateMisc").FormKey;
        order.Save(late);
        File.WriteAllBytes(order.PluginFile("SeBroken.esm"), File.ReadAllBytes(order.PluginFile("SeLight.esm"))[..40]);   // light, by its header
        order.Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SeBroken.esm", "SeLate.esm", "SePatch.esm");
        using (var session = order.Open())
        {
            Assert.Equal(["SeBase.esm", "SeMedium.esm", "SeLight.esm", "SeLate.esm", "SePatch.esm"], session.Plugins);
            Assert.Null(session.Index.Find(after)!.Value.FormId);
            Assert.Equal($"FE000{order.Light.ID:X3}", session.Index.Find(order.Light)!.Value.FormId);
            Assert.Equal($"FD00{order.Medium.ID:X4}", session.Index.Find(order.Medium)!.Value.FormId);
            Assert.Equal(order.Light, session.Index.FindGameFormId(0xFE000000 | order.Light.ID, out _)!.Value.FormKey);
            foreach (var n in new uint[] { 1, 2, 0xFF })
            {
                Assert.Null(session.Index.FindGameFormId(0xFE000000 | (n << 12) | after.ID, out var why));
                Assert.Contains("SeBroken.esm", why);
            }
            Assert.Contains(session.Problems, p => p.Contains("game FormIDs") && p.Contains("SeBroken.esm") && p.Contains("1 light"));
        }

        // nothing of its style comes after it: every number is known
        order.Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SeLate.esm", "SePatch.esm", "SeBroken.esm");
        using var last = order.Open();
        Assert.Equal($"FE001{after.ID:X3}", last.Index.Find(after)!.Value.FormId);
        Assert.DoesNotContain(last.Problems, p => p.Contains("game FormIDs"));
    }

    /// <summary>Rule T2: base, a whole copy Mutagen can't read, and a partial winner. The fields the winner leaves out
    /// come from the base, which the game no longer uses, so the line about the copy says that values may be wrong.</summary>
    [Fact]
    public void Values_from_under_a_copy_that_cannot_be_read_are_called_doubtful()
    {
        using var order = new Order();
        var mid = Plugin.New("SeMid.esm", PluginStyle.Full, "test", "made-up whole copy");
        mid.MiscItems.Add(new MiscItem(order.Misc, StarfieldRelease.Starfield) { EditorID = "Se_MidMisc", Name = "Newer part", Value = 30 });
        order.Save(mid);
        order.Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SeMid.esm", "SePatch.esm");
        order.Change("SeMid.esm", "Se_MidMisc", fields => fields.Append(("BFCB", [])));
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        using var session = order.Open();
        var unread = new List<string>();
        Assert.Contains("Se_Keyword", session.Tree(order.Misc, unread, out _)!.ToJsonString());   // the base's
        var line = Assert.Single(unread);
        Assert.StartsWith("SeMid.esm: MISC", line);
        Assert.Contains("may be wrong", line);
        Assert.Equal(line, Assert.Single(session.View(order.Misc)!.Problems));

        // the winning copy itself: no values are shown, so none can be wrong
        unread.Clear();
        Assert.Null(session.Tree(order.Light, unread, out _));
        Assert.DoesNotContain("may be wrong", Assert.Single(unread));
    }

    /// <summary>Mutagen reads a plugin with a record it can't read from a copy in memory, so another program can save the
    /// file while it is open. The records' places in it are then wrong, and a read past its end would end the program.</summary>
    [Fact]
    public void A_plugin_saved_again_while_open_gives_no_raw_view()
    {
        using var order = new Order();
        var big = new byte[60_000];
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        order.Change("SePatch.esm", "Se_MediumRenamed", fields => fields.Concat(Enumerable.Repeat(("ZZZZ", big), 40)));
        var file = order.PluginFile("SePatch.esm");
        using var session = order.Open();
        var copy = session.Index.Find(order.Medium)!.Value.Winner;
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..200]);
        var view = session.Raw(order.Medium, copy);
        Assert.Contains("saved again", view.Problem);
        Assert.Empty(view.Fields);
        Assert.NotEmpty(session.Raw(order.Misc, session.Index.Find(order.Misc)!.Value.Copies[0]).Fields);   // the others still show
    }

    /// <summary>Closing while another thread reads waits for that read, and a closed session refuses a raw view: the
    /// plugin files are mapped into memory, and reading one after it is let go would end the program.</summary>
    [Fact]
    public async Task A_closed_session_refuses_a_raw_view()
    {
        using var order = new Order();
        var session = order.Open();
        var misc = session.Index.Find(order.Misc)!.Value;
        using var reading = new ManualResetEventSlim();
        void ReadOn()
        {
            while (true)
            {
                Assert.NotEmpty(session.Raw(order.Misc, misc.Copies[0]).Fields);
                reading.Set();
            }
        }
        var reader = Task.Run(() => Assert.Throws<ObjectDisposedException>(ReadOn));
        Assert.True(reading.Wait(TimeSpan.FromMinutes(1)));
        session.Dispose();
        await reader;
        Assert.Throws<ObjectDisposedException>(() => session.Raw(order.Misc, misc.Winner));
        Directory.Delete(order.Data, true);
    }

    /// <summary>Mutagen 0.55.0 has no class for relationship records (RELA) and skips their group without a word.</summary>
    [Fact]
    public void A_record_type_Mutagen_has_no_code_for_is_listed_with_that_reason()
    {
        using var order = new Order();
        var mod = Plugin.New("SeRelation.esm", PluginStyle.Full, "test", "made-up relationship");
        var record = mod.MiscItems.AddNew("Se_Relation").FormKey;
        order.Save(mod);
        // the group's label and the record's type
        var file = order.PluginFile("SeRelation.esm");
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(file));
        Assert.Equal(3, text.Split("MISC").Length);
        File.WriteAllBytes(file, Encoding.Latin1.GetBytes(text.Replace("MISC", "RELA")));
        order.Activate("SeRelation.esm");
        using var session = order.Open();
        var entry = session.Index.Find(record)!.Value;
        Assert.Equal(("RELA", "Se_Relation"), (entry.Type, entry.EditorId));
        Assert.Null(session.Tree(record, [], out _));
        var view = session.Raw(record, entry.Winner);
        Assert.Equal("Mutagen has no code for RELA records", view.NotRead);
        Assert.NotEmpty(view.Fields);
        Assert.All(view.Fields, f => Assert.False(f.Decoded));
    }

    /// <summary>Every kind of record with a name in Mutagen, one record each: the index finds the name, whatever field
    /// holds it (FULL, or NNAM in gameplay options and their groups).</summary>
    [Fact]
    public void Every_kind_of_named_record_has_its_name_in_the_index()
    {
        using var order = new Order();
        var mod = Plugin.New("SeNames.esm", PluginStyle.Full, "test", "made-up names");
        var named = new Dictionary<FormKey, string>();
        foreach (var group in typeof(StarfieldMod).GetProperties().Where(p => typeof(IGroup).IsAssignableFrom(p.PropertyType)).Select(p => (IGroup)p.GetValue(mod)!))
        {
            var type = group.ContainedRecordRegistration.ClassType;
            if (type.IsAbstract || !typeof(ITranslatedNamed).IsAssignableFrom(type)) continue;
            var record = (IMajorRecord)System.Activator.CreateInstance(type, (IStarfieldMod)mod)!;
            record.EditorID = $"Se_{type.Name}";
            ((ITranslatedNamed)record).Name = $"Made-up {type.Name}";
            // Mutagen can't write these two without
            if (record is Note note) note.Data = new NoteVoice();
            if (record is GameplayOptionsGroup options) options.Options = new GameplayOptionsGroupLeaf();
            group.AddUntyped(record);
            named[record.FormKey] = $"Made-up {type.Name}";
        }
        Assert.Contains("Made-up GameplayOption", named.Values);
        Assert.Contains("Made-up GameplayOptionsGroup", named.Values);
        Assert.Contains("Made-up Npc", named.Values);
        order.Save(mod);
        order.Activate("SeNames.esm");
        using var session = order.Open();
        Assert.All(named, n => Assert.Equal(n.Value, session.Index.Find(n.Key)!.Value.Name));
    }

    /// <summary>Mutagen 0.55.0 still has another game's PhaseLength for a climate, and reads it one byte past the field, in
    /// whatever comes next (here the next record's type). The tree leaves it out.</summary>
    [Fact]
    public void A_climates_tree_has_no_value_from_outside_its_field()
    {
        using var order = new Order();
        var mod = Plugin.New("SeClimate.esm", PluginStyle.Full, "test", "made-up climates");
        var first = mod.Climates.AddNew("Se_First");
        var last = mod.Climates.AddNew("Se_Last");
        first.Volatility = last.Volatility = 7;
        order.Save(mod);
        order.Activate("SeClimate.esm");
        using var session = order.Open();
        var entry = session.Index.Find(first.FormKey)!.Value;
        Assert.Equal(5, session.Raw(first.FormKey, entry.Winner).Fields.Single(f => f.Type == "TNAM").Data.Length);
        var read = session.Read(first.FormKey, entry.Winner, out _)!;
        Assert.Equal((byte)('C' % 64), read.GetType().GetProperty("PhaseLength")!.GetValue(read));   // from "CLMT"
        foreach (var key in new[] { first.FormKey, last.FormKey })
        {
            var tree = session.Tree(key, [], out _)!;
            Assert.Equal("7", (string?)tree["Volatility"]);
            Assert.False(tree.ContainsKey("PhaseLength"));
        }
    }

    internal sealed class Watch(Action<IndexProgress> seen) : IProgress<IndexProgress>
    {
        public void Report(IndexProgress value) => seen(value);
    }

    [Fact]
    public void Opening_reports_progress_and_can_be_cancelled()
    {
        using var order = new Order();
        var steps = new List<IndexProgress>();
        using (order.Open(new Watch(steps.Add))) { }
        Assert.Equal(["Reading records", "Reading names"], steps.Select(s => s.Phase).Distinct());
        Assert.Equal(["SeBase.esm", "SeMedium.esm", "SeLight.esm", "SePatch.esm"], steps.Where(s => s.Phase == "Reading records").Select(s => s.Plugin).Distinct());
        Assert.All(steps, s => Assert.InRange(s.Done, 0, s.Total));

        foreach (var phase in new[] { "Reading records", "Reading names" })
        {
            using var stop = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => order.Open(new Watch(s => { if (s.Phase == phase) stop.Cancel(); }), stop.Token));
        }
        Directory.Delete(order.Data, true);   // nothing holds a plugin open
    }

    [Fact]
    public void Plugins_are_shared_with_other_readers_and_let_go_at_the_end()
    {
        using var order = new Order();
        var file = order.PluginFile("SeBase.esm");
        var before = File.ReadAllBytes(file);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var session = order.Open())
        {
            using var other = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.NotNull(session.Tree(order.Misc, [], out _));
        }
        Assert.Equal(before, File.ReadAllBytes(file));
        Directory.Delete(order.Data, true);
    }

    [Fact]
    public void What_cannot_be_opened_is_refused_with_the_reason()
    {
        using var order = new Order();
        string Refusal(SessionInput input) => Assert.Throws<SessionException>(() => ContentSession.Open(input)).Message;
        Assert.Contains("NoSuch.txt", Refusal(new() { DataDir = order.Data, PluginsTxt = Path.Combine(order.Dir, "NoSuch.txt") }));
        Assert.Contains("NoSuch.esm", Refusal(new() { DataDir = order.Data, Plugins = [order.PluginFile("NoSuch.esm")] }));
        // the header is the plugin's own, or that of a master
        File.WriteAllBytes(order.PluginFile("Zero.esm"), []);
        Assert.Contains("Zero.esm", Refusal(new() { DataDir = order.Data, Plugins = [order.PluginFile("Zero.esm")] }));
        var master = File.ReadAllBytes(order.PluginFile("SeLight.esm"));
        File.WriteAllBytes(order.PluginFile("SeLight.esm"), []);
        Assert.Contains("SePatch.esm, or that of one of its masters,", Refusal(new() { DataDir = order.Data, Plugins = [order.PluginFile("SePatch.esm")] }));
        File.WriteAllBytes(order.PluginFile("SeLight.esm"), master);
        Assert.Contains("Mod.zip is an archive", Refusal(new() { DataDir = order.Data, Plugins = [Path.Combine(order.Dir, "Mod.zip")] }));
        order.Activate("Gone.esm");
        Assert.Contains("Gone.esm", Refusal(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt }));
    }

    /// <summary>With an archive beside the plugin, Mutagen wants to know where Plugins.txt is, and on Linux it failed there
    /// (TextsOnLinux): the names of the game's own records were gone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_translated_plugin_beside_an_archive_has_its_names(bool inArchive)
    {
        using var order = new Order();
        order.Localize("SeBase.esm", "Se_Misc", 1);
        byte[] text = [.. "Translated part"u8, 0];
        byte[] table = [.. new[] { 1, text.Length, 1, 0 }.SelectMany(BitConverter.GetBytes), .. text];   // one entry: its number and its place in the text
        if (!inArchive) File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(order.Data, "Strings")).FullName, "SeBase_en.strings"), table);
        File.WriteAllBytes(order.PluginFile("SeBase - Main.ba2"), FileExportTests.Ba2(inArchive ? ("strings/sebase_en.strings", table) : ("scripts/a.pex", [1])));
        using var session = order.Open();
        Assert.Equal("Translated part", session.Index.Find(order.Misc)!.Value.Name);
    }

    /// <summary>Steam's usual folder is a Windows path, so on Linux it names nothing.</summary>
    [Fact]
    public void On_Linux_a_load_order_without_a_Data_folder_is_refused_with_the_options_to_give()
    {
        if (OperatingSystem.IsWindows()) return;
        using var order = new Order();
        foreach (var input in new SessionInput[] { new(), new() { PluginsTxt = order.PluginsTxt } })
        {
            var refused = Assert.Throws<SessionException>(() => ContentSession.Open(input)).Message;
            Assert.Contains("--data", refused);
            Assert.DoesNotContain("C:", refused);
        }
        // Mod Organizer runs under Wine there, and names the game by a Windows path
        var mo2 = Path.Combine(order.Dir, "MO2");
        var profile = Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Default")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\nselected_profile=Default\ngamePath=Z:\\\\home\\\\me\\\\Starfield\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "");
        File.Move(order.PluginsTxt, Path.Combine(profile, "plugins.txt"));
        Assert.EndsWith("doesn't exist. On Linux, start again with --data \"<the game's Data folder>\".", Assert.Throws<SessionException>(() => ContentSession.Open(new() { Mo2 = mo2 })).Message);
        using var session = ContentSession.Open(new() { Mo2 = mo2, DataDir = order.Data });
        Assert.Contains("SePatch.esm", session.Plugins);
    }

    /// <summary>Every kind of record Mutagen keeps in a group of its own can be looked up by its type.</summary>
    [Fact]
    public void Every_group_answers_to_its_record_type()
    {
        var (groups, failed) = RecordReader.GroupsOf(new StarfieldMod(ModKey.FromFileName("SeEmpty.esm"), StarfieldRelease.Starfield));
        Assert.Empty(failed);
        var properties = typeof(IStarfieldModGetter).GetProperties().Where(p => typeof(IGroupGetter).IsAssignableFrom(p.PropertyType)).ToList();
        Assert.Equal(properties.Count, groups.Values.Distinct().Count());
        Assert.Contains("GMST", groups.Keys);
        Assert.Contains("OMOD", groups.Keys);
    }
}

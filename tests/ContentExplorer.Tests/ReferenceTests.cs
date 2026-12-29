using System.Text;
using BuildKit;
using ContentExplorer.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using SfModCheck.Conflict;
using static ContentExplorer.Tests.SessionTests;

namespace ContentExplorer.Tests;

/// <summary>Who points at whom, on made-up plugins, and the cache of it.</summary>
public class ReferenceTests
{
    const int PartialForm = 0x4000;

    static ScriptObjectProperty To(FormKey key) => new() { Name = "Target", Object = key.ToLink<IStarfieldMajorRecordGetter>() };
    static ScriptEntry InStruct(FormKey key) =>
        new() { Name = "Re:Holder", Properties = { new ScriptStructProperty { Name = "One", Members = { new ScriptEntry { Properties = { To(key) } } } } } };

    /// <summary>SessionTests' order and two more plugins. ReLinks.esm: links in script structs, in a perk's text, in an
    /// outside cell's own fields and to a record that no plugin has; two recipes that make the misc item. ReLast.esm: the
    /// first recipe without the link, the second as a partial form without it, and the keyword list of a third as a partial
    /// form with one more link. Its header spells its master "sebase.esm", as the DLC files do.</summary>
    internal sealed class LinkOrder : IDisposable
    {
        public readonly Order Order = new();
        public readonly FormKey Dropped, Kept, Added, Perk, Scripted, Missing = FormKey.Factory("0FFFFF:SeBase.esm");
        public string Cache => Path.Combine(Order.Dir, "cache");

        public LinkOrder()
        {
            var m = Plugin.New("ReLinks.esm", PluginStyle.Full, "test", "made-up links");
            ConstructibleObject Recipe(string id)
            {
                var recipe = m.ConstructibleObjects.AddNew(id);
                recipe.CreatedObject.SetTo(Order.Misc);
                return recipe;
            }
            (Dropped, Kept, Added) = (Recipe("Re_Dropped").FormKey, Recipe("Re_Kept").FormKey, Recipe("Re_Added").FormKey);
            var scripted = m.MiscItems.AddNew("Re_Scripted");
            scripted.VirtualMachineAdapter = new() { Scripts = { InStruct(Order.Quest), new ScriptEntry { Name = "Re:Plain", Properties = { To(Missing) } } } };
            Scripted = scripted.FormKey;
            var perk = m.Perks.AddNew("Re_Perk");
            perk.Ranks.Add(new PerkRank { Activities = [new Activity { ATAN = "Actor Value", Configuration = $"{{\"Stream\":[\"{Order.Misc.ID}\"]}}" }] });
            Perk = perk.FormKey;
            // a quest whose own script, topic and response point at the same record, each on its own
            var quest = m.Quests.AddNew("Re_Quest");
            quest.VirtualMachineAdapter = new QuestAdapter { Scripts = { new ScriptEntry { Name = "Re:Quest", Properties = { To(Order.Misc) } } } };
            var topic = new DialogTopic(m) { EditorID = "Re_Topic" };
            topic.Responses.Add(new DialogResponses(m)
            {
                VirtualMachineAdapter = new DialogResponsesAdapter { Scripts = { new ScriptEntry { Name = "Re:Line", Properties = { To(Order.Misc) } } } },
            });
            quest.DialogTopics.Add(topic);
            // a cell that points at its own reference, and a worldspace cell with a link of its own
            var world = m.Worldspaces.AddNew("Re_World");
            var outside = new Cell(m) { EditorID = "Re_Outside" };
            outside.Location.SetTo(m.Locations.AddNew("Re_Location"));
            outside.Temporary.Add(new PlacedObject(m) { Base = Order.Misc.ToNullableLink<IPlaceableObjectGetter>() });
            world.SubCells.Add(new WorldspaceBlock
            {
                GroupType = GroupTypeEnum.ExteriorCellBlock,
                Items = [new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock, Items = [outside] }],
            });
            Order.Save(m);

            var last = Plugin.New("ReLast.esm", PluginStyle.Full, "test", "made-up last plugin");
            ConstructibleObject Copy(FormKey key, string? id, uint flags = 0) =>
                new(key, StarfieldRelease.Starfield) { EditorID = id, MajorRecordFlagsRaw = (int)flags };
            var added = Copy(Added, null, PartialForm);
            added.WorkbenchKeyword.SetTo(Order.Misc);
            last.ConstructibleObjects.Add(Copy(Dropped, "Re_Dropped"));
            last.ConstructibleObjects.Add(Copy(Kept, "Re_KeptRenamed", PartialForm));
            last.ConstructibleObjects.Add(added);
            last.MiscItems.AddNew("Re_LastMisc").Keywords = [Order.Misc.ToLink<IKeywordGetter>()];
            Order.Save(last);
            var file = Order.PluginFile("ReLast.esm");
            var bytes = File.ReadAllBytes(file);
            var at = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes("SeBase.esm\0"));
            Assert.True(at > 0);
            (bytes[at], bytes[at + 2]) = ((byte)'s', (byte)'b');
            File.WriteAllBytes(file, bytes);
            Order.Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SePatch.esm", "ReLinks.esm", "ReLast.esm");
        }

        public void Dispose() => Order.Dispose();
    }

    static string[] Names(IEnumerable<RecordEntry> entries) => entries.Select(e => e.EditorId ?? e.Type).ToArray();

    static string[] All(ContentSession session, ReferenceIndex index) => Enumerable.Range(0, session.Index.Count).Select(row =>
    {
        var to = index.To(session.Index[row].FormKey);
        return string.Join(" ", to.Records.Select(r => r.FormKey).Append(session.Index[row].FormKey).Concat(to.OnlyInOverridden.Select(r => r.FormKey)));
    }).ToArray();

    /// <summary>The answers of sf-mod-check's find --refs, for every record and for one that no plugin has.</summary>
    [Fact]
    public void Every_record_has_the_references_that_find_refs_lists()
    {
        using var made = new LinkOrder();
        using var session = made.Order.Open();
        Assert.Empty(session.Problems);
        var index = session.ReadReferences(null);
        Assert.Equal((6, 0), (index.PluginsRead, index.UnreadableCopies));
        SameAsFindRefs(made.Order, session, index, made.Missing);
    }

    static void SameAsFindRefs(Order order, ContentSession session, ReferenceIndex index, params FormKey[] more)
    {
        var keys = Enumerable.Range(0, session.Index.Count).Select(i => session.Index[i].FormKey).Concat(more).ToList();
        var loadOrder = LoadOrderSetup.Build(order.Data, order.PluginsTxt);
        try
        {
            var theirs = RecordRefs.Scan(keys, loadOrder.Plugins, []);
            Assert.Equal(index.Count, theirs.Values.Sum(i => i.Records.Count + i.OnlyInOverridden));
            foreach (var key in keys)
            {
                var ours = index.To(key);
                Assert.Equal(theirs[key].Records.Select(r => $"{r.FormKey} {r.Type} {r.EditorId} {r.Winner} in {r.In}").Order(),
                    ours.Records.Select(r => $"{r.FormKey} {r.Type} {r.EditorId} {session.Plugins[r.Winner.Plugin]} in {r.In}").Order());
                Assert.Equal(theirs[key].OnlyInOverridden, ours.OnlyInOverridden.Count);
            }
        }
        finally { foreach (var p in loadOrder.Plugins) p.Mod.Dispose(); }
    }

    /// <summary>A quest whose script points at Co_Old, and a partial copy of it whose values point at Co_New and Co_Other,
    /// which the game doesn't use, and whose fragment script points at Co_Fragment, which it does. The partial copy also
    /// leaves out a script that points at Co_Gone. With a later whole copy, that one's value (Co_New) counts.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_script_value_of_a_partial_quest_that_the_game_does_not_use_is_no_reference(bool laterWholeCopy)
    {
        using var order = new Order();
        var items = new Dictionary<string, FormKey>();
        ScriptEntry Script(string name, string item) => new() { Name = name, Properties = [To(items[item])] };
        Action<StarfieldMod, Quest> partial = (_, copy) =>
        {
            copy.MajorRecordFlagsRaw = PartialForm;
            copy.VirtualMachineAdapter = new() { Script = Script("Co_Fragments", "Co_Fragment"), Scripts = [Script("Co_First", "Co_New"), Script("Co_Second", "Co_Other")] };
        };
        Action<StarfieldMod, Quest> whole = (_, copy) => copy.VirtualMachineAdapter = new() { Scripts = [Script("Co_First", "Co_New")] };
        var quest = CompareTests.Copies(order, b =>
        {
            foreach (var name in new[] { "Co_Old", "Co_New", "Co_Other", "Co_Fragment", "Co_Gone" }) items[name] = b.MiscItems.AddNew(name).FormKey;
            var made = b.Quests.AddNew("Co_Quest");
            made.VirtualMachineAdapter = new() { Scripts = [Script("Co_First", "Co_Old"), Script("Co_Removed", "Co_Gone")] };
            return made;
        }, m => m.Quests, laterWholeCopy ? [partial, whole] : [partial]);
        using var session = order.Open();
        var index = session.ReadReferences(null);
        string Found(string item) => index.To(items[item]) switch
        {
            { Records: [var r], OnlyInOverridden: [] } when r.FormKey == quest => "yes",
            { Records: [], OnlyInOverridden: [var r] } when r.FormKey == quest => "overridden",
            { Records: [], OnlyInOverridden: [] } => "no",
            _ => "?",
        };
        Assert.Equal(laterWholeCopy ? ["overridden", "yes", "no", "overridden", "overridden"] : ["yes", "no", "no", "yes", "overridden"],
            new[] { "Co_Old", "Co_New", "Co_Other", "Co_Fragment", "Co_Gone" }.Select(Found));
        SameAsFindRefs(order, session, index);
    }

    [Fact]
    public void A_link_counts_for_the_record_that_holds_it_as_the_game_uses_it()
    {
        using var made = new LinkOrder();
        using var session = made.Order.Open();
        var index = session.ReadReferences(null);
        var misc = index.To(made.Order.Misc);
        // the references, not their cells and worldspaces; both the quest and its response, which hold a link each
        Assert.Equal(["REFR", "REFR", "Re_KeptRenamed", "Re_Added", "Re_Perk", "Re_Quest", "INFO", "REFR", "Re_LastMisc"], Names(misc.Records));
        Assert.Equal(["Re_Dropped"], Names(misc.OnlyInOverridden));
        var line = misc.Records.Single(r => r.Type == "INFO");
        Assert.Equal("Re_Topic", session.Index.Find(line.In!.Value)!.Value.EditorId);
        Assert.Equal("Re_Quest", session.Index.Find(session.Index.Find(line.In.Value)!.Value.In!.Value)!.Value.EditorId);
        Assert.Equal(["Re_Scripted"], Names(index.To(made.Order.Quest).Records));
        Assert.Equal(["Re_Scripted"], Names(index.To(made.Missing).Records));
        Assert.Empty(index.To(FormKey.Factory("000800:NotOpen.esm")).Records);
    }

    /// <summary>The copy under one that can't be read still counts, as in find --refs, and the copy is counted.</summary>
    [Fact]
    public void A_copy_that_cannot_be_read_keeps_the_earlier_links()
    {
        using var made = new LinkOrder();
        made.Order.Change("ReLast.esm", "Re_Dropped", fields => fields.Append(("BFCB", [])));
        using var session = made.Order.Open();
        foreach (var expected in new[] { 6, 0 })   // read, then from the cache
        {
            var index = session.ReadReferences(made.Cache);
            Assert.Equal((expected, 1), (index.PluginsRead, index.UnreadableCopies));
            Assert.Contains("Re_Dropped", Names(index.To(made.Order.Misc).Records));
            Assert.Empty(index.To(made.Order.Misc).OnlyInOverridden);
        }
    }

    [Fact]
    public void Only_a_changed_plugin_or_a_damaged_cache_file_is_read_again()
    {
        using var made = new LinkOrder();
        string[] before;
        using (var session = made.Order.Open())
        {
            var first = session.ReadReferences(made.Cache);
            Assert.Equal(6, first.PluginsRead);
            before = All(session, first);
            var again = session.ReadReferences(made.Cache);
            Assert.Equal((0, first.Count), (again.PluginsRead, again.Count));
            Assert.Equal(before, All(session, again));
        }
        Assert.Equal(6, Directory.GetFiles(made.Cache).Length);

        // one byte in each file's middle, half a file, an empty file
        var file = Directory.GetFiles(made.Cache, "ReLinks.esm.*").Single();
        var whole = File.ReadAllBytes(file);
        var changed = whole.ToArray();
        changed[whole.Length / 2] ^= 1;
        foreach (var bad in new[] { changed, whole[..(whole.Length / 2)], [] })
        {
            File.WriteAllBytes(file, bad);
            using var session = made.Order.Open();
            var index = session.ReadReferences(made.Cache);
            Assert.Equal(1, index.PluginsRead);
            Assert.Equal(before, All(session, index));
            Assert.Equal(whole, File.ReadAllBytes(file));
        }

        var mod = Plugin.New("ReLast.esm", PluginStyle.Full, "test", "made-up last plugin");
        mod.MiscItems.AddNew("Re_New").Keywords = [made.Order.Misc.ToLink<IKeywordGetter>()];
        File.Delete(made.Order.PluginFile("ReLast.esm")); // Save reads the plugins that are there
        made.Order.Save(mod);
        using (var session = made.Order.Open())
        {
            var index = session.ReadReferences(made.Cache);
            Assert.Equal(1, index.PluginsRead);
            var names = Names(index.To(made.Order.Misc).Records);
            Assert.Contains("Re_New", names);
            Assert.Contains("Re_Dropped", names);
            Assert.DoesNotContain("Re_LastMisc", names);
        }
        Assert.Equal(6, Directory.GetFiles(made.Cache).Length);

        // the same file with another time, as a restored backup has: what it holds isn't known
        File.SetLastWriteTimeUtc(made.Order.PluginFile("SeLight.esm"), new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        using (var session = made.Order.Open()) Assert.Equal(1, session.ReadReferences(made.Cache).PluginsRead);
    }

    /// <summary>Linux lets another program replace an open plugin. What was read is the old file, so it isn't kept as
    /// the new one's. Windows refuses the replacement.</summary>
    [Fact]
    public void A_plugin_replaced_while_it_is_open_is_read_again_next_time()
    {
        using var made = new LinkOrder();
        var file = made.Order.PluginFile("ReLast.esm");
        var other = Path.Combine(made.Order.Dir, "other.esm");
        File.Copy(file, other);
        File.SetLastWriteTimeUtc(other, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        using (var session = made.Order.Open())
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.ThrowsAny<SystemException>(() => File.Move(other, file, overwrite: true));
                return;
            }
            File.Move(other, file, overwrite: true);
            session.ReadReferences(made.Cache);
        }
        using (var session = made.Order.Open()) Assert.Equal(1, session.ReadReferences(made.Cache).PluginsRead);
    }

    /// <summary>A reference linked to itself: neither it nor its cell is listed (find --refs 0.35.1 lists the cell).</summary>
    [Fact]
    public void A_link_to_itself_is_no_reference()
    {
        using var order = new Order();
        var m = Plugin.New("ReSelf.esm", PluginStyle.Full, "test", "made-up self link");
        var cell = new Cell(m) { EditorID = "Re_Room" };
        var self = new PlacedObject(m) { Base = order.Misc.ToNullableLink<IPlaceableObjectGetter>() };
        self.LinkedReferences.Add(new LinkedReferences { Reference = self.ToLink<IPlacedGetter>() });
        cell.Temporary.Add(self);
        m.Cells.Records.Add(new CellBlock
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
        });
        order.Save(m);
        order.Activate("SeBase.esm", "ReSelf.esm");
        using var session = order.Open();
        var to = session.ReadReferences(null).To(self.FormKey);
        Assert.Empty(to.Records);
        var loadOrder = LoadOrderSetup.Build(order.Data, order.PluginsTxt);
        try { Assert.Equal("Re_Room", Assert.Single(RecordRefs.Scan([self.FormKey], loadOrder.Plugins, [])[self.FormKey].Records).EditorId); }
        finally { foreach (var p in loadOrder.Plugins) p.Mod.Dispose(); }
    }

    [Fact]
    public void A_cache_folder_that_cannot_be_used_is_a_problem_line_and_no_more()
    {
        using var made = new LinkOrder();
        File.WriteAllText(made.Cache, "a file where the folder should be");
        using var session = made.Order.Open();
        var index = session.ReadReferences(made.Cache);
        Assert.Contains("can't be saved", Assert.Single(index.Problems));
        Assert.Equal(All(session, session.ReadReferences(null)), All(session, index));
        Assert.Equal("a file where the folder should be", File.ReadAllText(made.Cache));
    }

    /// <summary>A download is unpacked to a folder with a new name each time, so only its masters are worth keeping.</summary>
    [Fact]
    public void The_plugins_of_a_temp_folder_are_not_cached()
    {
        using var made = new LinkOrder();
        using var session = made.Order.Open();
        session.TempDir = made.Order.Data;
        Assert.Equal(6, session.ReadReferences(made.Cache).PluginsRead);
        Assert.False(Directory.Exists(made.Cache));
    }

    [Fact]
    public void Reading_reports_progress_lets_others_read_and_can_be_cancelled()
    {
        using var made = new LinkOrder();
        var session = made.Order.Open();
        var steps = new List<IndexProgress>();
        var views = 0;
        session.ReadReferences(null, new Watch(s =>
        {
            steps.Add(s);
            // on another thread: a lock doesn't stop the thread that has it
            if (Task.Run(() => session.View(made.Order.Misc)).Wait(TimeSpan.FromSeconds(30))) views++;
        }));
        Assert.Equal(steps.Count, views);
        Assert.Equal(session.Plugins, steps.Where(s => s.Phase == "Reading links").Select(s => s.Plugin).Distinct());
        Assert.All(steps, s => Assert.InRange(s.Done, 0, s.Total));
        Assert.Equal(steps[^1].Total, steps[^1].Done);

        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => session.ReadReferences(made.Cache, new Watch(s => { if (s.Plugin == "SeLight.esm") stop.Cancel(); }), stop.Token));
        Assert.Equal(2, Directory.GetFiles(made.Cache).Length);   // the plugins before it, and no temporary file
        Assert.Equal(4, session.ReadReferences(made.Cache).PluginsRead);

        Assert.Throws<OperationCanceledException>(() => session.ReadReferences(null, new Watch(s => { if (s.Plugin == "SeLight.esm") session.Dispose(); })));
    }
}

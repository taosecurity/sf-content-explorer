using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;

namespace ContentExplorer.Tests;

/// <summary>The record view, in Core and in the window, on made-up plugins (SessionTests.Order).</summary>
public sealed class RecordViewTests
{
    private static string Text(FieldRow row) => string.Concat(row.Cells[0].Select(p => p.Text));

    [Fact]
    public void The_view_is_the_record_as_the_game_uses_it_with_links()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();

        var view = session.View(order.Misc)!;
        var misc = session.Index.Find(order.Misc)!.Value;
        Assert.Equal($"MISC  {misc.FormId}  Se_Misc  Made-up part", view.Title);
        Assert.Equal("In SeBase.esm, SePatch.esm (the last one wins)", view.Sources);
        Assert.Equal(["SePatch.esm"], view.Columns);
        Assert.Empty(view.Problems);
        Assert.Equal("40", Text(view.Rows.Single(r => r.Name == "Value"))); // the patch's value
        var keyword = Assert.Single(view.Rows.Single(r => r.Name == "Keywords").Children); // only the base holds it
        var link = Assert.Single(keyword.Cells[0]);
        Assert.StartsWith("Se_Keyword [", link.Text);
        Assert.Equal("Se_Keyword", session.Index.Find(link.Link!.Value)!.Value.EditorId);

        // a link to "any placeable object", which the tree shows by its FormKey alone, is named and followed
        var placed = session.View(order.InsideRef)!;
        var target = Assert.Single(placed.Rows.Single(r => r.Name == "Base").Cells[0]);
        Assert.Equal(($"Se_Misc [{order.Misc}]", order.Misc), (target.Text, target.Link!.Value));
        Assert.Null(session.View(Mutagen.Bethesda.Plugins.FormKey.Factory("000800:Other.esm")));
    }

    [Theory]
    [InlineData("Se Guns [Patch].esm")]
    [InlineData("[Se] Guns.esm")]
    public void A_link_to_a_plugin_with_brackets_in_its_name_can_be_followed(string name)
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New(name, PluginStyle.Full, "test", "made-up brackets");
        var keyword = mod.Keywords.AddNew("Se_BracketKeyword");
        var misc = mod.MiscItems.AddNew("Se_BracketMisc");
        misc.Keywords = [keyword.ToLink<IKeywordGetter>()];
        order.Save(mod);
        order.Activate(name);
        using var session = order.Open();
        var row = Assert.Single(session.View(misc.FormKey)!.Rows.Single(r => r.Name == "Keywords").Children);
        var link = Assert.Single(row.Cells[0]);
        Assert.Equal(($"Se_BracketKeyword [{keyword.FormKey}]", keyword.FormKey), (link.Text, link.Link!.Value));
    }

    [Fact]
    public void The_view_and_the_search_name_links()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var keyword = Assert.Single(session.View(order.Misc)!.Rows.Single(r => r.Name == "Keywords").Children);
        Assert.StartsWith("Se_Keyword [", Text(keyword));
        var hits = new List<SearchHit>();
        session.Search("Se_Keyword [", b => hits.AddRange(b.Hits));
        Assert.Equal("Se_Misc", Assert.Single(hits).EditorId);
    }

    [Fact]
    public void Mutagens_own_parsing_data_is_not_a_field_of_a_quest()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var view = session.View(order.Quest)!;
        Assert.Contains(view.Rows, r => r.Name == "EditorID");
        Assert.DoesNotContain(view.Rows, r => r.Name == "QuestSubGroupTriggerSpecs");
        var hits = new List<SearchHit>();
        session.Search("DLBR", b => hits.AddRange(b.Hits));
        Assert.Empty(hits);
    }

    [Fact]
    public void A_record_that_cannot_be_read_says_why()
    {
        using var order = new SessionTests.Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        using var session = order.Open();
        var view = session.View(order.Light)!;
        Assert.Empty(view.Rows);
        Assert.Contains("can't be read", Assert.Single(view.Problems));
    }

    /// <summary>Adds SeThings.esm, with a misc item and an NPC, and SeThin.esm, whose partial copy of the item is called
    /// Se_Thinned and holds no DATA (value and weight) and no OBND (size).</summary>
    private static (FormKey Thing, FormKey Npc) AddThings(SessionTests.Order order)
    {
        var b = Plugin.New("SeThings.esm", PluginStyle.Full, "test", "made-up things");
        var thing = b.MiscItems.AddNew("Se_Thing");
        (thing.Value, thing.Weight) = (25, 1.5f);
        thing.ObjectBounds = new() { First = new(1, 2, 3), Second = new(4, 5, 6) };
        var npc = b.Npcs.AddNew("Se_Npc");
        npc.FaceDialPositions.Add(new() { Index = 7, Position = 0.5f });
        order.Save(b);
        var thin = Plugin.New("SeThin.esm", PluginStyle.Full, "test", "made-up partial copy");
        thin.MiscItems.Add(new MiscItem(thing.FormKey, StarfieldRelease.Starfield) { EditorID = "Se_Thinned", MajorRecordFlagsRaw = 0x4000 });
        order.Save(thin);
        Drop(order, "SeThin.esm", "Se_Thinned", "DATA", "OBND");
        order.Activate("SeThings.esm", "SeThin.esm");
        return (thing.FormKey, npc.FormKey);
    }

    private static void Drop(SessionTests.Order order, string plugin, string text, params string[] types) =>
        order.Change(plugin, text, fields =>
        {
            Assert.All(types, t => Assert.Contains(fields, f => f.Type == t));
            return fields.Where(f => !types.Contains(f.Type));
        });

    private static IEnumerable<FieldRow> All(IEnumerable<FieldRow> rows) => rows.SelectMany(r => All(r.Children).Prepend(r));
    private static bool Marked(FieldRow row) => row.Cells[0].Any(p => p.NotInFile);

    [Fact]
    public void A_field_a_partial_copy_leaves_out_comes_from_the_copy_that_holds_it()
    {
        using var order = new SessionTests.Order();
        var (thing, _) = AddThings(order);
        using var session = order.Open();
        var view = session.View(thing)!;
        Assert.Contains("Se_Thinned", view.Title);
        Assert.Equal("25", Text(view.Rows.Single(r => r.Name == "Value")));
        // Mutagen gives an empty size for the partial copy, which must not hide the real one
        var size = view.Rows.Single(r => r.Name == "ObjectBounds").Children;
        Assert.Equal(["1, 2, 3", "4, 5, 6"], size.Select(Text));
        Assert.DoesNotContain(All(view.Rows), Marked);
    }

    [Fact]
    public void A_default_for_a_field_no_used_copy_holds_is_marked()
    {
        using var order = new SessionTests.Order();
        var (thing, npc) = AddThings(order);
        Drop(order, "SeThings.esm", "Se_Thing", "DATA", "OBND");
        Drop(order, "SeThings.esm", "Se_Npc", "FMRS");
        using var session = order.Open();
        var view = session.View(thing)!;
        Assert.Equal("0 (not in the file)", Text(view.Rows.Single(r => r.Name == "Value")));
        Assert.Equal("0 (not in the file)", Text(view.Rows.Single(r => r.Name == "Weight")));
        var size = view.Rows.Single(r => r.Name == "ObjectBounds");
        Assert.Equal("(not in the file)", Text(size));
        Assert.All(size.Children, r => Assert.True(Marked(r)));
        Assert.False(Marked(view.Rows.Single(r => r.Name == "EditorID")));
        Assert.False(Marked(view.Rows.Single(r => r.Name == "MajorRecordFlagsRaw")));

        // a field inside a list's entry
        var entry = Assert.Single(session.View(npc)!.Rows.Single(r => r.Name == "FaceDialPositions").Children);
        Assert.Equal("0 (not in the file)", Text(entry.Children.Single(r => r.Name == "Position")));
        Assert.Equal("7", Text(entry.Children.Single(r => r.Name == "Index")));
        Assert.False(Marked(entry));
    }

    [Fact]
    public void A_stored_male_and_female_pair_is_not_marked()
    {
        using var order = new SessionTests.Order();
        var b = Plugin.New("SeThings.esm", PluginStyle.Full, "test", "made-up things");
        var bone = b.BoneModifiers.AddNew("Se_Bone");
        var (with, without) = (b.ArmorAddons.AddNew("Se_With"), b.ArmorAddons.AddNew("Se_Without"));
        with.BoneDataModifiers.Male.Add(bone);
        order.Save(b);
        Drop(order, "SeThings.esm", "Se_Without", "BSMP");
        order.Activate("SeThings.esm");
        using var session = order.Open();
        FieldRow Pair(FormKey key) => session.View(key)!.Rows.Single(r => r.Name == "BoneDataModifiers");
        Assert.DoesNotContain(All([Pair(with.FormKey)]), Marked);
        Assert.Contains(All([Pair(with.FormKey)]), r => Text(r).StartsWith("Se_Bone ["));
        Assert.True(Marked(Pair(without.FormKey)));
    }

    [AvaloniaFact]
    public async Task The_grid_dims_a_default()
    {
        using var order = new SessionTests.Order();
        var (thing, _) = AddThings(order);
        Drop(order, "SeThings.esm", "Se_Thing", "DATA");
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        w.Go(thing);
        await Settle(w);
        var texts = Fields(w).GetVisualDescendants().OfType<TextBlock>().ToList();
        Assert.All(texts.Where(t => t.Text == "0 (not in the file)"), t => Assert.True(t.Opacity < 1));
        Assert.Equal(4, texts.Count(t => t.Text == "0 (not in the file)")); // value and weight, in both copies
        Assert.Equal(1, texts.First(t => t.Text == "1, 2, 3").Opacity);
        Assert.Contains("Not in the file", Find<NoteLine>(w, "RecordStatus").Text);
    }

    [AvaloniaFact]
    public async Task The_note_on_defaults_shows_only_with_a_default()
    {
        using var order = new SessionTests.Order();
        var (thing, _) = AddThings(order);
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        w.Go(thing);
        await Settle(w);
        Assert.NotEmpty(Fields(w).Rows);
        Assert.Equal("", Find<NoteLine>(w, "RecordStatus").Text);
    }

    [Fact]
    public void Each_field_of_a_record_past_the_cap_gets_the_cap_to_itself()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var full = session.View(order.Misc)!;
        var was = FindTree.MaxNodes;
        try
        {
            FindTree.MaxNodes = 1;
            var view = session.View(order.Misc)!;
            // every field still shows; the list shows that its entry was left out
            Assert.Equal(full.Rows.Select(r => r.Name), view.Rows.Select(r => r.Name));
            Assert.Equal("40", Text(view.Rows.Single(r => r.Name == "Value")));
            var left = Assert.Single(view.Rows.Single(r => r.Name == "Keywords").Children);
            Assert.Equal(("(not shown)", "1 more value(s) are past the size limit"), (left.Name, Text(left)));
        }
        finally { FindTree.MaxNodes = was; }
    }

    private static MainWindow Window(string dir)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var window = new MainWindow(new AppSession(new CliOptions(), Logger.Null, store, store.Load()));
        window.Show();
        return window;
    }

    private sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    private static T Find<T>(MainWindow w, string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;
    private static RecordGrid Fields(MainWindow w) => Find<RecordGrid>(w, "Fields");
    private static string? Title(MainWindow w) => Find<TextBlock>(w, "RecordTitle").Text is { } id ? $"{id}  {Find<TextBlock>(w, "RecordName").Text}" : null;
    private static void Click(MainWindow w, string name) => Find<Button>(w, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static bool Enabled(MainWindow w, string name) => Find<Button>(w, name).IsEnabled;

    private static async Task Settle(MainWindow w)
    {
        await w.Viewing;
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static async Task Open(MainWindow w, SessionTests.Order order)
    {
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        await w.Filtering;
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static Button LinkTo(MainWindow w, string editorId) => Fields(w).GetVisualDescendants().OfType<Button>()
        .First(b => b.Content is TextBlock t && t.Text!.StartsWith(editorId + " [", StringComparison.Ordinal));

    [AvaloniaFact]
    public async Task Picking_a_record_shows_it_and_links_go_there_and_back()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        Assert.False(Enabled(w, "BackButton"));

        var records = Find<ListBox>(w, "Records");
        var list = (RecordList)records.ItemsSource!;
        list.SetOpen("MISC", true);
        records.SelectedItem = list.OfType<RecordLine>().Single(l => l.EditorId == "Se_Misc");
        await Settle(w);
        Assert.EndsWith("Se_Misc  Made-up part", Title(w));
        Assert.Contains(Fields(w).Rows, r => r.Field.Name == "Value");
        var shown = Fields(w).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("SePatch.esm, wins, partial form", shown);
        Assert.Contains("40", shown);

        LinkTo(w, "Se_Keyword").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle(w);
        Assert.Contains("Se_Keyword", Title(w));
        Assert.True(Enabled(w, "BackButton"));
        Assert.False(Enabled(w, "ForwardButton"));

        Click(w, "BackButton");
        await Settle(w);
        Assert.EndsWith("Se_Misc  Made-up part", Title(w));
        Assert.True(Enabled(w, "ForwardButton"));
        Assert.False(Enabled(w, "BackButton"));

        w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Right, KeyModifiers = KeyModifiers.Alt });
        await Settle(w);
        Assert.Contains("Se_Keyword", Title(w));

        // another open forgets the history
        await Open(w, order);
        Assert.Null(Title(w));
        Assert.Empty(Fields(w).Rows);
        Assert.False(Enabled(w, "BackButton"));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Lines_open_and_close_and_a_late_read_is_dropped()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);

        w.Go(order.Misc);
        await Settle(w);
        var keywords = Fields(w).Rows.Single(r => r.Field.Name == "Keywords");
        Assert.True(keywords.Open); // a short list starts open
        var count = Fields(w).Rows.Count;
        Fields(w).SetOpen(keywords, false);
        Assert.Equal(count - 1, Fields(w).Rows.Count);
        Fields(w).SetOpen(Fields(w).Rows.Single(r => r.Field.Name == "Keywords"), true);
        Assert.Equal(count, Fields(w).Rows.Count);

        // a long list starts closed
        var many = Enumerable.Range(0, RecordGrid.OpenUpTo + 1).Select(i => new FieldRow($"[{i}]", [[new("x")]], [])).ToList();
        Fields(w).Show(["SeBase.esm"], [new("Long", [[]], many)], []);
        Assert.False(Assert.Single(Fields(w).Rows).Open);

        // a slow read that a newer one overtakes changes nothing
        using var release = new ManualResetEventSlim();
        var viewer = w.Viewer;
        w.Viewer = (session, key, cancel) =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return viewer(session, key, CancellationToken.None);
        };
        w.Go(order.Quest);
        var late = w.Viewing;
        w.Viewer = viewer;
        w.Go(order.Setting);
        await Settle(w);
        release.Set();
        await late;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("fSeSetting", Title(w));
        w.Close();
    }
}

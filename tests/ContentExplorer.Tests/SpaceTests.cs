using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ContentExplorer.App;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;

namespace ContentExplorer.Tests;

/// <summary>The window's room goes to rows, and what has no room is still there to read.</summary>
public sealed class SpaceTests
{
    /// <summary>A recipe whose fields take more rows than fit, in two copies, the last of them a partial form with a note.</summary>
    private static FormKey LongRecord(SessionTests.Order order) => CompareTests.Copies(order, b =>
    {
        var part = b.MiscItems.AddNew("Co_Part");
        var recipe = b.ConstructibleObjects.AddNew("Co_Recipe");
        recipe.ConstructableComponents = [.. Enumerable.Range(1, RecordGrid.OpenUpTo).Select(i => new ConstructibleObjectComponent { Component = part.ToLink<IItemGetter>(), RequiredCount = (uint)i })];
        return recipe;
    }, m => m.ConstructibleObjects, (_, copy) => copy.ConstructableComponents!.RemoveAt(3));

    private static Rect In(Visual part, Visual window) => new(part.TranslatePoint(default, window)!.Value, part.Bounds.Size);

    /// <summary>No wasted space. At 1920 by 1040, a full HD screen without the taskbar, at
    /// least 40 whole rows show, and at most 15% of the height is menus, search, headings and status.</summary>
    [AvaloniaFact]
    public async Task A_full_screen_shows_40_rows_and_little_else()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order, 1920, 1040);
        await s.Open(LongRecord(order));
        s.Find<NoteLine>("RecordStatus").Text = "A note about the record"; // one more line above the rows
        s.Draw();

        var list = s.Fields.GetVisualDescendants().OfType<ListBox>().Single();
        var pane = In(list, s.W);
        var rows = list.GetRealizedContainers().Where(c => c.IsVisible).Select(c => In(c, s.W)).ToList();
        Assert.True(s.Fields.Rows.Count > 60, $"{s.Fields.Rows.Count} rows are too few to fill the view");
        var whole = rows.Count(r => r.Top >= pane.Top - 0.5 && r.Bottom <= pane.Bottom + 0.5);
        Assert.True(whole >= 40, $"{whole} whole rows of {rows[0].Height}");

        var right = 1040 - pane.Height;
        Assert.True(right <= 0.15 * 1040, $"{right} of 1040 on the right isn't rows");
        var left = 1040 - s.Find<ListBox>("PluginList").Bounds.Height - s.Find<ListBox>("Records").Bounds.Height;
        Assert.True(left <= 0.15 * 1040, $"{left} of 1040 on the left isn't rows");

        // the same screen at 125% scaling
        (s.W.Width, s.W.Height) = (1536, 832);
        s.Draw();
        pane = In(list, s.W);
        whole = list.GetRealizedContainers().Where(c => c.IsVisible).Select(c => In(c, s.W)).Count(r => r.Top >= pane.Top - 0.5 && r.Bottom <= pane.Bottom + 0.5);
        Assert.True(whole >= 32, $"{whole} whole rows at 125%");
    }

    [AvaloniaFact]
    public async Task In_a_narrow_window_the_controls_take_two_lines_and_none_covers_another()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        await s.Open(LongRecord(order));
        foreach (var (width, lines) in new[] { (1920, 1), (900, 2), (1920, 1) })
        {
            s.W.Width = width;
            s.Draw();
            foreach (var names in new[] { new[] { "FilterBox", "KindBox", "SelectedOnly", "SavedButton" }, ["OnlyDifferences", "FindBox"], ["OpenName", "OpenCount"], ["RecordTitle", "RecordId", "RecordSources"] })
            {
                var parts = names.Select(n => (Name: n, At: In(s.Find<Control>(n), s.W))).ToList();
                foreach (var (a, b) in parts.SelectMany((a, i) => parts.Skip(i + 1).Select(b => (a, b))))
                    Assert.True(a.At.Intersect(b.At) is { Width: < 1 } or { Height: < 1 }, $"{a} and {b} at {width}");
            }
            var pane = In(s.Find<Grid>("LeftPane"), s.W);
            Assert.All(new[] { "FilterBox", "SavedButton" }, n => Assert.True(In(s.Find<Control>(n), s.W).Right <= pane.Right, $"{n} at {width}"));
            Assert.Equal(lines == 2, In(s.Find<Control>("KindBox"), s.W).Top > In(s.Find<Control>("FilterBox"), s.W).Bottom - 1);
            Assert.Equal(lines == 2, In(s.Find<Control>("FindBox"), s.W).Top > In(s.Find<Control>("RecordTab"), s.W).Bottom - 1);
            Assert.True(In(s.Find<Control>("FindBox"), s.W).Right <= width);
        }
    }

    /// <summary>At 1200 the path of the load order and the legend once left no room for the problems and Show.</summary>
    [AvaloniaTheory]
    [InlineData(900, false)]
    [InlineData(1200, false)]
    [InlineData(1920, true)]
    public async Task The_problems_and_their_button_always_have_room_in_the_status_bar(double width, bool legend)
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order, width, 800);
        var key = LongRecord(order);
        order.Activate("SeBase.esm", "CoBase.esm", "Co1.esm", "SeGone.esm");
        await s.Open(key);
        s.Find<TextBlock>("Status").Text = "Load order: " + new string('x', 300);
        s.Draw();
        var show = In(s.Find<Control>("ShowProblems"), s.W);
        var line = In(s.Find<Control>("ProblemLine"), s.W);
        var place = s.Find<Control>("LegendPlace");
        Assert.True(line.Width > 150, $"{line}");
        Assert.True(show.Width > 30 && show.Right <= width - 10, $"{show}");
        Assert.True(In(s.Find<Control>("Status"), s.W).Right <= line.Left);
        Assert.Equal(legend, place.IsVisible);
        if (legend) Assert.True(show.Right <= In(place, s.W).Left);
    }

    [AvaloniaFact]
    public void Notes_take_one_line_and_can_be_read_in_full()
    {
        var note = new NoteLine();
        var w = new Window { Width = 300, Height = 300, Content = new StackPanel { Children = { note } } };
        w.Show();
        void Draw() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); }
        List<string?> Shown() => note.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t is not Mark && t.FindAncestorOfType<Button>() == null).Select(t => t.Text).ToList();
        Assert.False(note.IsVisible);
        note.Text = "Short.";
        Draw();
        Assert.True(note.IsVisible);
        Assert.False(note.More.IsVisible); // nothing more to show
        var one = note.Bounds.Height;

        var text = string.Join("\n", Enumerable.Range(1, 3).Select(i => $"Note {i} has more words than one line of this small window has room for."));
        note.Text = text;
        Draw();
        Assert.Equal(text.Split('\n')[0], Assert.Single(Shown()));
        Assert.Equal(text, ToolTip.GetTip(note));
        Assert.True(note.More.IsVisible);
        Assert.True(note.Bounds.Height < one * 2, $"{note.Bounds.Height}");
        note.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw();
        Assert.Equal(text, Assert.Single(Shown()));
        Assert.True(note.Bounds.Height > one * 4, $"{note.Bounds.Height}");
        note.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw();
        Assert.Equal(text.Split('\n')[0], Assert.Single(Shown()));
        w.Close();
    }

    /// <summary>A FormKey such as 0008DD:du_retrograde.esm isn't cut in the list.</summary>
    [AvaloniaFact]
    public async Task The_FormID_column_has_room_for_the_FormKeys_of_a_mod()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order, 1920, 1040);
        ColumnSet Columns(string pane) => ColumnGrid.GetColumns(s.Find<Control>(pane))!;
        double Width() => Columns("LeftPane").Widths[0].Value;
        var usual = new AppSettings().ListColumns[0];

        // a load order's FormIDs fit the usual width
        await s.Open(order.Misc);
        Assert.Equal(usual, Width());

        s.Find<TextBox>("FilterBox").Text = "type:MISC";
        await s.Open(order.Misc, "SePatch.esm");
        var ids = s.Find<ListBox>("Records").GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text?.EndsWith(".esm", StringComparison.Ordinal) == true && t.IsEffectivelyVisible).ToList();
        Assert.Equal(3, ids.Count);
        Assert.All(ids, id =>
        {
            var room = id.Bounds.Width;
            Assert.Equal(id.Text, ToolTip.GetTip(id));
            Assert.False(id.TextLayout.TextLines[0].HasCollapsed, $"{id.Text} is cut off at {room}");
        });
        Assert.True(Width() > usual);
        Assert.Equal(Width(), Columns("ReferencePane").Widths[0].Value);

        // a width that was dragged stays, whatever is open
        Columns("LeftPane").Set([new(150), .. Columns("LeftPane").Widths.Skip(1)]);
        await s.Open();
        Assert.Equal(150, Width());
        Assert.Equal(usual, Columns("ReferencePane").Widths[0].Value);
    }

    /// <summary>What a mod's FormKeys need isn't the user's choice, so the next start doesn't begin with it.</summary>
    [AvaloniaFact]
    public async Task The_width_for_FormKeys_is_not_saved()
    {
        using var order = new SessionTests.Order();
        using (var s = new OpenWindow(order, 1920, 1040)) await s.Open(order.Misc, "SePatch.esm");
        using var again = new OpenWindow(order);
        Assert.Equal(new AppSettings().ListColumns[0], ColumnGrid.GetColumns(again.Find<Control>("LeftPane"))!.Widths[0].Value);
        Assert.Equal(new AppSettings().ReferenceColumns[0], ColumnGrid.GetColumns(again.Find<Control>("ReferencePane"))!.Widths[0].Value);
    }
}

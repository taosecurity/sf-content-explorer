using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;

namespace ContentExplorer.Tests;

/// <summary>Every copy of a record side by side in the window, on made-up plugins (CompareTests.Copies).</summary>
public sealed class CompareGridTests
{
    private static MainWindow Window(string dir)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var window = new MainWindow(new AppSession(new CliOptions(), Logger.Null, store, store.Load()));
        window.Show();
        return window;
    }

    private sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    private static RecordGrid Fields(MainWindow w) => ControlExtensions.FindControl<RecordGrid>(w, "Fields")!;

    private static void Draw(MainWindow w)
    {
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Open(MainWindow w, SessionTests.Order order, FormKey key)
    {
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        await w.Filtering;
        await Go(w, key);
    }

    private static async Task Go(MainWindow w, FormKey key)
    {
        w.Go(key);
        await w.Viewing;
        Draw(w);
    }

    private static List<T> All<T>(Visual within) where T : Visual => within.GetVisualDescendants().OfType<T>().ToList();
    private static CheckBox Switch(MainWindow w) => ControlExtensions.FindControl<CheckBox>(w, "OnlyDifferences")!;
    private static ScrollBar Bar(MainWindow w) => All<ScrollBar>(Fields(w)).Single(b => b.FindAncestorOfType<ListBox>() == null);
    private static IEnumerable<string> Names(MainWindow w) => Fields(w).Rows.Select(r => r.Field.Name);
    private static ColumnHeading Heading(MainWindow w) => All<ColumnHeading>(Fields(w)).Single();

    private static string[] Headings(MainWindow w) => Heading(w).Children.Where(c => c is not (GridSplitter or Border) && c.IsVisible)
        .Select(c => string.Join("|", c.GetSelfAndVisualDescendants().OfType<TextBlock>().Select(t => t.Text))).ToArray();

    /// <summary>The boxes of a field's cells, one per copy.</summary>
    private static Border[] Cells(MainWindow w, string field) => All<ColumnGrid>(Fields(w))
        .Single(l => l is not ColumnHeading && l.IsEffectivelyVisible && l.Children[0] is TextBlock t && t.Text![2..].Trim() == field)
        .Children.OfType<Border>().ToArray();

    private static string?[] HeadingTips(MainWindow w) => Heading(w).Children.Where(c => c is not (GridSplitter or Border)).Select(c => (string?)ToolTip.GetTip(c)).ToArray();

    private static string[] Texts(Visual cell) => All<TextBlock>(cell).Select(t => t.Text ?? "").ToArray();
    private static Color Fore(TextBlock text) => ((ISolidColorBrush)text.Foreground!).Color;

    internal static double Contrast(Color a, Color b)
    {
        static double Part(byte v) => v / 255.0 <= 0.04045 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
        static double Light(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B) + 0.05;
        return Math.Max(Light(a), Light(b)) / Math.Min(Light(a), Light(b));
    }

    [Fact]
    public void The_view_has_every_copy_when_there_is_more_than_one()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var one = session.ViewCopies(order.Quest)!;
        Assert.Empty(one.Compared);
        Assert.Equal(session.View(order.Quest)!.Rows.Select(r => r.Name), one.Rows.Select(r => r.Name));
        var two = session.ViewCopies(order.Misc)!;
        Assert.Equal(["SeBase.esm", "SePatch.esm"], two.Columns);
        Assert.Equal(two.Columns, two.Compared.Select(c => c.Plugin));
        Assert.Equal(session.View(order.Misc)!.Sources, two.Sources);
        Assert.Null(session.ViewCopies(FormKey.Factory("000800:Other.esm")));
    }

    /// <summary>A copy with other values and a new keyword, a partial one, and a winner that can't be read.</summary>
    [AvaloniaFact]
    public async Task Each_copy_has_a_column_and_each_difference_a_mark_and_a_word()
    {
        using var order = new SessionTests.Order();
        var key = CompareTests.Misc(order,
            (mod, copy) =>
            {
                (copy.Value, copy.Name) = (40, null);
                copy.Keywords = [mod.Keywords.AddNew("Co_Keyword").ToLink<IKeywordGetter>()];
            },
            (_, copy) => { copy.Clear(); (copy.EditorID, copy.Value, copy.MajorRecordFlagsRaw) = ("Co_Misc", 25, 0x4000); },
            (_, copy) => copy.EditorID = "Co_Bad");
        order.Change("Co3.esm", "Co_Bad", fields => fields.Append(("BFCB", [])));
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        w.Width = 1700; // room for all four
        await Open(w, order, key);
        ControlExtensions.FindControl<TabControl>(w, "RightTabs")!.SelectedIndex = 0; // it opened on Raw, for the winner
        Draw(w);
        Assert.Equal(["Field", "CoBase.esm", "Co1.esm", "Co2.esm, partial form", "✕|Co3.esm, wins, can't be read"], Headings(w));
        Assert.Equal((string?[])[null, "CoBase.esm", "Co1.esm\nCompared with CoBase.esm", "Co2.esm, partial form\nCompared with CoBase.esm", "Co3.esm, wins, can't be read"], HeadingTips(w));

        var value = Cells(w, "Value");
        Assert.Equal(["", "≠", "", ""], value.Select(c => Texts(c)[0]));
        Assert.Equal("40", Texts(value[1])[1]);
        Assert.Equal("changed (compared with CoBase.esm)\n40", ToolTip.GetTip(value[1]));
        Assert.Equal(["", "−", "", ""], Cells(w, "Name").Select(c => Texts(c)[0]));
        Assert.Equal(["", "+", "←", ""], Cells(w, "Keywords").Select(c => Texts(c)[0]));

        // the legend in the status bar has the same marks, with words
        var place = ControlExtensions.FindControl<Panel>(w, "LegendPlace")!;
        Assert.True(place.IsEffectivelyVisible);
        var legend = All<TextBlock>(place).ToList();
        Assert.Equal(StateLook.Marks.Select(m => $"{m.Mark} {m.Short}"), legend.Select(t => t.Text));
        Assert.Equal(StateLook.Marks.Select(m => m.Words), legend.Select(ToolTip.GetTip));
        Assert.Equal(Enum.GetValues<CellState>().Except([CellState.None, CellState.Same]).Order(), StateLook.Marks.Select(m => m.State).Order());
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            w.RequestedThemeVariant = theme;
            Draw(w);
            // no cell has a color; what is the same as in the other copy is quieter, and still easy to read
            Assert.All(Cells(w, "Value").Concat(Cells(w, "Keywords")), c => Assert.Null(c.Background));
            var (changed, same) = (Fore(All<TextBlock>(Cells(w, "Value")[1])[^1]), Fore(All<TextBlock>(Cells(w, "Value")[2])[^1]));
            Assert.NotEqual(changed, same);
            var back = ((ISolidColorBrush)w.Background!).Color;
            Assert.All(new[] { changed, same, Fore(legend[0]) }, c => Assert.True(Contrast(c, back) >= 4.5, $"{c} on {back}"));
            // and the difference has an edge, which the same value doesn't have
            Assert.Equal([false, true, false, false], Cells(w, "Value").Select(c => All<Border>(c).Single(b => b.Width == 3).Background != null));
        }
    }

    [AvaloniaFact]
    public async Task The_switch_leaves_only_what_differs()
    {
        using var order = new SessionTests.Order();
        MiscItem? iron = null, lead = null;
        ConstructibleObjectComponent Part(MiscItem item, uint count) => new() { Component = item.ToLink<IItemGetter>(), RequiredCount = count };
        var key = CompareTests.Copies(order, b =>
        {
            (iron, lead) = (b.MiscItems.AddNew("Co_Iron"), b.MiscItems.AddNew("Co_Lead"));
            var recipe = b.ConstructibleObjects.AddNew("Co_Recipe");
            recipe.ConstructableComponents = [Part(iron, 7), Part(lead, 2)];
            return recipe;
        }, m => m.ConstructibleObjects, (_, copy) => copy.ConstructableComponents = [Part(iron!, 7), Part(lead!, 3)]);
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order, key);
        var all = Names(w).ToList();
        Assert.Equal($"Only differences (1 of {Fields(w).Rows.Count(r => r.Depth == 0)} fields)", Switch(w).Content);

        Switch(w).IsChecked = true;
        Draw(w);
        // the rest is said to be hidden, and one click brings it back
        TextBlock? Hidden() => All<TextBlock>(Fields(w)).SingleOrDefault(t => t.IsEffectivelyVisible && t.Text?.Contains("hidden") == true);
        var said = Hidden()!.Text;
        All<Button>(Fields(w)).Single(b => b.Name == "ShowAllFields").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Draw(w);
        Assert.False(Switch(w).IsChecked);
        Assert.Null(Hidden());
        Assert.Equal(all, Names(w));
        Assert.Equal($"{Fields(w).Rows.Count(r => r.Depth == 0) - 1} fields without a difference are hidden.", said);
        Switch(w).IsChecked = true;
        Draw(w);
        // the changed entry still says which item it is
        Assert.Equal(["ConstructableComponents", "[1]", "Component", "RequiredCount"], Names(w));
        Fields(w).SetOpen(Fields(w).Rows[0], false);
        Assert.Single(Fields(w).Rows);
        Fields(w).SetOpen(Fields(w).Rows[0], true);
        Assert.Equal(4, Fields(w).Rows.Count);

        // the switch stays on, but a record with one copy has no use for it and looks as it always did
        await Go(w, order.Setting);
        Assert.False(Switch(w).IsEffectivelyVisible);
        Assert.NotEmpty(Fields(w).Rows);
        Assert.Equal(["Field", "SeBase.esm"], Headings(w));
        Assert.All(All<ColumnGrid>(Fields(w)).Where(l => l is not ColumnHeading && l.IsEffectivelyVisible), l => Assert.DoesNotContain(l.Children, c => c is Border));

        await Go(w, key);
        Assert.Equal(4, Fields(w).Rows.Count);
        Switch(w).IsChecked = false;
        Draw(w);
        Assert.Equal(all, Names(w));
    }

    [AvaloniaFact]
    public async Task A_list_in_another_order_shows_its_entries_with_the_switch_on()
    {
        using var order = new SessionTests.Order();
        IFormLinkGetter<IKeywordGetter>[] words = [];
        var key = CompareTests.Copies(order, b =>
        {
            words = Enumerable.Range(0, 2).Select(i => b.Keywords.AddNew($"Co_Word{i}").ToLink<IKeywordGetter>()).ToArray();
            var recipe = b.ConstructibleObjects.AddNew("Co_Recipe");
            recipe.RecipeFilters = [words[0], words[1]];
            return recipe;
        }, m => m.ConstructibleObjects, (_, copy) => copy.RecipeFilters = [words[1], words[0]]);
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order, key);
        Switch(w).IsChecked = true;
        Draw(w);
        Assert.Equal(["RecipeFilters", "[0]", "[1]"], Names(w));
        Assert.Equal("↕", Texts(Cells(w, "RecipeFilters")[1])[0]);
    }

    /// <summary>Dragging an edge gives the columns on the screen big star weights, and the ones that come in later had 1.</summary>
    [AvaloniaFact]
    public async Task A_copy_that_comes_in_after_a_drag_has_room()
    {
        using var order = new SessionTests.Order();
        Action<StarfieldMod, MiscItem>[] Changes(int n) => Enumerable.Range(1, n).Select(i => (Action<StarfieldMod, MiscItem>)((_, copy) => copy.Value = 100 + i)).ToArray();
        var key = CompareTests.Misc(order, Changes(7));
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order, key);
        double[] Widths() => Cells(w, "Value").Where(c => c.IsVisible).Select(c => c.Bounds.Width).ToArray();
        var edge = Heading(w).Children.OfType<GridSplitter>().Single(s => Grid.GetColumn(s) == 1);
        var from = edge.TranslatePoint(new(edge.Bounds.Width / 2, edge.Bounds.Height / 2), w)!.Value;
        w.MouseMove(from);
        w.MouseDown(from, MouseButton.Left);
        w.MouseMove(from + new Point(40, 0));
        w.MouseUp(from + new Point(40, 0), MouseButton.Left);
        Draw(w);
        var dragged = Widths();
        Assert.Equal(80, dragged[0] - dragged[1], 2.0);

        Bar(w).Value = 1;
        Draw(w);
        Assert.Equal(3, Widths().Length);
        Assert.All(Widths(), width => Assert.True(width > 100, string.Join(", ", Widths())));
        Bar(w).Value = 0;
        Draw(w);
        Assert.Equal(dragged[0] / dragged[1], Widths()[0] / Widths()[1], 0.1); // what was dragged stays

        // and a record with more copies than the last one
        await Go(w, order.Misc);
        await Go(w, key);
        Assert.All(Widths(), width => Assert.True(width > 80, string.Join(", ", Widths())));
    }

    [AvaloniaFact]
    public async Task Copies_that_do_not_fit_come_in_with_the_bar_and_the_field_names_stay()
    {
        using var order = new SessionTests.Order();
        var key = CompareTests.Misc(order,
            Enumerable.Range(1, 7).Select(i => (Action<StarfieldMod, MiscItem>)((_, copy) => copy.Value = 100 + i)).ToArray());
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order, key);
        string[] Values() => Cells(w, "Value").Where(c => c.IsVisible).Select(c => Texts(c)[1]).ToArray();
        Assert.Equal(["Field", "CoBase.esm", "Co1.esm", "Co2.esm"], Headings(w));
        Assert.True(Bar(w).IsEffectivelyVisible);
        Assert.Contains("Copies 1 to 3 of 8", Texts(Fields(w)));
        Assert.Equal(["25", "101", "102"], Values());
        Assert.All(Cells(w, "Value").Where(c => c.IsVisible), c => Assert.True(c.Bounds.Width > 120));

        // the names' column, made wider, leaves room for one less
        var edge = Heading(w).Children.OfType<GridSplitter>().Single(s => Grid.GetColumn(s) == 0);
        var from = edge.TranslatePoint(new(edge.Bounds.Width / 2, edge.Bounds.Height / 2), w)!.Value;
        w.MouseMove(from);
        w.MouseDown(from, MouseButton.Left);
        w.MouseMove(from + new Point(100, 0));
        w.MouseUp(from + new Point(100, 0), MouseButton.Left);
        Draw(w);
        Assert.Equal(400, Fields(w).NameWidth, 1.0);
        Assert.Equal(["25", "101"], Values());

        Bar(w).Value = Bar(w).Maximum;
        Draw(w);
        Assert.Equal(["Field", "Co6.esm", "◆|Co7.esm, wins"], Headings(w));
        Assert.Equal(["106", "107"], Values());
        Assert.Equal(400, Fields(w).NameWidth, 1.0);
        Assert.False(edge.IsVisible); // the column beside it isn't the one it would move

        // a wider window shows them all, and a record starts at its first copy
        w.Width = 3600;
        Draw(w);
        Assert.False(Bar(w).IsEffectivelyVisible);
        Assert.Equal(8, Values().Length);
        w.Width = 1200;
        Draw(w);
        Bar(w).Value = 2;
        await Go(w, order.Misc);
        await Go(w, key);
        Assert.Equal(["25", "101"], Values());
    }
}

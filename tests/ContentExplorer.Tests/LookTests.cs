using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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

namespace ContentExplorer.Tests;

/// <summary>Theme, fonts, row spacing and widths: what the window shows, and what a restart keeps.</summary>
public sealed class LookTests
{
    private static MainWindow Window(string dir, Logger? log = null)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), log ?? Logger.Null);
        var window = new MainWindow(new AppSession(new CliOptions(), log ?? Logger.Null, store, store.Load()));
        window.Show();
        Draw(window);
        return window;
    }

    private sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    private static T Find<T>(MainWindow w, string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;

    private static void Draw(Window w)
    {
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static void Click(Control c, RoutedEvent e) => c.RaiseEvent(new RoutedEventArgs(e));

    /// <summary>Opens a menu and clicks an entry with the mouse.</summary>
    private static void Choose(MainWindow w, string entry, string menu = "ViewMenu")
    {
        Find<MenuItem>(w, menu).Open();
        Draw(w);
        var item = Find<MenuItem>(w, entry);
        var popup = TopLevel.GetTopLevel(item)!;
        var at = item.TranslatePoint(new(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
        popup.MouseMove(at);
        popup.MouseDown(at, MouseButton.Left);
        popup.MouseUp(at, MouseButton.Left);
        Draw(w);
    }

    private static LookWindow OpenLook(MainWindow w)
    {
        Choose(w, "FontsAndSpacing");
        Draw(w.LookOpen!);
        return w.LookOpen!;
    }

    private static async Task ShowRecord(MainWindow w, SessionTests.Order order)
    {
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        Find<TextBox>(w, "FilterBox").Text = "Se_*"; // opens the headings
        await w.Filtering;
        w.Go(order.Misc);
        await w.Viewing;
        Draw(w);
    }

    private static async Task ShowRawTab(MainWindow w)
    {
        Find<TabControl>(w, "RightTabs").SelectedItem = Find<TabItem>(w, "RawTab");
        Dispatcher.UIThread.RunJobs();
        await w.Rawing;
        Draw(w);
    }

    private static List<ColumnGrid> Lines(Control pane) =>
        pane.GetVisualDescendants().OfType<ColumnGrid>().Where(l => l is not ColumnHeading && l.IsEffectivelyVisible).ToList();

    /// <summary>The text in the lines a list has made.</summary>
    private static List<TextBlock> Texts(Control pane) =>
        Lines(pane).SelectMany(l => l.GetVisualDescendants().OfType<TextBlock>()).ToList();

    private static ColumnHeading Heading(Control pane) =>
        pane as ColumnHeading ?? pane.GetVisualDescendants().OfType<ColumnHeading>().Single();

    /// <summary>The edge to drag after a heading's column.</summary>
    private static GridSplitter Edge(Control pane, int column) =>
        Heading(pane).Children.OfType<GridSplitter>().Single(s => Grid.GetColumn(s) == column);

    private static GridSplitter Splitter(MainWindow w, string grid) => Find<Grid>(w, grid).Children.OfType<GridSplitter>().Single();

    internal static void Drag(MainWindow w, GridSplitter edge, double x, double y)
    {
        var from = edge.TranslatePoint(new(edge.Bounds.Width / 2, edge.Bounds.Height / 2), w)!.Value;
        w.MouseMove(from);
        w.MouseDown(from, MouseButton.Left);
        w.MouseMove(from + new Point(x, y));
        w.MouseUp(from + new Point(x, y), MouseButton.Left);
        Draw(w);
    }

    [AvaloniaFact]
    public async Task A_restart_keeps_every_setting_made_in_the_window()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await ShowRecord(w, order);

        w.Width = 1000;
        w.Height = 700;
        Draw(w);
        Choose(w, "DarkTheme");
        Assert.Equal(ThemeVariant.Light, w.ActualThemeVariant);
        Find<ToggleButton>(w, "TasksButton").IsChecked = Find<ToggleButton>(w, "WhyButton").IsChecked = true;
        Draw(w);
        Click(Find<Button>(w, "SaveFilter"), Button.ClickEvent);

        Drag(w, Edge(Find<ColumnHeading>(w, "ListHeading"), 0), 25, 0);
        Drag(w, Edge(Find<ColumnHeading>(w, "ListHeading"), 1), 20, 0);
        Drag(w, Edge(Find<RecordGrid>(w, "Fields"), 0), -40, 0);
        await ShowRawTab(w);
        Drag(w, Edge(Find<RawPane>(w, "RawView"), 0), 15, 0);
        Find<TabControl>(w, "RightTabs").SelectedItem = Find<TabItem>(w, "ReferencesTab");
        Draw(w);
        await w.Linking; // its status lines go, and the heading moves up
        Draw(w);
        Drag(w, Edge(Find<ColumnHeading>(w, "ReferenceHeading"), 1), 15, 0);
        Drag(w, Splitter(w, "Panes"), 50, 0);
        Drag(w, Splitter(w, "LeftPane"), 0, 30);
        Drag(w, Find<GridSplitter>(w, "TasksEdge"), -30, 0);
        Drag(w, Find<GridSplitter>(w, "WhyEdge"), 40, 0);

        var look = OpenLook(w);
        var font = look.Panes[0].Family.Items.Cast<string>().ElementAt(1); // the first installed one
        foreach (var (pane, size) in look.Panes.Zip([11m, 12m, 13m]))
        {
            pane.Family.SelectedItem = font;
            pane.Size.Value = size;
        }
        look.Spacing.Value = 6;
        look.Close();
        Choose(w, "OutsidePrograms", "SettingsMenu");
        w.ProgramPicker = _ => Task.FromResult<string?>(ToolListTests.Tool);
        w.ProgramsOpen!.Program.Text = "Spriggit.CLI";
        w.ProgramsOpen.SfModCheck.Text = "sf-mod-check";
        Click(w.ProgramsOpen.Add, Button.ClickEvent);
        w.ProgramsOpen.Close();
        w.Close();

        // nothing is left at its default, so a setting added later has to be added here too
        var file = Path.Combine(order.Dir, "cfg", "settings.json");
        var saved = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
        var usual = JsonSerializer.SerializeToElement(new AppSettings());
        foreach (var setting in usual.EnumerateObject().Where(s => s.Name != nameof(AppSettings.WindowMaximized))) // below
            Assert.False(JsonElement.DeepEquals(setting.Value, saved.GetProperty(setting.Name)), $"{setting.Name} is still the default");

        var again = Window(order.Dir);
        using var closedAgain = new CloseAtEnd(again);
        Assert.Equal((1000d, 700d), (again.Width, again.Height));
        Assert.Equal(ThemeVariant.Light, again.ActualThemeVariant);
        Assert.False(Find<MenuItem>(again, "DarkTheme").IsChecked);
        Assert.Single(Find<ListBox>(again, "SavedBox").Items);
        look = OpenLook(again);
        Assert.Equal([(font, 11m), (font, 12m), (font, 13m)], look.Panes.Select(p => ((string)p.Family.SelectedItem!, p.Size.Value!.Value)));
        Assert.Equal(6m, look.Spacing.Value);
        look.Close();
        again.WindowState = WindowState.Maximized;
        again.Close();

        // opening and closing changed nothing but that
        var after = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
        foreach (var setting in saved.EnumerateObject().Where(s => s.Name != nameof(AppSettings.WindowMaximized)))
            Assert.True(Same(setting.Value, after.GetProperty(setting.Name)), $"{setting.Name}: {setting.Value} became {after.GetProperty(setting.Name)}");
        var third = Window(order.Dir);
        using var closedThird = new CloseAtEnd(third);
        Assert.Equal(WindowState.Maximized, third.WindowState);
    }

    // a share worked out again may differ in the last digits
    private static bool Same(JsonElement a, JsonElement b) =>
        a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number
            ? Math.Abs(a.GetDouble() - b.GetDouble()) < 1e-6
            : JsonElement.DeepEquals(a, b);

    [AvaloniaFact]
    public async Task Each_pane_shows_its_own_font_and_the_spacing_changes_every_row()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await ShowRecord(w, order);
        var records = Find<ListBox>(w, "Records");
        var fields = Find<RecordGrid>(w, "Fields");
        double Row() => records.GetRealizedContainers().First(c => c.IsVisible).Bounds.Height;
        Assert.Equal([12.5], Texts(records).Concat(Texts(fields)).Select(t => t.FontSize).Distinct());
        var before = Row();

        var look = OpenLook(w);
        var font = look.Panes[0].Family.Items.Cast<string>().ElementAt(1);
        look.Spacing.Value = 12;
        Draw(w);
        Assert.Equal(before + 10, Row(), 1.0);

        look.Panes[0].Size.Value = 20;
        look.Panes[1].Size.Value = 10;
        look.Panes[1].Family.SelectedItem = font;
        look.Panes[2].Size.Value = 17;
        Draw(w);
        Assert.NotEmpty(Texts(records));
        Assert.All(Texts(records), t => Assert.Equal(20, t.FontSize));
        Assert.All(Find<ListBox>(w, "PluginList").GetVisualDescendants().OfType<TextBlock>(), t => Assert.Equal(20, t.FontSize));
        Assert.All(Find<ColumnHeading>(w, "ListHeading").Children.OfType<TextBlock>(), t => Assert.Equal(20, t.FontSize));
        Assert.Contains(Texts(fields), t => t.TextDecorations != null); // a link, which sits in a button
        Assert.All(Texts(fields), t => Assert.Equal((10d, font), (t.FontSize, t.FontFamily.Name)));

        await ShowRawTab(w);
        var raw = Find<RawPane>(w, "RawView");
        Assert.NotEmpty(Texts(raw));
        Assert.All(Texts(raw), t => Assert.Equal((17d, new FontFamily(RawPane.Mono)), (t.FontSize, t.FontFamily)));

        // an emptied box changes nothing, and Reset puts all of it back
        look.Panes[0].Size.Value = null;
        Draw(w);
        Assert.All(Texts(records), t => Assert.Equal(20, t.FontSize));
        Click(look.ResetButton, Button.ClickEvent);
        Draw(w);
        Assert.Equal(before, Row(), 1.0);
        Assert.All(Texts(records), t => Assert.Equal(12.5, t.FontSize));
        Assert.Equal((0, 12.5m), (look.Panes[1].Family.SelectedIndex, look.Panes[1].Size.Value!.Value));
        w.Close(); // takes the small window with it
        Assert.Null(w.LookOpen);
    }

    [AvaloniaFact]
    public async Task The_lists_of_the_Mod_view_show_the_list_font()
    {
        using var made = new FileExportTests.Setup(("readme.txt", [1]));
        var w = Window(made.Game.Dir);
        using var closed = new CloseAtEnd(w);
        await w.OpenModAsync(made.Folder);
        OpenLook(w).Panes[0].Size.Value = 20;
        Draw(w);
        var tree = Find<ListBox>(w, "ModFiles").GetVisualDescendants().OfType<TextBlock>().ToList();
        Assert.NotEmpty(tree);
        Assert.All(tree, t => Assert.Equal(20, t.FontSize));
        foreach (var name in new[] { "FileFacts", "NamingRecords", "NamedFiles" }) Assert.Equal(20, Find<ListBox>(w, name).FontSize);
    }

    [AvaloniaFact]
    public async Task Dragging_a_heading_moves_the_lines_under_it_and_old_lines_let_go()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await ShowRecord(w, order);
        var records = Find<ListBox>(w, "Records");
        var fields = Find<RecordGrid>(w, "Fields");
        double First(Control pane) => Lines(pane).Select(l => l.ColumnDefinitions[0].ActualWidth).Distinct().Single();

        Assert.Equal(84, First(records), 1.0);
        Drag(w, Edge(Find<ColumnHeading>(w, "ListHeading"), 0), 40, 0);
        Assert.Equal(124, First(records), 1.0);
        Assert.Equal(300, First(fields), 1.0);
        Drag(w, Edge(fields, 0), -100, 0);
        Assert.Equal(200, First(fields), 1.0);

        // lines made after the drag have the new width, and the lines of earlier records aren't held on to
        var set = ColumnGrid.GetColumns(fields)!;
        var followers = new List<int>();
        for (int i = 0; i < 12; i++)
        {
            w.Go(i % 2 == 0 ? order.Setting : order.Misc);
            await w.Viewing;
            Draw(w);
            Assert.Equal(200, First(fields), 1.0);
            followers.Add(set.Followers);
        }
        Assert.True(followers[^1] > 1);
        Assert.Equal(followers[3], followers[^1]);
        w.Close();
    }

    [AvaloniaFact]
    public void A_damaged_file_opens_the_window_with_the_defaults_and_a_log_line()
    {
        using var order = new SessionTests.Order();
        var cfg = Directory.CreateDirectory(Path.Combine(order.Dir, "cfg")).FullName;
        var logFile = Path.Combine(order.Dir, "look.log");
        File.WriteAllText(Path.Combine(cfg, "settings.json"), """{ "RowSpacing": 9, "ListFont": { "Size": """);
        using (var log = new Logger(logFile, verbose: false, null))
        {
            var w = Window(order.Dir, log);
            Assert.Equal(new Thickness(8, 1), w.Resources["RowPadding"]);
            w.Close();
        }
        Assert.Contains("is damaged", Assert.Single(File.ReadAllLines(logFile), l => l.Contains(" WARN ")));
    }

    [Fact]
    public void Values_out_of_range_go_back_to_the_default_one_by_one()
    {
        using var order = new SessionTests.Order();
        var paths = new AppPaths(order.Dir, Path.DirectorySeparatorChar);
        File.WriteAllText(paths.SettingsFile, """
            { "DarkMode": false, "RowSpacing": 1e999, "ListFont": null, "RecordFont": { "Family": "x:/y#z", "Size": 11 },
              "RawFont": { "Size": 500 }, "ListColumns": [130, 1], "RawColumns": [90, 80, 0, 110], "ReferenceColumns": [130, 1, 1, 1], "FieldNameWidth": -4,
              "LeftPaneShare": 1.5, "PluginListShare": 0 }
            """);
        var logFile = Path.Combine(order.Dir, "s.log");
        AppSettings read;
        using (var log = new Logger(logFile, verbose: false, null)) read = new SettingsStore(paths, log).Load();
        var expected = new AppSettings { DarkMode = false, RecordFont = new() { Size = 11 } };
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(read));
        var lines = File.ReadAllLines(logFile).Where(l => l.Contains(" WARN ")).ToList();
        foreach (var name in new[] { "RowSpacing", "ListFont", "RecordFont", "RawFont", "ListColumns", "RawColumns", "ReferenceColumns", "FieldNameWidth", "LeftPaneShare", "PluginListShare" })
            Assert.Single(lines, l => l.Contains($": {name}"));
        Assert.Equal(10, lines.Count);
    }
}

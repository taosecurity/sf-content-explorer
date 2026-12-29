using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuildKit;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;

namespace ContentExplorer.Tests;

/// <summary>The plugin list and the record list, on made-up plugins and made-up rows.</summary>
public sealed class LeftPaneTests
{
    private static MainWindow Window(string dir)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var window = new MainWindow(new AppSession(new CliOptions(), Logger.Null, store, store.Load()));
        window.Show();
        return window;
    }

    // A failed check must still close the window, or its open plugins stop the temp folder being deleted.
    private sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    private static ListBox Box(MainWindow w, string name) => ControlExtensions.FindControl<ListBox>(w, name)!;
    private static RecordList List(MainWindow w) => (RecordList)Box(w, "Records").ItemsSource!;

    private static void Draw(MainWindow w)
    {
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    /// <summary>The text of each line the record list has made, top to bottom.</summary>
    private static List<string> Shown(MainWindow w) => Box(w, "Records").GetRealizedContainers()
        .Where(c => c.IsVisible).OrderBy(c => c.Bounds.Y)
        .Select(c => string.Join("|", c.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text)))
        .ToList();

    [AvaloniaFact]
    public async Task The_pane_lists_plugins_in_load_order_and_records_by_type()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        Draw(w);
        var index = w.OpenSession!.Index;

        var plugins = (IReadOnlyList<PluginLine>)Box(w, "PluginList").ItemsSource!;
        Assert.Equal(w.OpenSession.Plugins.Select((n, i) => new PluginLine(n, $"{index.CountIn(i)}")), plugins);

        // closed headings, one per type, whose counts add up to the index
        var list = List(w);
        var headings = list.Cast<TypeHeader>().ToList();
        Assert.Equal(headings.Select(h => h.Type).Order(StringComparer.Ordinal), headings.Select(h => h.Type));
        Assert.Equal(index.Count, headings.Sum(h => h.Count));
        Assert.Equal(index.Count, list.Records);
        Assert.Contains("▸ MISC  (3)", Shown(w));

        // Enter opens a heading; its records follow it with the FormID, EditorID and name the index gives
        var records = Box(w, "Records");
        var at = list.IndexOf(headings.Single(h => h.Type == "MISC"));
        records.SelectedIndex = at;
        records.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
        Draw(w);
        var misc = index.Find(order.Misc)!.Value;
        Assert.Contains("▾ MISC  (3)", Shown(w));
        Assert.Contains($"{misc.FormId}|Se_Misc|Made-up part", Shown(w));
        Assert.Equal(headings.Count + 3, list.Count);
        var line = (RecordLine)list[at + 1];
        Assert.Equal(at + 1, list.IndexOf(line));

        // Left closes it again
        records.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Left });
        Draw(w);
        Assert.Equal(headings.Count, list.Count);
        Assert.Equal(-1, list.IndexOf(line));

        // a click on a heading opens it too
        var container = records.ContainerFromIndex(at)!;
        var point = Avalonia.VisualExtensions.TranslatePoint(container, new(20, container.Bounds.Height / 2), w)!.Value;
        w.MouseDown(point, MouseButton.Left);
        w.MouseUp(point, MouseButton.Left);
        Draw(w);
        Assert.Equal(headings.Count + 3, list.Count);

        // another open replaces the pane
        await w.OpenAsync(new() { DataDir = order.Data, Plugins = [order.PluginFile("SeLight.esm")] });
        Draw(w);
        Assert.Equal([new("SeLight.esm", "1")], (IReadOnlyList<PluginLine>)Box(w, "PluginList").ItemsSource!);
        Assert.Equal("▸ MISC  (1)", Assert.Single(Shown(w)));
        List(w).SetOpen("MISC", true);
        Draw(w);
        // only chosen plugins: no game FormID, so the FormKey
        Assert.Contains($"{order.Light}|Se_LightMisc|", Shown(w));
        w.Close();
    }

    [AvaloniaFact]
    public void A_million_rows_make_only_the_visible_ones()
    {
        using var box = new Sandbox();
        var w = Window(box.Dir);
        int reads = 0;
        var list = new RecordList(1_000_000, _ => "MISC", row =>
        {
            reads++;
            return new(row, "MISC", row.ToString("X8"), $"Se_{row}", null);
        });
        w.ShowRecords(list);
        list.SetOpen("MISC", true);
        Draw(w);
        Assert.Equal(1_000_001, list.Count);
        Assert.Contains("00000000|Se_0|", Shown(w));

        Box(w, "Records").ScrollIntoView(list.Count - 1);
        Draw(w);
        Assert.Contains("000F423F|Se_999999|", Shown(w));
        Assert.InRange(Box(w, "Records").GetRealizedContainers().Count(), 1, 100);
        Assert.InRange(reads, 1, 1000);
        w.Close();
    }

    [Fact]
    public void Chosen_rows_are_grouped_by_type()
    {
        var list = new RecordList(6, row => row % 2 == 0 ? "WEAP" : "ARMO", row => new(row, "", "", null, null), [0, 2, 3]);
        Assert.Equal(3, list.Records);
        Assert.Equal([("ARMO", 1), ("WEAP", 2)], list.Cast<TypeHeader>().Select(h => (h.Type, h.Count)));
        list.SetOpen("WEAP", true);
        Assert.Equal([0, 2], list.OfType<RecordLine>().Select(l => l.Row));
        Assert.Equal(-1, list.SetOpen("MISC", true));
    }

    /// <summary>Rule T6: text from a plugin reaches the pane with its control characters as codes.</summary>
    [Fact]
    public void Plugin_text_is_escaped_in_the_list()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeOdd.esm", PluginStyle.Full, "test", "made-up odd names");
        var item = mod.MiscItems.AddNew("Se_Odd\u001bId");
        item.Name = "Two\r\nlines\u0007";
        order.Save(mod);
        order.Activate("SeOdd.esm");
        using var session = order.Open();
        var list = RecordList.Of(session.Index);
        list.SetOpen("MISC", true);
        var line = list.OfType<RecordLine>().Single();
        Assert.Equal((@"Se_Odd\u001bId", @"Two\r\nlines\u0007"), (line.EditorId, line.Name));
    }
}

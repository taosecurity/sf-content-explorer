using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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
using Mutagen.Bethesda.Plugins;

namespace ContentExplorer.Tests;

/// <summary>The window's Referenced by tab, on made-up plugins (ReferenceTests.LinkOrder).</summary>
public sealed class ReferencesTabTests
{
    private static MainWindow Window(string dir)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var window = new MainWindow(new AppSession(new CliOptions(), Logger.Null, store, store.Load()));
        window.Show();
        return window;
    }

    private sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    private static T Find<T>(MainWindow w, string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;
    private static void Click(MainWindow w, string name) => Find<Button>(w, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Front(MainWindow w, string tab) => Find<TabControl>(w, "RightTabs").SelectedItem = Find<TabItem>(w, tab);
    private static string? Status(MainWindow w) => Find<TextBlock>(w, "ReferenceStatus").Text;
    private static string? Notes(MainWindow w) => Find<TextBlock>(w, "ReferenceNotes") is { IsVisible: true } t ? t.Text : null;
    private static bool Shows(MainWindow w, string name) => Find<Control>(w, name).IsVisible;
    private static string? Title(MainWindow w) => Find<TextBlock>(w, "RecordTitle").Text;
    private static ListBox Box(MainWindow w) => Find<ListBox>(w, "References");
    private static RecordList? List(MainWindow w) => (RecordList?)Box(w).ItemsSource;

    /// <summary>The lines on the screen, their cells joined with |.</summary>
    private static List<string> Shown(MainWindow w) => Box(w).GetRealizedContainers().Where(c => c.IsVisible)
        .Select(c => string.Join("|", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text))).ToList();

    private static void Draw(MainWindow w)
    {
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static async Task Settle(MainWindow w)
    {
        await w.Viewing;
        await w.Linking;
        Draw(w);
    }

    private static async Task Open(MainWindow w, SessionTests.Order order)
    {
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        await w.Filtering;
        await Settle(w);
    }

    private static async Task Go(MainWindow w, FormKey key)
    {
        w.Go(key);
        await Settle(w);
    }

    private static void Tap(MainWindow w, int line)
    {
        var at = Box(w).ContainerFromIndex(line)!;
        var point = at.TranslatePoint(new(20, at.Bounds.Height / 2), w)!.Value;
        w.MouseDown(point, MouseButton.Left);
        w.MouseUp(point, MouseButton.Left);
    }

    private static int LineOf(MainWindow w, string editorId) =>
        List(w)!.ToList().FindIndex(l => l is RecordLine r && r.EditorId == editorId);

    [AvaloniaFact]
    public async Task The_tab_lists_who_points_at_the_record_and_a_click_opens_one()
    {
        using var made = new ReferenceTests.LinkOrder();
        var w = Window(made.Order.Dir);
        using var closed = new CloseAtEnd(w);
        var reads = 0;
        var reader = w.ReferenceReader;
        w.ReferenceReader = (session, dir, progress, cancel) => { reads++; return reader(session, dir, progress, cancel); };
        await Open(w, made.Order);
        await Go(w, made.Order.Misc);
        Assert.Equal(0, reads); // nothing is read until the tab is opened
        Front(w, "ReferencesTab");
        await Settle(w);

        var index = w.OpenSession!.Index;
        var to = w.OpenSession.ReadReferences(null).To(made.Order.Misc);
        Assert.Equal("9 record(s) point at this one. Click one to open it.", Status(w));
        Assert.Equal(to.Records.Select(r => r.FormKey.ToString()).Order(), List(w)!.OfType<ReferenceLine>().Select(l => index[l.Row].FormKey.ToString()).Order());
        Assert.StartsWith("1 more point(s) at it only in a copy that a later plugin overrides", Notes(w));
        Assert.DoesNotContain("couldn't be read", Notes(w));
        Assert.False(Shows(w, "ReferenceBusy"));
        Assert.False(Shows(w, "ReferenceStart"));

        // a heading per type; the FormID, EditorID, name, the record it sits in, and the plugin that wins
        string Id(string editorId) => index.FindEditorId(editorId).Single().FormId!;
        var shown = Shown(w);
        Assert.Contains("▾ COBJ  (2)", shown);
        Assert.Contains($"{Id("Re_KeptRenamed")}|Re_KeptRenamed|||ReLast.esm", shown);
        Assert.Contains($"{Id("Re_Quest")}|Re_Quest|||ReLinks.esm", shown);
        Assert.Contains(shown, l => l.EndsWith("|||DIAL Re_Topic|ReLinks.esm", StringComparison.Ordinal));
        Assert.Contains(shown, l => l.EndsWith("|||CELL Re_Outside|ReLinks.esm", StringComparison.Ordinal));
        Assert.True(Directory.Exists(Path.Combine(made.Order.Dir, "cfg", "cache")));

        // a heading closes, and a look at another tab leaves it closed
        Tap(w, 0);
        Draw(w);
        Assert.Contains("▸ COBJ  (2)", Shown(w));
        Front(w, "RecordTab");
        Front(w, "ReferencesTab");
        await Settle(w);
        Assert.Contains("▸ COBJ  (2)", Shown(w));

        // moving the selection stays on the record; a click and Enter open the other one, and Back comes back
        Box(w).SelectedIndex = LineOf(w, "Re_Perk");
        await Settle(w);
        Assert.Contains("Se_Misc", Title(w));
        Tap(w, LineOf(w, "Re_Perk"));
        await Settle(w);
        Assert.Contains("Re_Perk", Title(w));
        Assert.Equal(Find<TabItem>(w, "RecordTab"), Find<TabControl>(w, "RightTabs").SelectedItem); // its fields, not who points at it
        Front(w, "ReferencesTab");
        Assert.Equal("No record in the open load order points at this one.", Status(w));
        Assert.Empty(List(w)!);
        Assert.Null(Notes(w));
        Click(w, "BackButton");
        await Settle(w);
        Box(w).SelectedIndex = LineOf(w, "Re_Quest");
        Box(w).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await Settle(w);
        Assert.Contains("Re_Quest", Title(w));
        Assert.Equal(Find<TabItem>(w, "RecordTab"), Find<TabControl>(w, "RightTabs").SelectedItem);
        Front(w, "ReferencesTab");

        // a record that no plugin has can still be pointed at
        await Go(w, made.Missing);
        Assert.Contains("Re_Scripted", Shown(w).Single(l => !l.StartsWith('▾')));
        Assert.Equal(1, reads);

        // another load order: the tab is still in front, and reads again for its first record
        await Open(w, made.Order);
        Assert.Equal("Pick a record to see which records point at it.", Status(w));
        Assert.Null(List(w));
        Assert.Equal(1, reads);
        await Go(w, made.Order.Misc);
        Assert.Equal(2, reads);
        Assert.StartsWith("9 record(s)", Status(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Copies_that_cannot_be_read_and_a_bad_cache_folder_are_said()
    {
        using var made = new ReferenceTests.LinkOrder();
        made.Order.Change("ReLast.esm", "Re_Dropped", fields => fields.Append(("BFCB", [])));
        Directory.CreateDirectory(Path.Combine(made.Order.Dir, "cfg"));
        File.WriteAllText(Path.Combine(made.Order.Dir, "cfg", "cache"), "a file where the folder should be");
        var w = Window(made.Order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, made.Order);
        Front(w, "ReferencesTab");
        await Go(w, made.Order.Misc);
        Assert.StartsWith("10 record(s)", Status(w));
        Assert.Contains("The links of 1 record(s) in the load order couldn't be read in full", Notes(w));
        Assert.Contains("The links can't be saved in ", Notes(w));

        // the raw tab opens for a record that can't be read only in place of the record tab
        await Go(w, made.Dropped);
        Assert.Equal(Find<TabItem>(w, "ReferencesTab"), Find<TabControl>(w, "RightTabs").SelectedItem);
        Assert.StartsWith("No record", Status(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Reading_shows_how_far_it_is_and_can_be_cancelled_and_started_again()
    {
        using var made = new ReferenceTests.LinkOrder();
        var w = Window(made.Order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, made.Order);
        var reader = w.ReferenceReader;
        using var release = new ManualResetEventSlim();
        var reached = new TaskCompletionSource();
        w.ReferenceReader = (_, _, progress, cancel) =>
        {
            progress.Report(new("Reading links", "ReLinks.esm", 5, 10));
            reached.SetResult();
            release.Wait(TimeSpan.FromSeconds(30));
            cancel.ThrowIfCancellationRequested();
            throw new InvalidOperationException("it wasn't cancelled");
        };
        Front(w, "ReferencesTab");
        w.Go(made.Order.Misc);
        await reached.Task;
        Draw(w);
        Assert.StartsWith("Reading links: ReLinks.esm (5 of 10 records).", Status(w));
        Assert.Contains(Path.Combine(made.Order.Dir, "cfg", "cache"), Status(w));
        Assert.Equal(0.5, Find<ProgressBar>(w, "ReferenceBar").Value);
        Assert.True(Shows(w, "ReferenceBusy"));

        // another record meanwhile: the same read goes on
        var first = w.Linking;
        w.Go(made.Order.Quest);
        Assert.Same(first, w.Linking);

        Click(w, "ReferenceStop");
        Assert.Equal("Cancelling...", Status(w));
        release.Set();
        await Settle(w);
        Assert.StartsWith("Reading the links was cancelled", Status(w));
        Assert.False(Shows(w, "ReferenceBusy"));
        Assert.True(Shows(w, "ReferenceStart"));

        // only the button starts it again
        w.ReferenceReader = reader;
        await Go(w, made.Order.Misc);
        Assert.StartsWith("Reading the links was cancelled", Status(w));
        Click(w, "ReferenceStart");
        await Settle(w);
        Assert.StartsWith("9 record(s)", Status(w));
        Assert.False(Shows(w, "ReferenceStart"));
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_read_that_fails_says_why_and_can_be_started_again()
    {
        using var made = new ReferenceTests.LinkOrder();
        var w = Window(made.Order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, made.Order);
        var reader = w.ReferenceReader;
        w.ReferenceReader = (_, _, _, _) => throw new InvalidOperationException("made-up fault");
        Front(w, "ReferencesTab");
        await Go(w, made.Order.Misc);
        Assert.StartsWith("Reading the links failed: made-up fault", Status(w));
        w.ReferenceReader = reader;
        Click(w, "ReferenceStart");
        await Settle(w);
        Assert.StartsWith("9 record(s)", Status(w));
        w.Close();
    }

    /// <summary>The read ends late, and with an answer: it didn't see the cancel.</summary>
    [AvaloniaFact]
    public async Task Another_load_order_or_a_closed_window_drops_the_read()
    {
        using var made = new ReferenceTests.LinkOrder();
        var w = Window(made.Order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, made.Order);
        var reader = w.ReferenceReader;
        using var release = new ManualResetEventSlim();
        using var reading = new ManualResetEventSlim();
        ReferenceIndex Late(ContentSession session, string dir, IProgress<IndexProgress> progress, CancellationToken cancel)
        {
            var read = reader(session, dir, progress, CancellationToken.None);
            reading.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return read;
        }
        w.ReferenceReader = Late;
        Front(w, "ReferencesTab");
        w.Go(made.Order.Misc);
        Assert.True(reading.Wait(TimeSpan.FromSeconds(30)));
        var late = w.Linking;
        w.ReferenceReader = reader;
        await w.OpenAsync(new() { DataDir = made.Order.Data, Plugins = [made.Order.PluginFile("SeBase.esm")] });
        await Go(w, made.Order.Misc);
        var alone = Status(w);
        Assert.Contains("record(s) point at this one", alone);
        Assert.False(alone!.StartsWith('9'));
        release.Set();
        await late;
        Draw(w);
        Assert.Equal(alone, Status(w));

        // the window closes during a read
        await Open(w, made.Order);
        release.Reset();
        reading.Reset();
        w.ReferenceReader = Late;
        w.Go(made.Order.Misc);
        Assert.True(reading.Wait(TimeSpan.FromSeconds(30)));
        w.Close();
        release.Set();
        await w.Linking; // a fault in what follows the read would be thrown here
    }

    [AvaloniaFact]
    public void A_very_long_list_makes_only_the_lines_on_the_screen()
    {
        using var box = new Sandbox();
        var w = Window(box.Dir);
        using var closed = new CloseAtEnd(w);
        var reads = 0;
        var list = new RecordList(1_000_000, _ => "REFR", row =>
        {
            reads++;
            return new ReferenceLine(row, "REFR", row.ToString("X8"), null, null, "CELL Re_Room", "ReLinks.esm");
        });
        list.OpenAll();
        Front(w, "ReferencesTab");
        Box(w).ItemsSource = list;
        Draw(w);
        Box(w).ScrollIntoView(list.Count - 1);
        Draw(w);
        Assert.Contains("000F423F|||CELL Re_Room|ReLinks.esm", Shown(w));
        Assert.InRange(Box(w).GetRealizedContainers().Count(), 1, 100);
        Assert.InRange(reads, 1, 1000);
        w.Close();
    }
}

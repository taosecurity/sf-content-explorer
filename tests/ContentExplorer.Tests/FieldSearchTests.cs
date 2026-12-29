using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using BuildKit;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda;

namespace ContentExplorer.Tests;

/// <summary>Search inside field values, in Core and in the window, on made-up plugins (SessionTests.Order).</summary>
public sealed class FieldSearchTests
{
    private static (List<SearchHit> Hits, List<string> NotSearched, List<SearchBatch> Batches) Run(ContentSession session, string text)
    {
        var batches = new List<SearchBatch>();
        session.Search(text, batches.Add);
        return (batches.SelectMany(b => b.Hits).ToList(), batches.SelectMany(b => b.NotSearched).ToList(), batches);
    }

    private static string Found(IEnumerable<SearchHit> hits) => string.Join(" ", hits.Select(h => h.EditorId).Order(StringComparer.Ordinal));

    [Fact]
    public void Finds_text_numbers_and_linked_EditorIDs_in_any_field()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();

        // a link: the misc item's keyword, which only its earlier copy holds (the winner is a partial form)
        var (hits, missed, batches) = Run(session, "se_keyword");
        Assert.Empty(missed);
        Assert.Equal("Se_Keyword Se_Misc", Found(hits));
        Assert.StartsWith("MISC  Keywords[0]: Se_Keyword [", hits.Single(h => h.EditorId == "Se_Misc").Found);
        Assert.Equal(0, batches[0].Done);
        Assert.Equal(session.Index.Count, batches[^1].Done);
        Assert.All(batches, b => Assert.Equal(session.Index.Count, b.Total));

        // a number as the game uses it: the patch's value wins over the base's
        Assert.Equal("MISC  Value: 40", Run(session, "40").Hits.Single(h => h.EditorId == "Se_Misc").Found);
        Assert.DoesNotContain(Run(session, "25").Hits, h => h.Found == "MISC  Value: 25");

        // a name, once per record
        var named = Run(session, "made-up PART").Hits;
        Assert.Equal("MISC  Name: Made-up part", Assert.Single(named).Found);
        Assert.Equal(named[0].Row, Enumerable.Range(0, session.Index.Count).Single(r => session.Index[r].FormKey == order.Misc));

        // records under a cell or a quest are searched too: both cells' references link the misc item
        // (the tree shows a link to "any placeable object" by its FormKey alone: the search names it from the index)
        var placed = Run(session, "Se_Misc [").Hits;
        Assert.Equal(2, placed.Count);
        Assert.All(placed, h => Assert.StartsWith("REFR  Base: Se_Misc [", h.Found));
        Assert.Empty(Run(session, "nothing holds this").Hits);
    }

    [Fact]
    public void A_record_that_cannot_be_read_is_counted_and_named()
    {
        using var order = new SessionTests.Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        using var session = order.Open();

        var (hits, missed, _) = Run(session, "Se_Keyword");
        Assert.Equal("Se_Keyword Se_Misc", Found(hits));
        var line = Assert.Single(missed);
        Assert.Contains("Se_LightRenamed", line);
        Assert.Contains("can't be read", line);

        // found by its EditorID, it isn't also listed as not searched
        var (byName, none, _) = Run(session, "LightRenamed");
        Assert.Single(byName);
        Assert.Empty(none);
    }

    [Fact]
    public void A_text_too_long_to_search_whole_is_named()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeLong.esm", PluginStyle.Full, "test", "made-up long texts");
        mod.Messages.AddNew("Se_Whole").Description = new string('a', 2000);
        mod.Messages.AddNew("Se_CutText").Description = new string('a', 2001) + "hidden";
        order.Save(mod);
        order.Activate("SeBase.esm", "SeLong.esm");
        using var session = order.Open();

        var (hits, missed, _) = Run(session, "hidden");
        Assert.Empty(hits);
        var line = Assert.Single(missed);
        Assert.Contains("Se_CutText", line);
        Assert.EndsWith("only the first 2000 characters of Description were searched", line);

        // the note that says how much is cut isn't part of the text
        Assert.Empty(Run(session, "more character").Hits);
    }

    [Fact]
    public void Stops_when_asked_and_when_the_session_closes()
    {
        using var order = new SessionTests.Order();
        var session = order.Open();
        session.RecordsPerReport = 1;
        using var cancel = new CancellationTokenSource();
        var reports = 0;
        Assert.Throws<OperationCanceledException>(() => session.Search("Se", _ => { if (++reports == 2) cancel.Cancel(); }, cancel.Token));
        Assert.Equal(2, reports);

        reports = 0;
        Assert.Throws<OperationCanceledException>(() => session.Search("Se", _ => { if (++reports == 2) session.Dispose(); }));
        Assert.Equal(2, reports);
        session.Dispose(); // twice does no harm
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
    private static List<SearchHit> Listed(MainWindow w) => Find<ListBox>(w, "SearchResults").ItemsSource!.Cast<SearchHit>().ToList();
    private static string? Status(MainWindow w) => Find<TextBlock>(w, "SearchStatus") is { IsVisible: true } t ? t.Text : null;
    private static void Click(MainWindow w, string name) => Find<Button>(w, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Settle(MainWindow w)
    {
        await w.Filtering;
        await w.Searching;
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static async Task Open(MainWindow w, SessionTests.Order order)
    {
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        await Settle(w);
    }

    [AvaloniaFact]
    public async Task The_window_lists_the_matches_counts_them_and_goes_back()
    {
        using var order = new SessionTests.Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        Click(w, "SearchButton"); // nothing open: nothing happens
        Assert.Null(Status(w));
        await Open(w, order);

        Find<TextBox>(w, "SearchBox").Text = "Se_Keyword";
        Click(w, "SearchButton");
        await Settle(w);
        Assert.Equal("Se_Keyword Se_Misc", Found(Listed(w)));
        Assert.StartsWith($"{Listed(w).Count} match(es). Searched ", Status(w));
        Assert.Contains("1 record(s) with no match couldn't be searched in full", Status(w));
        Assert.True(Find<ListBox>(w, "NotSearched").IsVisible);
        Assert.False(Find<ListBox>(w, "Records").IsVisible);
        Assert.False(Find<Button>(w, "SearchStop").IsVisible);

        Click(w, "SearchClose");
        Assert.True(Find<ListBox>(w, "Records").IsVisible);
        Assert.False(Find<ListBox>(w, "SearchResults").IsVisible);
        Assert.False(Find<ListBox>(w, "NotSearched").IsVisible);
        Assert.Null(Status(w));

        // typing a filter also goes back to the record list
        Click(w, "SearchButton");
        await Settle(w);
        Find<TextBox>(w, "FilterBox").Text = "type:MISC";
        await Settle(w);
        Assert.True(Find<ListBox>(w, "Records").IsVisible);
        Assert.Null(Status(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task The_list_fills_as_the_search_goes_and_stop_keeps_it()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);

        using var release = new ManualResetEventSlim();
        var sent = new TaskCompletionSource();
        w.Searcher = (_, _, report, cancel) =>
        {
            report(new(5, 9, [new(0, "000800", "Se_First", null, "MISC  EditorID: Se_First")], []));
            sent.SetResult();
            release.Wait(TimeSpan.FromSeconds(30));
            cancel.ThrowIfCancellationRequested();
        };
        Find<TextBox>(w, "SearchBox").Text = "Se";
        Click(w, "SearchButton");
        await sent.Task;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Se_First", Found(Listed(w)));
        Assert.Equal("Searching: 5 of 9 record(s), 1 match(es) so far", Status(w));
        Assert.True(Find<ProgressBar>(w, "SearchBar").IsVisible);

        Click(w, "SearchStop");
        release.Set();
        await Settle(w);
        Assert.Equal("Search stopped after 5 of 9 record(s). 1 match(es) listed.", Status(w));
        Assert.Equal("Se_First", Found(Listed(w)));
        Assert.False(Find<ProgressBar>(w, "SearchBar").IsVisible);
        w.Close();
    }
}

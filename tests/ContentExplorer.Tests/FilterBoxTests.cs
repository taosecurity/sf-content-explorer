using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>The filter box, its switches and the saved filters, on made-up plugins (SessionTests.Order): SeBase.esm is
/// plugin 0, SeMedium.esm 1, SeLight.esm 2 and SePatch.esm 3, which overrides one misc item of each of the others.</summary>
public sealed class FilterBoxTests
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
    private static RecordList List(MainWindow w) => (RecordList)Find<ListBox>(w, "Records").ItemsSource!;
    private static string? Status(MainWindow w) => Find<TextBlock>(w, "FilterStatus") is { IsVisible: true } t ? t.Text : null;
    /// <summary>How many the filter found, as the box says it.</summary>
    private static string? Matches(MainWindow w) => Find<TextBlock>(w, "FilterCount").Text;
    private static string Found(MainWindow w) => string.Join(" ", List(w).OfType<RecordLine>().Select(l => l.EditorId).Order(StringComparer.Ordinal));
    private static void Click(MainWindow w, string name) => Find<Button>(w, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Settle(MainWindow w)
    {
        await w.Filtering;
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static async Task Type(MainWindow w, string text)
    {
        Find<TextBox>(w, "FilterBox").Text = text;
        await Settle(w);
    }

    private static Task Open(MainWindow w, SessionTests.Order order) => w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });

    /// <summary>The user, 2026-12-28: "yes add the Clear buttons that way".</summary>
    [AvaloniaFact]
    public async Task The_clear_button_and_Esc_empty_the_box_the_cursor_is_in()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        await s.Open(order.Misc);
        TextBox filter = s.Find<TextBox>("FilterBox"), search = s.Find<TextBox>("SearchBox"), find = s.Find<TextBox>("FindBox");
        (bool, bool) Buttons() => (s.Find<Button>("FilterClear").IsVisible, s.Find<Button>("SearchClear").IsVisible);
        Assert.Equal((false, false), Buttons());

        filter.Text = "type:MISC";
        await Settle(s.W);
        search.Text = "Se_Keyword";
        s.Click("SearchButton");
        await s.W.Searching;
        find.Text = "name";
        s.Draw();
        Assert.Equal((true, true), Buttons());
        var hits = s.Find<ListBox>("SearchResults").ItemCount;
        Assert.True(hits > 0);

        // in the search box only the words go, and the results stay until "Close results"
        search.Focus();
        s.Press(Avalonia.Input.Key.Escape);
        Assert.Equal(("type:MISC", "", "name"), (filter.Text, search.Text, find.Text));
        Assert.Equal((true, false), Buttons());
        Assert.True(s.Find<ListBox>("SearchResults").IsVisible);
        Assert.Equal(hits, s.Find<ListBox>("SearchResults").ItemCount);
        search.Text = "again";
        s.Click("SearchClear");
        Assert.Equal("", search.Text);
        Assert.True(search.IsFocused);
        Assert.True(s.Find<ListBox>("SearchResults").IsVisible);
        s.Press(Avalonia.Input.Key.Escape); // an empty box takes the key too, so it empties no other one
        Assert.Equal(("type:MISC", "name"), (filter.Text, find.Text));

        filter.Focus();
        s.Press(Avalonia.Input.Key.Escape);
        await Settle(s.W);
        Assert.Equal(("", "name"), (filter.Text, find.Text));
        Assert.Null(Matches(s.W));
        filter.Text = "Se_*";
        s.Click("FilterClear");
        await Settle(s.W);
        Assert.Equal("", filter.Text);
        Assert.Equal((false, false), Buttons());

        // the cursor in the find box, or in a list
        find.Focus();
        s.Press(Avalonia.Input.Key.Escape);
        Assert.Equal("", find.Text);
    }

    [AvaloniaFact]
    public async Task Esc_in_the_search_box_does_not_stop_a_search()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        await s.Open();
        using var go = new ManualResetEventSlim();
        var stopped = false;
        s.W.Searcher = (_, _, _, cancel) =>
        {
            go.Wait(TimeSpan.FromSeconds(20));
            stopped = cancel.IsCancellationRequested;
        };
        s.Find<TextBox>("SearchBox").Text = "Se";
        s.Click("SearchButton");
        s.Find<TextBox>("SearchBox").Focus();
        s.Press(Avalonia.Input.Key.Escape);
        Assert.Equal("", s.Find<TextBox>("SearchBox").Text);
        Assert.True(s.Find<Button>("SearchStop").IsVisible);
        go.Set();
        await s.W.Searching;
        Assert.False(stopped);
        Assert.StartsWith("0 match(es).", s.Find<TextBlock>("SearchStatus").Text);
    }

    [AvaloniaFact]
    public async Task Typing_filters_the_list_and_counts_the_rows_it_holds()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        await Settle(w);
        var all = List(w);
        Assert.Null(Status(w));
        Assert.Contains("/regex/", (string)ToolTip.GetTip(Find<TextBox>(w, "FilterBox"))!);

        await Type(w, "type:MISC");
        Assert.Equal("Se_LightRenamed Se_MediumRenamed Se_Misc", Found(w)); // headings open
        Assert.Equal(3, List(w).Records);
        Assert.Equal("3 found", Matches(w));

        // a bad filter says so in words and leaves the list alone
        var shown = List(w);
        await Type(w, "type:MISC /se");
        Assert.Contains("isn't closed", Status(w));
        Assert.Same(shown, List(w));

        Assert.Null(Matches(w));
        await Type(w, "");
        Assert.Same(all, List(w));
        Assert.Null(Status(w));
        Assert.Null(Matches(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task The_switches_narrow_the_list()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);

        Find<ComboBox>(w, "KindBox").SelectedIndex = (int)RecordKind.Overrides;
        await Settle(w);
        Assert.Equal("Se_LightRenamed Se_MediumRenamed Se_Misc", Found(w));

        Find<ComboBox>(w, "KindBox").SelectedIndex = (int)RecordKind.All;
        Find<CheckBox>(w, "SelectedOnly").IsChecked = true;
        await Settle(w);
        Assert.StartsWith("No plugin is selected", Status(w));
        Assert.Equal("0 found", Matches(w));

        var plugins = Find<ListBox>(w, "PluginList");
        plugins.Selection.Select(2); // SeLight.esm
        await Settle(w);
        Assert.Equal("Se_LightRenamed", Found(w));
        plugins.Selection.Select(1); // and SeMedium.esm
        await Settle(w);
        Assert.Equal("Se_LightRenamed Se_MediumRenamed", Found(w));
        Assert.Equal("2 found", Matches(w));

        // another load order: the box and switches still hold, on the new plugins
        Find<CheckBox>(w, "SelectedOnly").IsChecked = false;
        Find<TextBox>(w, "FilterBox").Text = "type:MISC";
        await w.OpenAsync(new() { DataDir = order.Data, Plugins = [order.PluginFile("SeLight.esm")] });
        await Settle(w);
        Assert.Equal("1 found", Matches(w));
        Assert.Equal(1, List(w).Records);
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_new_keystroke_cancels_the_run_before_it()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        await Settle(w);

        using var release = new ManualResetEventSlim();
        var older = new TaskCompletionSource<CancellationToken>();
        var run = w.Filterer;
        w.Filterer = (index, text, switches, cancel) =>
        {
            if (text != "Se_Misc") return run(index, text, switches, cancel);
            older.SetResult(cancel);
            release.Wait(TimeSpan.FromSeconds(30));
            return run(index, text, switches, default); // ends late, with rows
        };
        Find<TextBox>(w, "FilterBox").Text = "Se_Misc";
        var first = w.Filtering;
        var token = await older.Task;
        await Type(w, "Se_Quest");
        Assert.True(token.IsCancellationRequested);
        release.Set();
        await first;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Se_Quest", Found(w));
        Assert.Equal("1 found", Matches(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Saved_filters_survive_a_restart()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        Click(w, "SaveFilter"); // nothing to keep
        Assert.Empty((IReadOnlyList<string>)Find<ListBox>(w, "SavedBox").ItemsSource!);
        await Type(w, "Se_*");
        Find<ComboBox>(w, "KindBox").SelectedIndex = (int)RecordKind.Overrides;
        Click(w, "SaveFilter");
        Click(w, "SaveFilter"); // once is enough
        w.Close();

        var again = Window(order.Dir);
        using var closedAgain = new CloseAtEnd(again);
        await Open(again, order);
        var saved = Find<ListBox>(again, "SavedBox");
        Assert.Equal(["Se_*  (overrides only)"], (IReadOnlyList<string>)saved.ItemsSource!);
        saved.SelectedIndex = 0;
        await Settle(again);
        Assert.Equal("Se_*", Find<TextBox>(again, "FilterBox").Text);
        Assert.Equal((int)RecordKind.Overrides, Find<ComboBox>(again, "KindBox").SelectedIndex);
        Assert.Equal("Se_LightRenamed Se_MediumRenamed Se_Misc", Found(again));

        Click(again, "RemoveFilter");
        Assert.Empty((IReadOnlyList<string>)saved.ItemsSource!);
        again.Close();

        var third = Window(order.Dir);
        using var closedThird = new CloseAtEnd(third);
        Assert.Empty((IReadOnlyList<string>)Find<ListBox>(third, "SavedBox").ItemsSource!);
        third.Close();
    }

    [AvaloniaFact]
    public async Task A_saved_filter_can_be_picked_again_after_the_box_changed()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        await Type(w, "type:MISC");
        Click(w, "SaveFilter");
        var saved = Find<ListBox>(w, "SavedBox");
        Assert.Equal(0, saved.SelectedIndex);
        Assert.True(Find<Button>(w, "RemoveFilter").IsEnabled);

        await Type(w, "Se_Quest");
        Assert.Equal(-1, saved.SelectedIndex); // the box no longer holds it
        Assert.False(Find<Button>(w, "RemoveFilter").IsEnabled);
        saved.SelectedIndex = 0;
        await Settle(w);
        Assert.Equal("type:MISC", Find<TextBox>(w, "FilterBox").Text);
        Assert.Equal("3 found", Matches(w));

        Find<ComboBox>(w, "KindBox").SelectedIndex = (int)RecordKind.New;
        Assert.Equal(-1, saved.SelectedIndex);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Saving_a_filter_leaves_the_search_results_alone()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        await Type(w, "type:MISC");
        Find<TextBox>(w, "SearchBox").Text = "Se_Keyword";
        Click(w, "SearchButton");
        await w.Searching;
        Dispatcher.UIThread.RunJobs();
        Click(w, "SaveFilter");
        await Settle(w);
        Assert.Equal(0, Find<ListBox>(w, "SavedBox").SelectedIndex);
        Assert.True(Find<ListBox>(w, "SearchResults").IsVisible);
        Assert.NotEmpty(Find<ListBox>(w, "SearchResults").ItemsSource!);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Two_windows_keep_each_others_saved_filters()
    {
        using var order = new SessionTests.Order();
        var first = Window(order.Dir);
        using var closedFirst = new CloseAtEnd(first);
        var second = Window(order.Dir);
        using var closedSecond = new CloseAtEnd(second);
        await Type(first, "Se_A*");
        Click(first, "SaveFilter");
        await Type(second, "Se_B*");
        Click(second, "SaveFilter");
        Assert.Equal(["Se_A*", "Se_B*"], (IReadOnlyList<string>)Find<ListBox>(second, "SavedBox").ItemsSource!);
        first.Close(); // it never saw the second one's

        var third = Window(order.Dir);
        using var closedThird = new CloseAtEnd(third);
        var saved = Find<ListBox>(third, "SavedBox");
        Assert.Equal(["Se_A*", "Se_B*"], (IReadOnlyList<string>)saved.ItemsSource!);
        saved.SelectedIndex = 0;
        Click(third, "RemoveFilter");
        second.Close(); // it still lists the removed one
        third.Close();

        var last = Window(order.Dir);
        using var closedLast = new CloseAtEnd(last);
        Assert.Equal(["Se_B*"], (IReadOnlyList<string>)Find<ListBox>(last, "SavedBox").ItemsSource!);
        last.Close();
    }

    [AvaloniaFact]
    public async Task A_filter_that_could_not_be_saved_or_removed_says_so_and_can_be_tried_again()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        var saved = Find<ListBox>(w, "SavedBox");
        IReadOnlyList<string> Listed() => (IReadOnlyList<string>)saved.ItemsSource!;
        string? Said() => Find<TextBlock>(w, "SavedStatus") is { IsVisible: true } t ? t.Text : null;
        await Type(w, "Se_A*");
        Click(w, "SaveFilter");
        Assert.Null(Said());

        // a folder where the temporary file goes: nothing can be written, on Windows or Linux
        var file = Path.Combine(order.Dir, "cfg", "settings.json");
        Directory.CreateDirectory(file + ".tmp");
        Click(w, "RemoveFilter");
        Assert.Equal(["Se_A*"], Listed());
        Assert.Equal(0, saved.SelectedIndex);
        Assert.Contains(file, Said());
        await Type(w, "Se_B*");
        Click(w, "SaveFilter");
        Assert.Equal(["Se_A*"], Listed());
        Assert.Equal(-1, saved.SelectedIndex);
        Assert.Contains(file, Said());

        Directory.Delete(file + ".tmp");
        Click(w, "SaveFilter");
        Assert.Equal(["Se_A*", "Se_B*"], Listed());
        Assert.Null(Said());
        w.Close();

        var next = Window(order.Dir);
        using var closedNext = new CloseAtEnd(next);
        Assert.Equal(["Se_A*", "Se_B*"], (IReadOnlyList<string>)Find<ListBox>(next, "SavedBox").ItemsSource!);
        next.Close();
    }

    [Fact]
    public void Damaged_saved_filters_are_left_out()
    {
        var settings = new AppSettings { SavedFilters = [new() { Text = "Se_*" }, null!, new() { Kind = (RecordKind)9 }] };
        Assert.Single(settings.Normalize());
        Assert.Equal("Se_*", Assert.Single(settings.SavedFilters).Text);
        settings.SavedFilters = null!;
        Assert.Single(settings.Normalize());
        Assert.Empty(settings.SavedFilters);
    }
}

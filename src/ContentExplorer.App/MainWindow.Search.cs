using System.Globalization;
using Avalonia.Collections;
using Avalonia.Input;
using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

// Search inside field values. The search itself is Core's (ContentSession.Search); the results take the record list's
// place while they show.
internal sealed partial class MainWindow
{
    private CancellationTokenSource? _searching;
    private readonly AvaloniaList<SearchHit> _hits = [];
    private readonly AvaloniaList<string> _notSearched = [];
    private int _searched, _toSearch;

    /// <summary>ContentSession.Search; a test puts its own here to hold a search at a known point.</summary>
    internal Action<ContentSession, string, Action<SearchBatch>, CancellationToken> Searcher { get; set; }
        = (session, text, report, cancel) => session.Search(text, report, cancel);

    /// <summary>The newest search; it ends when the list and status show how it ended, or a newer one has taken over.</summary>
    internal Task Searching { get; private set; } = Task.CompletedTask;

    private void SetUpSearch()
    {
        SearchResults.ItemsSource = _hits;
        NotSearched.ItemsSource = _notSearched;
        SearchButton.Click += (_, _) => Search();
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Search();
            e.Handled = true;
        };
        Clearable(SearchBox, SearchClear, "search");
        SearchStop.Click += (_, _) => _searching?.Cancel();
        SearchClose.Click += (_, _) => CloseSearch();
        ShowResults(false);
    }

    private void Search()
    {
        var text = SearchBox.Text ?? "";
        if (text.Length == 0 || OpenSession is not { } session) return;
        CloseSearch();
        var cancel = _searching = new CancellationTokenSource();
        ShowResults(true);
        ShowSearching(true);
        SearchBar.IsIndeterminate = true;
        ShowSearchStatus("Searching...");
        Searching = SearchAsync(session, text, cancel);
    }

    private async Task SearchAsync(ContentSession session, string text, CancellationTokenSource cancel)
    {
        var searcher = Searcher;
        var token = cancel.Token;
        var progress = new Progress<SearchBatch>(batch =>
        {
            if (_searching != cancel) return; // a report from a search that was closed
            _hits.AddRange(batch.Hits);
            _notSearched.AddRange(batch.NotSearched);
            NotSearched.IsVisible = _notSearched.Count > 0;
            (_searched, _toSearch) = (batch.Done, batch.Total);
            if (batch.Done == 0) return;
            SearchBar.IsIndeterminate = false;
            SearchBar.Value = (double)batch.Done / batch.Total;
            ShowSearchStatus(Invariant($"Searching: {_searched:N0} of {_toSearch:N0} record(s), {_hits.Count:N0} match(es) so far"));
        });
        try
        {
            await Task.Run(() => searcher(session, text, ((IProgress<SearchBatch>)progress).Report, token), token);
            if (_searching != cancel) return;
            var end = Invariant($"{_hits.Count:N0} match(es). Searched {_searched:N0} record(s).");
            if (_notSearched.Count > 0)
                end += Invariant($" {_notSearched.Count:N0} record(s) with no match couldn't be searched in full; they are listed below.");
            ShowSearchStatus(end);
        }
        catch (OperationCanceledException)
        {
            if (_searching == cancel)
                ShowSearchStatus(Invariant($"Search stopped after {_searched:N0} of {_toSearch:N0} record(s). {_hits.Count:N0} match(es) listed."));
        }
        catch (Exception e)
        {
            _session.Log.Error("Search failed", e);
            if (_searching == cancel)
                ShowSearchStatus(Failed("Search", e));
        }
        finally
        {
            if (_searching == cancel)
            {
                ShowSearching(false);
                _searching = null;
                _session.Log.Info(Invariant($"Search ended: {_hits.Count} match(es), {_searched} of {_toSearch} record(s), {_notSearched.Count} not searched in full."));
            }
            cancel.Dispose();
        }
    }

    /// <summary>Stops the search, forgets its results and shows the record list again.</summary>
    private void CloseSearch()
    {
        _searching?.Cancel(); // its own run disposes it
        _searching = null;
        _hits.Clear();
        _notSearched.Clear();
        (_searched, _toSearch) = (0, 0);
        NotSearched.IsVisible = false;
        ShowResults(false);
        ShowSearching(false);
        ShowSearchStatus(null);
    }

    private void ShowResults(bool results)
    {
        SearchResults.IsVisible = results;
        SearchClose.IsVisible = results;
        Records.IsVisible = !results;
        ListHeading.ShowTitles("FormID", "EditorID", results ? "Found in" : "Name");
    }

    private void ShowSearching(bool busy)
    {
        SearchStop.IsVisible = busy;
        SearchBar.IsVisible = busy;
    }

    private void ShowSearchStatus(string? text)
    {
        SearchStatus.Text = text;
        SearchStatus.IsVisible = text != null;
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}

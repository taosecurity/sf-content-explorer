using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.App;

// The record view: what is picked in the record list or the search results, what the links lead to, and Back and
// Forward. The fields come from Core (ContentSession.View).
internal sealed partial class MainWindow
{
    private CancellationTokenSource? _viewing;
    private readonly List<FormKey> _history = [];
    private int _at = -1;

    /// <summary>ContentSession.ViewCopies; a test puts its own here to hold a read at a known point.</summary>
    internal Func<ContentSession, FormKey, CancellationToken, RecordView?> Viewer { get; set; }
        = (session, key, cancel) => session.ViewCopies(key, cancel);

    /// <summary>The newest read; it ends when the view shows its record, or a newer one has taken over.</summary>
    internal Task Viewing { get; private set; } = Task.CompletedTask;

    private void SetUpRecord()
    {
        Records.SelectionChanged += (_, e) =>
        {
            if (Records.ItemsSource is RecordList { Refreshing: true }) return; // nothing was picked
            Pick(LastPicked(e.AddedItems)); // several can be picked, for an export
        };
        LimitSelectAll(Records, "Export, All listed records exports it without a selection.");
        SearchResults.SelectionChanged += (_, _) => Pick((SearchResults.SelectedItem as SearchHit)?.Row);
        // a tap on the line that is already selected goes back to it after a link
        Records.Tapped += (_, e) =>
        {
            // a Ctrl+click that takes a record out of the selection doesn't go to it
            if ((e.Source as StyledElement)?.DataContext is RecordLine line && Records.SelectedItems!.Contains(line)) Pick(line.Row);
        };
        SearchResults.Tapped += (_, e) => Pick(((e.Source as StyledElement)?.DataContext as SearchHit)?.Row);
        Fields.Follow += Go;
        BackButton.Click += (_, _) => Step(-1);
        ForwardButton.Click += (_, _) => Step(1);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Left or Key.Right)) return;
            Step(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The longest list that Ctrl+A selects. Avalonia takes a selection apart line by line at the next click: 0.6
    /// seconds for 60,000 lines, 5.5 for 180,000.</summary>
    internal static int MostSelected { get; set; } = 20_000;

    /// <param name="instead">what the user can do in a list that is longer</param>
    private void LimitSelectAll(ListBox list, string instead) => list.AddHandler(KeyDownEvent, (_, e) =>
    {
        if (e.Key != Key.A || e.KeyModifiers != KeyModifiers.Control || list.ItemCount <= MostSelected) return;
        e.Handled = true;
        if (_exporting == null) ShowExport(Invariant($"The list is too long to select all of it (over {MostSelected:N0} lines). ") + instead);
    }, RoutingStrategies.Tunnel);

    // From the end, and only until the first record: "select all" adds more lines than should be read.
    private static int? LastPicked(System.Collections.IList added)
    {
        for (int i = added.Count - 1; i >= 0; i--)
            if (added[i] is RecordLine line) return line.Row;
        return null;
    }

    private void Pick(int? row)
    {
        if (row is { } at && OpenSession is { } session && at < session.Index.Count) Go(session.Index[at].FormKey);
    }

    /// <summary>Shows a record and puts it in the history, in place of what was forward of here.</summary>
    internal void Go(FormKey key)
    {
        LeaveFileTab();
        if (_at >= 0 && _history[_at] == key) return;
        _history.RemoveRange(_at + 1, _history.Count - _at - 1);
        _history.Add(key);
        _at++;
        Load(key);
    }

    private void Step(int by)
    {
        var to = _at + by;
        if (to < 0 || to >= _history.Count) return;
        _at = to;
        LeaveFileTab();
        Load(_history[to]);
    }

    // a picked record is what to look at
    private void LeaveFileTab()
    {
        if (RightTabs.SelectedItem == FileTab) RightTabs.SelectedItem = RecordTab;
    }

    private void Load(FormKey key)
    {
        if (OpenSession is not { } session) return;
        BackButton.IsEnabled = _at > 0;
        ForwardButton.IsEnabled = _at < _history.Count - 1;
        _viewing?.Cancel(); // its own run disposes it
        var cancel = _viewing = new CancellationTokenSource();
        ShowHeading(null);
        Fields.Clear();
        ShowRecordStatus("Reading the record...");
        Viewing = LoadAsync(session, key, cancel);
        ClearRaw();
        ShowRaw();
        ShowReferences();
        ShowNamedFiles();
    }

    private async Task LoadAsync(ContentSession session, FormKey key, CancellationTokenSource cancel)
    {
        var viewer = Viewer;
        var token = cancel.Token;
        try
        {
            var view = await Task.Run(() => viewer(session, key, token), token);
            if (_viewing != cancel) return; // a newer read has the view now
            if (view == null)
            {
                ShowRecordStatus("The open load order has no such record.");
                return;
            }
            ShowHeading(view, session.Index.Find(key));
            Fields.Show(view.Columns, view.Rows, view.Compared);
            var note = view.Rows.Any(HasDefault) ? ["\"Not in the file\": the record leaves that field out, and the value is the one Mutagen gives for it."] : Array.Empty<string>();
            ShowRecordStatus(string.Join("\n", view.Problems.Concat(note)), view.Problems.Count > 0);
            PickTab(view.Rows.Count == 0 || view.Compared.Any(c => c is { Winner: true, Read: false })); // the winning copy can't be read
        }
        catch (OperationCanceledException) { } // a newer read, or the window closed
        catch (Exception e)
        {
            _session.Log.Error("Reading a record failed", e);
            if (_viewing == cancel)
                ShowRecordStatus(Failed("Reading the record", e));
        }
        finally
        {
            if (_viewing == cancel) _viewing = null;
            cancel.Dispose();
        }
    }

    private static bool HasDefault(FieldRow row) => row.Cells.Any(c => c.Any(p => p.NotInFile)) || row.Children.Any(HasDefault);

    private void ClearRecord()
    {
        _viewing?.Cancel();
        _viewing = null;
        _history.Clear();
        _at = -1;
        BackButton.IsEnabled = ForwardButton.IsEnabled = false;
        ShowHeading(null);
        Fields.Clear();
        ShowNothingPicked();
        ClearRaw();
        ShowNamedFiles();
    }

    // beside a mod's files, the records are one click away, and nothing else says so
    private void ShowNothingPicked() => ShowRecordStatus(!ModFiles.IsVisible ? "Pick a record to see its fields."
        : OpenSession == null ? "This mod has no open plugin, so there are no records to show."
        : "To see records, click Records above the list on the left. For one plugin's own records, click the plugin under Plugins, then Show this plugin's records.");

    private void ShowRecordStatus(string text, bool attention = false) => (RecordStatus.Text, RecordStatus.Attention) = (text, attention);

    /// <summary>The record on one line: its EditorID, name, type and FormID, and the plugins that have it. What has no
    /// room there is in the tooltip.</summary>
    private void ShowHeading(RecordView? view, RecordEntry? entry = null)
    {
        var (id, name) = (SafeText.OneLine(entry?.EditorId), SafeText.OneLine(entry?.Name));
        var number = entry is { } e ? $"{SafeText.OneLine(e.Type)} {e.FormId ?? SafeText.OneLine(e.FormKey.ToString())}" : null;
        var hasId = !string.IsNullOrEmpty(id);
        (RecordTitle.Text, RecordName.Text, RecordId.Text, RecordSources.Text) = (hasId ? id : number, name, hasId ? number : null, view?.Sources);
        foreach (var part in new[] { RecordTitle, RecordName, RecordId, RecordSources }) part.IsVisible = !string.IsNullOrEmpty(part.Text);
        ToolTip.SetTip(RecordLine, view == null ? null : $"{view.Title}\n{view.Sources}");
    }
}

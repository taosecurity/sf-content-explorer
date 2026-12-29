using System.Globalization;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.App;

// The raw tab: the subrecords of the record the view shows. They are read only while the tab is open.
internal sealed partial class MainWindow
{
    private const string NothingPicked = "Pick a record to see its subrecords.";
    private CancellationTokenSource? _rawing;
    private FormKey? _rawShown; // the record the tab shows or is reading
    private bool _autoRaw;      // the raw tab was opened for a record Mutagen can't read

    /// <summary>ContentSession.Raw; a test puts its own here to hold a read at a known point.</summary>
    internal Func<ContentSession, FormKey, RecordCopy, CancellationToken, RawView> RawViewer { get; set; }
        = (session, key, copy, cancel) => session.Raw(key, copy, cancel);

    /// <summary>The newest raw read; it ends when the tab shows its copy, or a newer one has taken over.</summary>
    internal Task Rawing { get; private set; } = Task.CompletedTask;

    private void SetUpRaw()
    {
        RightTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != RightTabs) return; // the lists inside a tab report their selections up to here
            _autoRaw = false;
            ShowRaw();
            ShowReferences();
            ShowFound();
        };
        RawView.CopyPicked += picked => { if (_rawShown is { } key) LoadRaw(key, picked); };
        RawView.Clear(NothingPicked);
    }

    private void ShowRaw()
    {
        if (RightTabs.SelectedItem != RawTab || _at < 0 || _rawShown == _history[_at]) return;
        LoadRaw(_history[_at], 0);
    }

    /// <summary>Goes from the record tab to the raw one for a record the view can't show, and back for the next one it can.</summary>
    private void PickTab(bool unreadable)
    {
        if (unreadable && RightTabs.SelectedItem == RecordTab)
        {
            RightTabs.SelectedItem = RawTab;
            _autoRaw = true;
        }
        else if (!unreadable && _autoRaw) RightTabs.SelectedItem = RecordTab;
    }

    private void ClearRaw(string status = NothingPicked)
    {
        _rawing?.Cancel(); // its own run disposes it
        _rawing = null;
        _rawShown = null;
        RawView.Clear(status);
    }

    private void LoadRaw(FormKey key, int picked)
    {
        if (OpenSession is not { } session) return;
        _rawing?.Cancel();
        var cancel = _rawing = new CancellationTokenSource();
        _rawShown = key;
        RawView.Wait("Reading the raw bytes...");
        Rawing = LoadRawAsync(session, key, picked, cancel);
    }

    private async Task LoadRawAsync(ContentSession session, FormKey key, int picked, CancellationTokenSource cancel)
    {
        var viewer = RawViewer;
        var token = cancel.Token;
        try
        {
            var shown = await Task.Run(() => ReadRaw(session, key, picked, viewer, token), token);
            if (_rawing != cancel) return; // a newer read has the tab now
            if (shown is var (copies, lines, status, attention)) RawView.Show(copies, picked, lines, status, attention);
            else RawView.Clear("The open load order has no such record.");
        }
        catch (OperationCanceledException) { } // a newer read, or the window closed
        catch (ObjectDisposedException) { }    // another load order was opened
        catch (Exception e)
        {
            _session.Log.Error("Reading a record's raw bytes failed", e);
            if (_rawing == cancel)
                RawView.Wait(Failed("Reading the raw bytes", e));
        }
        finally
        {
            if (_rawing == cancel) _rawing = null;
            cancel.Dispose();
        }
    }

    // the winning copy is first in the picker
    private static (List<string> Copies, RawLines Lines, string Status, bool Attention)? ReadRaw(ContentSession session, FormKey key, int picked,
        Func<ContentSession, FormKey, RecordCopy, CancellationToken, RawView> viewer, CancellationToken cancel)
    {
        if (session.Index.Find(key) is not { } entry) return null;
        var copies = entry.Copies.Reverse().ToList();
        var plugins = session.Plugins;
        var names = copies.Select((c, i) => SafeText.OneLine(plugins[c.Plugin]) + (i == 0 && copies.Count > 1 ? " (wins)" : "")).ToList();
        var copy = copies[picked];
        var view = viewer(session, key, copy, cancel);

        var unknown = view.Fields.Count(f => !f.Decoded);
        var status = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture,
                $"{SafeText.OneLine(copy.Type)}, form version {view.FormVersion}, {view.Body.Length:N0} bytes of data{(copy.IsCompressed ? " (compressed in the file)" : "")}. {view.Fields.Count:N0} subrecord(s), {unknown:N0} not decoded."),
        };
        if (copy.IsPartial) status.Add("A partial copy: only what it holds itself is shown.");
        if (copy.IsDeleted) status.Add("This copy is marked deleted.");
        if (view.Problem != null) status.Add(SafeText.OneLine($"Problem: {view.Problem}"));
        if (view.NotRead != null) status.Add(SafeText.OneLine($"Not read in full: {view.NotRead}"));
        return (names, new RawLines(view), string.Join("\n", status), view.Problem != null || view.NotRead != null);
    }
}

using System.Diagnostics;
using Avalonia;
using Avalonia.Input;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.App;

// The Referenced by tab: the records that point at the one the view shows. Who points at whom is Core's
// (ContentSession.ReadReferences). It is read in the background the first time the tab has a record to show, and kept
// until another load order opens.
internal sealed partial class MainWindow
{
    private CancellationTokenSource? _linking;
    private ReferenceIndex? _references;
    private FormKey? _referencesShown;   // the record the list is for
    private string? _linkingEnded;       // why the last read ended with nothing; the button starts another

    /// <summary>ContentSession.ReadReferences; a test puts its own here to hold a read at a known point.</summary>
    internal Func<ContentSession, string, IProgress<IndexProgress>, CancellationToken, ReferenceIndex> ReferenceReader { get; set; }
        = (session, cacheDir, progress, cancel) => session.ReadReferences(cacheDir, progress, cancel);

    /// <summary>The newest read of the links; it ends when the tab shows how it ended, or another load order is open.</summary>
    internal Task Linking { get; private set; } = Task.CompletedTask;

    private void SetUpReferences()
    {
        ReferenceHeading.ShowTitles("FormID", "EditorID", "Name", "In", "Winning plugin");
        SetUpHeadings(References);
        // not on selection: the arrows move through the list without leaving the record
        OnOpen<RecordLine>(References, OpenReference);
        ReferenceStop.Click += (_, _) =>
        {
            _linking?.Cancel();
            ReferenceStatus.Text = "Cancelling...";
        };
        ReferenceStart.Click += (_, _) =>
        {
            _linkingEnded = null;
            ShowReferences();
        };
        ForgetReferences();
    }

    // Staying on this tab would show what points at the record just opened, often nothing, which looks like a failure.
    private void OpenReference(RecordLine line)
    {
        Pick(line.Row);
        RightTabs.SelectedItem = RecordTab;
    }

    /// <summary>Drops what was read: it belongs to the load order that was open.</summary>
    private void ForgetReferences()
    {
        _linking?.Cancel(); // its own run disposes it
        (_linking, _references, _linkingEnded, _referencesShown) = (null, null, null, null);
        References.ItemsSource = null;
        ShowReferences();
    }

    /// <summary>Shows what points at the record of the view, or how far reading that has come. Nothing is read or listed
    /// while another tab is in front.</summary>
    private void ShowReferences()
    {
        if (RightTabs.SelectedItem != ReferencesTab) return;
        FormKey? shown = _at < 0 ? null : _history[_at];
        if (shown != null && _referencesShown == shown) return; // the headings and the scroll place stay

        _referencesShown = null;
        References.ItemsSource = null;
        ReferenceNotes.IsVisible = false;
        if (shown != null && _references == null && _linking == null && _linkingEnded == null) StartLinking();
        ReferenceBusy.IsVisible = _linking != null;
        ReferenceStart.IsVisible = _linkingEnded != null;
        if (shown is { } key && _references is { } references) ListReferences(references, key);
        else if (_linking == null) ReferenceStatus.Text = _linkingEnded ?? "Pick a record to see which records point at it.";
    }

    private void ListReferences(ReferenceIndex references, FormKey key)
    {
        var to = references.To(key);
        _referencesShown = key;
        References.ItemsSource = RecordList.OfReferences(OpenSession!.Index, to.Records);
        ReferenceStatus.Text = to.Records.Count == 0
            ? "No record in the open load order points at this one."
            : Invariant($"{to.Records.Count:N0} record(s) point at this one. Click one to open it.");
        var notes = new List<string>();
        if (to.OnlyInOverridden.Count > 0)
            notes.Add(Invariant($"{to.OnlyInOverridden.Count:N0} more point(s) at it only in a copy that a later plugin overrides without the link, so not as the game uses it."));
        if (references.UnreadableCopies > 0)
            notes.Add(Invariant($"The links of {references.UnreadableCopies:N0} record(s) in the load order couldn't be read in full, so a reference from there may be missing here."));
        notes.AddRange(references.Problems);
        ReferenceNotes.Text = string.Join("\n", notes);
        ReferenceNotes.IsVisible = notes.Count > 0;
    }

    private void StartLinking()
    {
        if (OpenSession is not { } session) return;
        var cancel = _linking = new CancellationTokenSource();
        ReferenceBar.IsIndeterminate = true;
        ReferenceStatus.Text = "Reading which records point at which...";
        Linking = LinkAsync(session, cancel);
    }

    private async Task LinkAsync(ContentSession session, CancellationTokenSource cancel)
    {
        var reader = ReferenceReader;
        var token = cancel.Token;
        var cacheDir = _session.Store.CacheDir;
        var clock = Stopwatch.StartNew();
        var progress = new Progress<IndexProgress>(p =>
        {
            if (_linking != cancel || token.IsCancellationRequested) return; // a report that arrives after the end
            ShowProgress(ReferenceBar, p);
            ReferenceStatus.Text = SafeText.OneLine(Invariant($"{p.Phase}: {p.Plugin} ({p.Done:N0} of {p.Total:N0} records)."))
                + SafeText.OneLine($" The first time, a whole load order can take a minute or more. The links are kept in {cacheDir}, so later reads are much faster.");
        });
        try
        {
            var read = await Task.Run(() => reader(session, cacheDir, progress, token), token);
            if (_linking != cancel) return; // another load order is open
            _references = read;
            _session.Log.Info(Invariant($"Read {read.Count} links in {clock.Elapsed.TotalSeconds:0.0} s; {read.PluginsRead} plugin(s) weren't in the cache; {read.UnreadableCopies} copies couldn't be read."));
            foreach (var problem in read.Problems) _session.Log.Warning(problem);
        }
        catch (OperationCanceledException)
        {
            if (_linking == cancel) _linkingEnded = "Reading the links was cancelled, so what points at this record isn't known yet.";
        }
        catch (Exception e)
        {
            _session.Log.Error("Reading the links failed", e);
            if (_linking == cancel) _linkingEnded = Failed("Reading the links", e);
        }
        finally
        {
            if (_linking == cancel)
            {
                _linking = null;
                ShowReferences();
            }
            cancel.Dispose();
        }
    }
}

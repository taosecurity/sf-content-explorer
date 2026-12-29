using Avalonia;
using Avalonia.Controls;
using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

// The File tab: the file picked in the Mod view's tree. A script's or binary's facts come from triage, which runs only
// when the user asks for it (it can take minutes and gigabytes), and its result is kept while the mod is open.
internal sealed partial class MainWindow
{
    private ModFile? _file;
    private (ModContents Mod, ModTriage Result)? _triage;
    private (ModContents Mod, CancellationTokenSource Cancel, Task<ModTriage> Run)? _triaging;
    private string? _triageEnded;                 // why the last run ended with nothing
    private Task _retiring = Task.CompletedTask;  // mods that are closed when their triage has stopped

    private const string CancellingTriage = "Cancelling... Triage stops after the part it is reading.";

    /// <summary>ModContents.Triage; a test puts its own here to hold a run at a known point.</summary>
    internal Func<ModContents, IProgress<IndexProgress>, CancellationToken, ModTriage> Triager { get; set; }
        = (mod, progress, cancel) => mod.Triage(progress, cancel);

    /// <summary>The newest triage; it ends when the tab shows how it ended, or another mod is open.</summary>
    internal Task Triaging { get; private set; } = Task.CompletedTask;

    /// <summary>How long closing the window waits for a mod that is still being unpacked or read by triage.</summary>
    internal TimeSpan ClosingWait { get; set; } = TimeSpan.FromSeconds(60);

    private void SetUpFileDetails()
    {
        ModFiles.SelectionChanged += (_, e) =>
        {
            if (ModFiles.ItemsSource is ModTree { Refreshing: true }) return; // nothing was picked
            // with several lines selected, the one just added is shown
            if (e.AddedItems.OfType<ModLine>().LastOrDefault() is not { } line || ModFiles.ItemsSource is not ModTree tree) return;
            PickFile(tree, line);
        };
        // a tap on the file that is already selected goes back to it after a look at a record, as in the record list
        ModFiles.Tapped += (_, e) =>
        {
            if ((e.Source as StyledElement)?.DataContext is ModLine line && ModFiles.ItemsSource is ModTree tree && ModFiles.SelectedItems!.Contains(line)) PickFile(tree, line);
        };
        TriageStart.Click += (_, _) => StartTriage();
        TriageStop.Click += (_, _) =>
        {
            _triaging?.Cancel.Cancel();
            FileStatus.Text = CancellingTriage;
        };
        ShowPluginRecords.Click += (_, _) =>
        {
            if (PluginOf(_file) is >= 0 and var at) ShowRecordsOf(at);
        };
        ForgetFile();
    }

    /// <summary>The plugin's place in the open load order, or -1 when the file is no plugin that is open.</summary>
    private int PluginOf(ModFile? file)
    {
        if (file is not { Archive: null } || OpenSession is not { } session) return -1;
        var name = file.Path[(file.Path.LastIndexOf('\\') + 1)..];
        return session.Plugins.ToList().FindIndex(p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private void PickFile(ModTree tree, ModLine line)
    {
        _file = tree.FileOf(line);
        ShowFile();
        RightTabs.SelectedItem = FileTab;
    }

    /// <summary>Drops the picked file: the tree was replaced. Triage's result stays while its mod is open.</summary>
    private void ForgetFile()
    {
        _file = null;
        _triageEnded = null;
        if (_triage?.Mod != OpenMod) _triage = null;
        if (_winners?.Mod != OpenMod) _winners = null;
        ShowFile();
    }

    private void ShowFile()
    {
        var busy = _triaging is { } run && run.Mod == OpenMod;
        var result = _triage is { } kept && kept.Mod == OpenMod ? kept.Result : null;
        var none = _file != null && OpenMod is { } mod ? ModDetails.NoDetails(_file, mod.Source) : null;
        var mine = OpenMod is { Source: not ModSource.Game };
        var wanted = _file != null && mine; // triage's findings can be on any file of a mod
        ShowPluginRecords.IsVisible = PluginOf(_file) >= 0;
        WinnerLine.Text = _file != null && _winners is { } won && won.Mod == OpenMod && won.Files.TryGetValue(_file, out var answer)
            ? SafeText.OneLine($"In the load order {won.Order}: {answer.Text}") : null;
        WinnerLine.IsVisible = WinnerLine.Text != null;
        var naming = _file != null && OpenMod is { } owner ? owner.NamingRecords(_file) : [];
        NamingRecords.ItemsSource = naming;
        NamingRecords.IsVisible = naming.Count > 0;
        NamedByLine.Text = _file == null || OpenMod is not { } of ? null
            : naming.Count == 0 ? SafeText.OneLine("Named by: " + of.NamedByText(_file))
            : naming.Count == 1 ? "1 record uses this file. Click it to open it:" : Invariant($"{naming.Count:N0} records use this file. Click one to open it:");
        NamedByLine.IsVisible = NamedByLine.Text != null;
        FileTitle.Text = _file == null ? null : ModDetails.Title(_file);
        FileStatus.Text = _file == null ? OpenMod != null ? "Pick a file in the Mod files list to see it here."
                : "This tab shows one file of a mod. Open a mod or the game's own files from the File menu, then pick a file in the Mod files list."
            : !mine ? none
            : busy ? _triaging!.Value.Cancel.IsCancellationRequested ? CancellingTriage : "Running triage..."
            : result != null ? none
            : _triageEnded ?? (none == null ? "" : none + " ") + "Triage reads these facts. It takes half a minute or more and up to 8 GB of memory, and covers the whole mod.";
        FileStatus.IsVisible = FileStatus.Text != null;
        TriageBusy.IsVisible = busy;
        TriageStart.IsVisible = wanted && !busy && result == null;
        TriageNotes.IsVisible = wanted && result is { Incomplete.Count: > 0 };
        TriageIncomplete.Text = TriageNotes.IsVisible ? "INCOMPLETE, so something may be missing here:\n" + string.Join("\n", result!.Incomplete) : null;
        FileFacts.ItemsSource = wanted && result != null ? FactsOf(result, _file!, none == null) : null;
        ShareFileTab(facts: FileFacts.ItemsSource != null, records: naming.Count > 0);
    }

    private (bool Facts, bool Records)? _fileTabFor;

    /// <summary>Gives the facts and the records that use the file half of the tab each, with a bar to drag between them, or
    /// all of it to the one that is there. What the user dragged stays until one of them comes or goes.</summary>
    private void ShareFileTab(bool facts, bool records)
    {
        if (_fileTabFor == (facts, records)) return;
        _fileTabFor = (facts, records);
        var (both, rows) = (facts && records, FileParts.RowDefinitions);
        rows[0].Height = facts ? GridLength.Star : new(0);
        rows[1].Height = both ? new(4) : new(0);
        rows[2].Height = records ? GridLength.Star : GridLength.Auto; // only the line that says why there is none
        rows[0].MinHeight = rows[2].MinHeight = both ? 60 : 0;
        FileSplit.IsVisible = both;
    }

    private static List<string> FactsOf(ModTriage result, ModFile file, bool hasDetails)
    {
        List<string> lines = [.. hasDetails ? ModDetails.Lines(result, file) : ModFindings.On(result, file), .. ModFindings.Elsewhere(result)];
        if (result.Findings.Count > 0) lines.Add("Triage's texts are written for sf-mod-check: its report tables aren't in this window, and the options they name, except --data, are for sf-mod-check.");
        return lines;
    }

    private void StartTriage()
    {
        if (OpenMod is not { } mod || _triaging?.Mod == mod) return;
        var cancel = new CancellationTokenSource();
        var triager = Triager;
        var progress = new Progress<IndexProgress>(p =>
        {
            if (_triaging?.Cancel != cancel || cancel.IsCancellationRequested) return; // a report that arrives after the end
            ShowProgress(TriageBar, p);
            FileStatus.Text = SafeText.OneLine($"{p.Phase}: {p.Plugin}...");
        });
        var token = cancel.Token;
        var task = Task.Run(() => triager(mod, progress, token), token);
        _triaging = (mod, cancel, task);
        _triageEnded = null;
        TriageBar.IsIndeterminate = true;
        ShowFile();
        Triaging = FinishTriageAsync(mod, cancel, task);
    }

    private async Task FinishTriageAsync(ModContents mod, CancellationTokenSource cancel, Task<ModTriage> task)
    {
        try
        {
            var result = await task;
            WarnLeft(result.LeftBehind);
            if (_triaging?.Cancel != cancel) return; // the mod was closed
            _triage = (mod, result);
            if (OpenMod == mod && ModFiles.ItemsSource is ModTree tree) tree.Mark(ModFindings.Marks(result));
            _session.Log.Info($"Triage ended: {result.Findings.Count} findings, {result.Incomplete.Count} part(s) incomplete.");
            foreach (var part in result.Incomplete) _session.Log.Warning($"Triage is incomplete: {part}");
        }
        catch (OperationCanceledException e)
        {
            WarnLeft(ModContents.LeftBehindBy(e));
            if (_triaging?.Cancel == cancel) _triageEnded = "Triage was cancelled, so there are no facts to show.";
        }
        catch (Exception e)
        {
            WarnLeft(ModContents.LeftBehindBy(e));
            _session.Log.Error("Triage failed", e);
            if (_triaging?.Cancel == cancel) _triageEnded = Failed("Triage", e);
        }
        finally
        {
            if (_triaging?.Cancel == cancel)
            {
                _triaging = null;
                if (!_closed) ShowFile();
            }
            cancel.Dispose();
        }
    }

    /// <summary>For a mod that is being closed: when triage is reading it, stops triage and closes the mod after it, off
    /// the window's thread. False when no triage is, and the caller closes the mod.</summary>
    private bool DisposeAfterTriage(ModContents mod)
    {
        if (_triaging is not { } running || running.Mod != mod) return false;
        _triaging = null;
        running.Cancel.Cancel(); // FinishTriageAsync disposes it
        var closing = running.Run.ContinueWith(_ =>
        {
            mod.Dispose();
            WarnLeft(mod.LeftBehind);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _retiring = Task.WhenAll(_retiring, closing);
        return true;
    }

    /// <summary>Waits ClosingWait for work on a mod to end. When it doesn't, the log says what may stay.</summary>
    private bool EndsInTime(Task work)
    {
        if (work.Wait(ClosingWait)) return true;
        _session.Log.Warning($"The window was closed while a mod was still being read. If it is a download, its unpacked files may stay in a folder whose name starts with {Path.Combine(Path.GetTempPath(), "content-explorer-")}. You can delete it.");
        return false;
    }

    // so that a download's temp folder is deleted before the program ends
    private void WaitForTriage()
    {
        try { EndsInTime(_retiring); }
        catch (AggregateException e) { _session.Log.Error("Closing the mod after triage failed", e); }
    }
}

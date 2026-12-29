using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

// The Export menu: the records picked in the record list, or all it lists, to a text, JSON or CSV file. The file is
// written by Core (RecordExport), as for the export command.
internal sealed partial class MainWindow
{
    private CancellationTokenSource? _exporting;
    private Task? _writing;           // the background part of an export, which closing the window waits for
    private string _listedText = "";  // the filter text that gave the record list on screen
    private string? _stopReason;      // why the running export was asked to stop
    private string? _into;            // the picked folder an outside program writes into
    private string _running = "";     // what runs, to start a sentence with: an export, a clean preview or cleaning

    /// <summary>Asks where to write; null when the user cancels. A test puts its own here.</summary>
    internal Func<Task<string?>> SavePicker { get; set; } = null!;

    /// <summary>RecordExport.ToFile; a test puts its own here to hold a write at a known point.</summary>
    internal Func<ContentSession, IReadOnlyList<int>, ExportFormat, string, string, IProgress<int>, CancellationToken, ExportResult> Exporter { get; set; }
        = (session, rows, format, query, file, progress, cancel) => RecordExport.ToFile(session, rows, format, query, file, cancel, progress);

    /// <summary>The newest export; it ends when the window says how it ended.</summary>
    internal Task Exporting { get; private set; } = Task.CompletedTask;

    private void SetUpExport()
    {
        SavePicker = PickExportFile;
        ExportSelected.Click += (_, _) => Exporting = ExportAsync(selected: true);
        ExportAll.Click += (_, _) => Exporting = ExportAsync(selected: false);
        ExportStop.Click += (_, _) => StopExport("was cancelled.");
        ExportClose.Click += (_, _) => ExportPanel.IsVisible = false;
    }

    private void StopExport(string reason)
    {
        if (_exporting is not { } running) return;
        _stopReason = reason;
        running.Cancel();
        if (_writing != null) ExportStatus.Text = "Cancelling..."; // else a dialog is open, and the text is an earlier export's
    }

    private async Task<string?> PickExportFile()
    {
        static FilePickerFileType Kind(string name, string ending) => new(name) { Patterns = ["*." + ending] };
        var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export records",
            SuggestedFileName = "records",
            DefaultExtension = "txt",
            FileTypeChoices = [Kind("Text", "txt"), Kind("JSON", "json"), Kind("CSV", "csv")],
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>The index rows to export, ascending, or null with what to tell the user.</summary>
    private IReadOnlyList<int>? RowsToExport(bool selected, out string? why)
    {
        why = null;
        if (SearchResults.IsVisible) why = "Export works on the record list. Close the search results first.";
        else if (Records.ItemsSource is RecordList list)
        {
            var rows = selected
                ? Records.Selection.SelectedIndexes.Select(i => list[i]).OfType<RecordLine>().Select(l => l.Row).Order().ToList()
                : list.AllRows();
            if (rows.Count > 0) return rows;
            why = selected ? "No record is selected in the list." : "The list has no record.";
        }
        return null;
    }

    /// <summary>Runs one export, or other work on the open load order that shows in the same place, and says how it ended
    /// when it was stopped or failed.</summary>
    /// <param name="nothing">what is so then ("No file was written."), unless a program left something in the picked folder</param>
    /// <param name="what">what runs, to start a sentence with</param>
    private async Task OneExportAsync(string nothing, Func<CancellationTokenSource, Task> export, string what = "The export")
    {
        using var cancel = _exporting = new CancellationTokenSource();
        (_stopReason, _running, _into) = (null, what, null);
        string Rest()
        {
            if (_into == null || OutputFolder.Left(_into) is not { } left) return nothing;
            _session.Log.Warning(left); // the window may be closed by now
            return left;
        }
        AllowWork();
        try { await export(cancel); }
        catch (OperationCanceledException)
        {
            _session.Log.Info($"{_running} was stopped.");
            ShowExport($"{_running} {_stopReason ?? "was stopped."} {Rest()}");
        }
        catch (SessionException e) // an outside program failed
        {
            _session.Log.Warning($"{_running} failed: {e.Message}");
            foreach (var line in e.Details) _session.Log.Warning($"  {line}");
            ShowExport($"{e.Message} {Rest()}", e.Details);
        }
        catch (Exception e)
        {
            _session.Log.Error($"{_running} failed", e);
            ShowExport($"{_running} failed: {e.Message} {Rest()} The details are in {_session.Log.FilePath}.");
        }
        finally
        {
            _exporting = null;
            _writing = null;
            AllowWork();
        }
    }

    private async Task ExportAsync(bool selected)
    {
        if (_exporting != null || OpenSession is not { } session) return;
        var rows = RowsToExport(selected, out var why);
        if (rows == null)
        {
            ShowExport($"Nothing was exported. {why}");
            return;
        }
        var query = selected ? "selected records" : _listedText.Length > 0 ? _listedText : "all listed records";
        await OneExportAsync("No file was written.", async cancel =>
        {
            if (await SavePicker() is not { } file || _closed) return;
            cancel.Token.ThrowIfCancellationRequested(); // another load order opened meanwhile
            var format = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".json" => ExportFormat.Json,
                ".csv" => ExportFormat.Csv,
                _ => ExportFormat.Text,
            };
            var others = new List<(string, string)> { (_session.Store.FilePath, "the settings file"), (LoadOrderInput.GamePluginsTxt(), "the game's Plugins.txt") };
            if (_openedPluginsTxt != null) others.Add((_openedPluginsTxt, "the load order's Plugins.txt"));
            others.AddRange(session.ProfileFiles);
            if (_session.Log.FilePath != null) others.Add((_session.Log.FilePath, "the log file"));
            if (RecordExport.Problem(file, "Export", format, session.DataDir, others, session.ModDir) is { } wrong)
            {
                _session.Log.Warning($"Not exported: {wrong}");
                ShowExport($"Nothing was exported. {wrong}");
                return;
            }

            ShowExport(Invariant($"Exporting {rows.Count:N0} record(s)..."), running: true);
            var progress = new Progress<int>(done =>
            {
                if (_exporting != cancel || cancel.IsCancellationRequested) return; // a report that arrives after the end
                ExportBar.Value = (double)done / rows.Count;
                ExportStatus.Text = Invariant($"Exporting: {done:N0} of {rows.Count:N0} record(s)...");
            });
            var exporter = Exporter;
            var token = cancel.Token;
            var writing = Task.Run(() => exporter(session, rows, format, query, file, progress, token), token);
            _writing = writing;
            var result = await writing;
            var written = result.Problems.Count == 0
                ? Invariant($"Exported {result.Records:N0} record(s) to ") + file
                : Invariant($"Exported {result.Records:N0} of {rows.Count:N0} record(s) to ") + file
                  + Invariant($". Not everything is in the file: {result.Problems.Count:N0} problem(s), listed below.");
            _session.Log.Info(SafeText.OneLine(written));
            foreach (var problem in result.Problems) _session.Log.Warning(problem);
            _exporting = null; // a progress report still on its way has nothing to say
            ShowExport(written, result.Problems);
        });
    }

    private void ShowExport(string text, IReadOnlyList<string>? problems = null, bool running = false)
    {
        _session.Log.Debug($"Shown: {text}");
        ExportPanel.IsVisible = true;
        ExportStatus.Text = SafeText.OneLine(text);
        ExportBar.Value = 0;
        ExportBar.IsIndeterminate = false;
        ExportBar.IsVisible = ExportStop.IsVisible = running;
        ExportClose.IsVisible = !running;
        ExportProblems.ItemsSource = problems?.Select(p => SafeText.OneLine(p)).ToList();
        ExportProblems.IsVisible = problems is { Count: > 0 };
    }
}

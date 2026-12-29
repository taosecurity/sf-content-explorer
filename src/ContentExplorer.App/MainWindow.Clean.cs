using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

// Cleaning with the user's own sf-mod-check program (Core's Cleaner runs it). It shows in the place of an export.
internal sealed partial class MainWindow
{
    private CleanPreview? _preview; // of the open load order, whose records the list marks

    private void SetUpClean()
    {
        PreviewClean.Click += (_, _) => Exporting = PreviewCleanAsync();
        CleanPlugin.Click += (_, _) => Exporting = CleanAsync();
    }

    private CleanMark? MarkOf(int row) => _preview?.Marks.GetValueOrDefault(row);

    /// <summary>Marks what a preview found in the record list and lists only that, or takes the last one's marks away.</summary>
    private void ShowPreview(CleanPreview? preview)
    {
        _preview = preview;
        var any = preview is { Marks.Count: > 0 };
        _settingFilter = true;
        CleanOnly.IsVisible = any;
        CleanOnly.IsChecked = any;
        _settingFilter = false;
        if (preview == null) return; // another load order's list comes next
        _allRecords?.Refresh();
        Filter();
    }

    /// <summary>The program and the one plugin to clean, or null after saying what is missing.</summary>
    private (string Program, int Plugin, string Name)? ToClean(ContentSession session)
    {
        var one = OnePlugin(session, out var none);
        var program = _session.Settings.SfModCheckProgram;
        if ((ProgramProblem("sf-mod-check", program) ?? none) is not { } bad) return (program, one!.Value, SafeText.OneLine(session.Plugins[one.Value]));
        ShowExport(bad);
        return null;
    }

    /// <summary>Runs sf-mod-check in the background, with its messages in the log.</summary>
    private Task<T> RunCleaner<T>(string doing, Func<Action<string>, CancellationToken, T> run, CancellationToken token)
    {
        ShowExport(doing, running: true);
        ExportBar.IsIndeterminate = true;
        var working = Task.Run(() => run(line => _session.Log.Info($"sf-mod-check: {line}"), token), token);
        _writing = working; // it has a temp folder to remove
        return working;
    }

    private async Task PreviewCleanAsync()
    {
        if (_exporting != null || OpenSession is not { } session || ToClean(session) is not var (program, plugin, name)) return;
        const string nothing = "No plugin was changed.";
        await OneExportAsync(nothing, async cancel =>
        {
            var token = cancel.Token;
            var preview = await RunCleaner($"sf-mod-check is looking at what cleaning {name} would change...",
                (line, stop) => Cleaner.Preview(program, session, plugin, line, stop), token);
            token.ThrowIfCancellationRequested(); // another load order opened meanwhile
            var found = preview.AlreadyClean
                ? $"{name} is already clean."
                : Invariant($"Cleaning {name} would remove {preview.Removed:N0} record(s) that are the same as in a master (ITMs), and bring back {preview.Undeleted:N0} deleted reference(s) as disabled ones.");
            if (preview.Marks.Count > 0) found += " The record list marks them, with any record that stays deleted.";
            _session.Log.Info(found);
            foreach (var note in preview.Notes) _session.Log.Info($"  {note}");
            ShowPreview(preview);
            ShowExport($"{found} {nothing}", preview.Notes);
        }, "The clean preview");
    }

    private async Task CleanAsync()
    {
        if (_exporting != null || OpenSession is not { } session || ToClean(session) is not var (program, plugin, name)) return;
        const string nothing = "No cleaned copy was written, and no plugin was changed.";
        await OneExportAsync(nothing, async cancel =>
        {
            if (await FolderPicker($"Pick an empty folder for the cleaned copy of {name}") is not { } folder || _closed) return;
            var token = cancel.Token;
            token.ThrowIfCancellationRequested(); // another load order opened meanwhile
            if (OutputFolder.Problem(session, folder) is { } wrong)
            {
                _session.Log.Warning($"Not cleaned: {wrong}");
                ShowExport($"{nothing} {wrong}");
                return;
            }
            if (!await Asker($"sf-mod-check will write a cleaned copy of {name}, with its report, into {SafeText.OneLine(folder)}. The plugin itself isn't changed.", "Clean") || _closed) return;
            token.ThrowIfCancellationRequested();

            _into = folder;
            var result = await RunCleaner($"sf-mod-check is cleaning {name}...", (line, stop) => Cleaner.Clean(program, session, plugin, folder, line, stop), token);
            // from here on the copy is there, also when a stop was asked for at the last moment
            var report = result.Report == null ? "" : $" The report is {result.Report}.";
            var said = result.Copy == null
                ? $"{name} is already clean, so no copy was written.{report}"
                : Invariant($"Cleaned {name}: {result.Found.Removed:N0} record(s) that are the same as in a master (ITMs) removed, {result.Found.Undeleted:N0} deleted reference(s) brought back as disabled ones. ") +
                  $"Every proof passed ({string.Join(", ", result.Proofs)}). The cleaned copy is {result.Copy}.{report} The original wasn't changed.";
            _session.Log.Info(said);
            foreach (var note in result.Found.Notes) _session.Log.Info($"  {note}");
            if (OpenSession == session)
            {
                ShowPreview(result.Found);
                if (result.Shown)
                {
                    said += " Pick one of its records to see the copy beside the original.";
                    if (OperatingSystem.IsWindows()) said += " It stays open for that: you can copy the file now, and move it after you open something else or close this window.";
                    if (_at >= 0) Load(_history[_at]);
                }
            }
            ShowExport(said, result.Found.Notes);
        }, "Cleaning");
    }
}

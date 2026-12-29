using System.Globalization;
using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

// The two buttons over the Mod view's tree: the winner column of the mod's files against a load order, and the export of
// the selected files. Core's ModContents answers both, off the window's thread.
internal sealed partial class MainWindow
{
    private (ModContents Mod, string Order, Dictionary<ModFile, FileWinner> Files)? _winners;

    /// <summary>The INI files the winners go by; null for the game's and the user's. A test puts its own here.</summary>
    internal IReadOnlyList<string>? WinnerInis { get; set; }

    /// <summary>The newest comparison; it ends when the window says how it ended.</summary>
    internal Task Comparing { get; private set; } = Task.CompletedTask;

    private void SetUpWinners()
    {
        WinnersDefault.Click += (_, _) => Comparing = ShowWinnersAsync(ForWinners(new()));
        WinnersPluginsTxt.Click += (_, _) => Comparing = PickWinnersPluginsTxtAsync();
        WinnersMo2.Click += (_, _) => Comparing = PickWinnersMo2Async();
        ExportFilesButton.Click += (_, _) => Exporting = ExportFilesAsync();
    }

    /// <summary>A Mod Organizer 2 folder names its game itself; else it is the game the mod was opened with.</summary>
    internal SessionInput ForWinners(SessionInput what) => what.Mo2 != null ? WithFolders(what) : WithFolders(what) with { DataDir = KnownDataDir };

    private async Task PickWinnersPluginsTxtAsync()
    {
        var files = await PickFiles("Compare with a Plugins.txt", "Plugins.txt", ["*.txt"], many: false);
        if (files.Count > 0 && !_closed) await ShowWinnersAsync(ForWinners(new() { PluginsTxt = files[0] }));
    }

    private async Task PickWinnersMo2Async()
    {
        if (await FolderPicker("Compare with a Mod Organizer 2 folder") is { } dir && !_closed) await ShowWinnersAsync(ForWinners(SessionInput.ForMo2Folder(dir)));
    }

    /// <summary>Opens a load order beside the mod, asks which copy of each of the mod's files wins in it, and closes it
    /// again. What is open stays, and its problems stay in view below what is said about the comparison.</summary>
    internal async Task ShowWinnersAsync(SessionInput where)
    {
        if (OpenMod is not { Source: not ModSource.Game } mod) return;
        var opener = Opener;
        var inis = WinnerInis;
        await OpenInBackgroundAsync("Opening the load order to compare with...", async (cancel, progress) =>
        {
            var token = cancel.Token;
            try
            {
                if (_triaging?.Mod == mod)
                {
                    BusyText.Text = "Waiting for triage to end...";
                    await Triaging.WaitAsync(token);
                }
                var (source, answers) = await Task.Run(() =>
                {
                    using var order = opener(where, progress, token);
                    return (order.Source, mod.Winners(mod.Files, order, inis, progress, token));
                }, token);
                token.ThrowIfCancellationRequested();
                if (_closed || OpenMod != mod || ModFiles.ItemsSource is not ModTree tree) return;
                var files = new Dictionary<ModFile, FileWinner>();
                foreach (var (file, answer) in mod.Files.Zip(answers.Files)) files[file] = answer;
                _winners = (mod, source, files);
                tree.ShowWinners(files);
                ShowFile();
                var summary = WinnerSummary(source, answers.Files);
                ShowMessage(summary, [.. answers.Notes, .. mod.Problems], null);
                _session.Log.Info(summary);
                foreach (var note in answers.Notes) _session.Log.Warning(note);
            }
            catch (OperationCanceledException)
            {
                _session.Log.Info("Comparing with a load order was cancelled.");
                ShowMessage("Comparing was cancelled. The winner column is as it was.", mod.Problems, null);
            }
            catch (SessionException e)
            {
                _session.Log.Warning($"Can't compare: {e.Message}");
                foreach (var line in e.Details) _session.Log.Warning($"  {line}");
                ShowMessage(SafeText.OneLine($"Can't compare: {ForWindow(e.Message)}"), [.. e.Details, .. mod.Problems], MarkKind.Error);
            }
        });
    }

    // counted from the same answers the column shows
    private static string WinnerSummary(string source, IReadOnlyList<FileWinner> files)
    {
        int Count(WinState state) => files.Count(f => f.State == state);
        return SafeText.OneLine(string.Create(CultureInfo.InvariantCulture,
            $"Winners against {source}: of {files.Count:N0} file(s), {Count(WinState.Wins):N0} win, {Count(WinState.Overwritten):N0} overwritten, {Count(WinState.Uncertain):N0} uncertain, {Count(WinState.NotThere):N0} not there, {Count(WinState.NoContest):N0} with nothing to win."));
    }

    /// <summary>Copies the files selected in the tree into a folder the user picks.</summary>
    private async Task ExportFilesAsync()
    {
        if (_exporting != null || OpenMod is not { } mod || ModFiles.ItemsSource is not ModTree tree) return;
        if (mod.Source == ModSource.Game)
        {
            ShowExport("Nothing was exported. The game's own files are never exported.");
            return;
        }
        // a script is listed under two headings, so the same file may be selected twice
        var chosen = ModFiles.Selection.SelectedIndexes.Order().Select(i => tree[i]).OfType<ModLine>().Select(tree.FileOf).Distinct().ToList();
        if (chosen.Count == 0)
        {
            ShowExport("Nothing was exported. Select one or more files in the Mod files list first.");
            return;
        }
        await OneExportAsync("No file was written.", async cancel =>
        {
            if (await FolderPicker(Invariant($"Pick an empty folder for {chosen.Count:N0} file(s)")) is not { } folder || _closed) return;
            var token = cancel.Token;
            token.ThrowIfCancellationRequested(); // another mod opened meanwhile
            if (mod.FolderProblem(folder) is { } wrong)
            {
                _session.Log.Warning($"Not exported: {wrong}");
                ShowExport($"Nothing was exported. {wrong}");
                return;
            }
            if (_triaging?.Mod == mod)
            {
                ShowExport("Waiting for triage to end...", running: true);
                await Triaging.WaitAsync(token);
            }
            ShowExport(Invariant($"Exporting {chosen.Count:N0} file(s)..."), running: true);
            var progress = new Progress<IndexProgress>(p =>
            {
                if (_exporting != cancel || cancel.IsCancellationRequested) return; // a report that arrives after the end
                ShowProgress(ExportBar, p);
                ExportStatus.Text = SafeText.OneLine($"{p.Phase}: {p.Plugin}...");
            });
            _into = folder;
            var writing = Task.Run(() => mod.Export(chosen, folder, progress, token), token);
            _writing = writing;
            IReadOnlyList<FileExport> result;
            try { result = await writing; }
            catch (SessionException) // Core throws it only before the first file is written
            {
                _into = null; // so what is in the folder is the user's
                throw;
            }
            var refused = result.Where(r => r.Why != null)
                .Select(r => $"{(r.File.Archive == null ? "" : r.File.Archive + ":")}{r.File.Path}: {r.Why}").ToList();
            var written = Invariant($"Exported {result.Count - refused.Count:N0} of {result.Count:N0} file(s) to ") + folder + "."
                          + (refused.Count > 0 ? Invariant($" {refused.Count:N0} refused, listed below with the reason.") : "");
            _session.Log.Info(SafeText.OneLine(written));
            foreach (var line in refused) _session.Log.Warning($"Not exported: {line}");
            _exporting = null; // a progress report still on its way has nothing to say
            ShowExport(written, refused);
        });
    }
}

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

// A plugin as a Spriggit folder and back, and the window that says where the Spriggit program is. Core's Spriggit runs
// it. The user is asked before each run, because Spriggit may download the package it needs.
internal sealed partial class MainWindow
{
    /// <summary>Asks for a folder, with this title; null when the user cancels. A test puts its own here.</summary>
    internal Func<string, Task<string?>> FolderPicker { get; set; } = null!;

    /// <summary>Asks before a program runs: the text, and the button that goes on. A test puts its own here.</summary>
    internal Func<string, string, Task<bool>> Asker { get; set; } = null!;

    /// <summary>Asks for the file of the program with this name; null when the user cancels. A test puts its own here.</summary>
    internal Func<string, Task<string?>> ProgramPicker { get; set; } = null!;

    /// <summary>The newest open of a Spriggit folder; it ends when the window says how it ended.</summary>
    internal Task OpeningSpriggit { get; private set; } = Task.CompletedTask;

    /// <summary>The open "Outside programs" window, or null.</summary>
    internal ProgramsWindow? ProgramsOpen { get; private set; }

    private void SetUpSpriggit()
    {
        FolderPicker = async title =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = title });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        };
        ProgramPicker = async name => (await PickFiles($"Pick {name}", "Programs", OperatingSystem.IsWindows() ? ["*.exe"] : ["*"], many: false)).FirstOrDefault();
        Asker = (text, yes) => new AskWindow(ProductInfo.Name, text, yes, RequestedThemeVariant).ShowDialog<bool>(this);
        OpenSpriggit.Click += (_, _) => OpeningSpriggit = OpenSpriggitAsync();
        ExportSpriggit.Click += (_, _) => Exporting = ExportSpriggitAsync();
        OutsidePrograms.Click += (_, _) => OpenPrograms();
    }

    private void OpenPrograms()
    {
        if (ProgramsOpen is { } open)
        {
            open.Activate();
            return;
        }
        _session.Store.ReadPrograms(_session.Settings); // another window may have changed them
        ShowTools();
        var programs = ProgramsOpen = new ProgramsWindow(_session.Settings, RequestedThemeVariant, name => ProgramPicker(name), title => FolderPicker(title));
        programs.ToolsChanged += ShowTools;
        programs.Closed += (_, _) =>
        {
            ProgramsOpen = null;
            if (!_session.Store.SavePrograms(_session.Settings)) SayNotSaved();
        };
        programs.Show(this);
    }

    /// <summary>Why Spriggit can't be run, or null.</summary>
    private string? SpriggitProblem() => ProgramProblem("Spriggit", _session.Settings.Spriggit.Program);

    /// <summary>Why the outside program with this name can't be run, or null.</summary>
    private static string? ProgramProblem(string name, string program)
    {
        const string fix = "Pick it in Settings, Outside programs.";
        if (program.Length == 0) return $"This needs the {name} command-line program. {fix}";
        return ProgramRunner.Problem(program) is { } bad ? $"The {name} program can't be used: {bad} {fix}" : null;
    }

    /// <summary>The one plugin to work on: the selected one, or with none selected the one that was opened.</summary>
    private int? OnePlugin(ContentSession session, out string? why)
    {
        var picked = PluginList.Selection.SelectedIndexes;
        int? one = picked.Count == 1 ? picked[0] : picked.Count == 0 ? session.ChosenPlugin : null;
        why = one == null ? "Select one plugin in the plugin list first." : null;
        return one;
    }

    private void LogSpriggit(string line) => _session.Log.Info($"Spriggit: {line}");

    private async Task OpenSpriggitAsync()
    {
        if (_opening != null) return;
        if (SpriggitProblem() is { } bad)
        {
            ShowMessage(bad, []);
            return;
        }
        if (await FolderPicker("Open a Spriggit folder") is not { } folder || _closed) return;
        if (Spriggit.Read(folder, out var why) is not { } what)
        {
            _session.Log.Warning($"Can't open: {why}");
            ShowMessage($"Can't open: {why}", [], MarkKind.Error);
            return;
        }
        var shown = SafeText.OneLine(folder);
        if (!await Asker($"Spriggit will rebuild {SafeText.OneLine(what.Plugin)} from {shown} in a temp folder, which is deleted when you open something else or close " +
                         $"the window. The folder itself isn't changed.\n\n{Spriggit.About(what.Package, what.Version)}", "Run Spriggit") || _closed) return;
        var program = _session.Settings.Spriggit.Program;
        var where = new SessionInput { DataDir = KnownDataDir, MastersDirs = _session.Options.MastersDirs };
        await OpenAsync(where, (input, progress, cancel) => Spriggit.Open(program, what, folder, input, progress, LogSpriggit, cancel));
    }

    private async Task ExportSpriggitAsync()
    {
        if (_exporting != null || OpenSession is not { } session) return;
        const string nothing = "Nothing was exported.";
        var one = OnePlugin(session, out var none);
        if ((SpriggitProblem() ?? none) is { } bad)
        {
            ShowExport($"{nothing} {bad}");
            return;
        }
        var (plugin, name) = (one!.Value, SafeText.OneLine(session.Plugins[one.Value]));
        await OneExportAsync(nothing, async cancel =>
        {
            if (await FolderPicker($"Pick an empty folder for the text files of {name}") is not { } folder || _closed) return;
            cancel.Token.ThrowIfCancellationRequested(); // another load order opened meanwhile
            if (Spriggit.ExportProblem(session, plugin, folder) is { } wrong)
            {
                _session.Log.Warning($"Not exported: {wrong}");
                ShowExport($"{nothing} {wrong}");
                return;
            }
            var (program, json, version) = (_session.Settings.Spriggit.Program, _session.Settings.Spriggit.Json, _session.Settings.Spriggit.Version);
            var package = json ? Spriggit.Json : Spriggit.Yaml;
            if (!await Asker($"Spriggit will write {name} as {(json ? "JSON" : "YAML")} files into {SafeText.OneLine(folder)}. The plugin isn't changed.\n\n" +
                             Spriggit.About(package, version), "Run Spriggit") || _closed) return;
            cancel.Token.ThrowIfCancellationRequested();

            ShowExport($"Spriggit is writing {name}...", running: true);
            ExportBar.IsIndeterminate = true;
            IProgress<string> progress = new Progress<string>(line =>
            {
                if (_exporting == cancel && !cancel.IsCancellationRequested) ExportStatus.Text = $"Spriggit: {line}";
            });
            var token = cancel.Token;
            _into = folder;
            var writing = Task.Run(() => Spriggit.Export(program, package, version, session, plugin, folder, line =>
            {
                LogSpriggit(line);
                progress.Report(line);
            }, token), token);
            _writing = writing;
            var files = await writing;
            var written = Invariant($"Exported {name} as {files:N0} text file(s) to ") + folder;
            _session.Log.Info(written);
            _exporting = null; // a progress report still on its way has nothing to say
            ShowExport(written);
        });
    }
}

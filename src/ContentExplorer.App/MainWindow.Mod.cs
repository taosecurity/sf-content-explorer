using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

// The Mod view's tree: opening a mod's download or folder, or the game's own files, and the list of its files. Core's
// ModContents opens them and ModTree makes the lines.
internal sealed partial class MainWindow
{
    private Task<(ModContents Mod, ModTree Tree)>? _openingMod; // unpacks into a temp folder, which closing the window waits for

    /// <summary>The mod whose files the tree shows, or null.</summary>
    internal ModContents? OpenMod { get; private set; }

    /// <summary>The newest open of a mod; it ends when the window says how it ended.</summary>
    internal Task OpeningMod { get; private set; } = Task.CompletedTask;

    private void SetUpMod()
    {
        OpenDownload.Click += (_, _) => OpeningMod = PickDownloadAsync();
        OpenModFolder.Click += (_, _) => OpeningMod = PickModFolderAsync();
        OpenGameFiles.Click += (_, _) => OpeningMod = OpenGameAsync();
        ShowFilesPane.IsCheckedChanged += (_, _) => ShowLeft(ShowFilesPane.IsChecked == true);
        ModFiles.Tapped += (_, e) =>
        {
            if (e.Source is not StyledElement { DataContext: ModHeading heading } || ModFiles.ItemsSource is not ModTree tree) return;
            var keep = e.KeyModifiers.HasFlag(KeyModifiers.Control); // as in the record list (SetUpHeadings)
            if (keep && heading.Open && ModFiles.Selection.SelectedItems.OfType<ModLine>().Any(l => tree.IsUnder(l, heading)))
            {
                if (_exporting == null) ShowExport($"{heading.Label} stays open, because files under it are selected. A click without Ctrl closes it and ends the selection.");
                return;
            }
            SetModOpen(heading.Key, !heading.Open, keep);
        };
        LimitSelectAll(ModFiles, "Close some headings first.");
        ModFiles.AddHandler(KeyDownEvent, OnModHeadingKey, RoutingStrategies.Tunnel); // before the list takes the arrows
        SetUpFileDetails();
        SetUpLinks();
        SetUpWinners();
    }

    // Enter opens or closes the selected heading; Right opens it and Left closes it.
    private void OnModHeadingKey(object? sender, KeyEventArgs e)
    {
        if (ModFiles.SelectedItem is not ModHeading heading) return;
        bool? open = e.Key switch { Key.Enter => !heading.Open, Key.Right => true, Key.Left => false, _ => null };
        if (open is not { } to) return;
        SetModOpen(heading.Key, to);
        e.Handled = true;
    }

    private void SetModOpen(string key, bool open, bool keep = false)
    {
        if (ModFiles.ItemsSource is not ModTree tree || tree.SetOpen(key, open) is not (>= 0 and var at)) return;
        if (!keep) ModFiles.SelectedIndex = at;
        ModFiles.ScrollIntoView(at);
        ModFiles.ContainerFromIndex(at)?.Focus(); // so the keyboard goes on from the heading
    }

    private async Task PickDownloadAsync()
    {
        var files = await PickFiles("Open a mod download", "Mod downloads", ["*.zip", "*.7z", "*.rar"], many: false);
        if (files.Count > 0 && !_closed) await OpenModAsync(files[0]);
    }

    private async Task PickModFolderAsync()
    {
        if (await FolderPicker("Open a mod's folder") is { } folder && !_closed) await OpenModAsync(folder);
    }

    /// <summary>Opens a mod's download, folder or plugin in the background, as OpenAsync opens a load order.</summary>
    internal async Task OpenModAsync(string path)
    {
        var where = new SessionInput { DataDir = KnownDataDir, MastersDirs = _session.Options.MastersDirs };
        await OpenInBackgroundAsync("Opening the mod...", async (cancel, progress) =>
        {
            var opening = _openingMod = Task.Run(() =>
            {
                var mod = ModContents.Open(path, where, progress, cancel.Token);
                try { return (mod, new ModTree(mod)); }
                catch
                {
                    mod.Dispose();
                    throw;
                }
            }, cancel.Token);
            var (opened, tree) = await opening;
            if (_closed || cancel.IsCancellationRequested) // asked for after the last place Core looks
            {
                opened.Dispose();
                WarnLeft(opened.LeftBehind);
                throw new OperationCanceledException(cancel.Token);
            }
            StopExport("was stopped because a mod was opened.");
            var left = CloseSession();
            OpenMod = opened;
            OpenSession = opened.Session;
            _openedPluginsTxt = null;
            AllowWork();
            var name = SafeText.OneLine(Path.GetFileName(CommandLineOf.FullPath(path)));
            if (OpenSession is { } session) Show(session, name);
            else ShowNoRecords();
            ShowModTree(tree);
            ShowName(name, $"{Count(opened.Files.Count, "file")}, {Count(opened.Archives.Count, "archive")}, {Count(OpenSession?.Index.Count ?? 0, "record")} with the masters",
                $"Mod: {Path.GetFullPath(path)}");
            ShowModProblems(opened, left);
            _session.Log.Info($"Opened the mod {name}: {opened.Files.Count} files, {OpenSession?.Index.Count ?? 0} records.");
        });
    }

    /// <summary>Lists the game's own files beside the open load order, which stays open. Only when the user asks: it takes
    /// several seconds and about half a gigabyte of memory.</summary>
    internal async Task OpenGameAsync()
    {
        if (_opening != null) return;
        if (OpenSession is not { } session || OpenMod is { Source: not ModSource.Game })
        {
            ShowMessage("Open your load order from the File menu first, then pick the game's files again. They are listed for the load order that is open.", []);
            return;
        }
        await OpenInBackgroundAsync("Listing the game's files...", async (cancel, progress) =>
        {
            var (game, tree) = await Task.Run(() =>
            {
                var made = ModContents.OpenGame(session, progress: progress, cancel: cancel.Token);
                return (made, new ModTree(made));
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (_closed || OpenSession != session) return;
            OpenMod = game;
            ShowModTree(tree);
            ShowModProblems(game, null);
            _session.Log.Info($"Listed the game's files: {game.Files.Count}.");
        });
    }

    /// <summary>The most that a file's detail takes of the list, so that a long archive name leaves room for the file's own.</summary>
    public static readonly FuncValueConverter<double, double> DetailWidth = new(list => list * 0.4);

    private void ShowModProblems(ModContents mod, string? left)
    {
        foreach (var problem in mod.Problems) _session.Log.Warning(problem);
        // the game's files are listed beside a load order, whose own problems stay
        List<string> lines = [.. mod.Source == ModSource.Game ? OpenSession!.Problems : [], .. mod.Problems];
        if (left != null) lines.Add(LeftLine(left));
        KeepProblems($"{Count(lines.Count, "problem")}.", lines);
        Messages.IsVisible = false;
    }

    private void ShowModTree(ModTree tree)
    {
        ModFiles.ItemsSource = tree;
        ForgetFile();
        ForgetNamedFiles();
        ShowNamedFiles();
        LeftSwitch.IsVisible = true;
        ShowFilesPane.IsChecked = true;
        ShowLeft(true);
    }

    private void HideModTree()
    {
        ModFiles.ItemsSource = null;
        ForgetFile();
        ForgetNamedFiles();
        ShowNamedFiles();
        LeftSwitch.IsVisible = false;
        ShowRecordsPane.IsChecked = true;
        ShowLeft(false);
    }

    private void ShowLeft(bool files)
    {
        ModFiles.IsVisible = files;
        ModBar.IsVisible = files && OpenMod is { Source: not ModSource.Game };
        LeftPane.IsVisible = !files;
        if (_at < 0) ShowNothingPicked();
    }

    // A mod whose records aren't open (ModContents.Session): what the last load order showed goes.
    private void ShowNoRecords()
    {
        CloseSearch();
        _filtering?.Cancel(); // its own run disposes it
        _filtering = null;
        _allRecords = null;
        Records.ItemsSource = null;
        FilterCount.Text = null;
        ShowFilterStatus(null);
        PluginList.ItemsSource = null;
        ClearRecord();
        ForgetReferences();
        ShowPreview(null);
    }

    private static string LeftLine(string left) =>
        $"The temp folder {SafeText.OneLine(left)} of what was open before couldn't be deleted, because another program has a file in it open. You can delete it.";

    private void WarnLeft(string? left)
    {
        if (left != null) _session.Log.Warning($"The temp folder {left} couldn't be deleted, because another program has a file in it open. You can delete it.");
    }
}

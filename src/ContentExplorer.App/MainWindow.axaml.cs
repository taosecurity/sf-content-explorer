using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

internal sealed partial class MainWindow : Window
{
    private readonly AppSession _session;
    private CancellationTokenSource? _opening;
    private bool _closed;
    private Task<ContentSession>? _rebuilding; // an open that works in a temp folder, which closing the window waits for
    private string? _openedPluginsTxt;   // of the open load order, which an export must not write over

    /// <summary>ContentSession.Open; a test puts its own here to hold an open at a known point.</summary>
    internal Func<SessionInput, IProgress<IndexProgress>, CancellationToken, ContentSession> Opener { get; set; }
        = (what, progress, cancel) => ContentSession.Open(what, progress, cancel);

    /// <summary>The open load order, or null.</summary>
    internal ContentSession? OpenSession { get; private set; }

    public MainWindow(AppSession session)
    {
        _session = session;
        Launch = LaunchIt;
        LearnedCache.Root = session.Store.CacheDir; // triage's cache: not in the folder of the user's own sf-mod-check
        InitializeComponent();
        Title = ProductInfo.Name;
        var settings = session.Settings;
        if (settings.WindowWidth > 0) Width = settings.WindowWidth;
        if (settings.WindowHeight > 0) Height = settings.WindowHeight;
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;

        OpenDefault.Click += async (_, _) => await OpenAsync(WithFolders(new()));
        OpenPlugins.Click += OnOpenPlugins;
        OpenPluginsTxt.Click += OnOpenPluginsTxt;
        OpenMo2.Click += OnOpenMo2;
        Exit.Click += (_, _) => Leave();
        CancelButton.Click += (_, _) => CancelOpen();
        SetUpHeadings(Records);
        SetUpLook();
        SetUpStubs();
        SetUpHelp();
        CloseMessage.Click += (_, _) => Messages.IsVisible = false;
        ShowProblems.Click += (_, _) =>
        {
            if (Messages.IsVisible && MessageText.Text == _problemText) Messages.IsVisible = false; // a second click puts the list away
            else ShowMessage(_problemText, _openProblems, MarkKind.Attention);
        };
        SetUpFilter();
        SetUpSearch();
        SetUpRecord();
        SetUpRaw();
        SetUpFind();
        SetUpReferences();
        SetUpExport();
        SetUpSpriggit();
        SetUpClean();
        SetUpTools();
        SetUpMod();
    }

    // The type headings of a list that shows a RecordList open and close by a tap or a key.
    private void SetUpHeadings(ListBox list)
    {
        list.Tapped += (_, e) =>
        {
            if (e.Source is not StyledElement { DataContext: TypeHeader heading }) return;
            var keep = e.KeyModifiers.HasFlag(KeyModifiers.Control); // Ctrl adds to what is selected
            if (keep && heading.Open && list.Selection.SelectedItems.OfType<RecordLine>().Any(l => l.Type == heading.Type))
            {
                // a record under a closed heading can't stay selected, and an export would leave it out
                if (_exporting == null) ShowExport($"{heading.Type} stays open, because records under it are selected. A click without Ctrl closes it and ends the selection.");
                return;
            }
            SetOpen(list, heading.Type, !heading.Open, keep);
        };
        list.AddHandler(KeyDownEvent, OnHeadingKey, RoutingStrategies.Tunnel); // before the list takes the arrows
    }

    // Enter opens or closes the selected heading; Right opens it and Left closes it.
    private static void OnHeadingKey(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: TypeHeader heading } list) return;
        bool? open = e.Key switch { Key.Enter => !heading.Open, Key.Right => true, Key.Left => false, _ => null };
        if (open is not { } to) return;
        SetOpen(list, heading.Type, to);
        e.Handled = true;
    }

    private static void SetOpen(ListBox list, string type, bool open, bool keep = false)
    {
        if (list.ItemsSource is not RecordList records || records.SetOpen(type, open) is not (>= 0 and var at)) return;
        if (!keep) list.SelectedIndex = at;
        list.ScrollIntoView(at);
        list.ContainerFromIndex(at)?.Focus(); // so the keyboard goes on from the heading
    }

    /// <summary>Puts a list in the record pane, in place of the one there.</summary>
    internal void ShowRecords(RecordList records) => Records.ItemsSource = records;

    /// <summary>What the command line asks the window to open.</summary>
    internal static SessionInput InputFrom(Core.Cli.CliOptions o) => new()
    {
        DataDir = o.DataDir, PluginsTxt = o.PluginsTxt, Mo2 = o.Mo2, Mo2Profile = o.Mo2Profile,
        Plugins = o.Plugins, MastersDirs = o.MastersDirs,
    };

    // A --data or --masters-dir given at startup still holds for what the menu opens.
    private SessionInput WithFolders(SessionInput what) => what with
    {
        DataDir = _session.Options.DataDir,
        MastersDirs = what.Plugins.Count > 0 ? _session.Options.MastersDirs : [],
    };

    /// <summary>The Data folder for a mod and its winners: the command line's, else that of what is open. Without the game
    /// in it, it is only a plugin's own folder, or Steam's usual one on a PC that has none, and null leaves it to Core.</summary>
    private string? KnownDataDir => _session.Options.DataDir
        ?? ((OpenMod?.DataDir ?? OpenSession?.DataDir) is { } data && TriageCommand.HasStarfield(data) ? data : null);

    /// <summary>Opens a load order in the background. What was open stays until the new one is ready, so a cancel or a
    /// failure leaves it as it was. Does nothing while another open is running.</summary>
    /// <param name="rebuild">what opens it in place of Opener, when that works in a temp folder</param>
    internal async Task OpenAsync(SessionInput what, Func<SessionInput, IProgress<IndexProgress>, CancellationToken, ContentSession>? rebuild = null)
    {
        var opener = rebuild ?? Opener;
        await OpenInBackgroundAsync("Opening plugins...", async (cancel, progress) =>
        {
            var clock = Stopwatch.StartNew();
            var opening = Task.Run(() => opener(what, progress, cancel.Token), cancel.Token);
            if (rebuild != null) _rebuilding = opening;
            var opened = await opening;
            if (_closed || cancel.IsCancellationRequested) // asked for after the last place Core looks
            {
                opened.Dispose();
                throw new OperationCanceledException(cancel.Token);
            }
            StopExport("was stopped because another load order was opened.");
            var left = CloseSession();
            HideModTree();
            OpenSession = opened;
            _openedPluginsTxt = what.PluginsTxt;
            AllowWork();
            Show(opened, NameOf(what, opened), left);
            _session.Log.Info($"Opened {opened.Plugins.Count} plugins, {opened.Index.Count} records from {opened.Source} in {clock.Elapsed.TotalSeconds:0.0} s.");
            foreach (var problem in opened.Problems) _session.Log.Warning(problem);
        });
    }

    /// <summary>Runs one open with the busy bar, Cancel and the messages. Does nothing while another open is running.</summary>
    private async Task OpenInBackgroundAsync(string start, Func<CancellationTokenSource, IProgress<IndexProgress>, Task> open)
    {
        if (_opening != null) return;
        var cancel = _opening = new CancellationTokenSource();
        ShowBusy(true);
        BusyText.Text = start;
        BusyBar.IsIndeterminate = true;
        Messages.IsVisible = false;
        if (_exporting == null) ExportPanel.IsVisible = false; // how earlier work ended
        var progress = new Progress<IndexProgress>(p =>
        {
            if (_opening != cancel) return; // a report that arrives after the end
            BusyText.Text = SafeText.OneLine($"{p.Phase}: {p.Plugin}");
            ShowProgress(BusyBar, p);
        });
        try
        {
            await open(cancel, progress);
        }
        catch (OperationCanceledException e)
        {
            WarnLeft(ModContents.LeftBehindBy(e));
            _session.Log.Info(Cancelled);
            ShowOpenFailed(Cancelled, []);
        }
        catch (SessionException e)
        {
            WarnLeft(ModContents.LeftBehindBy(e));
            _session.Log.Warning($"Can't open: {e.Message}");
            foreach (var line in e.Details) _session.Log.Warning($"  {line}");
            ShowOpenFailed($"Can't open: {ForWindow(e.Message).TrimEnd('.', ' ')}. You can also pick another way in the File menu.", e.Details);
        }
        catch (Exception e)
        {
            WarnLeft(ModContents.LeftBehindBy(e));
            _session.Log.Error("Opening failed", e);
            ShowOpenFailed(Failed("Opening", e), []);
        }
        finally
        {
            _opening = null;
            _rebuilding = null;
            _openingMod = null;
            cancel.Dispose();
            ShowBusy(false);
        }
    }

    /// <summary>A failed or stopped open leaves what was open, so its problems stay listed.</summary>
    private void ShowOpenFailed(string text, IReadOnlyList<string> lines) =>
        ShowMessage(_openProblems.Count == 0 ? text : $"{text} The problems of what is still open are listed below.", [.. lines, .. _openProblems],
            text == Cancelled ? null : MarkKind.Error);

    private const string Cancelled = "Opening was cancelled.";

    /// <summary>sf-mod-check words an MO2 problem for its command line, and the window has no options to give.</summary>
    private static string ForWindow(string message) => message
        .Replace("Give --mo2 the MO2", "Pick the MO2", StringComparison.Ordinal)
        .Replace("no --profile given and no profile selected", "no profile selected", StringComparison.Ordinal)
        .Replace("Run again with --profile <name> (a folder in ", "Pick one profile's folder instead (a folder in ", StringComparison.Ordinal)
        .Replace("Run again with --profile and one of the folder names in ", "Pick one of the profile folders in ", StringComparison.Ordinal)
        .Replace("(from --profile)", "(as given)", StringComparison.Ordinal)
        .Replace("pick another profile with --profile", "pick another profile", StringComparison.Ordinal);

    /// <summary>Closes what is open. Returns a temp folder that couldn't be deleted, which is logged too.</summary>
    private string? CloseSession()
    {
        var mod = OpenMod;
        ForgetNamedFiles(); // cancels a read, which closing the mod would wait for
        // a mod that triage is reading is closed when triage has stopped, so the window doesn't wait for it here
        if (mod != null && DisposeAfterTriage(mod)) mod = null;
        mod?.Dispose();
        var left = mod?.LeftBehind;
        // the game's files sit beside a load order, which the game source leaves open; a mod owns its session
        if (OpenMod is null or { Source: ModSource.Game })
        {
            OpenSession?.Dispose();
            left = OpenSession?.LeftBehind;
        }
        OpenSession = null;
        OpenMod = null;
        KeepProblems("", []);
        WarnLeft(left);
        return left;
    }

    internal void CancelOpen()
    {
        if (_opening is not { } open) return;
        open.Cancel();
        BusyText.Text = "Cancelling...";
    }

    /// <summary>What works on the open load order needs one, and does one thing at a time.</summary>
    private void AllowWork() => ExportMenu.IsEnabled = PreviewClean.IsEnabled = CleanPlugin.IsEnabled = OpenSession != null && _exporting == null;

    private void ShowBusy(bool busy)
    {
        Busy.IsVisible = busy;
        foreach (var entry in FileMenu.Items.OfType<MenuItem>()) if (entry != Exit) entry.IsEnabled = !busy;
    }

    /// <summary>What was opened, in a few words.</summary>
    private static string NameOf(SessionInput what, ContentSession opened) =>
        what.Mo2 != null ? "Mod Organizer 2" : what.PluginsTxt != null ? "Load order"
        : opened.ChosenPlugin is { } one ? $"{opened.Plugins[one]} and its masters"
        : what.Plugins.Count > 0 ? $"{Count(what.Plugins.Count, "plugin")} and their masters"
        : "My load order";

    private static string Count(long n, string one) => Invariant($"{n:N0} {one}{(n == 1 ? "" : "s")}");

    private void ShowName(string name, string counts, string where)
    {
        (OpenName.Text, OpenCount.Text, Status.Text) = (SafeText.OneLine(name), counts, SafeText.OneLine(where));
        ToolTip.SetTip(OpenName, OpenName.Text);
        ToolTip.SetTip(OpenCount, counts);
        ToolTip.SetTip(Status, Status.Text);
        // Avalonia 12.1 keeps the old width of a text that changes while a row above it goes away, here the busy bar
        ((Control)OpenName.Parent!).InvalidateMeasure();
    }

    private void Show(ContentSession content, string name, string? left = null)
    {
        ShowName(name, $"{Count(content.Plugins.Count, "plugin")}, {Count(content.Index.Count, "record")}", $"Load order: {content.Source}");
        PluginList.ItemsSource = content.Plugins
            .Select((plugin, i) => new PluginLine(SafeText.OneLine(plugin), Invariant($"{content.Index.CountIn(i):N0}")))
            .ToList();
        FitIds();
        ClearRecord(); // the history belongs to the load order that was open
        ForgetReferences();
        ShowPreview(null);
        ShowAllRecords(content);
        List<string> lines = [.. content.Problems];
        if (left != null) lines.Add(LeftLine(left));
        KeepProblems($"{Count(lines.Count, "problem")}. {content.ProblemsFix}", lines);
    }

    private IReadOnlyList<string> _openProblems = []; // of the load order or mod that is open
    private string _problemText = "";

    /// <summary>Puts the problems of what is open into one line at the bottom of the window. Show opens the list.</summary>
    private void KeepProblems(string text, IReadOnlyList<string> lines)
    {
        (_problemText, _openProblems) = (text.TrimEnd(), lines);
        ProblemBar.IsVisible = lines.Count > 0;
        ShareStatusBar();
        if (lines.Count == 0) return;
        ProblemLine.Text = $"{Count(lines.Count, "problem")}: {lines[0]}";
        ToolTip.SetTip(ProblemBar, string.Join("\n", lines.Take(20)));
        _session.Log.Debug($"Shown: {ProblemLine.Text}");
    }

    /// <param name="mark">what kind of message it is; null for one that only tells how something ended</param>
    private void ShowMessage(string text, IReadOnlyList<string> lines, MarkKind? mark = MarkKind.Attention)
    {
        _session.Log.Debug($"Shown: {text}"); // what calls this logs the lines
        MessageMark.IsVisible = mark != null;
        if (mark is { } kind) MessageMark.Set(kind);
        CloseMessage.Classes.Set("problem", mark == MarkKind.Attention); // the amber of its mark
        MessageText.Text = text;
        ProblemList.ItemsSource = lines;
        ProblemList.IsVisible = lines.Count > 0;
        Messages.IsVisible = true;
    }

    // The three pickers: each only turns what was picked into a SessionInput. A cancelled picker does nothing.

    private async void OnOpenPlugins(object? sender, RoutedEventArgs e)
    {
        var files = await PickFiles("Open plugins", "Starfield plugins", ["*.esm", "*.esp", "*.esl"], many: true);
        if (files.Count > 0) await OpenAsync(WithFolders(new() { Plugins = files }));
    }

    private async void OnOpenPluginsTxt(object? sender, RoutedEventArgs e)
    {
        var files = await PickFiles("Open a Plugins.txt", "Plugins.txt", ["*.txt"], many: false);
        if (files.Count > 0) await OpenAsync(WithFolders(new() { PluginsTxt = files[0] }));
    }

    private async void OnOpenMo2(object? sender, RoutedEventArgs e)
    {
        if (await FolderPicker("Open a Mod Organizer 2 folder") is { } dir) await OpenAsync(WithFolders(SessionInput.ForMo2Folder(dir)));
    }

    /// <summary>What a status line says when work failed. The log has the whole error.</summary>
    private string Failed(string what, Exception e) => SafeText.OneLine($"{what} failed: {e.Message} The details are in {_session.Log.FilePath}.");

    private static void ShowProgress(ProgressBar bar, IndexProgress p)
    {
        bar.IsIndeterminate = p.Total <= 0;
        if (p.Total > 0) bar.Value = (double)p.Done / p.Total;
    }

    /// <summary>A click on a line opens it, and so does Enter on the selected one.</summary>
    private static void OnOpen<T>(ListBox list, Action<T> open) where T : class
    {
        list.Tapped += (_, e) => { if ((e.Source as StyledElement)?.DataContext is T line) open(line); };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || list.SelectedItem is not T line) return;
            open(line);
            e.Handled = true;
        };
    }

    private async Task<List<string>> PickFiles(string title, string kind, string[] patterns, bool many)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = title, AllowMultiple = many, FileTypeFilter = [new FilePickerFileType(kind) { Patterns = patterns }],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    /// <summary>Exit in the File menu, and Ctrl+Q: the same as the window's X.</summary>
    private void Leave()
    {
        _session.Log.Info("Exit was chosen.");
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        var settings = _session.Settings;
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) // a maximized or minimized size isn't the one to come back to
            (settings.WindowWidth, settings.WindowHeight) = (ClientSize.Width, ClientSize.Height);
        KeepWidths();
        base.OnClosing(e);
        if (_session.Store.Save(settings) || _closeUnsaved || e.Cancel || e.CloseReason == WindowCloseReason.OSShutdown) return;
        e.Cancel = true; // there is no window left to say it in after this
        _ = AskToCloseAsync();
    }

    private bool _closeUnsaved;

    private async Task AskToCloseAsync()
    {
        if (!await Asker($"{NotSaved} Close the window now, and this session's fonts, widths, theme and window size are lost.", "Close anyway")) return;
        _closeUnsaved = true;
        Close();
    }

    private string NotSaved => SafeText.OneLine($"The settings can't be saved: can't write {_session.Store.FilePath}. Check that the folder can be written to.");

    /// <summary>Saves the settings after a change, and says so when the file can't be written.</summary>
    private void SaveSettings()
    {
        if (!_session.Store.Save(_session.Settings)) SayNotSaved();
    }

    private void SayNotSaved()
    {
        if (!_closed) ShowMessage($"{NotSaved} What you changed holds until you close the window.", [], MarkKind.Error);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _filtering?.Cancel();
        _searching?.Cancel();
        _viewing?.Cancel();
        _rawing?.Cancel();
        _filesReading?.Cancel();
        _linking?.Cancel();
        _linking = null; // a read that ends all the same has no window to show it in
        CancelOpen();
        StopExport("was stopped.");
        // so that the half-written file or the temp folder is removed before the program ends
        try { _writing?.Wait(TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { } // the export's own catch says how it ended
        try { if (_rebuilding?.Wait(TimeSpan.FromSeconds(10)) == true) _rebuilding.Result.Dispose(); }
        catch (AggregateException) { }
        if (_openingMod is { } opening && EndsInTime(Task.WhenAny(opening))) // which waits without its exception
        {
            try
            {
                var mod = opening.GetAwaiter().GetResult().Mod;
                mod.Dispose();
                WarnLeft(mod.LeftBehind);
            }
            catch (Exception why) { WarnLeft(ModContents.LeftBehindBy(why)); } // the open's own message comes too late for the log
        }
        CloseSession();
        WaitForTriage();
        base.OnClosed(e);
    }
}

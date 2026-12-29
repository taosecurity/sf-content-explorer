using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>Opening from the command line and in the window, on made-up plugins.</summary>
public sealed class OpeningTests
{
    private static MainWindow Window(string dir, CliOptions? options = null)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var window = new MainWindow(new AppSession(options ?? new CliOptions(), Logger.Null, store, store.Load()));
        window.Show();
        return window;
    }

    private static T Find<T>(MainWindow w, string name) where T : Avalonia.Controls.Control =>
        Avalonia.Controls.ControlExtensions.FindControl<T>(w, name)!;

    /// <summary>The status bar has the problems of what is open on one line, and Show there lists them.</summary>
    private static void ShowProblems(MainWindow w, string holds)
    {
        Assert.False(Find<Avalonia.Controls.StackPanel>(w, "Messages").IsVisible);
        Assert.True(Find<Avalonia.Controls.DockPanel>(w, "ProblemBar").IsVisible);
        Assert.Contains(holds, Text(w, "ProblemLine"));
        void Click(string name) => Find<Avalonia.Controls.Button>(w, name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        foreach (var again in new[] { "ShowProblems", "CloseMessage" }) // both put the list away
        {
            Click("ShowProblems");
            Assert.True(Find<Avalonia.Controls.StackPanel>(w, "Messages").IsVisible);
            Click(again);
            Assert.False(Find<Avalonia.Controls.StackPanel>(w, "Messages").IsVisible);
        }
        Click("ShowProblems");
    }

    private static string Text(MainWindow w, string name) => Find<Avalonia.Controls.TextBlock>(w, name).Text ?? "";

    [Fact]
    public void The_command_line_says_what_to_open()
    {
        var parsed = CommandLine.Parse(["--data", "D", "--plugin=a.esm", "--plugin", "b b.esm", "--masters-dir", "M"]);
        Assert.True(parsed.Ok);
        Assert.False(parsed.UsesTerminal);
        var input = MainWindow.InputFrom(parsed.Options!);
        Assert.Equal(("D", (string?)null, (string?)null), (input.DataDir, input.PluginsTxt, input.Mo2));
        Assert.Equal(["a.esm", "b b.esm"], input.Plugins);
        Assert.Equal(["M"], input.MastersDirs);

        var mo2 = MainWindow.InputFrom(CommandLine.Parse(["--mo2", "I", "--profile=Two words", "--plugins", "P.txt"]).Options!);
        Assert.Equal(("I", "Two words", "P.txt"), (mo2.Mo2, mo2.Mo2Profile, mo2.PluginsTxt));
    }

    /// <summary>The reading code's own messages for these name options of sf-mod-check that this program doesn't have.</summary>
    [Fact]
    public void A_message_names_no_option_that_this_program_does_not_have()
    {
        using var order = new SessionTests.Order();
        string Why(SessionInput what)
        {
            var (before, printed) = (Console.Error, new StringWriter());
            Console.SetError(printed);
            try { return Assert.Throws<SessionException>(() => ContentSession.Open(what).Dispose()).Message + printed; }
            finally { Console.SetError(before); }
        }
        var alone = Why(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt, MastersDirs = [order.Dir] });
        Assert.StartsWith("--masters-dir says where the masters of a --plugin are, so give --plugin ", alone);
        Assert.DoesNotContain("--extra-data", alone);
        // on Linux this comes before the message that asks for --data
        Assert.StartsWith("--masters-dir says where ", Why(new() { MastersDirs = [order.Dir] }));
        var export = Path.Combine(order.Dir, "vortex.json");
        File.WriteAllText(export, "[{\"name\": \"SeBase.esm\", \"enabled\": true}]");
        var vortex = Why(new() { DataDir = order.Data, PluginsTxt = export });
        Assert.Contains("vortex.json is a Vortex export, not a Plugins.txt.", vortex);
        Assert.DoesNotContain("--vortex", vortex);
    }

    [Theory]
    [InlineData("--json=no")]
    [InlineData("--csv=")]
    [InlineData("--verbose=false")]
    public void A_switch_with_a_value_is_refused(string option)
    {
        var parsed = CommandLine.Parse(["export", "Se_Misc", option]);
        Assert.Equal($"{option[..option.IndexOf('=')]} takes no value. Leave out '{option[option.IndexOf('=')..]}'.", parsed.Error);
    }

    /// <summary>A click on a link starts xdg-open by its name alone on Linux, and .NET looks in the current folder first.</summary>
    [Fact]
    public void The_window_leaves_the_folder_it_was_started_in()
    {
        using var box = new Sandbox();
        var (before, store) = (Environment.CurrentDirectory, new SettingsStore(new AppPaths(Path.Combine(box.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null));
        var (from, own) = (Directory.CreateDirectory(Path.Combine(box.Dir, "from")).FullName, Directory.CreateDirectory(Path.Combine(box.Dir, "own")).FullName);
        try
        {
            Directory.SetCurrentDirectory(from);
            from = Environment.CurrentDirectory; // without links
            using var log = new Logger("run.log", false, TextWriter.Null);
            var session = App.Program.Started(new CliOptions { Plugins = ["a.esm"] }, log, store, own);
            Assert.Equal(Path.GetFileName(own), Path.GetFileName(Environment.CurrentDirectory));
            // what was given at the start, and the log, are still found
            Assert.Equal([Path.Combine(from, "a.esm")], session.Options.Plugins);
            Assert.Equal(Path.Combine(from, "run.log"), log.FilePath);
        }
        finally { Directory.SetCurrentDirectory(before); }
    }

    [Theory]
    [InlineData("--plugin")]
    [InlineData("--data", "--verbose")]
    [InlineData("--data", " ")]
    [InlineData("--mo2=")]
    [InlineData("--plugins", "a.txt", "--plugins", "b.txt")]
    public void A_load_order_option_without_one_value_is_refused_by_name(params string[] args)
    {
        var parsed = CommandLine.Parse(args);
        Assert.False(parsed.Ok);
        Assert.Contains(args[0].TrimEnd('='), parsed.Error);
    }

    [Fact]
    public void A_profile_folder_opens_that_profile_of_its_instance()
    {
        using var box = new Sandbox();
        var profile = Directory.CreateDirectory(Path.Combine(box.Dir, "profiles", "Second")).FullName;
        Assert.Equal(profile, SessionInput.ForMo2Folder(profile).Mo2); // no ModOrganizer.ini: taken as it is
        File.WriteAllText(Path.Combine(box.Dir, "ModOrganizer.ini"), "[General]\n");
        var one = SessionInput.ForMo2Folder(profile + Path.DirectorySeparatorChar);
        Assert.Equal((box.Dir, "Second"), (one.Mo2, one.Mo2Profile));
        var all = SessionInput.ForMo2Folder(box.Dir);
        Assert.Equal((box.Dir, (string?)null), (all.Mo2, all.Mo2Profile));
    }

    [AvaloniaFact]
    public async Task The_window_opens_a_load_order_and_says_what_it_holds()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        Assert.NotNull(w.OpenSession);
        Assert.Equal(("Load order", $"4 plugins, {w.OpenSession!.Index.Count:N0} records"), (Text(w, "OpenName"), Text(w, "OpenCount")));
        Assert.False(Find<Avalonia.Controls.DockPanel>(w, "ProblemBar").IsVisible);
        // Avalonia keeps an old width when the busy bar goes in the same moment
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        var name = Find<Avalonia.Controls.TextBlock>(w, "OpenName");
        Assert.Equal(name.DesiredSize.Width, name.Bounds.Width, 1.0);
        Assert.False(Find<Avalonia.Controls.StackPanel>(w, "Messages").IsVisible);
        Assert.False(Find<Avalonia.Controls.Grid>(w, "Busy").IsVisible);
        w.Close();
        Assert.Null(w.OpenSession);
        File.Delete(order.PluginFile("SeBase.esm")); // nothing holds it open
    }

    [AvaloniaFact]
    public async Task A_missing_master_is_named_with_the_fix()
    {
        using var order = new SessionTests.Order();
        File.Delete(order.PluginFile("SeLight.esm")); // a master of SePatch.esm
        var w = Window(order.Dir);
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        ShowProblems(w, "SeLight.esm");
        Assert.Contains("Install or enable a missing plugin", Text(w, "MessageText"));
        var lines = (IReadOnlyList<string>)Find<Avalonia.Controls.ListBox>(w, "ProblemList").ItemsSource!;
        Assert.Contains(lines, l => l.Contains("SePatch.esm") && l.Contains("SeLight.esm"));
        Assert.DoesNotContain("Mutagen", Text(w, "MessageText"));
        w.Close();
    }

    /// <summary>Such a plugin can be fine, so nothing tells the user to install it again.</summary>
    [AvaloniaFact]
    public async Task Records_that_cannot_be_read_are_not_called_a_damaged_file()
    {
        using var order = new SessionTests.Order();
        order.Change("SeBase.esm", "fSeSetting", fields => fields.Append(("BFCB", [])));
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        var w = Window(order.Dir);
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        ShowProblems(w, "1 problem: SePatch.esm: ");
        Assert.Contains("the plugin itself can be fine. The Raw tab shows such a record's data.", Text(w, "MessageText"));
        Assert.DoesNotContain("install", Text(w, "MessageText"));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Opening_something_takes_the_result_of_earlier_work_away()
    {
        using var order = new SessionTests.Order();
        var what = new SessionInput { DataDir = order.Data, PluginsTxt = order.PluginsTxt };
        var w = Window(order.Dir);
        await w.OpenAsync(what);
        w.SavePicker = () => Task.FromResult<string?>(Path.Combine(order.Dir, "out.txt"));
        Find<Avalonia.Controls.MenuItem>(w, "ExportAll").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
        await w.Exporting;
        Assert.True(Find<Avalonia.Controls.StackPanel>(w, "ExportPanel").IsVisible);
        await w.OpenAsync(what);
        Assert.False(Find<Avalonia.Controls.StackPanel>(w, "ExportPanel").IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_failed_open_keeps_the_problems_of_what_is_still_open()
    {
        using var order = new SessionTests.Order();
        File.Delete(order.PluginFile("SeLight.esm")); // a master of SePatch.esm
        var w = Window(order.Dir);
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        var open = w.OpenSession;
        await w.OpenAsync(new() { DataDir = order.Data, Plugins = [Path.Combine(order.Data, "SeGone.esm")] });
        Assert.Same(open, w.OpenSession);
        Assert.StartsWith("Can't open:", Text(w, "MessageText"));
        var lines = (IReadOnlyList<string>)Find<Avalonia.Controls.ListBox>(w, "ProblemList").ItemsSource!;
        Assert.Contains(lines, l => l.Contains("SePatch.esm") && l.Contains("SeLight.esm"));
        w.Close();
    }

    [AvaloniaFact]
    public async Task An_unreadable_plugin_is_named()
    {
        using var order = new SessionTests.Order();
        File.WriteAllText(order.PluginFile("SeMedium.esm"), "not a plugin");
        var w = Window(order.Dir);
        await w.OpenAsync(new() { DataDir = order.Data, Plugins = [order.PluginFile("SeMedium.esm")] });
        Assert.Null(w.OpenSession);
        Assert.StartsWith("Can't open:", Text(w, "MessageText"));
        Assert.Contains("SeMedium.esm", Text(w, "MessageText"));
        w.Close();
    }

    [AvaloniaFact]
    public async Task An_MO2_folder_that_cannot_be_used_says_why()
    {
        using var box = new Sandbox();
        File.WriteAllText(Path.Combine(box.Dir, "ModOrganizer.ini"), "[General]\n");
        var w = Window(box.Dir);
        await w.OpenAsync(SessionInput.ForMo2Folder(box.Dir)); // no profile is selected in it
        Assert.StartsWith("Can't open:", Text(w, "MessageText"));
        Assert.Contains("no profile selected", Text(w, "MessageText"));
        Assert.Contains(box.Dir, Text(w, "MessageText"));
        Assert.DoesNotContain("master", Text(w, "MessageText"));
        Assert.DoesNotContain("--", Text(w, "MessageText")); // the window has no options to give

        await w.OpenAsync(SessionInput.ForMo2Folder(Path.Combine(box.Dir, "gone")));
        Assert.Contains("there is no MO2 folder at", Text(w, "MessageText"));
        Assert.DoesNotContain("--", Text(w, "MessageText"));
        w.Close();
    }

    /// <summary>Progress shows while the open runs, a second open waits its turn, and Cancel keeps what was open.</summary>
    [AvaloniaFact]
    public async Task Progress_shows_and_cancel_keeps_what_was_open()
    {
        using var order = new SessionTests.Order();
        var what = new SessionInput { DataDir = order.Data, PluginsTxt = order.PluginsTxt };
        var w = Window(order.Dir);
        await w.OpenAsync(what);
        var first = w.OpenSession;

        using var go = new ManualResetEventSlim();
        int opens = 0;
        w.Opener = (input, progress, cancel) =>
        {
            Interlocked.Increment(ref opens);
            progress.Report(new("Reading records", "Se\u001bBase.esm", 1, 4));
            go.Wait(TimeSpan.FromSeconds(30));
            return ContentSession.Open(input, progress, cancel);
        };
        var running = w.OpenAsync(what);
        for (int i = 0; i < 500 && Text(w, "BusyText") != @"Reading records: Se\u001bBase.esm"; i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(@"Reading records: Se\u001bBase.esm", Text(w, "BusyText"));
        Assert.Equal(0.25, Find<Avalonia.Controls.ProgressBar>(w, "BusyBar").Value);
        Assert.True(Find<Avalonia.Controls.Grid>(w, "Busy").IsVisible);
        Assert.False(Find<Avalonia.Controls.MenuItem>(w, "OpenDefault").IsEnabled);
        Assert.True(Find<Avalonia.Controls.MenuItem>(w, "Exit").IsEffectivelyEnabled);
        Find<Avalonia.Controls.TextBlock>(w, "BusyText").Text = new string('n', 2000); // a long name takes no room from the bar and Cancel
        w.UpdateLayout();
        var (bar, stop) = (Find<Avalonia.Controls.ProgressBar>(w, "BusyBar").Bounds, Find<Avalonia.Controls.Button>(w, "CancelButton").Bounds);
        Assert.True(bar.Width >= 100 && bar.Right <= stop.Left && stop.Right <= w.Bounds.Width, $"bar {bar}, Cancel {stop}");
        await w.OpenAsync(what); // ignored while the first runs

        w.CancelOpen();
        go.Set();
        await running;
        Assert.Equal(1, opens);
        Assert.Same(first, w.OpenSession);
        Assert.Equal("Opening was cancelled.", Text(w, "MessageText"));
        Assert.True(Find<Avalonia.Controls.MenuItem>(w, "OpenDefault").IsEnabled);
        w.Close();
    }

    /// <summary>Exit takes the way of the window's X: the settings are saved, and an open that runs is cancelled.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Exit_and_its_key_close_the_window_as_the_X_does_also_while_an_open_runs(bool key)
    {
        using var order = new SessionTests.Order();
        var logFile = Path.Combine(order.Dir, "exit.log");
        using (var log = new Logger(logFile, verbose: false, null))
        {
            var store = new SettingsStore(new AppPaths(Path.Combine(order.Dir, "cfg"), Path.DirectorySeparatorChar), log);
            var w = new MainWindow(new AppSession(new CliOptions { DataDir = order.Data }, log, store, store.Load()));
            w.Show();
            using var started = new ManualResetEventSlim();
            bool? stopped = null;
            w.Opener = (_, _, cancel) =>
            {
                started.Set();
                stopped = cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(20));
                throw new OperationCanceledException(cancel);
            };
            var running = w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
            Assert.True(started.Wait(TimeSpan.FromSeconds(20)));
            if (key) w.KeyPress(Avalonia.Input.Key.Q, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.None, null);
            else Find<Avalonia.Controls.MenuItem>(w, "Exit").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
            Assert.False(w.IsVisible);
            await running;
            Assert.True(stopped);
            Assert.True(File.Exists(store.FilePath));
        }
        Assert.Single(File.ReadAllLines(logFile), l => l.Contains("Exit was chosen."));
    }

    [AvaloniaFact]
    public void File_is_the_first_menu_and_Exit_its_last_line()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        var file = s.Find<Avalonia.Controls.MenuItem>("FileMenu");
        Assert.Same(file, ((Avalonia.Controls.Menu)file.Parent!).Items[0]);
        Assert.Equal("_File", file.Header);
        Assert.Equal(("E_xit", "Ctrl+Q"), (s.W.Exit.Header, s.W.Exit.InputGesture!.ToString()));
        Assert.Same(s.W.Exit, file.Items[^1]);
        Assert.IsType<Avalonia.Controls.Separator>(file.Items[^2]);
        Assert.All(file.Items.OfType<Avalonia.Controls.MenuItem>().SkipLast(1), i => Assert.StartsWith("Open ", (string)i.Header!));
    }
}

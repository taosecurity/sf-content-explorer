using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>The window's Spriggit menu items and the "Outside programs" window, with a stand-in for Spriggit's program.</summary>
public sealed class SpriggitWindowTests
{
    private sealed class Shown : IDisposable
    {
        public SettingsStore Store { get; }
        public AppSettings Settings { get; }
        public MainWindow W { get; }
        /// <summary>What the user was asked, newest last.</summary>
        public List<string> Asked { get; } = [];
        public bool Answer { get; set; } = true;

        public Shown(SessionTests.Order order, string program, bool knowsData = true)
        {
            Store = new(new AppPaths(Path.Combine(order.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
            Settings = Store.Load();
            Settings.Spriggit.Program = program;
            W = new(new AppSession(new CliOptions { DataDir = knowsData ? order.Data : null }, Logger.Null, Store, Settings));
            W.Asker = (text, _) => { Asked.Add(text); return Task.FromResult(Answer); };
            W.Show();
        }

        public T Find<T>(string name) where T : Control => ControlExtensions.FindControl<T>(W, name)!;
        public string Exported => Find<TextBlock>("ExportStatus").Text!;
        public string Message => Find<StackPanel>("Messages").IsVisible ? Find<TextBlock>("MessageText").Text! : "";
        public List<string> Lines(string list) => Find<ListBox>(list).ItemsSource?.Cast<string>().ToList() ?? [];
        public void Click(string item) => Find<MenuItem>(item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        public void Pick(string? folder) => W.FolderPicker = _ => Task.FromResult(folder);

        public async Task Export(string? folder)
        {
            Pick(folder);
            Click("ExportSpriggit");
            await W.Exporting;
            Dispatcher.UIThread.RunJobs();
        }

        public async Task Open(string? folder)
        {
            Pick(folder);
            Click("OpenSpriggit");
            await W.OpeningSpriggit;
            await W.Filtering;
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose() => W.Close();
    }

    private static string Folder(SessionTests.Order order, string name) => Directory.CreateDirectory(Path.Combine(order.Dir, name)).FullName;

    [AvaloniaFact]
    public async Task The_selected_plugin_is_exported_and_the_folder_opens_again_after_asking()
    {
        using var order = new SessionTests.Order();
        using var standIn = new StandIn(order.Dir);
        using var s = new Shown(order, StandIn.Program);
        await s.W.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        var folder = Folder(order, "text");
        await s.Export(folder);
        Assert.Equal("Nothing was exported. Select one plugin in the plugin list first.", s.Exported);

        s.Find<ListBox>("PluginList").SelectedIndex = 3;
        s.Answer = false;
        await s.Export(folder);
        Assert.Empty(standIn.Started); // the user said no
        var asked = Assert.Single(s.Asked);
        Assert.Contains($"write SePatch.esm as YAML files into {folder}", asked);
        Assert.Contains("Spriggit.Yaml.Starfield 0.41.0", asked);
        Assert.Contains("downloads it from the internet", asked);

        s.Answer = true;
        s.Settings.Spriggit.Json = true;
        await s.Export(folder);
        Assert.Equal($"Exported SePatch.esm as 2 text file(s) to {folder}", s.Exported);
        Assert.Contains("Spriggit.Json.Starfield", standIn.Started);
        await s.Export(folder);
        Assert.StartsWith("Nothing was exported. ", s.Exported);
        Assert.Contains("isn't empty", s.Exported);

        var before = StandIn.TempFolders();
        await s.Open(null); // cancelled in the picker
        await s.Open(order.Data);
        Assert.Contains("isn't a Spriggit folder", s.Message);
        s.Answer = false;
        await s.Open(folder);
        Assert.Null(s.W.OpenSession!.ChosenPlugin); // still the load order
        s.Answer = true;
        await s.Open(folder);
        Assert.Contains("rebuild SePatch.esm", s.Asked[^1]);
        Assert.Contains("Spriggit.Json.Starfield 0.41.0", s.Asked[^1]);
        Assert.Equal(3, s.W.OpenSession!.ChosenPlugin);
        Assert.Contains(folder, s.Find<TextBlock>("Status").Text);
        var temp = Assert.Single(StandIn.TempFolders().Except(before));

        // the plugin that was opened is the one to export, with none selected
        await s.Export(Folder(order, "again"));
        Assert.StartsWith("Exported SePatch.esm as 2 ", s.Exported);
        await s.W.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        Assert.False(Directory.Exists(temp));
    }

    /// <summary>As with a Mod Organizer 2 folder that names a game outside Steam's usual folder.</summary>
    [AvaloniaFact]
    public async Task A_folder_opens_against_the_game_that_is_known_also_after_a_mod_without_records()
    {
        using var game = new ModContentsTests.Game();
        using var standIn = new StandIn(game.Order.Dir);
        using var s = new Shown(game.Order, StandIn.Program, knowsData: false);
        await s.W.OpenAsync(new() { DataDir = game.Order.Data, Plugins = [game.Order.PluginFile("ShatteredSpace.esm")] });
        var text = Folder(game.Order, "text");
        await s.Export(text);
        Assert.StartsWith("Exported ", s.Exported);
        using var apart = new Sandbox(); // a mod isn't opened from inside the game's folder
        File.WriteAllBytes(Path.Combine(apart.Dir, "readme.txt"), [1]);
        await s.W.OpenModAsync(apart.Dir);
        Assert.NotNull(s.W.OpenMod);
        Assert.Null(s.W.OpenSession);
        await s.Open(text);
        Assert.Contains("deserialize", standIn.Started);
        Assert.Equal(["-d", game.Order.Data], standIn.Started[^2..]);
        Assert.NotNull(s.W.OpenSession);
    }

    [AvaloniaFact]
    public async Task Without_a_usable_program_nothing_is_picked_or_run()
    {
        using var order = new SessionTests.Order();
        using var s = new Shown(order, "");
        await s.Open(order.Dir);
        Assert.Equal("This needs the Spriggit command-line program. Pick it in Settings, Outside programs.", s.Message);
        s.Settings.Spriggit.Program = Path.Combine(order.Dir, "gone.exe");
        await s.W.OpenAsync(new() { DataDir = order.Data, Plugins = [order.PluginFile("SePatch.esm")] });
        await s.Export(Folder(order, "text"));
        Assert.StartsWith("Nothing was exported. The Spriggit program can't be used: ", s.Exported);
        Assert.Contains("gone.exe doesn't exist.", s.Exported);
        Assert.Empty(s.Asked);
    }

    [AvaloniaFact]
    public async Task A_failure_lists_what_Spriggit_printed()
    {
        using var order = new SessionTests.Order();
        using var standIn = new StandIn(order.Dir);
        using var s = new Shown(order, StandIn.Program);
        await s.W.OpenAsync(new() { DataDir = order.Data, Plugins = [order.PluginFile("SePatch.esm")] });
        var good = Folder(order, "good");
        await s.Export(good);
        StandIn.How("fail");
        await s.Export(Folder(order, "bad"));
        Assert.StartsWith("Spriggit failed (exit code 3).", s.Exported);
        Assert.EndsWith($" {OutputFolder.Left(Path.Combine(order.Dir, "bad"))}", s.Exported);
        StandIn.How("nothing");
        await s.Export(Folder(order, "none"));
        Assert.EndsWith(" Nothing was exported.", s.Exported);
        StandIn.How("fail");
        Assert.Contains("stand-in: serialize", s.Lines("ExportProblems"));
        var open = s.W.OpenSession;
        await s.Open(good);
        Assert.StartsWith("Can't open: Spriggit failed (exit code 3).", s.Message);
        Assert.Contains("stand-in: deserialize", s.Lines("ProblemList"));
        Assert.Same(open, s.W.OpenSession);
    }

    [AvaloniaFact]
    public async Task Cancel_and_closing_the_window_stop_Spriggit_and_leave_nothing()
    {
        using var order = new SessionTests.Order();
        using var standIn = new StandIn(order.Dir);
        using var s = new Shown(order, StandIn.Program);
        await s.W.OpenAsync(new() { DataDir = order.Data, Plugins = [order.PluginFile("SePatch.esm")] });
        var good = Folder(order, "good");
        await s.Export(good);
        var before = StandIn.TempFolders();
        StandIn.How("wait");

        var stopped = Folder(order, "stopped");
        s.Pick(stopped);
        s.Click("ExportSpriggit");
        await standIn.Waiting();
        Assert.True(s.Find<ProgressBar>("ExportBar").IsIndeterminate);
        s.Find<Button>("ExportStop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await s.W.Exporting;
        Assert.Equal($"The export was cancelled. {OutputFolder.Left(stopped)}", s.Exported);

        s.Pick(good);
        s.Click("OpenSpriggit");
        await standIn.Waiting();
        s.Find<Button>("CancelButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await s.W.OpeningSpriggit;
        Assert.Equal("Opening was cancelled.", s.Message);
        Assert.Equal(before, StandIn.TempFolders());

        s.Click("OpenSpriggit");
        await standIn.Waiting();
        Assert.Single(StandIn.TempFolders().Except(before));
        s.W.Close();
        Assert.Equal(before, StandIn.TempFolders()); // at once: the program may end right after
        await s.W.OpeningSpriggit;
    }

    [AvaloniaFact]
    public void The_programs_window_keeps_what_is_typed_and_says_what_cannot_be_used()
    {
        using var order = new SessionTests.Order();
        using var s = new Shown(order, "");
        s.Click("OutsidePrograms");
        var p = s.W.ProgramsOpen!;
        Assert.Null(p.Wrong);
        p.Program.Text = "Spriggit.CLI.exe";
        Assert.Contains("isn't the full path", p.Wrong);
        p.Program.Text = $"\"{StandIn.Program}\""; // as Explorer copies it
        Assert.Null(p.Wrong);
        p.Format.SelectedIndex = 1;
        p.Version.Text = "0.40.1";
        p.Version.Text = "0.40.1 x";
        Assert.Contains("0.40.1 stays in use", p.Wrong);
        p.Close();
        Assert.Null(s.W.ProgramsOpen);
        Assert.Equal(new SpriggitSettings { Program = StandIn.Program, Json = true, Version = "0.40.1" }, s.Store.Load().Spriggit);
    }

    [AvaloniaFact]
    public async Task Only_the_button_that_goes_on_is_a_yes()
    {
        using var order = new SessionTests.Order();
        using var s = new Shown(order, "");
        async Task<bool> Answer(Action<AskWindow> how)
        {
            var ask = new AskWindow("Made up", "Go on?", "Do it", ThemeVariant.Light);
            var answer = ask.ShowDialog<bool>(s.W);
            Dispatcher.UIThread.RunJobs();
            how(ask);
            return await answer;
        }
        Assert.True(await Answer(a => a.Yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Assert.False(await Answer(a => a.No.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Assert.False(await Answer(a => a.Close()));
    }
}

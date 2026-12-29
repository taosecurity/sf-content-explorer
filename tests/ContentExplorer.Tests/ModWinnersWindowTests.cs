using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Order = ContentExplorer.Tests.SessionTests.Order;

namespace ContentExplorer.Tests;

/// <summary>The winner column and the export of selected files in the window, on a made-up mod.</summary>
public sealed class ModWinnersWindowTests
{
    [AvaloniaFact]
    public async Task The_open_mods_problems_stay_in_view_beside_a_comparison()
    {
        using var game = new Order();
        var folder = Directory.CreateDirectory(Path.Combine(game.Dir, "Mods", "Made Up Mod")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "Broken - Main.ba2"), [1, 2]);
        var store = new SettingsStore(new AppPaths(Path.Combine(game.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var w = new MainWindow(new AppSession(new CliOptions { DataDir = game.Data }, Logger.Null, store, store.Load())) { WinnerInis = [] };
        w.Show();
        T Find<T>(string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;
        void Said(string message)
        {
            Assert.StartsWith(message, Find<TextBlock>("MessageText").Text);
            Assert.Contains(Find<ListBox>("ProblemList").ItemsSource!.Cast<string>(), l => l.StartsWith("broken - main.ba2 can't be read"));
        }
        await w.OpenModAsync(folder);
        Assert.StartsWith("1 problem: broken - main.ba2 can't be read", Find<TextBlock>("ProblemLine").Text);
        await w.ShowWinnersAsync(new() { DataDir = game.Data, PluginsTxt = game.PluginsTxt });
        Said("Winners against ");
        await w.ShowWinnersAsync(new() { DataDir = game.Data, PluginsTxt = Path.Combine(game.Dir, "no such.txt") });
        Said("Can't compare: ");
        // no profile is selected in this Mod Organizer 2 folder, and the window has no options to give
        var mo2 = Directory.CreateDirectory(Path.Combine(game.Dir, "MO2")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\n");
        await w.ShowWinnersAsync(w.ForWinners(SessionInput.ForMo2Folder(mo2)));
        Said("Can't compare: ");
        Assert.Contains("no profile selected", Find<TextBlock>("MessageText").Text);
        Assert.Contains("Pick one profile's folder instead", Find<TextBlock>("MessageText").Text);
        Assert.DoesNotContain("--", Find<TextBlock>("MessageText").Text);
        var comparing = w.ShowWinnersAsync(new() { DataDir = game.Data, PluginsTxt = game.PluginsTxt });
        w.CancelOpen();
        await comparing;
        Said("Comparing was cancelled.");
        w.Close();
    }

    [AvaloniaFact]
    public async Task The_selected_files_get_a_winner_and_are_exported_and_a_refused_one_says_why()
    {
        using var game = new Order();
        var folder = Path.Combine(game.Dir, "Mods", "Made Up Mod");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "readme.txt"), [2]);
        File.WriteAllBytes(Path.Combine(folder, "other.txt"), [3]);
        Directory.CreateDirectory(Path.Combine(folder, "Scripts"));
        File.WriteAllBytes(Path.Combine(folder, "Scripts", "other.pex"), [3]); // the game's own file
        File.WriteAllBytes(Path.Combine(game.Data, "Starfield - Misc.ba2"), FileExportTests.Ba2(("scripts\\other.pex", [3])));
        var plugin = BuildKit.Plugin.New("WwMod.esm", BuildKit.PluginStyle.Light, "test", "made-up plugin");
        plugin.MiscItems.AddNew("Ww_Misc");
        game.Save(plugin);
        game.Activate("WwMod.esm");
        File.Copy(game.PluginFile("WwMod.esm"), Path.Combine(folder, "WwMod.esm"));

        var store = new SettingsStore(new AppPaths(Path.Combine(game.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var w = new MainWindow(new AppSession(new CliOptions { DataDir = game.Data }, Logger.Null, store, store.Load())) { WinnerInis = [] };
        w.Show();
        T Find<T>(string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;
        await w.OpenModAsync(folder);
        var list = Find<ListBox>("ModFiles");
        var tree = (ModTree)list.ItemsSource!;
        Assert.True(Find<Control>("ModBar").IsVisible);

        void Click(string name)
        {
            Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        Click("ExportFilesButton");
        await w.Exporting;
        Assert.Equal("Nothing was exported. Select one or more files in the Mod files list first.", Find<TextBlock>("ExportStatus").Text);

        tree.SetOpen("plugins", true);
        tree.SetOpen("loose", true);
        tree.SetOpen("archives", true);
        ModLine Line(string name) => tree.OfType<ModLine>().Single(l => l.Name == name);

        await w.ShowWinnersAsync(new() { DataDir = game.Data, PluginsTxt = game.PluginsTxt });
        Assert.StartsWith("Winners against ", Find<TextBlock>("MessageText").Text);
        Assert.Contains("of 4 file(s), 0 win, 0 overwritten, 0 uncertain, 3 not there, 1 with nothing to win.", Find<TextBlock>("MessageText").Text);
        Assert.Equal("not there", Line("readme.txt").Win);
        Assert.Equal("", Line("wwmod.esm").Win);

        list.Selection.Select(tree.IndexOf(Line("readme.txt")));
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("In the load order ", Find<TextBlock>("WinnerLine").Text);
        Assert.Contains("not in this load order", Find<TextBlock>("WinnerLine").Text);

        // a copy of a game file is refused; the readme and the plugin are written
        list.Selection.Select(tree.IndexOf(Line(@"scripts\other.pex")));
        list.Selection.Select(tree.IndexOf(Line("wwmod.esm")));
        var into = Path.Combine(game.Dir, "out");
        Directory.CreateDirectory(into);
        w.FolderPicker = _ => Task.FromResult<string?>(into);
        Click("ExportFilesButton");
        await w.Exporting;
        Assert.Equal([2], File.ReadAllBytes(Path.Combine(into, "readme.txt")));
        Assert.False(File.Exists(Path.Combine(into, "other.txt")));
        Assert.StartsWith("Exported 2 of 3 file(s) to ", Find<TextBlock>("ExportStatus").Text);
        Assert.StartsWith(@"scripts\other.pex: it is the game's own file", Assert.Single(Find<ListBox>("ExportProblems").ItemsSource!.Cast<string>()));

        // the folder isn't empty any more: refused before anything is written
        Click("ExportFilesButton");
        await w.Exporting;
        Assert.StartsWith("Nothing was exported. ", Find<TextBlock>("ExportStatus").Text);
        Assert.Contains("isn't empty", Find<TextBlock>("ExportStatus").Text);

        // files that the user puts there while the export waits for triage are never called the program's
        into = Directory.CreateDirectory(Path.Combine(game.Dir, "out2")).FullName;
        using (var hold = new ManualResetEventSlim())
        {
            w.Triager = (_, _, _) =>
            {
                hold.Wait(TimeSpan.FromSeconds(30));
                return new([], []);
            };
            Click("TriageStart");
            Click("ExportFilesButton");
            Assert.Equal("Waiting for triage to end...", Find<TextBlock>("ExportStatus").Text);
            File.WriteAllBytes(Path.Combine(into, "mine.txt"), [1]);
            hold.Set();
            await w.Exporting;
        }
        Assert.Contains("isn't empty", Find<TextBlock>("ExportStatus").Text);
        Assert.EndsWith(" No file was written.", Find<TextBlock>("ExportStatus").Text);
        w.Close();
    }
}

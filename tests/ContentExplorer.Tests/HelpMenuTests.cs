using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>The Help menu, and the About and Credits windows with their exact words.</summary>
public sealed class HelpMenuTests
{
    private static void Choose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    [AvaloniaFact]
    public void The_menu_has_these_lines_in_this_order()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        Assert.Equal(["_Help", "_Read Me", "Open the _log file", "Open the _settings folder", "-", "_Credits", "_About SF Content Explorer"],
            s.Find<MenuItem>("HelpMenu").Items.Select(i => i is MenuItem m ? (string)m.Header! : "-"));
    }

    [AvaloniaFact]
    public void Read_Me_the_log_file_and_the_settings_folder_open_by_a_click_and_the_log_says_so()
    {
        using var order = new SessionTests.Order();
        var logFile = Path.Combine(order.Dir, "run.log");
        var cfg = Path.Combine(order.Dir, "cfg");
        using (var log = new Logger(logFile, verbose: false, null))
        {
            var store = new SettingsStore(new AppPaths(cfg, Path.DirectorySeparatorChar), log);
            var w = new MainWindow(new AppSession(new CliOptions(), log, store, store.Load()));
            var opened = new List<string>();
            var works = true;
            w.Launch = what =>
            {
                opened.Add(what);
                return Task.FromResult(works);
            };
            w.Show();
            Assert.Empty(opened);
            Assert.Equal(Path.GetDirectoryName(Environment.ProcessPath), Path.GetDirectoryName(w.ReadMe)); // the program's own folder
            w.ReadMe = Path.Combine(order.Dir, "README.html");
            Choose(w.OpenReadMe);
            Assert.Empty(opened); // it isn't there
            Assert.StartsWith("README.html isn't in the program's folder.", w.MessageText.Text);
            w.Messages.IsVisible = false;
            File.WriteAllText(w.ReadMe, "made up");
            foreach (var item in new[] { w.OpenReadMe, w.OpenLogFile, w.OpenSettingsFolder }) Choose(item);
            Assert.Equal([w.ReadMe, logFile, cfg], opened);
            Assert.True(Directory.Exists(cfg)); // also before the first save
            Assert.False(w.Messages.IsVisible);

            works = false; // no program for it
            Choose(w.OpenLogFile);
            Assert.True(w.Messages.IsVisible);
            Assert.Equal($"The system couldn't open {logFile}. Open it yourself.", w.MessageText.Text);
            w.Close();
        }
        var lines = File.ReadAllLines(logFile);
        Assert.Single(lines, l => l.EndsWith($"Opened {Path.Combine(order.Dir, "README.html")} outside the app."));
        Assert.Single(lines, l => l.EndsWith($"Couldn't open {logFile}."));
    }

    /// <summary>The user, 2026-12-28: "Use it as written". The colons belong to it.</summary>
    [AvaloniaFact]
    public void About_is_word_for_word_the_users_text()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        Choose(s.W.OpenAbout);
        var about = s.W.TextOpen!;
        Assert.Equal("About SF Content Explorer", about.Title);
        Assert.Equal(string.Join("\n",
            $"SF Content Explorer {ProductInfo.Version}",
            "",
            "See what is inside Starfield plugins and mods. It only reads, and it never changes a plugin, a mod, or the game.",
            "",
            "Developed by Richard Bejtlich. Programmed by Claude Opus 5.6 and Claude Sonnet 5.6.",
            "",
            "Copyright (C) 2026 Richard Bejtlich. GPL-3.0 license, with no warranty.",
            "https://github.com/taosecurity/sf-content-explorer",
            "",
            "Watch Richard Presents Starfield Essentials at YouTube:",
            "https://www.youtube.com/@RichardBejtlich",
            "",
            "Settings:",
            s.SettingsFile,
            "",
            "Logs, one for each run:",
            Path.Combine(Path.GetDirectoryName(s.SettingsFile)!, "logs")), about.Words.Inlines!.Text);
    }

    /// <summary>On Linux install.sh copies the program without its folder, and puts the page in the data folder.</summary>
    [Fact]
    public void Read_Me_is_beside_the_program_or_on_Linux_where_install_sh_puts_it()
    {
        using var box = new Sandbox();
        var program = Directory.CreateDirectory(Path.Combine(box.Dir, "program")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(box.Dir, "data", "sf-content-explorer")).FullName;
        string? Env(string name) => name == "XDG_DATA_HOME" ? Path.Combine(box.Dir, "data") : null;
        var beside = Path.Combine(program, "README.html");
        string Found(bool windows) => Path.GetFullPath(AppPaths.ReadMe(program, windows, Env));
        Assert.Equal(beside, Found(windows: false)); // neither is there
        File.WriteAllText(Path.Combine(data, "README.html"), "installed");
        Assert.Equal(Path.Combine(data, "README.html"), Found(windows: false));
        Assert.Equal(beside, Found(windows: true));
        File.WriteAllText(beside, "beside");
        Assert.Equal(beside, Found(windows: false));
    }

    [AvaloniaFact]
    public void Credits_is_word_for_word_this_text()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        Choose(s.W.OpenCredits);
        Assert.Equal("Credits", s.W.TextOpen!.Title);
        Assert.Equal(string.Join("\n\n",
            "Thank you to Bethesda Game Studios for making Starfield.",
            "Thank you to Noggog and the Mutagen project for Mutagen, the library that reads Starfield's plugins.\nhttps://github.com/Mutagen-Modding/Mutagen",
            "Thank you to the Avalonia project for the toolkit that draws this window on Windows and Linux.\nhttps://avaloniaui.net",
            "Thank you to Adam Hathcock and the SharpCompress project for the library that opens mod downloads.",
            "Thank you to Anthropic for Claude, which programmed this tool.",
            "This program could not exist without Richard's Public Modding Tools. They check, build, and test Starfield mods, and anyone can use them.\nhttps://taosecurity.github.io/#tools",
            "Thank you to the authors of every other library in this program. The NOTICE file in the download names them all and gives their licenses.",
            "This is an unofficial tool. Bethesda didn't make or approve it."), s.W.TextOpen.Words.Inlines!.Text);
    }

    [AvaloniaFact]
    public void A_link_opens_only_by_a_click_on_it_and_the_text_can_be_selected()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        var opened = new List<string>();
        s.W.Launch = what =>
        {
            opened.Add(what);
            return Task.FromResult(true);
        };
        Choose(s.W.OpenAbout);
        var w = s.W.TextOpen!;
        s.Draw(w);
        var words = w.Words;
        Point At(int letter)
        {
            var box = words.TextLayout.HitTestTextPosition(letter);
            return words.TranslatePoint(box.Center, w)!.Value;
        }
        void Drag(Point from, Point to)
        {
            w.MouseMove(from);
            w.MouseDown(from, MouseButton.Left);
            w.MouseMove(to, RawInputModifiers.LeftMouseButton);
            w.MouseUp(to, MouseButton.Left);
            s.Draw(w);
        }
        Assert.Equal(2, words.Links.Count);
        Drag(At(5), At(5)); // the first line, no link
        Assert.Empty(opened);
        foreach (var (start, address) in words.Links)
        {
            opened.Clear();
            Drag(At(start + 10), At(start + 10));
            Assert.Equal([address], opened);
        }
        opened.Clear();
        Drag(At(words.Links[0].Start + 2), At(words.Links[0].Start + 12));
        Assert.Empty(opened);
        Assert.InRange(words.SelectedText.Length, 9, 11);
        Assert.Contains(words.SelectedText, words.Links[0].Address);
        words.SelectAll();
        Assert.Equal(words.Inlines!.Text, words.SelectedText);
    }

    [AvaloniaFact]
    public void The_window_is_as_high_as_its_text_and_Esc_and_OK_close_it()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        Choose(s.W.OpenAbout);
        var about = s.W.TextOpen!;
        s.Draw(about);
        var scroll = (ScrollViewer)about.Words.Parent!;
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height, $"{scroll.Extent.Height} in {scroll.Viewport.Height}");
        Assert.True(about.Ok.Bounds.Bottom <= about.ClientSize.Height);
        Assert.True(about.ClientSize.Height < about.Words.Bounds.Height + 120, $"{about.ClientSize.Height} for {about.Words.Bounds.Height}");
        about.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        Assert.Null(s.W.TextOpen);

        Choose(s.W.OpenCredits);
        var credits = s.W.TextOpen!;
        Choose(s.W.OpenAbout); // one at a time
        Assert.False(credits.IsVisible);
        s.W.TextOpen!.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(s.W.TextOpen);
    }
}

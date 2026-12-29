extern alias launcher;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using AppProgram = ContentExplorer.App.Program;
using LauncherProgram = launcher::ContentExplorer.Launcher.Program;

namespace ContentExplorer.Tests;

/// <summary>The command line, the log, the settings file and the terminal helper.</summary>
public sealed class ShellTests : Sandbox
{
    private static (int Code, string Out, string Error) Run(params string[] args)
    {
        var (stdout, stderr) = (Console.Out, Console.Error);
        using var o = new StringWriter();
        using var e = new StringWriter();
        Console.SetOut(o);
        Console.SetError(e);
        try { return (AppProgram.Main(args), o.ToString(), e.ToString()); }
        finally { Console.SetOut(stdout); Console.SetError(stderr); }
    }

    [Fact]
    public void Version_prints_the_command_and_the_version()
    {
        var r = Run("--version");
        Assert.Equal((0, $"sf-content-explorer {ProductInfo.Version}"), (r.Code, r.Out.Trim()));
        Assert.StartsWith("0.", ProductInfo.Version);
        Assert.DoesNotContain("+", ProductInfo.Version);
    }

    [Fact]
    public void Help_and_paths_print_and_succeed()
    {
        var help = Run("--help").Out;
        Assert.Contains("--log FILE.log", help);
        foreach (var said in new[] { "apostrophe", @"\r\n", "0x...", "INCOMPLETE" }) Assert.Contains(said, help);
        var paths = Run("paths", "--log=my.log");
        Assert.Equal(0, paths.Code);
        Assert.Contains("settings.json", paths.Out);
        Assert.Contains("my.log", paths.Out);
        Assert.Contains("Cache folder:", paths.Out);
    }

    [Fact]
    public void A_bad_argument_is_named_with_control_characters_shown_as_codes()
    {
        var r = Run("--nope\u001b[2J");
        Assert.Equal(2, r.Code);
        Assert.Contains(@"--nope\u001b[2J", r.Error);
        Assert.DoesNotContain('\u001b', r.Error);
    }

    /// <summary>The name of the profile comes from the file, and sf-mod-check's code prints it.</summary>
    [Fact]
    public void Control_characters_that_the_reading_code_prints_are_shown_as_codes()
    {
        var mo2 = Directory.CreateDirectory(Path.Combine(Dir, "MO2")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(A\u001b]0;Made up\u0007Z)\n");
        var r = Run("export", "Any", "--mo2", mo2, "--log", Path.Combine(Dir, "esc.log"));
        Assert.Equal(ExitCodes.BadArguments, r.Code);
        Assert.Contains(@"A\x1B]0;Made up\x07Z", r.Error);
        Assert.DoesNotContain(r.Error, c => char.IsControl(c) && c is not ('\r' or '\n'));
    }

    /// <summary>The window's standard output has only this between it and the terminal. The errors are tested above.</summary>
    [Fact]
    public void The_writer_for_both_outputs_shows_control_characters_as_codes()
    {
        using var terminal = new StringWriter();
        using (var log = new Logger(Path.Combine(Dir, "out.log"), verbose: false, null)) AppProgram.CleanAndLogged(terminal, log).WriteLine("A\u001b]0;x\u0007Z");
        Assert.Equal(@"A\x1B]0;x\x07Z" + Environment.NewLine, terminal.ToString());
    }

    [Theory]
    [InlineData("--log")]
    [InlineData("--log", "Starfield.esm")]
    [InlineData("--log=Plugins.txt")]
    public void The_log_can_only_be_a_log_file(params string[] args)
    {
        var parsed = CommandLine.Parse(args);
        Assert.False(parsed.Ok);
        Assert.Contains(".log", parsed.Error);
    }

    [Theory]
    [InlineData("[12:00:01] another program's line\n")]
    [InlineData("2026-12-23 another program's line\n")]
    [InlineData("2026-12-23 01:02:03.456 NOTE  another program's line\n")]
    [InlineData("\n")]
    public void A_log_that_this_app_did_not_write_is_refused_and_stays_as_it_was(string line)
    {
        string file = Path.Combine(Dir, "other.log");
        string text = string.Concat(Enumerable.Repeat(line, 3));
        File.WriteAllText(file, text);
        var r = Run("export", "Any", "--plugin", Path.Combine(Dir, "None.esm"), "--log", file);
        Assert.Equal(ExitCodes.BadArguments, r.Code);
        Assert.Contains($"{file} exists and isn't a log of this app", r.Error);
        Assert.Equal(text, File.ReadAllText(file));
        Assert.True(LauncherProgram.ShouldWait(["--log", file])); // so the helper's prompt comes after the reason
    }

    [Fact]
    public void This_apps_own_log_is_added_to_and_never_cut()
    {
        string file = Path.Combine(Dir, "own.log");
        File.WriteAllText(file, "");
        foreach (var level in Enum.GetValues<LogLevel>()) // whichever kind of line comes first
        {
            using (var log = new Logger(file, verbose: true, null))
            {
                Action<string> write = level switch { LogLevel.Debug => log.Debug, LogLevel.Info => log.Info, LogLevel.Warning => log.Warning, _ => log.Error };
                write("first");
            }
            Assert.Null(CommandLine.Parse(["--log", file]).Error);
            File.WriteAllText(file, "");
        }
        using (var log = new Logger(file, verbose: true, null))
            for (int i = 0; i < 30; i++) log.Info(i + new string('x', 100_000));
        using (var log = new Logger(file, verbose: true, null)) log.Info("the newest");
        var lines = File.ReadAllLines(file);
        Assert.Equal(31, lines.Length);
        Assert.EndsWith("INFO  0" + new string('x', 100_000), lines[0]);
        Assert.EndsWith("the newest", lines[^1]);
    }

    [Fact]
    public void Each_run_has_a_log_of_its_own_named_for_when_it_started()
    {
        var folder = Path.Combine(Dir, "cfg", "logs");
        var start = new DateTime(2026, 12, 23, 9, 5, 7);
        using var first = Logger.ForRun(folder, start, verbose: false, null);
        using var second = Logger.ForRun(folder, start, verbose: false, null); // two windows started in the same second
        using var later = Logger.ForRun(folder, start.AddHours(12), verbose: false, null);
        first.Info("the first");
        second.Info("the second");
        Assert.Equal(["sf-content-explorer-2026-12-23_090507-2.log", "sf-content-explorer-2026-12-23_090507.log", "sf-content-explorer-2026-12-23_210507.log"],
            Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        first.Dispose();
        second.Dispose();
        Assert.EndsWith("the first", Assert.Single(File.ReadAllLines(first.FilePath!)));
        Assert.EndsWith("the second", Assert.Single(File.ReadAllLines(second.FilePath!)));

        File.WriteAllText(Path.Combine(Dir, "file"), "");
        using var said = new StringWriter();
        using (var none = Logger.ForRun(Path.Combine(Dir, "file", "logs"), start, verbose: false, said)) none.Info("goes nowhere");
        Assert.Contains("can't write the log file", said.ToString());
    }

    [Fact]
    public void No_log_is_written_into_the_games_Data_folder()
    {
        string inside = Path.Combine(Directory.CreateDirectory(Path.Combine(Dir, "Data", "Logs")).FullName, "new.log");
        File.WriteAllText(Path.Combine(Dir, "Data", "Starfield.esm"), "");
        var r = Run("export", "Any", "--plugin", Path.Combine(Dir, "None.esm"), $"--log={inside}");
        Assert.Equal(ExitCodes.BadArguments, r.Code);
        Assert.Contains("Starfield.esm", r.Error);
        Assert.False(File.Exists(inside));
        Assert.Null(CommandLine.Parse(["--log", Path.Combine(Dir, "new.log")]).Error);
    }

    [Fact]
    public void What_the_libraries_print_goes_to_the_terminal_and_the_log()
    {
        using var terminal = new StringWriter();
        var logged = new List<string>();
        using var console = new LoggedConsole(terminal, logged.Add);
        console.Write("note: ");
        console.WriteLine("one");
        console.WriteLine((object)"two\r\nthree");
        Assert.Equal(["note: one", "two", "three"], logged);
        Assert.Equal($"note: one{Environment.NewLine}two\r\nthree{Environment.NewLine}", terminal.ToString());
    }

    [Fact]
    public void The_log_holds_every_step_one_line_each_and_verbose_also_prints_it()
    {
        string quiet = Path.Combine(Dir, "quiet.log"), loud = Path.Combine(Dir, "loud.log");
        using StringWriter silent = new(), echo = new();
        using (var log = new Logger(quiet, verbose: false, silent))
        {
            log.Debug("small step");
            log.Info("step");
            log.Warning("bad\r\nname");
            log.Error("failed", new InvalidOperationException("why"));
        }
        using (var log = new Logger(loud, verbose: true, echo)) log.Info("step");
        var lines = File.ReadAllLines(quiet);
        Assert.Equal(["DEBUG small step", "INFO  step", @"WARN  bad\r\nname", "ERROR failed (InvalidOperationException: why)", "DEBUG System.InvalidOperationException: why"],
            lines.Select(l => l[(LogFormat.Time.Length + 1)..]));
        Assert.Equal("", silent.ToString());
        Assert.Contains("INFO  step", File.ReadAllText(loud));
        Assert.Contains("INFO  step", echo.ToString());
    }

    [Fact]
    public void A_damaged_settings_file_gives_the_defaults_a_log_line_and_a_copy()
    {
        var paths = new AppPaths(Dir, Path.DirectorySeparatorChar);
        File.WriteAllText(paths.SettingsFile, "{ not json");
        string logFile = Path.Combine(Dir, "s.log");
        AppSettings settings;
        using (var log = new Logger(logFile, verbose: false, null)) settings = new SettingsStore(paths, log).Load();
        Assert.True(settings.DarkMode);
        Assert.Contains("is damaged", File.ReadAllText(logFile));
        Assert.Equal("{ not json", File.ReadAllText(paths.SettingsFile + ".bad"));
    }

    [Fact]
    public void Settings_and_log_are_in_a_folder_named_for_the_command()
    {
        Assert.Equal(@"C:\A\sf-content-explorer\settings.json", AppPaths.ForWindows(_ => @"C:\A").SettingsFile);
        Assert.Equal("/h/.config/sf-content-explorer/logs", AppPaths.ForLinux(n => n == "HOME" ? "/h" : null).LogDir);
        Assert.Equal(@"C:\L\sf-content-explorer", AppPaths.ForWindows(n => n == "LOCALAPPDATA" ? @"C:\L\" : null).CacheDir);
        Assert.Equal(@"C:\U\AppData\Local\sf-content-explorer", AppPaths.ForWindows(n => n == "USERPROFILE" ? @"C:\U" : null).CacheDir);
        Assert.Equal("/h/.cache/sf-content-explorer", AppPaths.ForLinux(n => n == "HOME" ? "/h" : null).CacheDir);
        Assert.Equal("/c/sf-content-explorer", AppPaths.ForLinux(n => n == "XDG_CACHE_HOME" ? "/c/" : null).CacheDir);
    }

    [Theory]
    [InlineData("sf-content-explorer.com", "")]
    [InlineData(@"""D:\My Tools\sf-content-explorer.com""  --help", " --help")]
    [InlineData("sf-content-explorer\tpaths", " paths")]
    public void The_helper_passes_the_arguments_on_as_typed(string commandLine, string expected)
        => Assert.Equal(expected, LauncherProgram.ArgumentsPart(commandLine));

    [Theory]
    [InlineData(false)]
    [InlineData(true, "--version")]
    [InlineData(true, "paths")]
    [InlineData(true, "--verbose")]
    [InlineData(true, "--no-such-option")]
    public void The_helper_waits_only_when_the_program_prints(bool wait, params string[] args)
        => Assert.Equal(wait, LauncherProgram.ShouldWait(args));

    [Fact]
    public void The_helper_finds_the_program_beside_it_and_never_starts_itself()
    {
        string exe = Path.Combine(Dir, "sf-content-explorer.exe"), helper = Path.Combine(Dir, "sf-content-explorer.com");
        Assert.Equal(exe, LauncherProgram.FindTarget(helper, f => f == exe, f => f));
        Assert.Null(LauncherProgram.FindTarget(helper, f => f == exe, f => f == exe ? helper : f));
    }
}

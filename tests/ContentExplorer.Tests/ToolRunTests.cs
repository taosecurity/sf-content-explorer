using System.Diagnostics;
using System.Text.Json;
using ContentExplorer.Core;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using static ContentExplorer.Tests.ToolListTests;

namespace ContentExplorer.Tests;

/// <summary>The tools in the settings, finding them, and running them, with a made-up tool.</summary>
public sealed class ToolRunTests
{
    /// <summary>A sandbox with a log that takes everything, and the stand-in told what to do.</summary>
    sealed class Box : Sandbox
    {
        readonly string logFile;
        public Logger Log { get; }
        public List<string> Lines { get; } = [];

        public Box(string how = "")
        {
            logFile = Path.Combine(Dir, "app.log");
            Log = new(logFile, verbose: true, console: null);
            Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", how);
        }

        public void Take(string line) { lock (Lines) Lines.Add(line); }

        public string[] Logged()
        {
            Log.Dispose();
            return File.ReadAllLines(logFile);
        }

        public string File_(string name, string text = "")
        {
            var file = Path.GetFullPath(Path.Combine(Dir, name));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            return file;
        }

        public override void Dispose()
        {
            Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", null);
            Log.Dispose();
            base.Dispose();
        }
    }

    static ToolCommand Polish() => Command("""
        "name": "gem polish", "arguments": [ { "name": "gem", "accepts": ["file"], "help": "G." } ],
        "options": [ { "name": "--log", "accepts": ["file"], "output": true, "help": "L." } ],
        "exitCodes": [ { "code": 0, "result": "ok", "meaning": "It shines." }, { "code": 1, "result": "attention", "meaning": "It has a scratch." } ]
        """);

    static readonly string Ending = OperatingSystem.IsWindows() ? ".exe" : "";

    [Fact]
    public void A_settings_file_without_the_newer_parts_is_read_as_it_is()
    {
        using var box = new Box();
        var paths = new AppPaths(box.Dir, Path.DirectorySeparatorChar);
        File.WriteAllText(paths.SettingsFile, """
            {
              "DarkMode": true, "WindowWidth": 1200, "WindowHeight": 800, "WindowMaximized": false,
              "ListFont": { "Family": "", "Size": 15 }, "RecordFont": { "Family": "", "Size": 14 }, "RawFont": { "Family": "", "Size": 13 },
              "RowSpacing": 3, "ListColumns": [ 130, 1, 1 ], "FieldNameWidth": 240, "RawColumns": [ 80, 70, 120, 110 ], "ReferenceColumns": [ 130, 1, 1, 1, 1 ],
              "LeftPaneShare": 0.4, "PluginListShare": 0.25, "SavedFilters": [ { "Text": "type:MISC", "Kind": "Overrides" } ],
              "Spriggit": { "Program": "", "Json": true, "Version": "0.41.0" }, "SfModCheckProgram": "C:\\Tools\\sf-mod-check.exe"
            }
            """);
        var store = new SettingsStore(paths, box.Log);
        var read = store.Load();
        Assert.Equal((true, 15d, 3d, true, @"C:\Tools\sf-mod-check.exe"), (read.DarkMode, read.ListFont.Size, read.RowSpacing, read.Spriggit.Json, read.SfModCheckProgram));
        Assert.Equal("type:MISC", Assert.Single(read.SavedFilters).Text);
        Assert.Empty(read.OtherTools);
        Assert.Equal([@"C:\Tools\sf-mod-check.exe"], read.AllTools());

        Assert.True(read.AddTool(@"C:\Tools\sf-mod-build.exe"));
        Assert.True(store.SavePrograms(read));
        Assert.Equal([@"C:\Tools\sf-mod-check.exe", @"C:\Tools\sf-mod-build.exe"], store.Load().AllTools());
        Assert.DoesNotContain(box.Logged(), l => l.Contains("WARN"));
    }

    [Fact]
    public void A_save_keeps_the_programs_that_another_window_saved()
    {
        using var box = new Box();
        var store = new SettingsStore(new AppPaths(box.Dir, Path.DirectorySeparatorChar), box.Log);
        AppSettings one = store.Load(), two = store.Load();
        Assert.True(store.Save(two)); // the file is there from now on
        one.AddTool(@"C:\Tools\sf-mod-build.exe");
        one.SfModCheckProgram = @"C:\Tools\sf-mod-check.exe";
        one.Spriggit.Program = @"C:\Tools\Spriggit.CLI.exe";
        Assert.True(store.SavePrograms(one));

        two.DarkMode = true;
        Assert.True(store.Save(two));
        Assert.True(store.SaveFilters(two, f => f.Add(new() { Text = "Se_*" })));
        var read = store.Load();
        Assert.Equal([one.SfModCheckProgram, @"C:\Tools\sf-mod-build.exe"], read.AllTools());
        Assert.Equal(one.Spriggit, read.Spriggit);
        Assert.True(read.DarkMode);
        Assert.Empty(two.AllTools()); // what this window shows stays, until it reads them again
        store.ReadPrograms(two);
        Assert.Equal(read.AllTools(), two.AllTools());
        Assert.Equal(one.Spriggit, two.Spriggit);

        Assert.True(store.SavePrograms(one)); // it knows no filter
        Assert.Equal("Se_*", Assert.Single(store.Load().SavedFilters).Text);
    }

    [Fact]
    public void A_tool_is_added_once_and_the_first_sf_mod_check_is_also_for_cleaning()
    {
        var settings = new AppSettings();
        string check = Path.Combine(Path.GetTempPath(), "sf-mod-check" + Ending), other = Path.Combine(Path.GetTempPath(), "other", "sf-mod-check" + Ending);
        Assert.Empty(settings.AllTools());
        Assert.True(settings.AddTool(check));
        Assert.Equal(check, settings.SfModCheckProgram);
        Assert.False(settings.AddTool(check));
        if (OperatingSystem.IsWindows()) Assert.False(settings.AddTool(check.ToUpperInvariant()));
        Assert.True(settings.AddTool(other));
        Assert.Equal((check, other), (settings.SfModCheckProgram, Assert.Single(settings.OtherTools)));

        settings.OtherTools = [null!, " ", other];
        Assert.Equal(["2 tool(s) without a path were left out."], settings.Normalize());
        Assert.Equal([check, other], settings.AllTools());
        settings.OtherTools = null!;
        Assert.Single(settings.Normalize());
        Assert.Empty(settings.OtherTools);
    }

    [Fact]
    public void Known_tools_are_found_in_a_folder_and_on_the_path()
    {
        using var box = new Box();
        string check = box.File_($"tools/a/sf-mod-check{Ending}"), build = box.File_($"tools/b/one/two/sf-mod-build{Ending}");
        box.File_($"tools/b/one/two/three/sf-cut-check{Ending}"); // too deep
        box.File_($"tools/a/other{Ending}");
        box.File_("tools/a/sf-load-order.py");
        box.File_("tools/a/sf-save-reader.cmd");
        if (OperatingSystem.IsWindows()) box.File_("tools/a/sf-save-reader");
        Directory.CreateDirectory(Path.Combine(box.Dir, "tools", $"sf-save-health{Ending}")); // a folder
        Assert.Equal([check, build], ToolFinder.InFolder(Path.Combine(box.Dir, "tools")), ToolFinder.PathComparer);
        Assert.Contains("can't be searched", Assert.Throws<SessionException>(() => ToolFinder.InFolder(Path.Combine(box.Dir, "none"))).Message);
        Assert.Throws<OperationCanceledException>(() => ToolFinder.InFolder(box.Dir, new(true)));

        var folder = Path.GetDirectoryName(check)!;
        // a relative folder that does hold a tool; in the current folder, because the temp folder can be on another drive
        var relative = Directory.CreateDirectory($"sce-relative-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(Path.Combine(relative.FullName, $"sf-cut-check{Ending}"), "");
            var path = string.Join(Path.PathSeparator, Path.GetDirectoryName(build), "", Path.Combine(box.Dir, "none"),
                relative.Name, $"\"{folder}\"", folder + Path.DirectorySeparatorChar);
            Assert.Equal([build, check], ToolFinder.OnPath(path), ToolFinder.PathComparer);
        }
        finally { relative.Delete(true); }
    }

    [Fact]
    public void A_script_is_never_started()
    {
        using var box = new Box();
        var mark = Path.Combine(box.Dir, "started.txt");
        foreach (var ending in (string[])[".cmd", ".bat", ".ps1", ".py"])
        {
            var script = box.File_("sf-mod-check" + ending, ending == ".py" ? $"open(r'{mark}', 'w')" : $"echo x > \"{mark}\"");
            foreach (var run in (Action[])[() => ToolRun.RunTyped(script, [], box.Log), () => ToolRun.Run(script, Polish(), [], null, null, box.Log), () => CommandList.Ask(script)])
            {
                var why = Assert.Throws<SessionException>(run).Message;
                if (OperatingSystem.IsWindows()) Assert.Contains("isn't a program (.exe)", why);
            }
        }
        Assert.False(File.Exists(mark));
        Assert.Empty(ToolFinder.InFolder(box.Dir));
    }

    [Fact]
    public void A_run_gives_its_output_its_lines_and_what_its_exit_code_means()
    {
        using var box = new Box();
        var command = Polish();
        string gem = Path.Combine(box.Dir, "réd ✔.gem"), log = Path.Combine(box.Dir, "new.log");
        var ended = ToolRun.Run(Tool, command, [Use(command, "gem", gem), Use(command, "--log", log)], null, null, box.Log, box.Take);
        Assert.Equal((new ToolExitCode(0, "ok", "It shines."), null), (ended.Exit, ended.CutNote));
        Assert.Equal(["gem", "polish", gem, "--log", log], Printed(ended.Output));
        Assert.Equal(ended.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries), box.Lines);
        Assert.True(File.Exists(log));
        var logged = box.Logged();
        Assert.Contains(logged, l => l.Contains($"Running {Tool} \"gem\" \"polish\" \"{gem}\" \"--log\" \"{log}\""));
        Assert.Contains(logged, l => l.Contains("PmtToolStandIn: \"polish\""));
        Assert.Contains("ended with exit code 0 (ok): It shines.", logged[^1]);
    }

    /// <summary>Windows gives a program without a console of its own the system's old code page, not UTF-8. The letters here are in every western one.</summary>
    [Fact]
    public void Accented_letters_arrive_from_a_tool_that_does_not_write_utf_8()
    {
        using var box = new Box("console");
        var ended = ToolRun.RunTyped(Tool, [], box.Log, box.Take);
        Assert.Equal("wrote C:\\Größe\\réd.esm\n", ended.Output);
        Assert.Contains("wrote C:\\Größe\\réd.esm", box.Lines);
        Assert.Contains("can't read Müll.esm", box.Lines);
    }

    [Fact]
    public void A_table_keeps_its_tabs_but_not_in_the_log()
    {
        using var box = new Box();
        Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", box.File_("table.txt", "FormKey\tName\n000801:A.esm\tred\u202Egem\u001b[31m"));
        try { ToolRun.RunTyped(Tool, [], box.Log, box.Take); }
        finally { Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", null); }
        Assert.Equal(["FormKey\tName", "000801:A.esm\tred\\u202egem\\u001b[31m"], box.Lines); // only the tab is safe to show
        var logged = box.Logged();
        Assert.Contains(logged, l => l.EndsWith(@"PmtToolStandIn: FormKey\tName"));
        Assert.DoesNotContain(logged, l => l.Contains('\t'));
    }

    [Fact]
    public void Blank_lines_arrive_but_not_in_the_log()
    {
        using var box = new Box();
        Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", box.File_("scenes.md", "| You say |\n\nAnna says:\n\n- \"Hi.\""));
        try { ToolRun.RunTyped(Tool, [], box.Log, box.Take); }
        finally { Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", null); }
        Assert.Equal(["| You say |", "", "Anna says:", "", "- \"Hi.\""], box.Lines);
        Assert.DoesNotContain(box.Logged(), l => l.TrimEnd().EndsWith("PmtToolStandIn:"));
    }

    /// <summary>Cleaning and Spriggit show one line at a time, so a blank one would only hide the last.</summary>
    [Fact]
    public void Blank_lines_are_left_out_where_one_line_shows_how_it_goes()
    {
        using var box = new Box();
        Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", box.File_("steps.txt", "one\n\ntwo"));
        try { ProgramRunner.Run(Tool, [], box.Take); }
        finally { Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", null); }
        Assert.Equal(["one", "two"], box.Lines);
    }

    [Theory]
    [InlineData("wait")]
    [InlineData("code")]
    public async Task The_log_says_what_a_stopped_or_failed_run_left(string how)
    {
        using var box = new Box(how);
        using var cancel = new CancellationTokenSource();
        var command = Polish();
        var half = Path.Combine(box.Dir, "half.log");
        var run = Task.Run(() => ToolRun.Run(Tool, command, [Use(command, "gem", Path.Combine(box.Dir, "a.gem")), Use(command, "--log", half)], null, null, box.Log,
            line => { if (line.StartsWith("running ")) cancel.Cancel(); }, cancel.Token));
        if (how == "wait") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(60)));
        else Assert.Equal(7, (await run).Exit.Code);
        Assert.Contains(box.Logged(), l => l.Contains(" WARN ") && l.EndsWith($"The tool wrote {half}, and it may not be finished: check it or delete it."));
    }

    [Fact]
    public void An_exit_code_that_the_list_does_not_name_counts_as_failed()
    {
        using var box = new Box("code");
        var ended = ToolRun.Run(Tool, Polish(), [], null, null, box.Log, box.Take);
        Assert.Equal((7, "failed"), (ended.Exit.Code, ended.Exit.Result));
        Assert.Contains("doesn't name this exit code", ended.Exit.Meaning);
        Assert.Contains(@"made-up reason \u001b[31m", box.Lines);
        Assert.DoesNotContain("made-up", ended.Output);
        Assert.Equal("attention", ToolRun.Meaning(Polish(), 1).Result);
        Assert.Contains(box.Logged(), l => l.Contains(" WARN ") && l.Contains("exit code 7 (failed)"));
    }

    /// <summary>sf-mod-check's patch ends with exit code 2, "failed" in its list, when it wrote the patch and left records
    /// out. The patch is good apart from those, so it is incomplete and it is listed.</summary>
    [Theory]
    [InlineData("RESULT: INCOMPLETE, patch written", "incomplete")]
    [InlineData("RESULT: OK, patch written: 2 to do by hand", "incomplete")]
    [InlineData("RESULT: FAILED, read-back difference", "failed")]
    public void A_failed_run_that_wrote_its_plugin_and_says_so_is_incomplete(string last, string result)
    {
        using var box = new Box("code");
        var command = Command("""
            "name": "patch", "writes": "folder", "writesTo": "--out", "options": [ { "name": "--out", "accepts": ["folder"], "help": "O." } ],
            "returns": [ { "kind": "plugin", "where": "--out", "file": "*.es*" } ]
            """);
        var made = Directory.CreateDirectory(Path.Combine(box.Dir, "made")).FullName;
        File.WriteAllText(Path.Combine(made, "Patch.esm"), "made up");
        var to = Directory.CreateDirectory(Path.Combine(box.Dir, "out")).FullName;
        Given[] given = [Use(command, "--out", to)];
        try
        {
            Environment.SetEnvironmentVariable("PMT_STANDIN_MADE", made);
            Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", box.File_("print.txt", last + "\n"));
            var ended = ToolRun.Run(Tool, command, given, null, null, box.Log, box.Take);
            Assert.Equal((7, result), (ended.Exit.Code, ended.Exit.Result));
            string[] listed = result == "incomplete" ? [Path.Combine(to, "Patch.esm")] : [];
            Assert.Equal(listed, ToolResults.Of(command, given, ended).Plugins);
            Assert.Equal(result == "failed", box.Logged().Any(l => l.Contains("check it or delete it")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PMT_STANDIN_MADE", null);
            Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", null);
        }
    }

    [Fact]
    public void The_output_place_is_looked_at_again_right_before_the_run()
    {
        using var box = new Box();
        var command = Polish();
        Given[] given = [Use(command, "--log", Path.Combine(box.Dir, "mine.txt"))];
        Assert.Null(ToolOutput.Problem(command, given, null, null));
        var mine = box.File_("mine.txt", "mine");
        Assert.Contains("exists already", Assert.Throws<SessionException>(() => ToolRun.Run(Tool, command, given, null, null, box.Log, box.Take)).Message);
        Assert.Contains("isn't a full path", Assert.Throws<SessionException>(() => ToolRun.Run(Tool, command, [Use(command, "gem", "a.gem")], null, null, box.Log, box.Take)).Message);
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Empty(box.Lines);
    }

    [Fact]
    public void A_tool_without_a_list_is_run_with_typed_arguments()
    {
        using var box = new Box();
        var args = ToolRun.Split("check  \"C:\\my mods\\a & b.esm\"\t--name=\"two words\" \"\" %PATH%;$(id)", out var problem);
        Assert.Null(problem);
        Assert.Equal(["check", @"C:\my mods\a & b.esm", "--name=two words", "", "%PATH%;$(id)"], args);
        var ended = ToolRun.RunTyped(Tool, args!, box.Log, box.Take);
        Assert.Equal(args, Printed(ended.Output));
        Assert.Equal("ok", ended.Exit.Result);
        Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", "code");
        Assert.Equal((7, "failed"), (ToolRun.RunTyped(Tool, [], box.Log).Exit is var exit ? (exit.Code, exit.Result) : default));

        Assert.Empty(ToolRun.Split(" \r\n", out _)!);
        Assert.Equal(["check", ""], ToolRun.Split("check \"\"", out _));
        Assert.Null(ToolRun.Split("check \"C:\\my mods", out problem));
        Assert.Contains("no second one", problem);
    }

    [Fact]
    public void Too_much_output_is_cut_in_the_window_and_said_and_the_log_has_it_all()
    {
        using var box = new Box("flood");
        var ended = ToolRun.Run(Tool, Polish(), [], null, null, box.Log, box.Take);
        Assert.Equal(ToolRun.MaxOutput, ended.Output.Length);
        Assert.Equal("The output is longer than 20,000,000 characters, so only its start was kept.", ended.CutNote);
        Assert.Equal("ok", ended.Exit.Result); // it ran to its end
        Assert.Equal("RESULT: the end", box.Lines[^1]);
        Assert.Equal(2_103, box.Lines.Count);
        var logged = box.Logged();
        Assert.Equal(box.Lines, logged.Where(l => l.Contains(" INFO  PmtToolStandIn: ")).Select(l => l[(l.IndexOf(": ", StringComparison.Ordinal) + 2)..]));
        Assert.Contains(logged, l => l.Contains(" WARN ") && l.EndsWith(ended.CutNote!));
    }

    [Fact]
    public async Task Cancel_stops_the_tool_and_its_children()
    {
        using var box = new Box("wait");
        var command = Polish();
        var log = Path.Combine(box.Dir, "half.log");
        Given[] given = [Use(command, "--log", log)];
        Assert.Null(ToolRun.Left(given));
        using var cancel = new CancellationTokenSource();
        var told = new TaskCompletionSource<string>();
        var running = Task.Run(() => ToolRun.Run(Tool, command, given, null, null, box.Log, line => { if (line.StartsWith("running ")) told.TrySetResult(line); }, cancel.Token));
        var line = await told.Task.WaitAsync(TimeSpan.FromSeconds(30)); // comes while the tool runs
        var programs = line.Split(' ')[1..].Select(id => Process.GetProcessById(int.Parse(id))).ToList();
        Assert.Equal(2, programs.Count);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(30)));
        foreach (var program in programs)
            using (program) Assert.True(program.WaitForExit(TimeSpan.FromSeconds(10)));
        Assert.Equal($"The tool wrote {log}, and it may not be finished: check it or delete it.", ToolRun.Left(given));
        Assert.Contains("was stopped", box.Logged()[^1]);

        var folder = Command("\"writes\": \"folder\", \"writesTo\": \"--out\", \"options\": [ { \"name\": \"--out\", \"accepts\": [\"folder\"], \"help\": \"O.\" } ]");
        Given[] into = [Use(folder, "--out", Path.Combine(box.Dir, "out"))];
        Directory.CreateDirectory(Path.Combine(box.Dir, "out"));
        Assert.Null(ToolRun.Left(into));
        box.File_("out/half.txt");
        // sf-mod-check's clean ends as failed when it refused one plugin of several: the others there are good
        Assert.Equal($"The tool wrote into {Path.Combine(box.Dir, "out")}, and it may not be finished: check it or delete it.", ToolRun.Left(into));
    }
}

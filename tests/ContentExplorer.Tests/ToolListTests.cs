using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ContentExplorer.Core;

namespace ContentExplorer.Tests;

/// <summary>Reading a tool's command list, making its command line, and where it may write, with a made-up tool.</summary>
public sealed class ToolListTests
{
    internal static readonly string Tool = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "PmtToolStandIn.exe" : "PmtToolStandIn");

    /// <summary>A copy of the made-up tool whose header says that it opens a window of its own.</summary>
    internal static string WithWindow(string folder)
    {
        var bytes = File.ReadAllBytes(Tool);
        bytes[BitConverter.ToInt32(bytes, 0x3C) + 0x5C] = 2; // the subsystem: 3 is a console program
        var file = Path.Combine(folder, "Windowed.exe");
        File.WriteAllBytes(file, bytes);
        return file;
    }

    [Fact]
    public void A_program_with_a_window_of_its_own_is_never_started()
    {
        if (!OperatingSystem.IsWindows()) return; // only a Windows program says so
        using var box = new Sandbox();
        var file = WithWindow(box.Dir);
        Assert.EndsWith("Windowed.exe opens a window of its own, so it can't be run from here. Only a command-line program can.", ProgramRunner.Problem(file));
        Assert.Contains("a window of its own", Assert.Throws<SessionException>(() => CommandList.Ask(file)).Message);
    }

    static CommandList Ask(string how = "", TimeSpan? longest = null)
    {
        Environment.SetEnvironmentVariable("PMT_STANDIN", how);
        try { return CommandList.Ask(Tool, longest: longest); }
        finally { Environment.SetEnvironmentVariable("PMT_STANDIN", null); }
    }

    /// <summary>A list with one command "make", whose fields the test gives.</summary>
    static CommandList Read(string fields, string top = "\"formatVersion\": 1") => CommandList.Read(0, $$"""
        { "format": "pmt-command-list", {{top}}, "tool": "made-up", "toolVersion": "1.0", "commands": [ {{Make(fields)}} ] }
        """);

    static string Make(string fields, string name = "make")
    {
        var command = JsonNode.Parse($$"""{ "name": "{{name}}", "summary": "Make it.", "writes": "nothing" }""")!.AsObject();
        foreach (var (key, value) in JsonNode.Parse("{" + fields + "}")!.AsObject().ToList()) command[key] = value?.DeepClone();
        return command.ToJsonString();
    }

    internal static ToolCommand Command(string fields)
    {
        var list = Read(fields);
        Assert.True(list.State == ListState.Read, string.Join("; ", list.LeftOut.Prepend(list.Why)));
        return Assert.Single(list.Commands);
    }

    internal static Given Use(ToolCommand command, string name, params string[] values) => new(command.Arguments.Concat(command.Options).Single(v => v.Name == name), values);

    static string? Refused(ToolCommand command, params Given[] given)
    {
        var args = CommandLineOf.Args(command, given, out var problem);
        Assert.Equal(problem == null, args != null);
        return problem;
    }

    static string[] Args(ToolCommand command, params Given[] given)
    {
        var args = CommandLineOf.Args(command, given, out var problem);
        Assert.Null(problem);
        return [.. args!];
    }

    static readonly string Root = OperatingSystem.IsWindows() ? @"C:\" : "/";

    [Fact]
    public void A_made_up_command_and_option_show_up_with_no_change_here()
    {
        var list = Ask();
        Assert.Equal((ListState.Read, null, "made-up-tool", "4.5.6"), (list.State, list.Why, list.Tool, list.ToolVersion));
        Assert.Empty(list.LeftOut);
        var command = Assert.Single(list.Commands);
        Assert.Equal(("gem polish", "Polish a made-up gem. Größe \u2714", ToolWrites.Nothing), (command.Name, command.Summary, command.Writes));
        var shine = command.Options[0];
        Assert.Equal(("--shine", 1d, 9d, "3"), (shine.Name, shine.Minimum, shine.Maximum, shine.Default));
        Assert.True(command.Options[1].Output);
        Assert.Equal(new(0, "ok", "It shines."), Assert.Single(command.ExitCodes));
        Assert.Equal(["gem", "polish", Path.Combine(Root, "red.gem"), "--shine", "9"], Args(command, Use(command, "--shine", "9"), Use(command, "gem", Path.Combine(Root, "red.gem"))));
    }

    [Fact]
    public void A_tool_without_a_list_is_too_old()
    {
        var old = Ask("old");
        Assert.Equal((ListState.None, "This tool has no command list that can be read: it ended with exit code 2."), (old.State, old.Why));
        foreach (var answer in (string[])["", "Usage: made-up", "[]", "{}", """{"format": "other"}""", """{"format": "pmt-command-list"}""", """{"format": "pmt-command-list", "formatVersion": 1}""", """{"format": "pmt-command-list", "formatVersion": "1"}"""])
            Assert.Equal(ListState.None, CommandList.Read(0, answer).State);
    }

    [Fact]
    public void A_list_that_is_too_long_or_never_ends_is_not_read()
    {
        var much = Ask("much");
        Assert.Equal((ListState.None, "This tool has no command list that can be read: its answer is longer than 4,000,000 characters."), (much.State, much.Why));
        var clock = Stopwatch.StartNew();
        var wait = Ask("wait", TimeSpan.FromSeconds(1));
        Assert.Equal((ListState.None, "This tool has no command list that can be read: it didn't finish its answer in 1 seconds, so it was stopped."), (wait.State, wait.Why));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30));
        Assert.Throws<OperationCanceledException>(() => CommandList.Ask(Tool, new CancellationToken(true)));
    }

    [Fact]
    public void A_newer_format_is_not_guessed()
    {
        var list = Read("", "\"formatVersion\": 2");
        Assert.Equal((ListState.Newer, 0), (list.State, list.Commands.Count));
        Assert.Contains("format version 2, and this app reads version 1", list.Why);
    }

    [Fact]
    public void What_this_app_does_not_know_is_read_the_careful_way()
    {
        var command = Command("""
            "color": "red", "writes": "planet", "options": [ { "name": "--sky", "accepts": ["cloud"], "help": "Sky.\nMore \u202e", "mood": 1 } ],
            "returns": [ { "kind": "hologram", "where": "stdout" } ], "exitCodes": [ { "code": 7, "result": "odd", "meaning": "Odd." } ]
            """);
        Assert.Equal(ToolWrites.Unknown, command.Writes);
        Assert.Equal([ToolValueType.Text], command.Options[0].Accepts);
        Assert.Equal(@"Sky.\nMore \u202e", command.Options[0].Help);
        Assert.Equal("text", Assert.Single(command.Returns).Kind);
        Assert.Equal("failed", Assert.Single(command.ExitCodes).Result);
    }

    [Fact]
    public void An_unknown_kind_of_writing_asks_first()
    {
        Assert.True(ToolOutput.Writes(Command("\"writes\": \"planet\""), []));
        Assert.True(ToolOutput.Writes(Command("\"writes\": \"folder\""), []));
        var command = Command("""
            "options": [ { "name": "--log", "accepts": ["file"], "output": true, "help": "Log." }, { "name": "--data", "accepts": ["folder"], "help": "Data." } ]
            """);
        Assert.False(ToolOutput.Writes(command, [Use(command, "--data", Root)]));
        Assert.True(ToolOutput.Writes(command, [Use(command, "--log", Path.Combine(Root, "a.log"))]));
    }

    [Theory]
    [InlineData("\"name\": \"make; del\"", "letters, digits and dashes")]
    [InlineData("\"name\": \"--make\"", "letters, digits and dashes")]
    [InlineData("\"options\": [ { \"name\": \"--a=b\", \"accepts\": [\"text\"], \"help\": \"A.\" } ]", "letters, digits and dashes")]
    [InlineData("\"options\": [ { \"name\": \"--a\\n\", \"accepts\": [\"text\"], \"help\": \"A.\" } ]", "letters, digits and dashes")]
    [InlineData("\"options\": [ { \"name\": \"--a\", \"help\": \"A.\" } ]", "what --a accepts")]
    [InlineData("\"options\": [ { \"name\": \"--a\", \"accepts\": [\"text\"], \"help\": \"A.\", \"belongsTo\": \"--b\" } ]", "refers to --b")]
    [InlineData("\"writesTo\": \"--out\"", "refers to --out")]
    [InlineData("\"options\": [ { \"name\": \"--a\", \"accepts\": [\"choice\"], \"help\": \"A.\", \"choices\": [ { \"value\": \"x\\ny\" } ] } ]", "a line break")]
    [InlineData("\"options\": 5", "options isn't a list")]
    [InlineData("\"options\": [ { \"name\": \"--a\", \"accepts\": [\"text\"], \"help\": \"A.\" } ], \"preview\": { \"option\": \"--a\", \"writes\": \"nothing\" }", "--a isn't a switch")]
    [InlineData("\"options\": [ { \"name\": \"--a\", \"accepts\": [\"switch\"], \"help\": \"A.\", \"belongsTo\": \"--b\" }, { \"name\": \"--b\", \"accepts\": [\"text\"], \"help\": \"B.\" } ], \"preview\": { \"option\": \"--a\", \"writes\": \"nothing\" }", "--a isn't a switch")]
    public void A_command_that_can_not_be_used_is_left_out_with_a_reason(string fields, string reason)
    {
        var list = CommandList.Read(0, $$"""
            { "format": "pmt-command-list", "formatVersion": 1, "tool": "made-up", "toolVersion": "1.0", "commands": [ {{Make(fields)}}, {{Make("", "other")}}, {{Make("", "other")}} ] }
            """);
        Assert.Equal("other", Assert.Single(list.Commands).Name);
        Assert.Equal(2, list.LeftOut.Count);
        Assert.Contains(reason, list.LeftOut[0]);
        Assert.Equal("made-up 1.0: the command \"other\" is left out, because the list has two with this name", list.LeftOut[1]);
        Assert.All(list.LeftOut, line => Assert.DoesNotContain('\n', line));
    }

    [Fact]
    public void Values_that_belong_together_stay_together_in_the_lists_order()
    {
        var command = Command("""
            "name": "text set", "arguments": [ { "name": "plugin", "accepts": ["plugin"], "required": true, "help": "P." }, { "name": "more", "accepts": ["plugin"], "repeatable": true, "help": "M." } ],
            "options": [
              { "name": "--set", "accepts": ["record"], "repeatable": true, "help": "S." },
              { "name": "--text", "accepts": ["text"], "belongsTo": "--set", "required": true, "help": "T." },
              { "name": "--near", "accepts": ["group"], "help": "N.", "parts": [ { "name": "world", "accepts": ["record"], "help": "W." }, { "name": "x", "accepts": ["number"], "help": "X." } ] },
              { "name": "--dirs", "accepts": ["folder"], "separator": ";", "help": "D." },
              { "name": "--fast", "accepts": ["switch"], "help": "F." } ]
            """);
        Given Set(string record, string? text) => Use(command, "--set", record) with { With = text == null ? null : [Use(command, "--text", text)] };
        string a = Path.Combine(Root, "a.esm"), b = Path.Combine(Root, "b.esm");
        Assert.Equal(["text", "set", a, b, a, "--set", "One", "--text", "First text", "--set", "Two", "--text", "2", "--near", "World", "-10.5", "--dirs", $"{a};{b}", "--fast"],
            Args(command, Use(command, "--fast"), Use(command, "--dirs", $"{a};{Path.Combine(Root, "x", "..", "b.esm")}{Path.DirectorySeparatorChar}"), Use(command, "--near", "World", "-10.5"), Set("One", "First text"), Set("Two", "2"),
                Use(command, "more", b, a), Use(command, "plugin", a)));
        Assert.Equal("--text is needed with each --set. If the tool's help allows an empty text, type the command under \"Run with arguments\".", Refused(command, Use(command, "plugin", a), Set("One", "First"), Set("Two", null)));
        Assert.Equal("plugin is needed.", Refused(command, Set("One", "First")));
        Assert.Equal("--near doesn't have all its values.", Refused(command, Use(command, "plugin", a), Use(command, "--near", "World")));
        Assert.Equal("--fast can be given only once.", Refused(command, Use(command, "plugin", a), Use(command, "--fast"), Use(command, "--fast")));
    }

    [Fact]
    public void Options_that_do_not_go_together_are_refused()
    {
        var command = Command("""
            "arguments": [ { "name": "cell", "accepts": ["record"], "help": "C." }, { "name": "part", "accepts": ["text"], "help": "P." } ], "oneOf": [["cell", "--ref"]],
            "options": [
              { "name": "--ref", "accepts": ["record"], "help": "R." }, { "name": "--mo2", "accepts": ["switch"], "help": "M." }, { "name": "--profile", "accepts": ["text"], "needs": ["--mo2"], "help": "P." },
              { "name": "--plugins", "accepts": ["switch"], "excludes": ["--mo2"], "help": "L." } ]
            """);
        Assert.Equal("Give exactly one of these: cell, --ref.", Refused(command));
        Assert.Equal("Give exactly one of these: cell, --ref.", Refused(command, Use(command, "cell", "A"), Use(command, "--ref", "B")));
        Assert.Equal("part can't be given without cell, because the tool tells them apart by their order.", Refused(command, Use(command, "part", "A"), Use(command, "--ref", "B")));
        Assert.Equal("--profile also needs --mo2.", Refused(command, Use(command, "cell", "A"), Use(command, "--profile", "B")));
        Assert.Equal("--plugins can't be given together with --mo2.", Refused(command, Use(command, "cell", "A"), Use(command, "--mo2"), Use(command, "--plugins")));
        Assert.Null(Refused(command, Use(command, "cell", "A"), Use(command, "--mo2"), Use(command, "--profile", "B")));
    }

    [Fact]
    public void A_value_can_not_become_an_option()
    {
        var command = Command("""
            "options": [ { "name": "--text", "accepts": ["text"], "help": "T." }, { "name": "--max", "accepts": ["integer"], "minimum": -5, "help": "M." }, { "name": "--least", "accepts": ["number"], "minimum": 0.000001, "help": "L." },
              { "name": "--file", "accepts": ["file"], "help": "F." }, { "name": "--mode", "accepts": ["choice"], "choices": [ { "value": "slow" } ], "help": "O." } ]
            """);
        Assert.Equal("--text: --out starts with a dash, so the tool could take it for an option. If its help allows that, type the command under \"Run with arguments\".", Refused(command, Use(command, "--text", "--out")));
        Assert.Contains("starts with a dash", Refused(command, Use(command, "--text", "-5")));
        Assert.Null(Refused(command, Use(command, "--max", "-5")));
        Assert.Equal("--max: -6 is less than -5.", Refused(command, Use(command, "--max", "-6")));
        Assert.Equal("--least: 0 is less than 0.000001.", Refused(command, Use(command, "--least", "0")));
        Assert.Equal("--max: 1.5 isn't a whole number.", Refused(command, Use(command, "--max", "1.5")));
        Assert.Equal("--file: my.esm isn't a full path.", Refused(command, Use(command, "--file", "my.esm")));
        Assert.Equal("--mode: fast isn't one of slow.", Refused(command, Use(command, "--mode", "fast")));
        Assert.Equal("--text has no value.", Refused(command, Use(command, "--text", "")));
    }

    const string OddName = "a b & %PATH% $HOME $(id) `x 'y' \u2018z\u2019 ;q.gem";

    [Fact]
    public void A_file_name_with_an_ampersand_reaches_the_tool_as_one_argument()
    {
        var command = Ask().Commands[0];
        var file = Path.Combine(Root, "gems", OddName);
        Assert.Equal(["gem", "polish", file], Printed(ProgramRunner.Run(Tool, Args(command, Use(command, "gem", file)), keepOutput: true).Output!));
    }

    internal static string[] Printed(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonSerializer.Deserialize<string>(l)!).ToArray();

    [Fact]
    public void The_copied_line_gives_the_same_output_by_hand()
    {
        var command = Ask().Commands[0];
        string[] args = [.. Args(command, Use(command, "gem", Path.Combine(Root, "gems", OddName) + Path.DirectorySeparatorChar), Use(command, "--shine", "4")), @"ends\", "-a:b", "@x", "é✔"];
        var line = CommandLineOf.Copied(Tool, args, out var problem);
        Assert.Null(problem);
        var (shell, how) = OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), (string[])["-NoProfile", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(line!))])
            : ("/bin/sh", ["-c", line!]);
        Assert.Equal(args, Printed(ProgramRunner.Run(shell, how, keepOutput: true).Output!));
        Assert.Equal(ProgramRunner.Run(Tool, args, keepOutput: true).Output, ProgramRunner.Run(shell, how, keepOutput: true).Output);
    }

    [Fact]
    public void A_line_that_would_not_work_by_hand_is_not_copied()
    {
        Assert.Equal(@"& 'C:\a b\t.exe' 'it''s' '" + "\u2018\u2018" + "'", CommandLineOf.ForPowerShell(@"C:\a b\t.exe", ["it's", "\u2018"], out _));
        Assert.Equal(@"'/a b/t' 'it'\''s' 'a""b'", CommandLineOf.ForShell("/a b/t", ["it's", "a\"b"], out _));
        foreach (var bad in (string[])["", "a\"b", @"a b\", "a\nb", "a\u202eb"])
        {
            Assert.Null(CommandLineOf.ForPowerShell("t", ["x", bad], out var problem));
            Assert.NotNull(problem);
            Assert.DoesNotContain('\n', problem);
        }
        Assert.Null(CommandLineOf.ForShell("t", ["a\nb"], out _));
    }

    [Theory]
    [InlineData(""" "arguments": [ { "name": "report", "accepts": ["file"], "output": true, "help": "R." } ] """, "report")]
    [InlineData(""" "options": [ { "name": "--pair", "accepts": ["group"], "help": "P.", "parts": [ { "name": "to", "accepts": ["file"], "output": true, "help": "T." } ] } ] """, "to")]
    public void A_command_with_an_output_place_that_isnt_an_option_is_left_out(string fields, string name)
    {
        var list = Read(fields);
        Assert.Empty(list.Commands);
        Assert.Contains($"{name} is marked as a place to write to, and only an option can be one", Assert.Single(list.LeftOut));
    }

    [Fact]
    public void An_output_place_in_the_games_or_the_plugins_folder_is_refused()
    {
        using var sandbox = new Sandbox();
        string Folder(params string[] path) => Directory.CreateDirectory(Path.Combine([sandbox.Dir, .. path])).FullName;
        string data = Folder("Data"), inData = Folder("Data", "new"), plugins = Folder("mods", "one"), mod = Folder("mod"), free = Folder("free"), game = Folder("other game"), inGame = Folder("other game", "x");
        File.WriteAllText(Path.Combine(game, "Starfield.esm"), "");
        var link = Path.Combine(sandbox.Dir, "link");
        ModContentsTests.Link(link, data);
        var command = Command("""
            "writes": "folder", "writesTo": "--out", "options": [ { "name": "--out", "accepts": ["folder"], "help": "O." }, { "name": "--log", "accepts": ["file"], "output": true, "help": "L." },
              { "name": "--json", "accepts": ["file"], "output": true, "help": "J." } ]
            """);
        string? Problem(params Given[] given) => ToolOutput.Problem(command, given, data, [plugins + Path.DirectorySeparatorChar], mod);
        string? Out(string place) => Problem(Use(command, "--out", place));
        string? Log(params string[] place) => Problem(Use(command, "--out", free), Use(command, "--log", Path.Combine(place)));

        try
        {
            Assert.NotNull(Out(Path.Combine(link, "new"))); // Windows may not follow this link at all, and then the folder "doesn't exist"
            Assert.Contains("Data folder", Log(link, "a.log"));
        }
        finally { Directory.Delete(link); } // the link only
        Assert.Null(Out(free));
        Assert.Contains("Data folder", Out(inData));
        Assert.Contains("holds Starfield.esm", Out(inGame));
        Assert.Contains("open mod's own folder", Out(Folder("mod", "new")));
        Assert.Equal("Say where it writes: --out is needed.", Problem());

        Assert.Null(Log(sandbox.Dir, "a.log"));
        Assert.Contains("Data folder", Log(data, "a.log"));
        Assert.Contains("holds Starfield.esm", Log(inGame, "a.log"));
        Assert.Contains("folder of an open plugin", Log(plugins, "a.log"));
        Assert.Contains("open mod's own folder", Log(mod, "a.log"));
        Assert.Contains("folder that doesn't exist", Log(sandbox.Dir, "none", "a.log"));
        Assert.Contains("is a folder", Log(free));
        File.WriteAllText(Path.Combine(sandbox.Dir, "a.log"), "mine");
        Assert.Contains("exists already", Log(sandbox.Dir, "a.log"));
        var twice = Path.Combine(sandbox.Dir, "b.log");
        Assert.Equal("--json and --log name the same place. Give each its own.", Problem(Use(command, "--out", free), Use(command, "--log", twice), Use(command, "--json", twice)));
    }

    [Fact]
    public void The_folders_of_an_open_load_order_are_refused()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var command = Ask().Commands[0];
        Assert.Contains("Data folder", ToolOutput.Problem(command, [Use(command, "--log", Path.Combine(order.Data, "a.log"))], session, null));
        Assert.Null(ToolOutput.Problem(command, [Use(command, "--log", Path.Combine(order.Dir, "a.log"))], session, null));
        Assert.Null(ToolOutput.Problem(command, [Use(command, "--log", Path.Combine(order.Dir, "a.log"))], null, null));
    }

    [Fact]
    public void The_folder_of_a_mod_that_opened_without_records_is_refused()
    {
        using var order = new SessionTests.Order();
        using var box = new Sandbox();
        var command = Ask().Commands[0];
        string? Problem(ModContents mod, string file) => ToolOutput.Problem(command, [Use(command, "--log", file)], mod.Session, mod);
        ModContents Open(string path)
        {
            var mod = ModContents.Open(path, new() { DataDir = order.Data });
            Assert.Null(mod.Session);
            return mod;
        }
        var folder = Directory.CreateDirectory(Path.Combine(box.Dir, "mod")).FullName;
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "made-up");
        using (var mod = Open(folder)) // no plugin in it
        {
            Assert.Contains("open mod's own folder", Problem(mod, Path.Combine(folder, "a.log")));
            Assert.Contains("Data folder", Problem(mod, Path.Combine(order.Data, "a.log")));
            Assert.Null(Problem(mod, Path.Combine(box.Dir, "a.log")));
            Assert.Contains("open mod's own folder", Assert.Throws<SessionException>(() =>
                ToolRun.Run(Tool, command, [Use(command, "gem", Path.Combine(Root, "red.gem")), Use(command, "--log", Path.Combine(folder, "a.log"))], mod.Session, mod, ContentExplorer.Core.Logging.Logger.Null)).Message);
        }
        var plugin = Path.Combine(folder, "SePatch.esm");
        File.Copy(order.PluginFile("SePatch.esm"), plugin);
        foreach (var other in Directory.GetFiles(order.Data, "*.es?")) File.Delete(other); // its masters
        using (var mod = Open(plugin))
            Assert.Contains("folder of an open plugin", Problem(mod, Path.Combine(folder, "a.log")));
    }
}

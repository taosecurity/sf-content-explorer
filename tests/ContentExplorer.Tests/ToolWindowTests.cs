using System.Diagnostics;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda.Plugins;

namespace ContentExplorer.Tests;

/// <summary>The Tools menu's entries, the window of a tool with its form, and the list of tools in "Outside programs", with
/// a made-up tool.</summary>
public sealed class ToolWindowTests
{
    const string List = """
        { "format": "pmt-command-list", "formatVersion": 1, "tool": "made-up", "toolVersion": "4.5", "commands": [
          { "name": "find", "summary": "Find a record.", "writes": "nothing",
            "returns": [ { "kind": "text", "where": "stdout" }, { "kind": "json", "where": "stdout", "with": ["--json"], "records": "found.all" } ],
            "exitCodes": [ { "code": 0, "result": "ok", "meaning": "It was found." } ],
            "arguments": [ { "name": "record", "accepts": ["record"], "help": "What to find." } ],
            "options": [
              { "name": "--type", "accepts": ["record-type"], "help": "Only this type." },
              { "name": "--plugins", "accepts": ["load-order"], "help": "The load order." },
              { "name": "--mo2", "accepts": ["mo2-folder"], "excludes": ["--plugins"], "help": "The MO2 folder." },
              { "name": "--profile", "accepts": ["text"], "needs": ["--mo2"], "help": "The MO2 profile." },
              { "name": "--data", "accepts": ["data-folder"], "help": "The Data folder." },
              { "name": "--save", "accepts": ["plugin"], "output": true, "help": "Write a plugin." },
              { "name": "--extra-data", "accepts": ["folder", "archive"], "help": "More files." },
              { "name": "--plugin", "accepts": ["plugin", "archive"], "excludes": ["--plugins", "--mo2", "--extra-data"], "help": "Only this plugin." },
              { "name": "--json", "accepts": ["switch"], "help": "Print JSON." },
              { "name": "--log", "accepts": ["file"], "output": true, "help": "Write a log." } ] },
          { "name": "cell", "summary": "List a cell.", "writes": "nothing", "oneOf": [["cell", "--ref", "--near"]],
            "arguments": [ { "name": "cell", "accepts": ["record"], "recordTypes": ["CELL"], "help": "The cell." } ],
            "options": [
              { "name": "--ref", "accepts": ["record"], "recordTypes": ["MISC"], "excludes": ["--data"], "help": "Something in it." },
              { "name": "--near", "accepts": ["group"], "help": "A point.", "parts": [
                { "name": "world", "accepts": ["record"], "help": "The world." }, { "name": "x", "accepts": ["number"], "help": "Its X." } ] },
              { "name": "--max", "accepts": ["integer"], "minimum": 0.00001, "default": "100", "help": "At most this many." },
              { "name": "--plugins", "accepts": ["load-order"], "excludes": ["--ref"], "help": "The load order." },
              { "name": "--data", "accepts": ["data-folder"], "help": "The Data folder." } ] },
          { "name": "change", "summary": "Change a [b]plugin[/b].", "writes": "file", "writesTo": "--out",
            "returns": [ { "kind": "plugin", "where": "--out" } ], "exitCodes": [ { "code": 0, "result": "ok", "meaning": "It was changed." } ],
            "arguments": [ { "name": "plugin", "accepts": ["plugin"], "required": true, "help": "The plugin." } ],
            "options": [
              { "name": "--how", "accepts": ["choice"], "choices": [ { "value": "soft", "help": "A bit." }, { "value": "hard" } ], "help": "How much." },
              { "name": "--set-text", "accepts": ["record"], "repeatable": true, "help": "Whose text." },
              { "name": "--text", "accepts": ["text"], "belongsTo": "--set-text", "required": true, "help": "The new text." },
              { "name": "--check", "accepts": ["switch"], "help": "Check it." },
              { "name": "--strict", "accepts": ["switch"], "belongsTo": "--check", "help": "Check it well." },
              { "name": "--out", "accepts": ["plugin"], "output": true, "valueName": "new plugin", "help": "The new plugin." } ] },
          { "name": "pack", "summary": "Pack a mod.", "writes": "folder", "writesTo": "--out", "preview": { "option": "--dry", "writes": "folder" },
            "returns": [ { "kind": "html", "where": "--out", "file": "*-report.*" }, { "kind": "html", "where": "--out", "file": "../evil.html" },
              { "kind": "plugin", "where": "--out", "file": "*.es*" }, { "kind": "json", "where": "--out", "file": "lost.json", "records": "lost" } ],
            "arguments": [ { "name": "mod", "accepts": ["plugin", "archive", "folder"], "required": true, "repeatable": true, "help": "The mod." } ],
            "options": [ { "name": "--out", "accepts": ["folder"], "required": true, "output": true, "help": "Where to." },
              { "name": "--older", "accepts": ["plugin", "archive", "folder"], "help": "An older one." },
              { "name": "--dry", "accepts": ["switch"], "help": "Only look." } ] },
          { "name": "guess", "summary": "Do something.", "writes": "a shelf" },
          { "name": "try", "summary": "Try it.", "writes": "file", "writesTo": "--out", "preview": { "option": "--dry", "writes": "nothing" },
            "options": [ { "name": "--out", "accepts": ["file"], "help": "Where to." }, { "name": "--log", "accepts": ["file"], "output": true, "help": "A log." },
              { "name": "--dry", "accepts": ["switch"], "help": "Only look." } ] },
          { "name": "bad;name", "summary": "Left out.", "writes": "nothing" } ] }
        """;

    /// <summary>The main window with the made-up tool in its settings. PMT_STANDIN says what the tool answers.</summary>
    sealed class Shown : IDisposable
    {
        readonly string _starts;
        readonly Logger _log;
        public SessionTests.Order Order { get; } = new();
        public SettingsStore Store { get; }
        public AppSettings Settings { get; }
        public MainWindow W { get; }
        public string LogFile { get; }

        public Shown(string? how = null, params string[] tools)
        {
            var list = Path.Combine(Order.Dir, "list.json");
            File.WriteAllText(list, List);
            (_starts, LogFile) = (Path.Combine(Order.Dir, "starts.txt"), Path.Combine(Order.Dir, "app.log"));
            Environment.SetEnvironmentVariable("PMT_STANDIN", how ?? list);
            Environment.SetEnvironmentVariable("PMT_STANDIN_STARTS", _starts);
            _log = new(LogFile, verbose: false, null);
            Store = new(new AppPaths(Path.Combine(Order.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
            Settings = Store.Load();
            Settings.OtherTools.AddRange(tools.Length > 0 ? tools : [ToolListTests.Tool]);
            File.WriteAllBytes(Order.PluginFile("Starfield.esm"), File.ReadAllBytes(Order.PluginFile("SeLight.esm"))); // so that Data is a game's
            W = new(new AppSession(new CliOptions { DataDir = Order.Data }, _log, Store, Settings));
            W.Show();
        }

        /// <summary>What the tool was started with, one line each.</summary>
        public string[] Starts => File.Exists(_starts) ? Lines(_starts) : [];
        public T Find<T>(string name) where T : Control => ControlExtensions.FindControl<T>(W, name)!;
        public List<MenuItem> Entries => Find<MenuItem>("ToolsMenu").Items.OfType<MenuItem>().Where(i => i.Name is null).ToList();
        public string InOrderDir(string name) => Path.Combine(Order.Dir, name);

        public async Task<ToolWindow> OpenTool(string? command = null)
        {
            Click(Entries[0], MenuItem.ClickEvent);
            var tool = Assert.Single(W.ToolsOpen.Values);
            await tool.Asking;
            if (command != null) Pick(tool, command);
            return tool;
        }

        public void Dispose()
        {
            W.Close();
            foreach (var name in new[] { "PMT_STANDIN", "PMT_STANDIN_STARTS", "PMT_STANDIN_RUN", "PMT_STANDIN_PRINT", "PMT_STANDIN_MADE" }) Environment.SetEnvironmentVariable(name, null);
            _log.Dispose();
            Order.Dispose();
        }
    }

    /// <summary>A file's lines, also while another program writes to it.</summary>
    static string[] Lines(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    static void Click(Control c, RoutedEvent e) => c.RaiseEvent(new RoutedEventArgs(e));
    static void Click(Button b) => Click(b, Button.ClickEvent);

    static void Pick(ToolWindow w, string command)
    {
        w.Commands.SelectedItem = w.Commands.ItemsSource!.Cast<ToolCommand>().Single(c => c.Name == command);
        Dispatcher.UIThread.RunJobs();
    }

    static ToolField Field(ToolWindow w, string name) => w.Form!.Fields.Single(f => f.Of.Name == name);
    static void Type(ToolWindow w, string name, string text) => Field(w, name).Uses.Last().Boxes[0].Text = text;

    /// <summary>What the form gives now, as "name=value".</summary>
    static string[] Filled(ToolWindow w) => w.Form!.Read().Select(g => $"{g.Of.Name}={string.Join("|", g.Values)}").ToArray();

    static string Line(params string[] args) => CommandLineOf.Copied(ToolListTests.Tool, args, out _)!;

    [AvaloniaFact]
    public async Task Nothing_is_started_when_the_window_opens()
    {
        using var s = new Shown();
        await s.W.OpenAsync(new() { DataDir = s.Order.Data, PluginsTxt = s.Order.PluginsTxt });
        s.Find<MenuItem>("ToolsMenu").Open();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(s.Starts);

        var tool = await s.OpenTool();
        Assert.Equal(["commands --json"], s.Starts); // the click on its entry
        foreach (var command in new[] { "cell", "change", "pack", "find" }) Pick(tool, command);
        Click(tool.StartOver);
        Assert.Single(s.Starts);
        Assert.Same(tool, await s.OpenTool()); // again brings the same window up
        Assert.Single(s.Starts);
        s.W.Close();
        Assert.Empty(s.W.ToolsOpen);
    }

    [AvaloniaFact]
    public void The_menu_has_an_entry_for_each_tool_with_nothing_open()
    {
        var other = Path.Combine(Path.GetTempPath(), "other", "my_tool.exe");
        using var s = new Shown(null, other, ToolListTests.Tool);
        Assert.True(s.Find<MenuItem>("ToolsMenu").IsEnabled);
        Assert.False(s.Find<MenuItem>("PreviewClean").IsEnabled);
        Assert.False(s.Find<MenuItem>("CleanPlugin").IsEnabled);
        Assert.Equal(["my__tool...", "PmtToolStandIn..."], s.Entries.Select(e => (string)e.Header!));
        var items = s.Find<MenuItem>("ToolsMenu").Items;
        Assert.Equal(["PreviewClean", "CleanPlugin", null, null, null, "AddTool"], items.Select(i => (i as MenuItem)?.Name));

        // two with the same name say where they are; each change in the settings window shows at once
        Click(s.Find<MenuItem>("AddTool"), MenuItem.ClickEvent);
        var folder = Path.GetDirectoryName(other)!;
        s.W.ProgramsOpen!.SfModCheck.Text = Path.Combine(folder, "sub", "my_tool.exe");
        Assert.Equal([$"my__tool ({Path.Combine(folder, "sub").Replace("_", "__")})...", $"my__tool ({folder.Replace("_", "__")})...", "PmtToolStandIn..."], s.Entries.Select(e => (string)e.Header!));
    }

    [AvaloniaFact]
    public async Task The_commands_are_listed_with_a_mark_on_those_that_write()
    {
        using var s = new Shown();
        var tool = await s.OpenTool();
        Assert.Equal("made-up 4.5", tool.Title);
        Assert.Equal([null, null, "writes a file", "writes a folder", "may write files", "writes a file"], tool.Commands.ItemsSource!.Cast<ToolCommand>().Select(ToolWindow.Mark));
        tool.UpdateLayout();
        var shown = tool.Commands.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Change a [b]plugin[/b].", shown); // plain text
        Assert.Contains("writes a folder", shown);
        // the one that can't be used is said, and the log says why
        Assert.StartsWith("1 of the tool's commands can't be shown here.", tool.Message);
        Assert.Contains(Lines(s.LogFile), l => l.Contains("bad;name"));
        Pick(tool, "guess"); // no fields at all
        Assert.Equal(Line("guess"), tool.Line.Text);
    }

    [AvaloniaFact]
    public async Task The_form_starts_with_what_is_open()
    {
        using var s = new Shown();
        var (data, misc, patch) = (s.Order.Data, s.Order.Misc, s.Order.PluginFile("SePatch.esm"));
        var tool = await s.OpenTool("find");
        Assert.Equal([$"--data={data}"], Filled(tool)); // from the command line; nothing is open

        await s.W.OpenAsync(new() { DataDir = data, PluginsTxt = s.Order.PluginsTxt });
        s.W.Go(misc);
        await s.W.Viewing;
        Click(tool.StartOver);
        Assert.Equal([$"record={misc}", $"--plugins={s.Order.PluginsTxt}", $"--data={data}"], Filled(tool));
        Assert.Equal("More options (2 filled in from what is open)", tool.Form!.More!.Header);
        Assert.Equal(Line("find", misc.ToString(), "--plugins", s.Order.PluginsTxt, "--data", data), tool.Line.Text);
        Pick(tool, "cell"); // a MISC is no cell, and --ref goes with neither --data nor --plugins
        Assert.Equal([$"--ref={misc}"], Filled(tool));
        Pick(tool, "change");
        Assert.Empty(Filled(tool)); // no plugin is selected, and what to change is for the user to say
        Assert.Equal("plugin is needed.", tool.Line.Text);
        s.Find<ListBox>("PluginList").SelectedIndex = s.W.OpenSession!.Plugins.ToList().IndexOf("SePatch.esm");
        Click(tool.StartOver);
        Assert.Equal([$"plugin={patch}"], Filled(tool));
        Pick(tool, "pack");
        Assert.Equal([$"mod={patch}"], Filled(tool)); // and not --older too
        Assert.Null(OpenNow.From(s.W.OpenSession, 0, null, null, data).Alone); // a load order is open, so that is what to read

        // one plugin with its masters
        await s.W.OpenAsync(new() { DataDir = data, Plugins = [patch] });
        Pick(tool, "find");
        Assert.Equal([$"--data={data}", $"--plugin={patch}"], Filled(tool));

        // a Mod Organizer 2 profile that isn't the selected one
        var mo2 = s.InOrderDir("MO2");
        foreach (var name in new[] { "Default", "Second one" })
            File.Copy(s.Order.PluginsTxt, Path.Combine(Directory.CreateDirectory(Path.Combine(mo2, "profiles", name)).FullName, "plugins.txt"));
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\nselected_profile=Default\n");
        await s.W.OpenAsync(new() { DataDir = data, Mo2 = mo2, Mo2Profile = "Second one" });
        Click(tool.StartOver);
        Assert.Equal([$"--mo2={mo2}", "--profile=Second one", $"--data={data}"], Filled(tool));
    }

    [AvaloniaFact]
    public async Task The_form_reads_the_mod_that_is_open_and_not_the_games_load_order()
    {
        using var mods = new Sandbox(); // deleted after the window has closed its plugins
        using var s = new Shown();
        string Mod(string name, params string[] plugins)
        {
            var folder = Directory.CreateDirectory(Path.Combine(mods.Dir, name)).FullName;
            foreach (var plugin in plugins) File.Copy(s.Order.PluginFile(plugin), Path.Combine(folder, plugin));
            return folder;
        }
        var (one, two, zip) = (Mod("one", "SeMedium.esm"), Mod("two", "SeMedium.esm", "SeLight.esm"), Path.Combine(mods.Dir, "one.zip"));
        ZipFile.CreateFromDirectory(one, zip);
        var tool = await s.OpenTool("find");
        async Task<string> Reads(string mod, string? select = null)
        {
            await s.W.OpenModAsync(mod);
            if (select != null) s.Find<ListBox>("PluginList").SelectedIndex = s.W.OpenSession!.Plugins.ToList().IndexOf(select);
            Click(tool.StartOver);
            return Assert.Single(Filled(tool), f => !f.StartsWith("--data="));
        }
        Assert.Equal($"--plugin={Path.Combine(one, "SeMedium.esm")}", await Reads(one));
        Assert.Equal($"--plugin={zip}", await Reads(zip));
        Assert.Equal($"--extra-data={two}", await Reads(two)); // it takes one plugin, and there are two
        Assert.Equal($"--plugin={Path.Combine(two, "SeMedium.esm")}", await Reads(two, "SeMedium.esm"));
    }

    [Fact]
    public void The_window_gets_full_paths_from_the_command_line()
    {
        static string Full(string name) => Path.Combine(Environment.CurrentDirectory, name);
        var o = new AppSession(new CliOptions { DataDir = "Data", PluginsTxt = "Plugins.txt", Mo2 = "MO2", Mo2Profile = "Default", Plugins = ["a.esm"], MastersDirs = ["masters"] },
            Logger.Null, null!, null!).Options;
        Assert.Equal([Full("Data"), Full("Plugins.txt"), Full("MO2"), "Default", Full("a.esm"), Full("masters")],
            [o.DataDir!, o.PluginsTxt!, o.Mo2!, o.Mo2Profile!, .. o.Plugins, .. o.MastersDirs]);
        o = new AppSession(new CliOptions(), Logger.Null, null!, null!).Options;
        Assert.Equal((null, null, null, 0), (o.DataDir, o.PluginsTxt, o.Mo2, o.Plugins.Count));
    }

    [AvaloniaFact]
    public async Task Short_paths_at_the_start_work_in_a_form_too()
    {
        using var s = new Shown();
        string Short(string path) => Path.GetRelativePath(Environment.CurrentDirectory, path);
        var patch = s.Order.PluginFile("SePatch.esm");
        var session = new AppSession(new CliOptions { DataDir = Short(s.Order.Data), Plugins = [Short(patch)] }, Logger.Null, s.Store, s.Settings);
        var w = new MainWindow(session);
        w.Show();
        try
        {
            await w.OpenAsync(MainWindow.InputFrom(session.Options));
            Click(ControlExtensions.FindControl<MenuItem>(w, "ToolsMenu")!.Items.OfType<MenuItem>().First(i => i.Name is null), MenuItem.ClickEvent);
            var tool = Assert.Single(w.ToolsOpen.Values);
            await tool.Asking;
            Pick(tool, "find");
            Assert.Equal([$"--data={s.Order.Data}", $"--plugin={patch}"], Filled(tool));
            Type(tool, "record", "gem");
            Assert.True(tool.Run.IsEnabled, tool.Line.Text);
            w.OpenSession!.OpenBeside(patch, patch); // it finds the plugin by its full path
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public void Programs_changed_in_another_window_stay()
    {
        using var s = new Shown();
        var other = Path.Combine(Path.GetTempPath(), "other", "sf-mod-build.exe");
        MainWindow Window()
        {
            var w = new MainWindow(new AppSession(new CliOptions { DataDir = s.Order.Data }, Logger.Null, s.Store, s.Store.Load()));
            w.Show();
            return w;
        }
        MainWindow first = Window(), second = Window();
        void Programs(MainWindow w) => Click(ControlExtensions.FindControl<MenuItem>(w, "AddTool")!, MenuItem.ClickEvent);
        first.ProgramPicker = _ => Task.FromResult<string?>(ToolListTests.Tool);
        Programs(first);
        Click(first.ProgramsOpen!.Add);
        first.Close(); // with the programs window still open
        Assert.Equal([ToolListTests.Tool], s.Store.Load().OtherTools);

        Programs(second); // it was started before, and shows what is there now
        Assert.Equal([ToolListTests.Tool], second.ProgramsOpen!.Tools.ItemsSource!.Cast<string>());
        Assert.Single(ControlExtensions.FindControl<MenuItem>(second, "ToolsMenu")!.Items.OfType<MenuItem>(), i => i.Name is null);
        second.ProgramsOpen.SfModCheck.Text = other;
        second.ProgramsOpen.Close();
        second.Close();
        Assert.Equal([other, ToolListTests.Tool], s.Store.Load().AllTools());
    }

    [AvaloniaFact]
    public void A_program_picked_after_the_programs_window_closed_is_not_taken()
    {
        using var s = new Shown();
        var picked = new TaskCompletionSource<string?>();
        s.W.ProgramPicker = _ => picked.Task;
        Click(s.Find<MenuItem>("AddTool"), MenuItem.ClickEvent);
        var p = s.W.ProgramsOpen!;
        Click(p.Add);
        Click(p.BrowseSfModCheck);
        p.Close(); // which saves the programs
        picked.SetResult(Path.Combine(Path.GetDirectoryName(ToolListTests.Tool)!, "ContentExplorer.Core.dll"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([ToolListTests.Tool], s.Settings.AllTools());
        Assert.Null(p.Wrong);
        Assert.Single(s.Entries);
    }

    [AvaloniaFact]
    public async Task A_mods_folder_goes_where_a_folder_is_taken()
    {
        using var mod = new Sandbox(); // deleted after the window has closed its plugin
        using var s = new Shown();
        var plugin = Path.Combine(mod.Dir, "SePatch.esm");
        File.Copy(s.Order.PluginFile("SePatch.esm"), plugin);
        await s.W.OpenModAsync(mod.Dir);
        var tool = await s.OpenTool("pack");
        Assert.Equal([$"mod={mod.Dir}"], Filled(tool));
        Pick(tool, "change");
        Assert.Equal([$"plugin={plugin}"], Filled(tool));
        Type(tool, "--out", Path.Combine(mod.Dir, "new", "New.esm"));
        Assert.Contains("is in the open mod's own folder, and nothing is written there.", tool.Line.Text);
    }

    [AvaloniaFact]
    public async Task A_mod_without_records_is_no_place_to_write_to_either()
    {
        using var mod = new Sandbox();
        using var s = new Shown();
        File.WriteAllText(Path.Combine(mod.Dir, "readme.txt"), "made-up");
        await s.W.OpenModAsync(mod.Dir);
        Assert.NotNull(s.W.OpenMod);
        Assert.Null(s.W.OpenSession);
        var tool = await s.OpenTool("find");
        Type(tool, "record", "gem");
        Type(tool, "--log", Path.Combine(mod.Dir, "find.log"));
        Assert.Contains("is in the open mod's own folder, and nothing is written there.", tool.Line.Text);
        Assert.False(tool.Run.IsEnabled);
    }

    [AvaloniaFact]
    public async Task The_form_makes_the_command_line_and_says_what_is_missing()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("change");
        // what it needs first, in its order, and the place it writes to with it; the rest under More options
        Assert.Equal(["plugin", "--out", "--how", "--set-text", "--check"], tool.Form!.Fields.Select(f => f.Of.Name));
        Assert.Equal(3, ((StackPanel)tool.Form.More!.Content!).Children.Count);
        Assert.False(tool.Copy.IsEnabled);
        var (patch, made) = (s.Order.PluginFile("SePatch.esm"), s.InOrderDir("it's new.esm"));
        Type(tool, "plugin", $" \"{patch}\""); // as Explorer copies it
        Assert.Equal("Say where it writes: --out is needed.", tool.Line.Text);
        Type(tool, "--out", s.Order.PluginFile("New.esm"));
        Assert.False(tool.Copy.IsEnabled); // the game's Data folder
        Assert.Contains("nothing is written there", tool.Line.Text);
        tool.Picker = (of, folder) => Task.FromResult<string?>(of.Output && !folder ? made : null);
        Click(Field(tool, "--out").GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "File..."));
        Assert.Equal(Line("change", patch, "--out", made), tool.Line.Text);

        Field(tool, "--how").Uses.Single().Choice!.SelectedIndex = 1;
        var texts = Field(tool, "--set-text");
        Type(tool, "--set-text", "First");
        Assert.Equal("--text is needed with each --set-text. If the tool's help allows an empty text, type the command under \"Run with arguments\".", tool.Line.Text);
        texts.Uses.Single().With.Single().Uses.Single().Boxes[0].Text = "One & two ";
        Click(texts.Another!);
        Click(texts.Another!); // left empty, so it isn't given
        var second = texts.Uses.ElementAt(1);
        second.With.Single().Uses.Single().Boxes[0].Text = "Three";
        Assert.Equal("--set-text has no value.", tool.Line.Text);
        second.Boxes[0].Text = "Second";
        var check = Field(tool, "--check").Uses.Single();
        check.With.Single().Uses.Single().Switch!.IsChecked = true;
        Assert.DoesNotContain("--strict", tool.Line.Text); // it belongs to a switch that is off
        check.Switch!.IsChecked = true;
        Assert.Equal(Line("change", patch, "--how", "soft", "--set-text", "First", "--text", "One & two ", "--set-text", "Second", "--text", "Three",
            "--check", "--strict", "--out", made), tool.Line.Text);
        Click(tool.Copy);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(tool.Line.Text, await tool.Clipboard!.TryGetTextAsync());

        Pick(tool, "cell");
        Assert.Equal("Give exactly one of these: cell, --ref, --near.", tool.Line.Text);
        var near = Field(tool, "--near").Uses.Single();
        near.Boxes[0].Text = "Se_World";
        Assert.Equal("--near: x has no value.", tool.Line.Text);
        near.Boxes[1].Text = "-5.5";
        Assert.Contains(Texts(Field(tool, "--max")), t => t!.Contains(" The least is 0.00001. "));
        Type(tool, "--max", " 7 ");
        Assert.Equal(Line("cell", "--near", "Se_World", "-5.5", "--max", "7", "--data", s.Order.Data), tool.Line.Text);

        Pick(tool, "pack");
        Type(tool, "mod", patch);
        Click(Field(tool, "mod").Another!);
        Type(tool, "mod", s.Order.Data);
        Type(tool, "--out", Directory.CreateDirectory(s.InOrderDir("out")).FullName);
        Assert.Equal(Line("pack", patch, s.Order.Data, "--out", s.InOrderDir("out")), tool.Line.Text);
    }

    [AvaloniaTheory]
    [InlineData("old", "it ended with exit code 2. See if there is a newer version of the tool.")]
    [InlineData("newer", "its command list has format version 2, and this app reads version 1. See if there is a newer version of SF Content Explorer.")]
    [InlineData("gone", "gone.exe doesn't exist. Check its path in Settings, Outside programs.")]
    public async Task A_tool_whose_list_cannot_be_read_says_why(string how, string expected)
    {
        using var newer = new Sandbox();
        var list = Path.Combine(newer.Dir, "newer.json");
        File.WriteAllText(list, List.Replace("\"formatVersion\": 1", "\"formatVersion\": 2"));
        using var s = how == "gone" ? new Shown(null, Path.Combine(newer.Dir, "gone.exe")) : new Shown(how == "newer" ? list : how);
        var tool = await s.OpenTool();
        Assert.EndsWith(expected, tool.Message);
        Assert.Null(tool.Form);
        Assert.False(tool.CommandsTab.IsVisible);
        Assert.Contains(Lines(s.LogFile), l => l.Contains("WARN"));
    }

    [AvaloniaFact]
    public async Task Closing_the_window_stops_a_tool_that_is_still_answering()
    {
        using var s = new Shown("wait");
        Click(s.Entries[0], MenuItem.ClickEvent);
        var tool = s.W.ToolsOpen.Values.Single();
        Assert.Equal("Asking PmtToolStandIn for its commands...", tool.Message);
        for (var i = 0; s.Starts.Length == 0 && i < 300; i++) await Task.Delay(50);
        tool.Close();
        var done = tool.Asking;
        Assert.Same(done, await Task.WhenAny(done, Task.Delay(TimeSpan.FromSeconds(20)))); // it would answer after a minute
        Assert.Empty(s.W.ToolsOpen);
    }

    [AvaloniaFact]
    public async Task Tools_are_added_found_and_removed_in_the_programs_window()
    {
        var gone = Path.Combine(Path.GetTempPath(), "gone.exe");
        using var s = new Shown(null, gone);
        Click(s.Find<MenuItem>("AddTool"), MenuItem.ClickEvent);
        var p = s.W.ProgramsOpen!;
        Assert.Contains("gone.exe doesn't exist.", p.Wrong);
        p.Tools.SelectedIndex = 0;
        Click(p.Remove);
        Assert.Empty(s.Settings.OtherTools);
        Assert.Null(p.Wrong);
        Assert.Empty(s.Entries);

        string? picked = null;
        s.W.ProgramPicker = _ => Task.FromResult(picked);
        Click(p.Add); // cancelled in the picker
        picked = s.InOrderDir("list.json");
        if (OperatingSystem.IsWindows())
        {
            Click(p.Add);
            Assert.Contains("Not added: ", p.Wrong);
            Assert.Contains("list.json isn't a program (.exe).", p.Wrong);
            picked = ToolListTests.WithWindow(s.Order.Dir);
            Click(p.Add);
            Assert.Contains("Windowed.exe opens a window of its own", p.Wrong);
        }
        Assert.Empty(s.Settings.AllTools());
        picked = ToolListTests.Tool;
        Click(p.Add);
        Assert.Null(p.Wrong);
        Click(p.Add);
        Assert.EndsWith("is in the list already.", p.Wrong);
        Assert.Equal([ToolListTests.Tool], s.Settings.OtherTools);
        Assert.Equal([ToolListTests.Tool], p.Tools.ItemsSource!.Cast<string>());
        Assert.Single(s.Entries);

        var ending = OperatingSystem.IsWindows() ? ".exe" : "";
        string check = s.InOrderDir("sf-mod-check" + ending), build = Path.Combine(Directory.CreateDirectory(s.InOrderDir("tools")).FullName, "sf-mod-build" + ending);
        foreach (var file in new[] { check, build }) File.WriteAllText(file, "");
        async Task<List<CheckBox>> Find()
        {
            s.W.FolderPicker = _ => Task.FromResult<string?>(s.Order.Dir);
            Click(p.Find);
            await p.Finding;
            return p.Found.Children.Cast<CheckBox>().Where(c => ((string)c.Tag!).StartsWith(s.Order.Dir, StringComparison.Ordinal)).ToList();
        }
        var found = await Find();
        Assert.Equal([check, build], found.Select(c => (string)c.Tag!));
        Assert.All(found, c => Assert.False(c.IsChecked));
        Assert.Single(s.Settings.AllTools()); // nothing is added by finding it
        found[0].IsChecked = true;
        Click(p.AddFound);
        Assert.Equal([check, ToolListTests.Tool], s.Settings.AllTools());
        Assert.Equal(check, p.SfModCheck.Text); // the first sf-mod-check is the one for cleaning
        Assert.False(p.Found.IsVisible);
        Assert.Equal([build], (await Find()).Select(c => (string)c.Tag!));
        Assert.Empty(s.Starts);
        p.Close();
        Assert.Equal([check, ToolListTests.Tool], s.Store.Load().AllTools());
    }

    /// <summary>Answers the questions of a tool window, and keeps them.</summary>
    static List<(string Text, bool Preview)> Answers(ToolWindow w, ToolAnswer answer)
    {
        var asked = new List<(string, bool)>();
        w.Asker = (text, preview) => { asked.Add((text, preview)); return Task.FromResult(answer); };
        return asked;
    }

    static async Task Run(ToolWindow w, Button? button = null)
    {
        Click(button ?? w.Run);
        await w.Running.WaitAsync(TimeSpan.FromSeconds(60));
        Dispatcher.UIThread.RunJobs();
    }

    static string[] Shows(ToolWindow w) => w.Output.ItemsSource!.Cast<string>().ToArray();
    /// <summary>The lines that are wholly in view.</summary>
    static string[] Seen(ToolWindow w)
    {
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return w.Output.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(i => (Line: (string)i.DataContext!, Top: i.TranslatePoint(default, w.Output)!.Value.Y, i.Bounds.Height))
            .Where(i => i.Height > 0 && i.Top >= -0.5 && i.Top + i.Height <= w.Output.Bounds.Height + 0.5).OrderBy(i => i.Top).Select(i => i.Line).ToArray();
    }

    static IEnumerable<string?> Texts(Control c) => c.GetSelfAndLogicalDescendants().OfType<TextBlock>().Select(t => t.Text);
    static Button MadeButton(ToolWindow w, string text) => w.Made.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == text);
    /// <summary>A file for the stand-in to print or to write.</summary>
    static string Put(string folder, string name, string text)
    {
        var file = Path.Combine(Directory.CreateDirectory(folder).FullName, name);
        File.WriteAllText(file, text);
        return file;
    }

    [AvaloniaFact]
    public async Task A_command_that_only_reads_runs_at_once()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("find");
        var asked = Answers(tool, ToolAnswer.Cancel);
        Type(tool, "record", "say \"hi\"");
        Assert.StartsWith("This can't be copied as one line: ", OperatingSystem.IsWindows() ? tool.Line.Text : "This can't be copied as one line: ");
        Assert.True(tool.Run.IsEnabled); // the run doesn't use that line
        await Run(tool);
        Assert.Empty(asked);
        Assert.Same(tool.ResultTab, tool.Tabs.SelectedItem);
        Assert.Equal(["\"find\"", "\"say \\u0022hi\\u0022\"", "\"--data\"", $"\"{s.Order.Data.Replace(@"\", @"\\")}\""], Shows(tool));
        Assert.Equal("PmtToolStandIn find ended with exit code 0 (ok). It was found.", tool.State.Text);
        Assert.False(tool.Stop.IsVisible);
        Assert.Equal(Shows(tool), Seen(tool)); // all of them, and nothing else
        Click(tool.CopyOutput);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(string.Join(Environment.NewLine, Shows(tool)), await tool.Clipboard!.TryGetTextAsync());

        // an option that writes makes it ask
        Type(tool, "--log", s.InOrderDir("find.log"));
        await Run(tool);
        Assert.Contains($"It writes here (--log):\n{s.InOrderDir("find.log")}", Assert.Single(asked).Text);
        Assert.Equal(2, s.Starts.Length); // the list, and the first run
        Type(tool, "record", "");
        Type(tool, "--log", "find.log");
        Assert.False(tool.Run.IsEnabled);
    }

    /// <summary>Another program can hold the clipboard for a while. A click that throws would end the whole app.</summary>
    [AvaloniaFact]
    public async Task A_copy_that_fails_says_so_and_can_be_tried_again()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("find");
        Type(tool, "record", "Gem");
        await Run(tool);
        var copier = tool.Copier;
        foreach (var (button, label, text) in new[] { (tool.Copy, "Copy", tool.Line.Text!), (tool.CopyOutput, "Copy these lines", string.Join(Environment.NewLine, Shows(tool))) })
        {
            tool.Copier = _ => throw new System.Runtime.InteropServices.COMException("OpenClipboard Failed");
            Click(button);
            await tool.Copying;
            Assert.Equal("Not copied. Try again", button.Content);
            tool.Copier = copier;
            Click(button);
            await tool.Copying;
            Assert.Equal(label, button.Content);
            Assert.Equal(text, await tool.Clipboard!.TryGetTextAsync());
        }
    }

    [AvaloniaFact]
    public async Task A_table_is_copied_with_its_tabs()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("find");
        Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", Put(s.Order.Dir, "table.txt", "FormKey\tName\n000801:A.esm\tGem"));
        await Run(tool);
        Click(tool.CopyOutput);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal($"FormKey\tName{Environment.NewLine}000801:A.esm\tGem", await tool.Clipboard!.TryGetTextAsync());
        double Width(string text)
        {
            var block = new TextBlock { Text = text };
            block.Measure(Size.Infinity);
            return block.DesiredSize.Width;
        }
        Assert.True(Width("a\tb") > Width("a b")); // and a tab is seen as a gap
    }

    /// <summary>Without its blank lines, a Markdown text that sf-mod-check's scenes prints reads as something else.</summary>
    [AvaloniaFact]
    public async Task Blank_lines_are_shown_and_copied()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("find");
        Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", Put(s.Order.Dir, "scenes.md", "| You say |\n\nAnna says:"));
        await Run(tool);
        Assert.Equal(["| You say |", "", "Anna says:"], Seen(tool));
        Click(tool.CopyOutput);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(string.Join(Environment.NewLine, "| You say |", "", "Anna says:"), await tool.Clipboard!.TryGetTextAsync());
        var heights = tool.Output.GetVisualDescendants().OfType<ListBoxItem>().Select(i => i.Bounds.Height).Distinct();
        Assert.True(Assert.Single(heights) > 0); // a blank line takes as much room as any other
    }

    [AvaloniaFact]
    public async Task A_command_that_writes_asks_first_and_cancel_runs_nothing()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("pack");
        var asked = Answers(tool, ToolAnswer.Cancel);
        string patch = s.Order.PluginFile("SePatch.esm"), folder = Directory.CreateDirectory(s.InOrderDir("out")).FullName;
        Type(tool, "mod", patch);
        Assert.False(tool.Run.IsEnabled);
        Type(tool, "--out", Path.Combine(folder, "..", "out"));
        await Run(tool);
        var (text, preview) = Assert.Single(asked);
        Assert.Contains(Line("pack", patch, "--out", folder), text);
        Assert.Contains($"It writes here (--out):\n{folder}", text);
        Assert.Contains("\"Preview first\" adds --dry", text);
        Assert.Contains("needs a new place", text);
        Assert.True(preview);
        Assert.Single(s.Starts); // only its list was asked for

        asked = Answers(tool, ToolAnswer.Preview);
        await Run(tool);
        Assert.Equal($"pack {patch} --out {folder} --dry", s.Starts[^1]);
        Assert.EndsWith(" This was only a preview (--dry).", tool.State.Text); // the exit code's meaning is about a real run
        Field(tool, "--dry").Uses.Single().Switch!.IsChecked = true;
        asked = Answers(tool, ToolAnswer.Run);
        await Run(tool);
        Assert.False(Assert.Single(asked).Preview); // it is one already
        Field(tool, "--dry").Uses.Single().Switch!.IsChecked = false;
        await Run(tool);
        Assert.DoesNotContain("preview", tool.State.Text);
        Assert.Equal(4, s.Starts.Length);

        Pick(tool, "try"); // its preview writes nothing, but a log is one more place
        asked = Answers(tool, ToolAnswer.Cancel);
        Type(tool, "--out", s.InOrderDir("tried.txt"));
        await Run(tool);
        Assert.EndsWith("It writes nothing.", Assert.Single(asked).Text);
        Type(tool, "--log", s.InOrderDir("tried.log"));
        await Run(tool);
        Assert.EndsWith("It can still write a report or a log to the same place, and then the run itself needs a new place.", asked[^1].Text);

        Pick(tool, "guess"); // it may write, and nobody says where
        asked = Answers(tool, ToolAnswer.Cancel);
        await Run(tool);
        Assert.Contains("doesn't say where this command writes", Assert.Single(asked).Text);
        Assert.Equal(4, s.Starts.Length);

        // a place that was filled while the question was open
        Pick(tool, "pack");
        Type(tool, "mod", patch);
        Type(tool, "--out", folder);
        tool.Asker = (_, _) => { Put(folder, "mine.txt", "mine"); return Task.FromResult(ToolAnswer.Run); };
        await Run(tool);
        Assert.StartsWith("PmtToolStandIn pack wasn't started. --out: ", tool.State.Text);
        Assert.Equal(4, s.Starts.Length);
        Assert.False(tool.Run.IsEnabled); // the form says why
        Assert.Contains("isn't empty", tool.Line.Text);
    }

    [AvaloniaFact]
    public async Task The_question_has_cancel_as_its_default()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("guess");
        async Task<ToolAnswer> Answer(bool preview, Action<AskWindow> how)
        {
            var answer = tool.Asker("Go on?", preview);
            Dispatcher.UIThread.RunJobs();
            var ask = tool.OwnedWindows.OfType<AskWindow>().Single();
            Assert.Equal(preview, ask.Other != null);
            how(ask);
            return await answer.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(ToolAnswer.Run, await Answer(true, a => Click(a.Yes)));
        Assert.Equal(ToolAnswer.Preview, await Answer(true, a => Click(a.Other!)));
        Assert.Equal(ToolAnswer.Cancel, await Answer(true, a => Click(a.No)));
        Assert.Equal(ToolAnswer.Cancel, await Answer(false, a => a.Close()));
        Assert.Equal(ToolAnswer.Cancel, await Answer(false, a => a.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null)));
    }

    [AvaloniaFact]
    public async Task Cancel_stops_a_run_and_says_what_it_left()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("find");
        Answers(tool, ToolAnswer.Run);
        var log = s.InOrderDir("half.log");
        Type(tool, "--log", log);
        Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", "wait");
        Click(tool.Run);
        for (var i = 0; !Shows(tool).Any(l => l.StartsWith("running ")) && i < 600; i++) await Task.Delay(50);
        Assert.Contains(Shows(tool), l => l.StartsWith("running ")); // while it runs
        Assert.Equal("Running PmtToolStandIn find...", tool.State.Text);
        Assert.True(tool.Stop.IsVisible);
        Assert.False(tool.Run.IsEnabled);
        Assert.False(tool.RunTyped.IsEnabled);
        Click(tool.Stop);
        await tool.Running.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal($"PmtToolStandIn find was stopped. The tool wrote {log}, and it may not be finished: check it or delete it.", tool.State.Text);
        Assert.False(tool.Stop.IsVisible);
        Assert.True(tool.RunTyped.IsEnabled);
        Assert.False(tool.Run.IsEnabled); // the log exists now
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_a_window_stops_the_run(bool main)
    {
        using var s = new Shown();
        var tool = await s.OpenTool("find");
        Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", "wait");
        Click(tool.Run);
        string? line = null;
        for (var i = 0; (line = Shows(tool).FirstOrDefault(l => l.StartsWith("running "))) == null && i < 600; i++) await Task.Delay(50);
        var programs = line!.Split(' ')[1..].Select(id => Process.GetProcessById(int.Parse(id))).ToList();
        tool.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); // one key doesn't end a run
        Assert.Single(s.W.ToolsOpen);
        if (main) s.W.Close();
        else tool.Close();
        foreach (var program in programs)
            using (program) Assert.True(program.WaitForExit(TimeSpan.FromSeconds(10)));
        await tool.Running.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [AvaloniaFact]
    public async Task Only_the_newest_lines_are_on_show_and_a_failure_says_what_its_code_means()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("find");
        Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", "flood");
        await Run(tool);
        var lines = Shows(tool);
        Assert.Equal((2_000, "RESULT: the end"), (lines.Length, lines[^1]));
        Assert.EndsWith("... (cut, 9,999 characters)", lines[0]);
        Assert.Equal(lines[^Seen(tool).Length..], Seen(tool)); // the end is in view
        Assert.Equal("Only the newest 2,000 lines are here. 104 came before them.", tool.OutputNote); // the 3 arguments too
        Assert.EndsWith("The output is longer than 20,000,000 characters, so only its start was kept.", tool.State.Text);

        Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", "code");
        await Run(tool);
        Assert.Contains(@"made-up reason \u001b[31m", Shows(tool));
        Assert.Equal("", tool.OutputNote);
        Assert.Equal("PmtToolStandIn find ended with exit code 7 (failed). The tool's list doesn't name this exit code, so the run counts as failed.", tool.State.Text);
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("old")]
    public async Task Typed_arguments_are_shown_split_and_always_ask(string? how)
    {
        using var s = new Shown(how);
        var tool = await s.OpenTool();
        Assert.Equal(how == null, tool.CommandsTab.IsVisible);
        Assert.Same(how == null ? tool.CommandsTab : tool.TypedTab, tool.Tabs.SelectedItem);
        tool.Tabs.SelectedItem = tool.TypedTab;
        Assert.Contains(Texts((Control)tool.TypedTab.Content!), t => t?.Contains("Write each path as a full path") == true);
        Assert.Equal("No arguments.", tool.TypedShown.Text);
        tool.Typed.Text = "check \"C:\\my mods";
        Assert.Contains("no second one", tool.TypedShown.Text);
        Assert.False(tool.RunTyped.IsEnabled);
        tool.Typed.Text = "check \"C:\\my mods\\a & b.esm\" \"\"";
        Assert.Equal("Argument 1: check\nArgument 2: C:\\my mods\\a & b.esm\nArgument 3: (empty)", tool.TypedShown.Text);
        var asked = Answers(tool, ToolAnswer.Cancel);
        await Run(tool, tool.RunTyped);
        Assert.Contains(tool.TypedShown.Text!, asked[0].Text);
        Assert.Contains("can't check where", asked[0].Text);
        Assert.False(asked[0].Preview);
        Assert.Single(s.Starts);

        asked = Answers(tool, ToolAnswer.Run);
        await Run(tool, tool.RunTyped);
        await Run(tool, tool.RunTyped);
        Assert.Equal(2, asked.Count);
        Assert.Equal(["\"check\"", "\"C:\\\\my mods\\\\a \\u0026 b.esm\"", "\"\""], Shows(tool));
        Assert.Equal("PmtToolStandIn ended with exit code 0 (ok). The tool reports no problem.", tool.State.Text);
    }

    [AvaloniaFact]
    public async Task A_listed_record_is_shown_in_the_main_window_if_it_is_open()
    {
        using var s = new Shown();
        var tool = await s.OpenTool("find");
        Field(tool, "--json").Uses.Single().Switch!.IsChecked = true;
        Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", Put(s.Order.Dir, "found.json", $$"""
            { "found": { "all": [ { "type": "MISC", "formKey": "{{s.Order.Misc}}", "editorId": "Se_\nMisc", "copies": 2, "more": [1] }, { "formKey": "000801:Gone.esm" }, { "formKey": "odd" } ] } }
            RESULT: 3 found
            """));
        await Run(tool);
        var records = tool.Records.ItemsSource!.Cast<ToolRecord>().ToList();
        Assert.Equal([$"{s.Order.Misc}   type: MISC, editorId: Se_\\nMisc, copies: 2", "000801:Gone.esm"], records.Select(r => r.Text));
        Assert.Equal("2 record(s). Click one to see it in the main window. 1 of the entries have no FormKey, so they aren't listed.", tool.RecordsNote);
        tool.GoTo(records[0]);
        Assert.Equal($"{s.Order.Misc} isn't in what is open in the main window.", tool.RecordsNote);
        await s.W.OpenAsync(new() { DataDir = s.Order.Data, PluginsTxt = s.Order.PluginsTxt });

        tool.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var line = tool.Records.GetVisualDescendants().OfType<ListBoxItem>().First();
        var at = line.TranslatePoint(new(20, line.Bounds.Height / 2), tool)!.Value;
        tool.MouseDown(at, MouseButton.Left);
        tool.MouseUp(at, MouseButton.Left);
        await s.W.Viewing;
        Assert.Contains("Se_Misc", s.Find<TextBlock>("RecordTitle").Text);
        Assert.Equal($"{s.Order.Misc} is in the main window.", tool.RecordsNote);
        tool.GoTo(records[1]);
        Assert.Equal("000801:Gone.esm isn't in what is open in the main window.", tool.RecordsNote);

        Field(tool, "--json").Uses.Single().Switch!.IsChecked = false; // then its output isn't the JSON
        await Run(tool);
        Assert.False(tool.Records.IsVisible);
        Assert.Equal("", tool.RecordsNote);
        Field(tool, "--json").Uses.Single().Switch!.IsChecked = true;
        Environment.SetEnvironmentVariable("PMT_STANDIN_PRINT", Put(s.Order.Dir, "odd.json", "{ \"found\": [] }"));
        await Run(tool);
        Assert.Equal("Its records can't be listed, because the output isn't what the tool's list says.", tool.RecordsNote);
    }

    [AvaloniaFact]
    public async Task A_new_plugin_opens_beside_the_original()
    {
        using var s = new Shown();
        var patch = s.Order.PluginFile("SePatch.esm");
        var made = Directory.CreateDirectory(s.InOrderDir("made")).FullName;
        File.Copy(patch, Path.Combine(made, "any.esm"));
        Environment.SetEnvironmentVariable("PMT_STANDIN_MADE", made);
        var tool = await s.OpenTool("change");
        Answers(tool, ToolAnswer.Run);
        async Task<string> Make(string name)
        {
            var file = Path.Combine(Directory.CreateDirectory(s.InOrderDir(Path.GetRandomFileName())).FullName, name);
            Type(tool, "plugin", patch);
            Type(tool, "--out", file);
            await Run(tool);
            Assert.Equal("PmtToolStandIn change ended with exit code 0 (ok). It was changed.", tool.State.Text);
            return file;
        }

        var other = await Make("Other.esm");
        Assert.Equal([other], Texts(tool.Made)); // its own records have other FormKeys
        Assert.Empty(tool.Made.GetLogicalDescendants().OfType<Button>());
        var file = await Make("SePatch.esm");
        async Task<string> Open()
        {
            Click(MadeButton(tool, "Open it beside the original"));
            await tool.Opening;
            return Texts(tool.Made).Single(t => t?.StartsWith(file) == true)!;
        }
        Assert.Equal($"{file}\n{patch} isn't open now. Open it first.", await Open());

        await s.W.OpenAsync(new() { DataDir = s.Order.Data, PluginsTxt = s.Order.PluginsTxt });
        s.W.Go(s.Order.Light); // SePatch.esm has a copy of it
        await s.W.Viewing;
        Assert.StartsWith($"{file}\nIt is open beside the original: ", await Open());
        await s.W.Viewing;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("SePatch.esm (new copy)", s.Find<RecordGrid>("Fields").GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

        // a file that is no plugin
        File.WriteAllText(Path.Combine(made, "any.esm"), "not a plugin");
        file = await Make("SePatch.esm");
        Assert.Contains("can't be shown beside SePatch.esm", await Open());

        Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", "code"); // a failed run made nothing to use
        Type(tool, "--out", Path.Combine(Directory.CreateDirectory(s.InOrderDir("failed")).FullName, "SePatch.esm"));
        await Run(tool);
        Assert.Empty(tool.Made.Children);
        Assert.Contains("it may not be finished", tool.State.Text);
    }

    [AvaloniaFact]
    public async Task Only_a_report_that_the_list_names_in_the_picked_folder_is_opened()
    {
        using var s = new Shown();
        var made = s.InOrderDir("made");
        foreach (var name in new[] { "My mod-report.html", "x-report.exe", "other.html", "New.esm" }) Put(made, name, "x");
        Put(made, "lost.json", """{ "lost": [ { "formKey": "000801:Gone.esm", "editorID": "Lost" } ] }""");
        Put(s.Order.Dir, "evil.html", "x"); // ../evil.html from the output folder
        Environment.SetEnvironmentVariable("PMT_STANDIN_MADE", made);
        var tool = await s.OpenTool("pack");
        Answers(tool, ToolAnswer.Run);
        var opened = new List<string>();
        var works = true;
        tool.Browser = file => { opened.Add(file); return Task.FromResult(works); };
        var folder = Directory.CreateDirectory(s.InOrderDir("out")).FullName;
        Type(tool, "mod", s.Order.Data);
        Type(tool, "--out", folder);
        Environment.SetEnvironmentVariable("PMT_STANDIN_RUN", null);
        await Run(tool);
        // no exit codes in this command's list, so the run counts as failed: the report is offered all the same, the rest isn't
        Assert.Contains("(failed)", tool.State.Text);
        var report = Path.Combine(folder, "My mod-report.html");
        Assert.Equal([report], Texts(tool.Made).Where(t => t?.StartsWith(folder) == true));
        Assert.Empty(opened); // nothing opens by itself
        Click(MadeButton(tool, "Open the report in your browser"));
        await tool.Opening;
        Assert.Equal([report], opened);
        works = false;
        Click(MadeButton(tool, "Open the report in your browser"));
        await tool.Opening;
        Assert.Contains($"{report}\n{report} can't be opened.", Texts(tool.Made));
    }

    [Fact]
    public void Results_come_from_the_places_that_the_list_names()
    {
        using var box = new Sandbox();
        var command = CommandList.Read(0, List).Commands.Single(c => c.Name == "pack");
        var folder = Directory.CreateDirectory(Path.Combine(box.Dir, "out")).FullName;
        Given[] given = [ToolListTests.Use(command, "mod", Path.Combine(box.Dir, "My.esm")), ToolListTests.Use(command, "--out", folder)];
        ToolResults Of(string? cut = null) => ToolResults.Of(command, given, new(new(0, "ok", ""), "", cut));
        Assert.Equal((null, null, 0, 0), Of() is var none ? (none.Records, none.Note, none.Plugins.Count, none.Reports.Count) : default);
        string esm = Put(folder, "New.esm", ""), json = Put(folder, "lost.json", """{ "lost": [ { "formKey": "000801:Gone.esm", "editorID": "Lost" } ] }""");
        Put(folder, "New.est", "");
        var some = Of("cut"); // the records are in the file, so a cut output doesn't matter
        Assert.Equal([esm], some.Plugins);
        Assert.Equal(new ToolRecord(FormKey.Factory("000801:Gone.esm"), "000801:Gone.esm   editorID: Lost"), Assert.Single(some.Records!));
        Assert.Equal(Path.Combine(box.Dir, "My.esm"), ToolResults.Original(command, given));
        Assert.Null(ToolResults.Original(command, [ToolListTests.Use(command, "mod", esm, json)]));

        var find = CommandList.Read(0, List).Commands.Single(c => c.Name == "find");
        var cut = ToolResults.Of(find, [ToolListTests.Use(find, "--json")], new(new(0, "ok", ""), "{ \"found\"", "cut"));
        Assert.Equal((null, "Its records can't be listed, because the output was cut."), (cut.Records, cut.Note));

        if (OperatingSystem.IsWindows()) return; // a link needs more rights there
        var elsewhere = Put(box.Dir, "elsewhere.html", "");
        File.CreateSymbolicLink(Path.Combine(folder, "a-report.html"), elsewhere);
        Assert.Empty(Of().Reports);
    }
}

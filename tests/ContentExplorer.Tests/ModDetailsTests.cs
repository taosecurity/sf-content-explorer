using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>The detail pane's facts for scripts and binaries, on made-up mods.</summary>
public sealed class ModDetailsTests
{
    /// <summary>A compiled script with one function that calls type.name once. The bytes are Starfield's PEX 3.12.</summary>
    private static byte[] Pex(string script, string parent, string type, string name, string function = "OnInit")
    {
        var strings = new List<string>();
        ushort Index(string s)
        {
            var at = strings.IndexOf(s);
            if (at < 0) { at = strings.Count; strings.Add(s); }
            return (ushort)at;
        }
        var body = new MemoryStream();
        var w = new BinaryWriter(body);
        void S(string s) => w.Write(Index(s));
        void Ident(string s) { w.Write((byte)1); S(s); }
        w.Write((byte)0);       // no debug info
        w.Write((ushort)0);     // user flags
        w.Write((ushort)1);     // objects
        S(script);
        var sizeAt = body.Position;
        w.Write(0u);
        S(parent); S(""); w.Write((byte)0); w.Write(0u); S("");
        for (int i = 0; i < 4; i++) w.Write((ushort)0);   // structs, variables, guards, properties
        w.Write((ushort)1); S(""); w.Write((ushort)1);    // the empty state, one function
        S(function); S("None"); S(""); w.Write(0u); w.Write((byte)0);
        w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)1);
        w.Write((byte)0x19);    // callstatic
        Ident(type); Ident(name); Ident("::nonevar");
        w.Write((byte)3); w.Write(0);
        var size = (uint)(body.Position - sizeAt - 4);
        body.Position = sizeAt;
        w.Write(size);

        var file = new MemoryStream();
        var f = new BinaryWriter(file);
        void Text(string s) { var bytes = Encoding.UTF8.GetBytes(s); f.Write((ushort)bytes.Length); f.Write(bytes); }
        f.Write(0xFA57C0DEu); f.Write((byte)3); f.Write((byte)12); f.Write((ushort)4); f.Write(0UL);
        Text(""); Text(""); Text("");
        f.Write((ushort)strings.Count);
        foreach (var s in strings) Text(s);
        f.Write(body.ToArray());
        return file.ToArray();
    }

    private static byte[] RealDll => File.ReadAllBytes(typeof(ModContents).Assembly.Location);

    private static FileExportTests.Setup Made() => new(
        ("FxMod - Main.ba2", FileExportTests.Ba2(("scripts\\packed.pex", Pex("Packed", "Quest", "Game", "GetPlayer")),
            ("sfse\\plugins\\packed.dll", [1]))),
        ("Scripts\\Loose.pex", Pex("Loose", "Act\u001bor", "Debug", "Tr\race")), ("Scripts\\Broken.pex", [6]),
        ("Scripts\\Again.pex", Pex("Again", "Quest", "Again", "StartTimer", "OnTimer")),
        ("SFSE\\Plugins\\fx.dll", RealDll), ("SFSE\\Plugins\\bad.dll", [7, 8]), ("readme.txt", [9]));

    private static ModFile FileAt(ModContents mod, string path) => mod.Files.Single(f => f.Path == path);

    [Fact]
    public void Scripts_and_binaries_have_triages_facts_with_the_mods_text_escaped()
    {
        using var made = Made();
        using var mod = made.Open();
        var triage = mod.Triage();
        IReadOnlyList<string> Lines(string path) => ModDetails.Lines(triage, FileAt(mod, path));

        var loose = Lines("scripts\\loose.pex");
        Assert.Contains("Script: Loose", loose);
        Assert.Contains("Parent: Act\\u001bor", loose);
        Assert.Contains("Calls: 1", loose);
        Assert.Contains("    Debug: Tr\\race", loose);
        Assert.DoesNotContain(loose, l => l.Any(char.IsControl));

        var packed = Lines("scripts\\packed.pex");
        Assert.Contains("Parent: Quest", packed);
        Assert.Contains("    Game: GetPlayer", packed);
        Assert.Contains("Logs with Debug.Trace: no", packed);
        Assert.Contains("Calls worth a look: none", packed);

        // a call that is worth a look, and under it triage's reason, which the call alone doesn't give
        var again = Lines("scripts\\again.pex");
        Assert.Contains(again, l => l.StartsWith("    LOOK  in OnTimer: Again.StartTimer", StringComparison.Ordinal));
        var reasons = triage.Findings.Where(f => f.On == FileAt(mod, "scripts\\again.pex")).ToList();
        Assert.Contains(reasons, f => f.Text.Contains("the event starts itself again", StringComparison.Ordinal));
        Assert.Equal(["Triage's findings on this file:", .. reasons.Select(f => $"    {(f.Look ? "LOOK" : "NOTE")}  {f.Text}")], again.TakeLast(reasons.Count + 1));

        var broken = Lines("scripts\\broken.pex");
        Assert.Equal("Triage couldn't read this script.", broken[0]);
        Assert.Contains(broken, l => l.StartsWith("    LOOK  can't be read as a compiled script", StringComparison.Ordinal));

        var dll = Lines("sfse\\plugins\\fx.dll");
        Assert.Contains(dll, l => l.StartsWith("Kind: DLL", StringComparison.Ordinal));
        Assert.Contains(dll, l => l.StartsWith("Machine: ", StringComparison.Ordinal));
        Assert.Contains(dll, l => l.StartsWith("Imports", StringComparison.Ordinal));
        Assert.Contains("Kind: not a readable PE file", Lines("sfse\\plugins\\bad.dll"));
    }

    [Fact]
    public void Which_files_have_no_facts_and_why()
    {
        var loose = new ModFile("scripts\\a.pex", null);
        Assert.Null(ModDetails.NoDetails(loose, ModSource.Folder));
        Assert.Null(ModDetails.NoDetails(new("a.pex", "a.ba2"), ModSource.Download));
        Assert.StartsWith("Details are made for", ModDetails.NoDetails(new("readme.txt", null), ModSource.Folder));
        Assert.StartsWith("Triage looks over a mod", ModDetails.NoDetails(loose, ModSource.Game));
        Assert.Contains("inside an archive", ModDetails.NoDetails(new("a.dll", "a.ba2"), ModSource.Folder));
        Assert.Equal("a.dll\nin a.ba2, 1 byte", ModDetails.Title(new("a.dll", "a.ba2") { Size = 1 }));
    }

    private sealed class Shown : IDisposable
    {
        public MainWindow W { get; }

        public Shown(string dir, string data, Logger? log = null)
        {
            log ??= Logger.Null;
            var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
            W = new(new AppSession(new CliOptions { DataDir = data }, log, store, store.Load()));
            W.Show();
        }

        public T Find<T>(string name) where T : Control => ControlExtensions.FindControl<T>(W, name)!;
        public ModTree Tree => (ModTree)Find<ListBox>("ModFiles").ItemsSource!;
        public string Status => Find<TextBlock>("FileStatus").Text ?? "";
        public Button Start => Find<Button>("TriageStart");
        public List<string> Facts => Find<ListBox>("FileFacts").ItemsSource?.Cast<string>().ToList() ?? [];

        public void Pick(string key, string path)
        {
            Tree.SetOpen(key, true);
            var at = Tree.Select((r, i) => (r, i)).First(x => x.r is ModLine l && l.Name == path).i;
            Find<ListBox>("ModFiles").SelectedIndex = at;
            Dispatcher.UIThread.RunJobs();
        }

        public void Run() => Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        public void Dispose() => W.Close();
    }

    [AvaloniaFact]
    public async Task Picking_a_file_shows_it_and_triage_runs_only_when_asked_for_and_is_kept()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        var runs = 0;
        var real = s.W.Triager;
        s.W.Triager = (mod, progress, cancel) =>
        {
            runs++;
            return real(mod, progress, cancel);
        };
        await s.W.OpenModAsync(made.Folder);
        s.Pick("scripts", "scripts\\loose.pex");

        Assert.Same(s.Find<TabItem>("FileTab"), s.Find<TabControl>("RightTabs").SelectedItem);
        Assert.StartsWith("scripts\\loose.pex\nloose, ", s.Find<TextBlock>("FileTitle").Text);
        Assert.StartsWith("Triage reads these facts.", s.Status);
        Assert.True(s.Start.IsVisible);
        Assert.Empty(s.Facts);
        Assert.Equal(0, runs);

        s.Run();
        Assert.False(s.Start.IsVisible);
        Assert.True(s.Find<DockPanel>("TriageBusy").IsVisible);
        await s.W.Triaging;
        Assert.Contains("Script: Loose", s.Facts);
        Assert.Contains(s.Facts, l => l.EndsWith("the options they name, except --data, are for sf-mod-check.", StringComparison.Ordinal));
        Assert.False(s.Find<DockPanel>("TriageBusy").IsVisible);
        Assert.False(s.Find<DockPanel>("TriageNotes").IsVisible);

        s.Pick("binaries", "sfse\\plugins\\fx.dll");
        Assert.Contains(s.Facts, l => l.StartsWith("Kind: DLL", StringComparison.Ordinal));
        s.Pick("loose", "readme.txt");
        Assert.StartsWith("Details are made for", s.Status);
        Assert.False(s.Start.IsVisible);
        Assert.Contains(s.Facts, l => l.StartsWith("Triage has no finding", StringComparison.Ordinal) || l.StartsWith("Triage's findings on this file", StringComparison.Ordinal));
        Assert.Equal(1, runs);

        // another mod: what was read goes with the one it was read from
        await s.W.OpenModAsync(made.Folder);
        s.Pick("scripts", "scripts\\loose.pex");
        Assert.True(s.Start.IsVisible);
        Assert.Empty(s.Facts);
    }

    /// <summary>PRIVACY.md names the folders the app writes in, and sf-mod-check's own cache is the user's.</summary>
    [AvaloniaFact]
    public async Task Triage_keeps_its_cache_in_the_apps_own_cache_folder()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Pick("scripts", "scripts\\loose.pex");
        made.Data("Starfield.esm", []); // without it triage compares nothing with the game
        s.Run();
        await s.W.Triaging;
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(made.Game.Dir, "cfg", "cache", "vanilla-index")));
        Assert.False(Directory.Exists(made.Game.Caches));
    }

    [AvaloniaFact]
    public async Task A_cancelled_or_incomplete_triage_says_so()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Pick("scripts", "scripts\\loose.pex");

        using var hold = new ManualResetEventSlim();
        s.W.Triager = (_, _, cancel) =>
        {
            hold.Wait(cancel);
            return new([], []);
        };
        s.Run();
        s.Find<Button>("TriageStop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await s.W.Triaging;
        Assert.Equal("Triage was cancelled, so there are no facts to show.", s.Status);
        Assert.True(s.Start.IsVisible);

        s.W.Triager = (_, _, _) => new([], ["Scripts: stopped early"]);
        s.Run();
        await s.W.Triaging;
        var incomplete = s.Find<TextBlock>("TriageIncomplete");
        Assert.True(incomplete.IsVisible);
        Assert.EndsWith("Scripts: stopped early", incomplete.Text);
        Assert.Equal(["Triage lists no facts for this file."], s.Facts);
    }

    /// <summary>Alt and a letter goes to one place: the menus along the top can be opened while the button shows.</summary>
    [AvaloniaFact]
    public void The_triage_button_has_a_letter_of_its_own()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        static char Letter(object? text) => char.ToUpperInvariant(((string)text!)[((string)text!).IndexOf('_') + 1]);
        var others = s.W.GetLogicalDescendants().OfType<Menu>().Single().Items.OfType<MenuItem>().Select(m => Letter(m.Header))
            .Concat(new[] { "ShowRecordsPane", "ShowFilesPane", "WinnersButton", "ExportFilesButton" }.Select(n => Letter(s.Find<ContentControl>(n).Content))).ToList();
        Assert.Equal(10, others.Distinct().Count());
        Assert.DoesNotContain(Letter(s.Start.Content), others);
    }

    [AvaloniaFact]
    public async Task The_log_names_a_work_folder_that_triage_left()
    {
        using var made = Made();
        var logFile = Path.Combine(made.Game.Dir, "log.txt");
        using (var log = new Logger(logFile, verbose: false, null))
        using (var s = new Shown(made.Game.Dir, made.Game.Data, log))
        {
            await s.W.OpenModAsync(made.Folder);
            s.Pick("loose", "readme.txt");
            s.W.Triager = (_, _, _) => new([], []) { LeftBehind = "made-up-folder" };
            s.Run();
            await s.W.Triaging;
        }
        Assert.Contains("The temp folder made-up-folder couldn't be deleted", File.ReadAllText(logFile));
    }

    [AvaloniaFact]
    public async Task A_cancelled_triage_still_says_so_when_another_file_is_picked()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Pick("scripts", "scripts\\loose.pex");
        using var hold = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        s.W.Triager = (_, _, _) => // a long section, which doesn't look at the cancel
        {
            started.Set();
            hold.Wait(TimeSpan.FromSeconds(30));
            return new([], []);
        };
        s.Run();
        Assert.Equal("Running triage...", s.Status);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30))); // a run that hasn't started ends at once
        s.Find<Button>("TriageStop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        s.Pick("loose", "readme.txt");
        Assert.StartsWith("Cancelling...", s.Status);
        hold.Set();
        await s.W.Triaging;
    }

    [AvaloniaFact]
    public async Task Closing_while_triage_runs_stops_it_and_still_deletes_the_temp_folder()
    {
        using var made = Made();
        var zip = Path.Combine(made.Game.Dir, "mod.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(made.Folder, zip);
        var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(zip);
        var unpacked = s.W.OpenSession!.PathOf(0);
        s.Pick("scripts", "scripts\\loose.pex");
        var real = s.W.Triager;
        using var started = new ManualResetEventSlim();
        var stopped = false;
        s.W.Triager = (mod, progress, cancel) =>
        {
            started.Set();
            cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            Thread.Sleep(200);   // still reading after the cancel
            stopped = File.Exists(unpacked);
            cancel.ThrowIfCancellationRequested();
            return real(mod, progress, cancel);
        };
        s.Run();
        started.Wait(TimeSpan.FromSeconds(30));
        s.W.Close();
        Assert.True(stopped, "the mod was closed while triage was still reading it");
        Assert.False(File.Exists(unpacked));
    }

    [AvaloniaFact]
    public async Task Closing_says_in_the_log_what_may_stay_when_triage_takes_too_long_to_stop()
    {
        using var made = Made();
        var logFile = Path.Combine(made.Game.Dir, "log.txt");
        Task closing;
        using (var log = new Logger(logFile, verbose: false, null))
        {
            var s = new Shown(made.Game.Dir, made.Game.Data, log);
            await s.W.OpenModAsync(made.Folder);
            s.Pick("scripts", "scripts\\loose.pex");
            using var hold = new ManualResetEventSlim();
            using var started = new ManualResetEventSlim();
            s.W.Triager = (_, _, _) =>
            {
                started.Set();
                hold.Wait(TimeSpan.FromSeconds(30));
                return new([], []);
            };
            s.W.ClosingWait = TimeSpan.FromMilliseconds(100);
            s.Run();
            Assert.True(started.Wait(TimeSpan.FromSeconds(30))); // a run that hasn't started ends at once
            s.W.Close();
            hold.Set();
            closing = s.W.Triaging;
            await closing;
        }
        Assert.Contains(Path.Combine(Path.GetTempPath(), "content-explorer-"), File.ReadAllText(logFile));
    }
}

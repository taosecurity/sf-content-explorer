using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuildKit;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Order = ContentExplorer.Tests.SessionTests.Order;

namespace ContentExplorer.Tests;

/// <summary>The links both ways and triage's findings by file, in Core and in the window, on a made-up mod.</summary>
public sealed class ModLinksTests
{
    /// <summary>A mod whose misc item names a script it has and a model it lacks.</summary>
    private sealed class Made : IDisposable
    {
        public readonly Order Game = new();
        public readonly FormKey Misc;
        public string Folder => Path.Combine(Game.Dir, "Mods", "Made Up Mod");

        public Made()
        {
            var plugin = Plugin.New("LkMod.esm", PluginStyle.Light, "test", "made-up plugin");
            var misc = plugin.MiscItems.AddNew("Lk_Misc");
            misc.VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { new ScriptEntry { Name = "LkCounter" } } };
            misc.Model = new Model { File = @"Lk\Gone.nif" };
            Misc = misc.FormKey;
            Game.Save(plugin);
            Directory.CreateDirectory(Path.Combine(Folder, "Scripts"));
            File.WriteAllBytes(Path.Combine(Folder, "Scripts", "LkCounter.pex"), [1]);
            File.WriteAllBytes(Path.Combine(Folder, "readme.txt"), [2]);
            File.Move(Game.PluginFile("LkMod.esm"), Path.Combine(Folder, "LkMod.esm"));
            File.WriteAllBytes(Path.Combine(Game.Data, "Starfield - Misc.ba2"), FileExportTests.Ba2(("scripts\\other.pex", [3])));
        }

        public ModContents Open() => ModContents.Open(Folder, new() { DataDir = Game.Data });
        public void Dispose() => Game.Dispose();
    }

    private sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    [Fact]
    public void A_records_files_say_what_is_missing_and_a_file_names_its_records()
    {
        using var made = new Made();
        using var mod = made.Open();

        var files = mod.FilesOf(made.Misc)!;
        Assert.Equal("Named by the copy in LkMod.esm:", files.From);
        var script = Assert.Single(files.Lines, l => l.Text.Contains(@"scripts\lkcounter.pex", StringComparison.Ordinal));
        Assert.StartsWith("found  script  ", script.Text);
        Assert.Equal(@"scripts\lkcounter.pex", script.File!.Path);
        var model = Assert.Single(files.Lines, l => l.Text.Contains("gone.nif", StringComparison.Ordinal));
        Assert.StartsWith("MISSING  model  ", model.Text);
        Assert.Null(model.File);

        var naming = Assert.Single(mod.NamingRecords(script.File));
        Assert.Equal(made.Misc, naming.Record);
        Assert.StartsWith("MISC  ", naming.Text);
        Assert.EndsWith("Lk_Misc  (script)", naming.Text);
        Assert.Empty(mod.NamingRecords(mod.Files.Single(f => f.Path == "readme.txt")));
        Assert.Null(mod.FilesOf(new FormKey(made.Misc.ModKey, 0xABCDEF)));
    }

    [Fact]
    public void Findings_go_to_their_files_and_the_rest_to_the_whole_mod()
    {
        ModFile a = new("a.txt", null), b = new("b.txt", null);
        var triage = new ModTriage([new(false, "Files", "a.txt", "one", a), new(true, "Files", "a.txt", "two", a),
            new(false, "Files", "b.txt", "three", b), new(true, "Files", @"meshes\", "four", null), new(false, "Plugins", "", "five", null),
            new(false, "Replaces vanilla", "a - main.ba2", "six", new("a - main.ba2", null)), new(false, "Files", "a - main.ba2:c.txt", "seven", new("c.txt", "a - main.ba2"))], []);

        var marks = ModFindings.Marks(triage);
        Assert.Equal(("LOOK", "NOTE", 4), (marks[a], marks[b], marks.Count));
        Assert.Equal(["Triage's findings on this file:", "    NOTE  one", "    LOOK  two"], ModFindings.On(triage, a));
        Assert.Equal(["Triage has no finding on this file."], ModFindings.On(triage, new("c.txt", null)));
        // an archive is a heading in the tree, so it can't be picked: its findings are in the list for the whole mod
        Assert.Equal(["Findings about a folder, an archive or the whole mod:", @"    LOOK  four  [meshes\]", "    NOTE  five", "    NOTE  six  [a - main.ba2]"], ModFindings.Elsewhere(triage));
        Assert.Empty(ModFindings.Elsewhere(new([], [])));
    }

    [AvaloniaFact]
    public async Task A_record_leads_to_its_files_and_a_file_back_to_the_record()
    {
        using var made = new Made();
        var store = new SettingsStore(new AppPaths(Path.Combine(made.Game.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var w = new MainWindow(new AppSession(new CliOptions { DataDir = made.Game.Data }, Logger.Null, store, store.Load()));
        w.Show();
        using var closed = new CloseAtEnd(w);
        T Find<T>(string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;
        var tabs = Find<TabControl>("RightTabs");
        await w.OpenModAsync(made.Folder);

        tabs.SelectedItem = Find<TabItem>("LinksTab");
        Assert.Equal("Pick a record to see which files it names.", Find<TextBlock>("NamedStatus").Text);
        w.Go(made.Misc);
        await w.FilesReading;
        Assert.Equal("Named by the copy in LkMod.esm:", Find<TextBlock>("NamedStatus").Text);
        var named = Find<ListBox>("NamedFiles");
        var script = named.ItemsSource!.Cast<NamedFileLine>().Single(l => l.File != null);

        var files = Find<ListBox>("ModFiles");
        var lines = (ModTree)files.ItemsSource!;
        lines.SetOpen("loose", true);
        foreach (var i in Enumerable.Range(0, lines.Count).Where(i => lines[i] is ModLine)) files.Selection.Select(i);
        Dispatcher.UIThread.RunJobs();
        var chosen = files.Selection.SelectedItems.ToList();
        Assert.Equal(2, chosen.OfType<ModLine>().Count());
        tabs.SelectedItem = Find<TabItem>("LinksTab");
        var clicks = 0;
        void Click(ListBox list, int line)
        {
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            var at = list.ContainerFromIndex(line)!;
            var point = at.TranslatePoint(new(30 + 20 * clicks++, 8), w)!.Value; // at the same place, two would be a double-click
            w.MouseDown(point, Avalonia.Input.MouseButton.Left);
            w.MouseUp(point, Avalonia.Input.MouseButton.Left);
        }
        // a line that opens nothing looks different, and a click on it says why
        var rows = named.ItemsSource!.Cast<NamedFileLine>().ToList();
        Click(named, rows.FindIndex(l => l.File == null));
        Assert.Same(Find<TabItem>("LinksTab"), tabs.SelectedItem);
        Assert.Equal("This line has no file to open in the opened mod: not in the mod, nor in the files the game loads with it", Find<TextBlock>("NamedWhy").Text);
        Assert.True(Find<TextBlock>("NamedWhy").IsVisible);
        Assert.Equal(rows.Select(l => l.File != null), Enumerable.Range(0, rows.Count).Select(i =>
            named.ContainerFromIndex(i)!.GetVisualDescendants().OfType<TextBlock>().First().TextDecorations is { Count: > 0 }));
        Click(named, rows.IndexOf(script));
        Assert.Same(Find<TabItem>("FileTab"), tabs.SelectedItem);
        Assert.False(Find<TextBlock>("NamedWhy").IsVisible);
        tabs.SelectedItem = Find<TabItem>("LinksTab");
        named.SelectedItem = script;
        named.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
        Dispatcher.UIThread.RunJobs();
        Assert.Same(Find<TabItem>("FileTab"), tabs.SelectedItem);
        Assert.StartsWith(@"scripts\lkcounter.pex", Find<TextBlock>("FileTitle").Text);
        Assert.Equal(chosen, files.Selection.SelectedItems); // they may be waiting for an export
        Assert.Equal("1 record uses this file. Click it to open it:", Find<TextBlock>("NamedByLine").Text);
        // the list has the tab to itself until triage has something to show
        var parts = Find<Grid>("FileParts");
        double Height(string name) { Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); return Find<ListBox>(name).Bounds.Height; }
        Assert.True(Height("NamingRecords") > parts.Bounds.Height - 60 && !Find<GridSplitter>("FileSplit").IsVisible);
        var naming = Find<ListBox>("NamingRecords");
        var line = Assert.Single(naming.ItemsSource!.Cast<NamingRecordLine>());

        naming.SelectedItem = line;
        naming.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
        Assert.Same(Find<TabItem>("RecordTab"), tabs.SelectedItem);

        // while triage reads the mod, a record's files wait for it without holding a thread, and another record ends the wait
        using (var hold = new ManualResetEventSlim())
        {
            w.Triager = (_, _, _) =>
            {
                hold.Wait(TimeSpan.FromSeconds(30));
                return new([], []);
            };
            Find<Button>("TriageStart").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            w.Go(new FormKey(made.Misc.ModKey, 0xABCDEF));
            tabs.SelectedItem = Find<TabItem>("LinksTab");
            var first = w.FilesReading;
            w.Go(made.Misc);
            await first.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("Waiting for triage to end...", Find<TextBlock>("NamedStatus").Text);
            Assert.NotSame(w.FilesReading, await Task.WhenAny(w.FilesReading, Task.Delay(500)));
            hold.Set();
            await w.FilesReading;
            Assert.Equal("Named by the copy in LkMod.esm:", Find<TextBlock>("NamedStatus").Text);
        }
        // with triage's facts too, both have half, and a bar to drag between them
        Click(named, rows.IndexOf(script));
        Assert.Equal(Height("FileFacts"), parts.Bounds.Height / 2, 4.0);
        Assert.True(Height("NamingRecords") > parts.Bounds.Height / 2 - 60 && Find<GridSplitter>("FileSplit").IsVisible);
        await w.OpenModAsync(made.Folder); // without triage's result

        // a finding marks its file in the tree and shows on the File tab
        var tree = (ModTree)Find<ListBox>("ModFiles").ItemsSource!;
        w.Triager = (mod, _, _) => new([new(true, "Files", "readme.txt", "made up", mod.Files.Single(f => f.Path == "readme.txt"))], []);
        tree.SetOpen("loose", true);
        var at = tree.Select((r, i) => (r, i)).First(x => x.r is ModLine l && l.Name == "readme.txt").i;
        Find<ListBox>("ModFiles").SelectedIndex = at;
        Dispatcher.UIThread.RunJobs();
        Find<Button>("TriageStart").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await w.Triaging;
        Assert.StartsWith("LOOK, ", ((ModLine)tree[at]).Detail);
        var given = Height("FileFacts");
        Assert.StartsWith("Named by: ", Find<TextBlock>("NamedByLine").Text); // no list to head, so it says why
        Assert.Equal(Find<Grid>("FileParts").Bounds.Height, given + Find<TextBlock>("NamedByLine").Bounds.Height + 4, 1.0); // 4: the line's margins
        Assert.Contains("    LOOK  made up", Find<ListBox>("FileFacts").ItemsSource!.Cast<string>());
        w.Close();
    }
}

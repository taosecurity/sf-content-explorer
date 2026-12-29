using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>The window's Export menu, on made-up plugins.</summary>
public sealed class ExportWindowTests
{
    private static MainWindow Window(string dir, string? data = null)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var window = new MainWindow(new AppSession(new CliOptions { DataDir = data }, Logger.Null, store, store.Load()));
        window.Show();
        return window;
    }

    private sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    private static T Find<T>(MainWindow w, string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;
    private static string Status(MainWindow w) => Find<TextBlock>(w, "ExportStatus").Text!;
    private static bool MenuOn(MainWindow w) => Find<MenuItem>(w, "ExportMenu").IsEnabled;
    private static ListBox Box(MainWindow w) => Find<ListBox>(w, "Records");
    private static RecordList List(MainWindow w) => (RecordList)Box(w).ItemsSource!;
    private static List<string> Problems(MainWindow w) => Find<ListBox>(w, "ExportProblems").ItemsSource?.Cast<string>().ToList() ?? [];

    private static async Task Open(MainWindow w, SessionTests.Order order)
    {
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        await w.Filtering;
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Filter(MainWindow w, string text)
    {
        Find<TextBox>(w, "FilterBox").Text = text;
        await w.Filtering;
        Dispatcher.UIThread.RunJobs();
    }

    private static int LineOf(MainWindow w, string editorId) => List(w).ToList().FindIndex(l => l is RecordLine r && r.EditorId == editorId);

    private static void Menu(MainWindow w, string item) => Find<MenuItem>(w, item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static async Task Export(MainWindow w, string item, string? file)
    {
        w.SavePicker = () => Task.FromResult(file);
        Menu(w, item);
        await w.Exporting;
        Dispatcher.UIThread.RunJobs();
    }

    private static List<string> Ids(string file) =>
        JsonNode.Parse(File.ReadAllText(file))!["matches"]!.AsArray().Select(m => (string)m!["editorId"]!).ToList();

    [AvaloniaFact]
    public async Task The_selected_records_are_written_and_the_view_follows_the_last_one_picked()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        Assert.False(MenuOn(w)); // nothing is open
        await Open(w, order);
        Assert.True(MenuOn(w));
        var file = Path.Combine(order.Dir, "picked.json");
        await Export(w, "ExportSelected", file);
        Assert.Equal("Nothing was exported. No record is selected in the list.", Status(w));

        await Filter(w, "Se_");
        Box(w).SelectedIndex = LineOf(w, "Se_Misc");
        await w.Viewing;
        await Export(w, "ExportSelected", file);
        Assert.Equal(["Se_Misc"], Ids(file));
        Assert.Equal($"Exported 1 record(s) to {file}", Status(w));

        Box(w).Selection.Select(LineOf(w, "Se_Quest"));
        await w.Viewing;
        Assert.Contains("Se_Quest", Find<TextBlock>(w, "RecordTitle").Text);
        Box(w).Selection.Select(0); // a heading is selected with them: no record of its own
        await Export(w, "ExportSelected", file);
        Assert.Equal(["Se_Misc", "Se_Quest"], Ids(file).Order());
        Assert.Equal("selected records", (string?)JsonNode.Parse(File.ReadAllText(file))!["query"]);

        // the dialog is cancelled: nothing changes
        var before = Status(w);
        await Export(w, "ExportSelected", null);
        Assert.Equal(before, Status(w));
        // also when a stop was asked for while it was open
        w.SavePicker = () =>
        {
            Find<Button>(w, "ExportStop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return Task.FromResult<string?>(null);
        };
        Menu(w, "ExportSelected");
        await w.Exporting;
        Assert.Equal(before, Status(w));
        Assert.True(MenuOn(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_click_on_a_heading_opens_it_and_keeps_the_picked_records()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        await Filter(w, "Se_");
        List(w).SetOpen("QUST", false);
        Dispatcher.UIThread.RunJobs();
        void Click(int line, KeyModifiers keys)
        {
            Box(w).ScrollIntoView(line);
            Dispatcher.UIThread.RunJobs();
            var at = Box(w).ContainerFromIndex(line)!;
            var point = at.TranslatePoint(new(20, at.Bounds.Height / 2), w)!.Value;
            var held = keys == KeyModifiers.Control ? RawInputModifiers.Control : RawInputModifiers.None;
            w.MouseDown(point, MouseButton.Left, held);
            w.MouseUp(point, MouseButton.Left, held);
            Dispatcher.UIThread.RunJobs();
        }
        List<string?> Picked() => Box(w).Selection.SelectedIndexes.Select(i => List(w)[i]).OfType<RecordLine>().Select(l => l.EditorId).Order().ToList();
        int Heading() => List(w).ToList().FindIndex(l => l is TypeHeader { Type: "QUST" });

        Click(LineOf(w, "Se_Misc"), KeyModifiers.None);
        Click(LineOf(w, "Se_LightRenamed"), KeyModifiers.Control);
        Assert.Equal(["Se_LightRenamed", "Se_Misc"], Picked());
        Click(Heading(), KeyModifiers.Control);
        Assert.True(LineOf(w, "Se_Quest") > 0);
        Assert.Equal(["Se_LightRenamed", "Se_Misc"], Picked());
        Click(LineOf(w, "Se_Quest"), KeyModifiers.Control);
        Assert.Equal(["Se_LightRenamed", "Se_Misc", "Se_Quest"], Picked());

        // a record under a closed heading can't stay selected, so the heading stays open and says why
        Click(Heading(), KeyModifiers.Control);
        Assert.Equal(["Se_LightRenamed", "Se_Misc", "Se_Quest"], Picked());
        Assert.StartsWith("QUST stays open", Status(w));
        Click(LineOf(w, "Se_Quest"), KeyModifiers.Control); // no longer picked
        Click(Heading(), KeyModifiers.Control);
        Assert.Equal(-1, LineOf(w, "Se_Quest"));
        Assert.Equal(["Se_LightRenamed", "Se_Misc"], Picked());

        Click(Heading(), KeyModifiers.None); // a plain click still takes the heading alone
        Assert.Empty(Picked());
        await w.Viewing;
    }

    [AvaloniaFact]
    public async Task An_export_never_writes_over_the_mod_list_of_a_Mod_Organizer_profile()
    {
        using var order = new SessionTests.Order();
        var mo2 = Path.Combine(order.Dir, "MO2");
        var profile = Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Default")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\nselected_profile=Default\n");
        var list = Path.Combine(profile, "modlist.txt");
        File.WriteAllText(list, "-Made-up mod\n");
        File.Copy(order.PluginsTxt, Path.Combine(profile, "plugins.txt"));
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await w.OpenAsync(new() { DataDir = order.Data, Mo2 = mo2 });
        await Export(w, "ExportAll", list);
        Assert.StartsWith("Nothing was exported.", Status(w));
        Assert.Contains("the Mod Organizer 2 profile's modlist.txt", Status(w));
        Assert.Equal("-Made-up mod\n", File.ReadAllText(list));
    }

    [AvaloniaFact]
    public async Task An_export_never_writes_over_a_file_of_the_open_mod()
    {
        using var made = new FileExportTests.Setup(("settings.json", [1]));
        var w = Window(made.Game.Dir, made.Game.Data);
        using var closed = new CloseAtEnd(w);
        await w.OpenModAsync(made.Folder);
        await w.Filtering;
        var own = Path.Combine(made.Folder, "settings.json");
        await Export(w, "ExportAll", own);
        Assert.StartsWith("Nothing was exported.", Status(w));
        Assert.Contains("is in the open mod's own folder", Status(w));
        Assert.Equal([1], File.ReadAllBytes(own));
        await Export(w, "ExportAll", Path.Combine(made.Out, "records.json"));
        Assert.StartsWith("Exported 1 record(s) to ", Status(w));
    }

    /// <summary>A made-up mod with three textures in textures\fx, one of them the game's, and one elsewhere.</summary>
    private static FileExportTests.Setup TextureMod()
    {
        static FileExportTests.Tex Of(string name, byte seed) => new(name, 8, 8, 1, 71, false, Enumerable.Repeat(seed, 32).ToArray());
        var made = new FileExportTests.Setup(("FxMod - Textures.ba2", FileExportTests.Textures("zlib",
            Of("textures\\fx\\a.dds", 1), Of("textures\\fx\\deep\\b.dds", 2), Of("textures\\fx\\game.dds", 3), Of("textures\\other\\c.dds", 4))));
        made.Data("Starfield - Textures01.ba2", FileExportTests.Textures("lz4", Of("textures\\fx\\game.dds", 3)));
        return made;
    }

    /// <summary>Opens the mod and its texture archive, clicks the first of these files in the tree, and the last with Shift.</summary>
    private static async Task SelectTextures(MainWindow w, FileExportTests.Setup made, string first, string last)
    {
        await w.OpenModAsync(made.Folder);
        var tree = (ModTree)Find<ListBox>(w, "ModFiles").ItemsSource!;
        tree.SetOpen("archives", true);
        tree.SetOpen(tree.OfType<ModHeading>().Single(h => h.Depth == 1).Key, true);
        Dispatcher.UIThread.RunJobs();
        void Click(string name, RawInputModifiers held)
        {
            var line = Find<ListBox>(w, "ModFiles").ContainerFromIndex(tree.IndexOf(tree.OfType<ModLine>().Single(l => l.Name == name)))!;
            var point = line.TranslatePoint(new(20, line.Bounds.Height / 2), w)!.Value;
            w.MouseDown(point, MouseButton.Left, held);
            w.MouseUp(point, MouseButton.Left, held);
            Dispatcher.UIThread.RunJobs();
        }
        Click(first, RawInputModifiers.None);
        if (last != first) Click(last, RawInputModifiers.Shift);
        w.FolderPicker = _ => Task.FromResult<string?>(made.Out);
    }

    private static void Press(MainWindow w, string button) => Find<Button>(w, button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task One_texture_of_a_mods_archive_is_exported()
    {
        using var made = TextureMod();
        var w = Window(made.Game.Dir, made.Game.Data);
        using var closed = new CloseAtEnd(w);
        await SelectTextures(w, made, "textures\\other\\c.dds", "textures\\other\\c.dds");
        Press(w, "ExportFilesButton");
        await w.Exporting;
        Assert.StartsWith("Exported 1 of 1 file(s) to ", Status(w));
        Assert.Empty(Problems(w));
        var file = File.ReadAllBytes(Path.Combine(made.Out, "FxMod - Textures.ba2", "textures", "other", "c.dds"));
        Assert.Equal("DDS "u8, file.AsSpan(0, 4));
        Assert.Equal(Enumerable.Repeat((byte)4, 32), file[148..]);
    }

    /// <summary>The tree lists an archive's files by path, so a folder's files are next to each other.</summary>
    [AvaloniaFact]
    public async Task A_folder_of_textures_is_exported_with_progress_and_the_reason_for_a_refused_one()
    {
        using var made = TextureMod();
        var w = Window(made.Game.Dir, made.Game.Data);
        using var closed = new CloseAtEnd(w);
        await SelectTextures(w, made, "textures\\fx\\a.dds", "textures\\fx\\game.dds");
        var said = new List<string?>();
        Find<TextBlock>(w, "ExportStatus").PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) said.Add((string?)e.NewValue); };
        Press(w, "ExportFilesButton");
        Assert.True(Find<ProgressBar>(w, "ExportBar").IsVisible);
        Assert.True(Find<Button>(w, "ExportStop").IsVisible);
        await w.Exporting;
        Assert.Equal("Exporting 3 file(s)...", said[0]);
        Assert.Contains("Comparing with the game's files: Starfield - Textures01.ba2...", said);
        Assert.Contains("Exporting files: textures\\fx\\deep\\b.dds...", said);
        Assert.StartsWith("Exported 2 of 3 file(s) to ", Status(w));
        Assert.StartsWith("fxmod - textures.ba2:textures\\fx\\game.dds: it is the game's own file: it holds the same picture as the copy in Starfield - Textures01.ba2", Assert.Single(Problems(w)));
        Assert.False(Find<ProgressBar>(w, "ExportBar").IsVisible);
        Assert.Equal([Path.Combine("fx", "a.dds"), Path.Combine("fx", "deep", "b.dds")], Directory.EnumerateFiles(made.Out, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Path.Combine(made.Out, "FxMod - Textures.ba2", "textures"), f)).Order(StringComparer.Ordinal));
    }

    [AvaloniaFact]
    public async Task Cancel_stops_an_export_of_textures()
    {
        using var made = TextureMod();
        var w = Window(made.Game.Dir, made.Game.Data);
        using var closed = new CloseAtEnd(w);
        await SelectTextures(w, made, "textures\\fx\\a.dds", "textures\\fx\\game.dds");
        Press(w, "ExportFilesButton");
        Press(w, "ExportStop");
        Assert.Equal("Cancelling...", Status(w));
        await w.Exporting;
        Assert.Equal("The export was cancelled. No file was written.", Status(w));
        Assert.Empty(Directory.EnumerateFileSystemEntries(made.Out));
    }

    [AvaloniaFact]
    public async Task Opening_a_heading_keeps_the_record_in_view()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        await Filter(w, "Se_");
        Box(w).SelectedIndex = LineOf(w, "Se_Misc");
        var other = ((RecordLine)List(w)[LineOf(w, "Se_LightRenamed")]).Row;
        w.Go(w.OpenSession!.Index[other].FormKey); // as a link does: the list still has the first one selected
        await w.Viewing;
        var title = ControlExtensions.FindControl<TextBlock>(w, "RecordTitle")!;
        var shown = title.Text;
        Assert.Contains("Se_LightRenamed", shown);
        List(w).SetOpen("QUST", false);
        Dispatcher.UIThread.RunJobs();
        await w.Viewing;
        Assert.Equal(shown, title.Text);
    }

    [AvaloniaFact]
    public async Task Select_all_is_refused_in_a_list_that_is_too_long_for_it()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        await Filter(w, "Se_");
        var lines = List(w).Count;
        var most = MainWindow.MostSelected;
        int SelectAll()
        {
            Box(w).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.A, KeyModifiers = KeyModifiers.Control, Source = Box(w) });
            return Box(w).Selection.SelectedIndexes.Count;
        }
        try
        {
            MainWindow.MostSelected = lines - 1;
            Assert.Equal(0, SelectAll());
            Assert.StartsWith("The list is too long to select all of it", Status(w));
            Assert.Contains("All listed records", Status(w));
            MainWindow.MostSelected = lines;
            Assert.Equal(lines, SelectAll());
        }
        finally { MainWindow.MostSelected = most; }
    }

    [AvaloniaFact]
    public async Task All_listed_records_are_written_under_closed_headings_too_and_the_ending_picks_the_format()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        var file = Path.Combine(order.Dir, "all.csv");
        await Export(w, "ExportAll", file); // every heading is closed
        var total = w.OpenSession!.Index.Count;
        Assert.Equal(total + 1, File.ReadAllLines(file).Length);

        await Filter(w, "Se_*Renamed");
        foreach (var type in List(w).OfType<TypeHeader>().Select(h => h.Type).ToList()) List(w).SetOpen(type, false);
        var json = Path.Combine(order.Dir, "found.JSON");
        await Export(w, "ExportAll", json);
        Assert.Equal(2, Ids(json).Count);
        Assert.Equal("Se_*Renamed", (string?)JsonNode.Parse(File.ReadAllText(json))!["query"]);

        var text = Path.Combine(order.Dir, "found.txt");
        await Export(w, "ExportAll", text);
        Assert.Contains("export: Se_*Renamed in ", File.ReadLines(text).First());

        await Filter(w, "");
        await Export(w, "ExportAll", text);
        Assert.Contains("export: all listed records in ", File.ReadLines(text).First());

        Find<ComboBox>(w, "KindBox").SelectedIndex = 2; // a switch narrows the list too
        await w.Filtering;
        await Export(w, "ExportAll", text);
        Assert.Contains("export: all records (overrides only) in ", File.ReadLines(text).First());
        await Filter(w, "Se_*Renamed");
        await Export(w, "ExportAll", text);
        Assert.Contains("export: Se_*Renamed (overrides only) in ", File.ReadLines(text).First());
        Find<ComboBox>(w, "KindBox").SelectedIndex = 0;

        await Filter(w, "NoSuchThing");
        await Export(w, "ExportAll", text);
        Assert.Equal("Nothing was exported. The list has no record.", Status(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_refused_file_is_said_with_control_characters_shown_and_nothing_is_written()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        var plugin = order.PluginFile("SeBase.esm");
        var was = File.ReadAllBytes(plugin);
        await Export(w, "ExportAll", plugin);
        Assert.StartsWith("Nothing was exported. Export writes a text file, not a .esm file", Status(w));
        Assert.Equal(was, File.ReadAllBytes(plugin));
        await Export(w, "ExportAll", order.PluginsTxt);
        Assert.StartsWith("Nothing was exported.", Status(w));

        await Export(w, "ExportAll", Path.Combine(order.Data, "x\u202Ey.txt"));
        Assert.Contains("x\\u202ey.txt is in the folder used as the game's Data folder", Status(w));
        Assert.DoesNotContain('\u202E', Status(w));

        // a file that is written is named the same way
        await Export(w, "ExportAll", Path.Combine(order.Dir, "x\u202Ey.txt"));
        Assert.Contains(" record(s) to ", Status(w));
        Assert.EndsWith("x\\u202ey.txt", Status(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_record_that_cannot_be_read_is_listed_with_the_result()
    {
        using var order = new SessionTests.Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        await Filter(w, "type:MISC");
        var file = Path.Combine(order.Dir, "out.txt");
        await Export(w, "ExportAll", file);
        Assert.StartsWith($"Exported 2 of 3 record(s) to {file}. Not everything is in the file: 1 problem(s)", Status(w));
        Assert.StartsWith("SePatch.esm: MISC", Assert.Single(Problems(w)));
        w.Close();
    }

    /// <summary>A write that waits to be let go, after it has made the half-written file as ToFile does.</summary>
    private static (Task Reached, ManualResetEventSlim Release) Hold(MainWindow w)
    {
        var release = new ManualResetEventSlim();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exporter = w.Exporter;
        w.Exporter = (session, rows, format, query, file, progress, cancel) =>
            exporter(session, new Held(rows, () => { reached.TrySetResult(); release.Wait(TimeSpan.FromSeconds(30)); }), format, query, file, progress, cancel);
        return (reached.Task, release);
    }

    /// <summary>Rows that wait when the first is read.</summary>
    private sealed class Held(IReadOnlyList<int> rows, Action first) : IReadOnlyList<int>
    {
        public int this[int index] => rows[index];
        public int Count => rows.Count;
        public IEnumerator<int> GetEnumerator()
        {
            first();
            foreach (var row in rows) yield return row;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [AvaloniaFact]
    public async Task Cancel_another_load_order_and_closing_stop_an_export_and_leave_the_old_file()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);
        var file = Path.Combine(order.Dir, "stopped.txt");
        File.WriteAllText(file, "old");
        var exporter = w.Exporter;

        async Task<ManualResetEventSlim> Start()
        {
            w.Exporter = exporter;
            var (reached, release) = Hold(w);
            w.SavePicker = () => Task.FromResult<string?>(file);
            Menu(w, "ExportAll");
            await reached.WaitAsync(TimeSpan.FromSeconds(30)); // fails, not hangs, when no write starts
            Assert.False(MenuOn(w)); // one export at a time
            Assert.True(Find<Button>(w, "ExportStop").IsVisible);
            return release;
        }
        async Task End(ManualResetEventSlim release)
        {
            release.Set();
            await w.Exporting;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("old", File.ReadAllText(file));
            Assert.Single(Directory.EnumerateFiles(order.Dir, "stopped*"));
        }

        var held = await Start();
        Find<Button>(w, "ExportStop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await End(held);
        Assert.Equal("The export was cancelled. No file was written.", Status(w));
        Assert.True(MenuOn(w));
        Assert.False(Find<Button>(w, "ExportStop").IsVisible);

        held = await Start();
        await Open(w, order);
        await End(held);
        Assert.Equal("The export was stopped because another load order was opened. No file was written.", Status(w));
        Assert.True(MenuOn(w));

        held = await Start();
        _ = Task.Run(async () => { await Task.Delay(200); held.Set(); }); // closing waits for the write to end
        w.Close();
        Assert.Single(Directory.EnumerateFiles(order.Dir, "stopped*")); // at once: the half-written file is gone
        await End(held);
    }
}

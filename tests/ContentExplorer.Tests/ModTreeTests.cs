using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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

namespace ContentExplorer.Tests;

/// <summary>The Mod view's tree, on made-up mods.</summary>
public sealed class ModTreeTests
{
    private sealed class Shown : IDisposable
    {
        public MainWindow W { get; }

        public Shown(string dir, string? data, Logger? log = null)
        {
            var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
            W = new(new AppSession(new CliOptions { DataDir = data }, log ?? Logger.Null, store, store.Load()));
            W.Show();
        }

        public T Find<T>(string name) where T : Control => ControlExtensions.FindControl<T>(W, name)!;
        public ListBox Files => Find<ListBox>("ModFiles");
        public ModTree Tree => (ModTree)Files.ItemsSource!;
        public List<string> Lines => Tree.Select(r => r is ModHeading h ? h.Text : $"{((ModLine)r).Text} | {((ModLine)r).Detail}").ToList();
        public string Status => $"{Find<TextBlock>("OpenName").Text}: {Find<TextBlock>("OpenCount").Text}";

        public string Message => Find<StackPanel>("Messages").IsVisible ? Find<TextBlock>("MessageText").Text! : "";

        /// <summary>The problems of what is open, which a click on Show in the status bar lists.</summary>
        public string Problems
        {
            get
            {
                Assert.True(Find<DockPanel>("ProblemBar").IsVisible);
                Assert.False(Find<StackPanel>("Messages").IsVisible);
                Find<Button>("ShowProblems").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return Find<TextBlock>("MessageText").Text!;
            }
        }

        public void Draw()
        {
            Dispatcher.UIThread.RunJobs();
            W.UpdateLayout();
        }

        /// <summary>Selects the heading that starts with this label and presses the key on it.</summary>
        public void Press(string label, Key key)
        {
            var at = Tree.Select((r, i) => (r, i)).First(x => x.r is ModHeading h && h.Label.StartsWith(label, StringComparison.Ordinal)).i;
            Files.SelectedIndex = at;
            Files.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            Draw();
        }

        /// <summary>The text of each line the tree has made, top to bottom.</summary>
        public List<string> OnScreen => Files.GetRealizedContainers().Where(c => c.IsVisible).OrderBy(c => c.Bounds.Y)
            .Select(c => string.Join("|", c.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text))).ToList();

        public void Dispose() => W.Close();
    }

    private static FileExportTests.Setup Made() => new(
        ("FxMod - Main.ba2", FileExportTests.Ba2(("Meshes\\Fx\\Part.nif", [1, 2, 3]), ("scripts\\packed.pex", [4, 5]))),
        ("Scripts\\Loose.pex", [6]), ("SFSE\\Plugins\\fx.dll", [7, 8]), ("readme.txt", [9]));

    /// <summary>With a load order open, the File tab names no list that isn't there.</summary>
    [AvaloniaFact]
    public async Task The_File_tab_names_the_Mod_files_list_as_the_one_here_only_when_it_is()
    {
        using var made = Made();
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        const string None = "This tab shows one file of a mod. Open a mod or the game's own files from the File menu, then pick a file in the Mod files list.";
        string? Says() => s.Find<TextBlock>("FileStatus").Text;
        Assert.Equal(None, Says());
        await s.Open(order.Misc);
        Assert.Equal(None, Says());
        Assert.False(s.Find<Control>("LeftSwitch").IsVisible);
        await s.W.OpenModAsync(made.Folder);
        Assert.Equal("Pick a file in the Mod files list to see it here.", Says());
        Assert.True(s.Find<Control>("LeftSwitch").IsVisible);
        await s.Open();
        Assert.Equal(None, Says());
    }

    [AvaloniaFact]
    public async Task A_mods_folder_opens_as_a_tree_with_its_records()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Draw();

        Assert.True(s.Files.IsVisible);
        Assert.False(s.Find<Grid>("LeftPane").IsVisible);
        Assert.Equal(["▸ Plugins  (1)", "▸ Archives  (1)", "▸ Loose files  (3)", "▸ Scripts  (2)", "▸ Binaries  (1)"], s.Lines);
        Assert.Equal("Made Up Mod: 7 files, 1 archive, 1 record with the masters", s.Status);
        Assert.Equal("▸ Plugins  (1)", s.OnScreen[0]);

        s.Press("Plugins", Key.Enter);
        s.Press("Scripts", Key.Right);
        s.Press("Binaries", Key.Enter);
        s.Press("Loose files", Key.Enter);
        s.Press("Archives", Key.Enter);
        s.Press("fxmod - main.ba2", Key.Enter);
        var size = new FileInfo(Path.Combine(made.Folder, "FxMod.esm")).Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(
        [
            "▾ Plugins  (1)", $"    fxmod.esm | {size} bytes",
            "▾ Archives  (1)", "    ▾ fxmod - main.ba2  (2), loaded by FxMod.esm",
            "        meshes\\fx\\part.nif | stored, 3 bytes", "        scripts\\packed.pex | stored, 2 bytes",
            "▾ Loose files  (3)", "    readme.txt | 1 byte", "    scripts\\loose.pex | 1 byte", "    sfse\\plugins\\fx.dll | 2 bytes",
            "▾ Scripts  (2)", "    scripts\\loose.pex | loose, 1 byte", "    scripts\\packed.pex | in fxmod - main.ba2, stored, 2 bytes",
            "▾ Binaries  (1)", "    sfse\\plugins\\fx.dll | loose, 2 bytes",
        ], s.Lines);
        var tree = s.Tree;
        for (int i = 0; i < tree.Count; i++) Assert.Equal(i, tree.IndexOf(tree[i]));

        // Left closes; the archive's own heading goes with Archives, and comes back as it was
        var file = tree[4];
        s.Press("Archives", Key.Left);
        Assert.Equal(-1, tree.IndexOf(file));
        Assert.Equal(-1, tree.SetOpen("a0", false));
        s.Press("Archives", Key.Right);
        Assert.Equal(4, tree.IndexOf(file));

        // the records are in the record list, as for any load order
        s.Find<RadioButton>("ShowRecordsPane").IsChecked = true;
        s.Draw();
        Assert.True(s.Find<Grid>("LeftPane").IsVisible);
        Assert.False(s.Files.IsVisible);
        Assert.Equal(1, ((RecordList)s.Find<ListBox>("Records").ItemsSource!).Records);
    }

    [AvaloniaFact]
    public async Task A_download_is_unpacked_and_its_temp_folder_goes_when_something_else_opens()
    {
        using var made = Made();
        using var order = new SessionTests.Order();
        var zip = Path.Combine(made.Game.Dir, "Made Up Mod.zip");
        ZipFile.CreateFromDirectory(made.Folder, zip);
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(zip);
        Assert.Equal("Made Up Mod.zip: 7 files, 1 archive, 1 record with the masters", s.Status);
        var unpacked = s.W.OpenSession!.PathOf(0);
        Assert.True(File.Exists(unpacked));

        await s.W.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        s.Draw();
        Assert.False(File.Exists(unpacked));
        Assert.Null(s.W.OpenMod);
        Assert.False(s.Find<StackPanel>("LeftSwitch").IsVisible);
        Assert.True(s.Find<Grid>("LeftPane").IsVisible);
        Assert.Null(s.Files.ItemsSource);
    }

    [AvaloniaFact]
    public async Task A_temp_folder_that_stays_is_told_beside_the_problems_of_what_was_opened()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere an open file can be deleted
        using var made = Made();
        using var order = new SessionTests.Order();
        order.Activate("SeBase.esm", "SeGone.esm");
        var zip = Path.Combine(made.Game.Dir, "mod.zip");
        ZipFile.CreateFromDirectory(made.Folder, zip);
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(zip);
        var temp = s.W.OpenSession!.TempDir!;
        using (new FileStream(Directory.EnumerateFiles(temp, "readme.txt", SearchOption.AllDirectories).Single(), FileMode.Open, FileAccess.Read, FileShare.Read))
            await s.W.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        Assert.StartsWith("2 problems. ", s.Problems);
        var lines = s.Find<ListBox>("ProblemList").ItemsSource!.Cast<string>().ToList();
        Assert.Contains("SeGone.esm: listed but not found", lines[0]);
        Assert.StartsWith($"The temp folder {temp} of what was open before couldn't be deleted", lines[1]);
        Directory.Delete(temp, true);
    }

    /// <summary>Someone who opened a mod has to find its records.</summary>
    [AvaloniaFact]
    public async Task A_plugin_in_the_file_list_leads_to_its_records()
    {
        using var order = new SessionTests.Order();
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        Assert.StartsWith("To see records, click Records above the list on the left.", s.Find<NoteLine>("RecordStatus").Text);
        var show = s.Find<Button>("ShowPluginRecords");
        void PickFile(string name)
        {
            s.Files.SelectedIndex = s.Tree.Select((r, i) => (r, i)).First(x => x.r is ModLine l && l.Name == name).i;
            s.Draw();
        }
        s.Press("Loose files", Key.Enter);
        PickFile("readme.txt");
        Assert.False(show.IsVisible);
        s.Press("Loose files", Key.Enter);
        s.Press("Plugins", Key.Enter);
        PickFile("fxmod.esm");
        Assert.True(show.IsVisible);

        // a filter from before would hide them
        s.Find<TextBox>("FilterBox").Text = "nothing has this";
        s.Find<ComboBox>("KindBox").SelectedIndex = 2;
        await s.W.Filtering;
        show.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await s.W.Filtering;
        s.Draw();
        Assert.True(s.Find<Grid>("LeftPane").IsVisible);
        Assert.Equal(("", 0, true), (s.Find<TextBox>("FilterBox").Text, s.Find<ComboBox>("KindBox").SelectedIndex, s.Find<CheckBox>("SelectedOnly").IsChecked));
        var plugin = s.Find<ListBox>("PluginList").SelectedIndex;
        Assert.Equal("FxMod.esm", s.W.OpenSession!.Plugins[plugin]);
        Assert.Equal("1 found", s.Find<TextBlock>("FilterCount").Text);
        Assert.Single(((RecordList)s.Find<ListBox>("Records").ItemsSource!).OfType<RecordLine>());
        Assert.Same(s.Find<TabItem>("RecordTab"), s.Find<TabControl>("RightTabs").SelectedItem);
        Assert.Equal("Pick a record to see its fields.", s.Find<NoteLine>("RecordStatus").Text);

        // another load order has none of its plugins selected, so the switch would leave an empty list
        await s.W.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        await s.W.Filtering;
        Assert.False(s.Find<CheckBox>("SelectedOnly").IsChecked);
        Assert.False(s.Find<TextBlock>("FilterStatus").IsVisible);
        Assert.NotEmpty((RecordList)s.Find<ListBox>("Records").ItemsSource!);
    }

    [AvaloniaFact]
    public async Task A_long_archive_name_leaves_room_for_the_name_of_the_file()
    {
        using var made = new FileExportTests.Setup(("FxMod - " + new string('m', 120) + ".ba2", FileExportTests.Ba2(("scripts\\packed.pex", [4, 5]))));
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Press("Scripts", Key.Right);
        var line = s.Files.GetRealizedContainers().Single(c => c.DataContext is ModLine);
        var (name, detail) = line.GetVisualDescendants().OfType<TextBlock>().ToList() is [var a, var b, ..] ? (a, b) : default;
        Assert.True(name!.Bounds.Width > s.Files.Bounds.Width / 2 && detail!.Bounds.Right <= s.Files.Bounds.Width, $"{name.Bounds} {detail!.Bounds}");
        s.Press("Plugins", Key.Right); // a short detail takes no more than it needs
        var plugin = s.Files.GetRealizedContainers().First(c => c.DataContext is ModLine l && l.Name.EndsWith(".esm")).GetVisualDescendants().OfType<TextBlock>().ToList();
        Assert.True(plugin[0].Bounds.Width > s.Files.Bounds.Width * 0.65, $"{plugin[0].Bounds} {plugin[1].Bounds}");
    }

    /// <summary>As with a Mod Organizer 2 folder that names a game outside Steam's usual folder.</summary>
    [AvaloniaFact]
    public async Task A_mod_and_its_winners_use_the_Data_folder_of_what_is_open()
    {
        using var made = Made();
        using var game = new ModContentsTests.Game();
        var data = game.Order.Data;
        var bare = Directory.CreateDirectory(Path.Combine(made.Game.Dir, "Bare")).FullName; // a mod without a plugin
        File.WriteAllBytes(Path.Combine(bare, "readme.txt"), [1]);
        using var s = new Shown(made.Game.Dir, null);
        await s.W.OpenAsync(new() { DataDir = made.Game.Data, PluginsTxt = made.Game.PluginsTxt });
        Assert.Null(s.W.ForWinners(new()).DataDir); // the game isn't in that folder
        await s.W.OpenAsync(new() { DataDir = data, Plugins = [game.Order.PluginFile("ShatteredSpace.esm")] });
        foreach (var next in new[] { made.Folder, bare, made.Folder })
        {
            await s.W.OpenModAsync(next);
            Assert.Equal(data, s.W.ForWinners(new() { PluginsTxt = made.Game.PluginsTxt }).DataDir);
        }
        Assert.Equal(data, s.W.OpenSession!.DataDir);
        Assert.Null(s.W.ForWinners(new() { Mo2 = made.Game.Dir }).DataDir); // that folder names its game itself
    }

    [AvaloniaFact]
    public async Task Closing_the_window_deletes_a_downloads_temp_folder()
    {
        using var made = Made();
        var zip = Path.Combine(made.Game.Dir, "mod.zip");
        ZipFile.CreateFromDirectory(made.Folder, zip);
        var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(zip);
        var unpacked = s.W.OpenSession!.PathOf(0);
        s.W.Close();
        Assert.False(File.Exists(unpacked));
    }

    /// <summary>The window is closed while a download is unpacked, and another program holds one of its files.</summary>
    [AvaloniaFact]
    public void Closing_while_a_download_is_unpacked_logs_a_temp_folder_that_stays()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere an open file can be deleted
        using var box = new Sandbox();
        var download = Path.Combine(box.Dir, "mod.zip");
        var first = Guid.NewGuid().ToString("N") + ".txt";
        using (var zip = ZipFile.Open(download, ZipArchiveMode.Create))
        {
            zip.CreateEntry(first);
            for (int i = 0; i < 5000; i++) zip.CreateEntry($"{i}.txt");
        }
        var logFile = Path.Combine(box.Dir, "log.txt");
        string left;
        using (var log = new Logger(logFile, verbose: false, null))
        {
            var s = new Shown(box.Dir, box.Dir, log);
            var opening = s.W.OpenModAsync(download);
            string? file = null;
            Assert.True(SpinWait.SpinUntil(() => (file = Directory.EnumerateDirectories(Path.GetTempPath(), "content-explorer-*")
                .Select(d => Path.Combine(d, "mod", first)).FirstOrDefault(File.Exists)) != null, TimeSpan.FromSeconds(30)));
            left = Path.GetFullPath(Path.Combine(file!, "..", ".."));
            using (new FileStream(file!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) s.W.Close();
            Assert.False(opening.IsCompleted); // its own message comes too late for a program that ends here
        }
        Assert.True(Directory.Exists(left));
        Directory.Delete(left, true);
        Assert.Contains($"The temp folder {left} couldn't be deleted", File.ReadAllText(logFile));
    }

    /// <summary>A patch for a mod that isn't installed: its files are listed, with the reason why there are no records.</summary>
    [AvaloniaFact]
    public async Task A_mod_whose_master_is_not_there_opens_with_its_files()
    {
        using var made = Made();
        var master = Plugin.New("FxBase.esm", PluginStyle.Full, "test", "made-up master");
        var item = master.MiscItems.AddNew("Fx_Base").FormKey;
        made.Game.Save(master);
        var patch = Plugin.New("FxMod.esm", PluginStyle.Light, "test", "made-up patch");
        patch.MiscItems.Add(new Mutagen.Bethesda.Starfield.MiscItem(item, Mutagen.Bethesda.Starfield.StarfieldRelease.Starfield));
        made.Game.Save(patch);
        File.Move(made.Game.PluginFile("FxMod.esm"), Path.Combine(made.Folder, "FxMod.esm"), overwrite: true);
        File.Delete(made.Game.PluginFile("FxBase.esm"));
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Draw();
        Assert.Null(s.W.OpenSession);
        Assert.NotNull(s.W.OpenMod);
        Assert.StartsWith("Made Up Mod: 7 files, 1 archive, 0 records", s.Status);
        Assert.Equal("1 problem.", s.Problems);
        Assert.StartsWith("No records are shown: ", Assert.Single(s.Find<ListBox>("ProblemList").ItemsSource!.Cast<string>()));
    }

    [AvaloniaFact]
    public async Task A_mod_without_a_plugin_has_files_and_no_records()
    {
        using var made = Made();
        using var order = new SessionTests.Order();
        var folder = Directory.CreateDirectory(Path.Combine(made.Game.Dir, "Textures Only", "Textures")).Parent!.FullName;
        File.WriteAllBytes(Path.Combine(folder, "Textures", "a.dds"), [1]);
        File.WriteAllBytes(Path.Combine(folder, "Broken - Main.ba2"), [1, 2]);
        using var s = new Shown(made.Game.Dir, order.Data);
        await s.W.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        await s.W.OpenModAsync(folder);
        s.Draw();

        Assert.Null(s.W.OpenSession); // the load order is gone, with its records
        Assert.Null(s.Find<ListBox>("Records").ItemsSource);
        Assert.Null(s.Find<ListBox>("PluginList").ItemsSource);
        Assert.False(s.Find<MenuItem>("ExportMenu").IsEnabled);
        Assert.Equal("Textures Only: 2 files, 1 archive, 0 records with the masters", s.Status);
        s.Press("Archives", Key.Enter);
        s.Press("broken - main.ba2", Key.Enter);
        Assert.Contains("    ▾ broken - main.ba2  (no files listed), nothing in the mod loads it", s.Lines);
        Assert.Equal("1 problem.", s.Problems);
        Assert.Contains("broken - main.ba2 can't be read", Assert.Single(s.Find<ListBox>("ProblemList").ItemsSource!.Cast<string>()));
    }

    [AvaloniaFact]
    public async Task A_cancel_or_a_failure_leaves_what_was_open()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        var mod = s.W.OpenMod;

        await s.W.OpenModAsync(Path.Combine(made.Game.Dir, "no such.zip"));
        Assert.StartsWith("Can't open: ", s.Message);
        Assert.EndsWith("no such.zip: no such file or folder. You can also pick another way in the File menu.", s.Message);
        Assert.Same(mod, s.W.OpenMod);

        var opening = s.W.OpenModAsync(made.Folder);
        s.W.CancelOpen();
        await opening;
        Assert.Equal("Opening was cancelled.", s.Message);
        Assert.Same(mod, s.W.OpenMod);
        Assert.NotNull(s.Files.ItemsSource);
    }

    /// <summary>A .7z with two small text files.</summary>
    private const string SevenZip = "N3q8ryccAAMUqlvlcAAAAAAAAAAhAAAAAAAAAEKCkqoAMJic//////AAAAAAAIEzB64PzpwGxQkqrtViZNtPpJt61ji0bH7xunia3bYSp1nTQMZS/68jGKiYX4fPG09iAAbgJFhGGy1QfpZXmfhQJXuPFWKQcqnv/xnkiEMgEY9/7kX9TPP858Fv//+WnQAAFwYMAQlkAAcLAQABIwMBAQVdAACAAAyAkgoBVgKigAAA";

    [Theory]
    [InlineData("zip")]
    [InlineData("7z")]
    public void A_cancel_stops_unpacking_before_the_next_file(string kind)
    {
        using var box = new Sandbox();
        var download = Path.Combine(box.Dir, "mod." + kind);
        if (kind == "7z") File.WriteAllBytes(download, Convert.FromBase64String(SevenZip));
        else
        {
            using var zip = ZipFile.Open(download, ZipArchiveMode.Create);
            zip.CreateEntry("readme.txt");
            zip.CreateEntry("../bad.txt"); // refused when unpacking gets this far
        }
        using var cancel = new CancellationTokenSource();
        var unpacking = new SessionTests.Watch(p => { if (p.Phase == "Unpacking") cancel.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => ModContents.Open(download, new() { DataDir = box.Dir }, unpacking, cancel.Token));
    }

    [Fact]
    public void An_ASI_plugin_is_a_binary()
    {
        var file = new ModFile("loader.asi", null);
        var tree = new ModTree([file], [], false);
        Assert.Contains("Binaries  (1)", tree.OfType<ModHeading>().Select(h => h.Label));
        Assert.Null(ModDetails.NoDetails(file, ModSource.Folder));
    }

    [AvaloniaFact]
    public async Task Ctrl_click_on_a_heading_keeps_the_selected_files()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Tree.SetOpen("scripts", true);
        s.Draw();
        void Click(Func<ModRow, bool> which, KeyModifiers keys = KeyModifiers.None)
        {
            var line = s.Tree.ToList().FindIndex(r => which(r));
            s.Files.ScrollIntoView(line);
            s.Draw();
            var at = s.Files.ContainerFromIndex(line)!;
            var point = at.TranslatePoint(new(20, at.Bounds.Height / 2), s.W)!.Value;
            var held = keys == KeyModifiers.Control ? RawInputModifiers.Control : RawInputModifiers.None;
            s.W.MouseDown(point, MouseButton.Left, held);
            s.W.MouseUp(point, MouseButton.Left, held);
            s.Draw();
        }
        Func<ModRow, bool> Heading(string label) => r => r is ModHeading h && h.Label.StartsWith(label, StringComparison.Ordinal);
        Func<ModRow, bool> Line(string name) => r => r is ModLine l && l.Name == name;
        List<string> Picked() => s.Files.Selection.SelectedIndexes.Select(i => s.Tree[i]).OfType<ModLine>().Select(l => l.Name).Order(StringComparer.Ordinal).ToList();

        Click(Line("scripts\\loose.pex"));
        Click(Heading("Archives"), KeyModifiers.Control);
        Click(Heading("fxmod - main.ba2"), KeyModifiers.Control);
        Assert.Equal(["scripts\\loose.pex"], Picked());
        Click(Line("meshes\\fx\\part.nif"), KeyModifiers.Control);
        Assert.Equal(["meshes\\fx\\part.nif", "scripts\\loose.pex"], Picked());

        // a file under a closed heading can't stay selected, so the heading stays open and says why
        foreach (var heading in (string[])["fxmod - main.ba2", "Archives"])
        {
            s.Find<StackPanel>("ExportPanel").IsVisible = false;
            Click(Heading(heading), KeyModifiers.Control);
            Assert.Equal(["meshes\\fx\\part.nif", "scripts\\loose.pex"], Picked());
            Assert.True(s.Find<StackPanel>("ExportPanel").IsVisible);
            Assert.Contains("stays open, because files under it are selected", s.Find<TextBlock>("ExportStatus").Text);
        }
        Click(Heading("Archives")); // a plain click still takes the heading alone
        Assert.Empty(Picked());
    }

    /// <summary>Seen in the user's test on 2026-12-28: after triage, Plugins and Scripts were highlighted beside the script.</summary>
    [AvaloniaFact]
    public async Task Headings_clicked_earlier_are_not_selected_again_when_triage_ends()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Draw();
        void Click(Func<ModRow, bool> which)
        {
            var at = s.Files.ContainerFromIndex(s.Tree.ToList().FindIndex(r => which(r)))!;
            var point = at.TranslatePoint(new(20, at.Bounds.Height / 2), s.W)!.Value;
            s.W.MouseDown(point, MouseButton.Left);
            s.W.MouseUp(point, MouseButton.Left);
            s.Draw();
        }
        Click(r => r is ModHeading { Key: "plugins" });
        Assert.Equal("▾ Plugins  (1)", s.OnScreen[0]);
        Click(r => r is ModHeading { Key: "scripts" });
        Click(r => r is ModLine { Name: "scripts\\packed.pex" });
        string[] Selected() => [.. s.Files.Selection.SelectedItems.Select(r => r is ModHeading h ? h.Label : ((ModLine)r!).Name)];
        Assert.Equal(["scripts\\packed.pex"], Selected());

        s.W.Triager = (_, _, _) => new([], []);
        s.Find<Button>("TriageStart").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await s.W.Triaging;
        s.Draw();
        Assert.Equal(["scripts\\packed.pex"], Selected());
        Assert.Single(s.Files.GetRealizedContainers().OfType<ListBoxItem>(), i => i.IsSelected);
    }

    /// <summary>As in the record list: after a look at a record, a click on the file that is still selected goes back to it.</summary>
    [AvaloniaFact]
    public async Task A_click_on_the_selected_file_brings_it_back()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Tree.SetOpen("loose", true);
        s.Draw();
        void Click(string name, int x, RawInputModifiers held = RawInputModifiers.None) // at another x, so that two aren't a double click
        {
            var at = s.Files.ContainerFromIndex(s.Tree.ToList().FindIndex(r => r is ModLine l && l.Name == name))!;
            var point = at.TranslatePoint(new(x, at.Bounds.Height / 2), s.W)!.Value;
            s.W.MouseDown(point, MouseButton.Left, held);
            s.W.MouseUp(point, MouseButton.Left, held);
            s.Draw();
        }
        var tabs = s.Find<TabControl>("RightTabs");
        Click("readme.txt", 20);
        Assert.Same(s.Find<TabItem>("FileTab"), tabs.SelectedItem);
        s.W.Go(s.W.OpenSession!.Index[0].FormKey);
        await s.W.Viewing;
        Assert.Same(s.Find<TabItem>("RecordTab"), tabs.SelectedItem);
        Click("readme.txt", 60);
        Assert.Same(s.Find<TabItem>("FileTab"), tabs.SelectedItem);
        Assert.StartsWith("readme.txt", s.Find<TextBlock>("FileTitle").Text);

        // a Ctrl+click that takes the file out of the selection doesn't go to it
        tabs.SelectedItem = s.Find<TabItem>("RecordTab");
        Click("readme.txt", 20, RawInputModifiers.Control);
        Assert.Empty(s.Files.SelectedItems!);
        Assert.Same(s.Find<TabItem>("RecordTab"), tabs.SelectedItem);
    }

    [AvaloniaFact]
    public async Task Select_all_is_refused_in_a_tree_that_is_too_long_for_it()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Draw();
        var most = MainWindow.MostSelected;
        int SelectAll()
        {
            s.Files.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.A, KeyModifiers = KeyModifiers.Control, Source = s.Files });
            return s.Files.Selection.SelectedIndexes.Count;
        }
        try
        {
            MainWindow.MostSelected = s.Tree.Count - 1;
            Assert.Equal(0, SelectAll());
            Assert.StartsWith("The list is too long to select all of it", s.Find<TextBlock>("ExportStatus").Text);
            MainWindow.MostSelected = s.Tree.Count;
            Assert.Equal(s.Tree.Count, SelectAll());
        }
        finally { MainWindow.MostSelected = most; }
    }

    [AvaloniaFact]
    public async Task Only_a_pick_brings_the_File_tab_to_the_front()
    {
        using var made = Made();
        using var s = new Shown(made.Game.Dir, made.Game.Data);
        await s.W.OpenModAsync(made.Folder);
        s.Tree.SetOpen("loose", true);
        s.Draw();
        s.Files.SelectedIndex = s.Tree.ToList().FindIndex(r => r is ModLine { Name: "readme.txt" });
        s.Draw();
        var tabs = s.Find<TabControl>("RightTabs");
        Assert.Same(s.Find<TabItem>("FileTab"), tabs.SelectedItem);

        // reading a record while triage ends, winners arrive, or a heading opens
        var record = tabs.SelectedItem = s.Find<TabItem>("RecordTab");
        foreach (var refresh in (Action[])[() => s.Tree.Mark(new Dictionary<ModFile, string>()), () => s.Tree.ShowWinners(new Dictionary<ModFile, FileWinner>()), () => s.Tree.SetOpen("plugins", true)])
        {
            refresh();
            s.Draw();
            Assert.Same(record, tabs.SelectedItem);
        }
        Assert.Equal("readme.txt", Assert.IsType<ModLine>(s.Files.SelectedItem).Name);

        // a record that is picked, or gone back to, comes to the front, also the one already in view
        var key = s.W.OpenSession!.Index[0].FormKey;
        s.W.Go(key);
        tabs.SelectedItem = s.Find<TabItem>("FileTab");
        s.W.Go(key);
        Assert.Same(record, tabs.SelectedItem);
        await s.W.Viewing;
    }

    [AvaloniaFact]
    public async Task Listing_the_games_files_keeps_the_load_orders_problems_in_view()
    {
        using var made = new ModContentsTests.Game();
        File.WriteAllLines(made.Order.PluginsTxt, ["*ShatteredSpace.esm", "*SeGone.esm"]);
        using var s = new Shown(made.Order.Dir, made.Order.Data);
        await s.W.OpenAsync(new() { DataDir = made.Order.Data, PluginsTxt = made.Order.PluginsTxt });
        await s.W.OpenGameAsync();
        Assert.Equal(ModSource.Game, s.W.OpenMod!.Source);
        Assert.StartsWith("1 problem.", s.Problems);
        Assert.Contains("SeGone.esm: listed but not found", Assert.Single(s.Find<ListBox>("ProblemList").ItemsSource!.Cast<string>()));
    }

    [AvaloniaFact]
    public async Task The_games_files_are_listed_only_when_asked_for_and_keep_the_load_order()
    {
        using var made = new ModContentsTests.Game();
        using var order = new SessionTests.Order();
        using var s = new Shown(made.Order.Dir, made.Order.Data);
        await s.W.OpenGameAsync();
        Assert.StartsWith("Open your load order from the File menu first", s.Message);

        await s.W.OpenAsync(new() { DataDir = made.Order.Data, Plugins = [made.Order.PluginFile("ShatteredSpace.esm")] });
        var session = s.W.OpenSession!;
        Assert.Null(s.Files.ItemsSource);
        s.Find<MenuItem>("OpenGameFiles").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await s.W.OpeningMod;
        s.Draw();
        Assert.Same(session, s.W.OpenSession);
        Assert.Equal(ModSource.Game, s.W.OpenMod!.Source);
        s.Press("Archives", Key.Enter);
        Assert.Contains(s.Lines, l => l.StartsWith("    ▸ starfield - misc.ba2  (2), loaded by ", StringComparison.Ordinal));
        Assert.Contains(s.Lines, l => l.StartsWith("▸ Scripts  (1)", StringComparison.Ordinal));
        s.Find<RadioButton>("ShowRecordsPane").IsChecked = true;
        Assert.NotNull(s.Find<ListBox>("Records").ItemsSource);

        await s.W.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        Assert.Null(s.W.OpenMod);
        Assert.False(s.Find<StackPanel>("LeftSwitch").IsVisible);
    }

    [AvaloniaFact]
    public void A_million_files_make_only_the_visible_lines()
    {
        using var box = new Sandbox();
        using var s = new Shown(box.Dir, box.Dir);
        var files = Enumerable.Range(0, 1_000_000).Select(i => new ModFile($"meshes\\{i:D7}.nif", "a.ba2")).Prepend(new ModFile("a.ba2", null)).ToList();
        var tree = new ModTree(files, [new ModArchive("a.ba2", null)], false);
        s.Files.ItemsSource = tree;
        s.Files.IsVisible = true;
        s.Find<Grid>("LeftPane").IsVisible = false;
        tree.SetOpen("archives", true);
        tree.SetOpen("a0", true);
        s.Draw();
        Assert.Equal(1_000_006, tree.Count);

        s.Files.ScrollIntoView(tree.Count - 1);
        s.Files.ScrollIntoView(500_000);
        s.Draw();
        Assert.Contains(s.OnScreen, l => l.Contains("meshes\\0499997.nif", StringComparison.Ordinal));
        Assert.InRange(s.Files.GetRealizedContainers().Count(), 1, 100);
    }
}

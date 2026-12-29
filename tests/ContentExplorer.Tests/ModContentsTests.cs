using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BuildKit;
using ContentExplorer.Core;
using ContentExplorer.Coverage;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Order = ContentExplorer.Tests.SessionTests.Order;

namespace ContentExplorer.Tests;

/// <summary>A mod's files joined to its records, on a made-up mod whose master is in a made-up Data folder.</summary>
public class ModContentsTests
{
    /// <summary>MdMod.esm, a light plugin over MdBase.esm: a misc item with a script and a model, a static with the same
    /// model and an animation graph component, an idle with an animation graph and file, a weapon with a model the mod lacks, a cell without file names
    /// that holds a reference with a script, and a partial form of the master's misc item, which leaves out
    /// the model the master gives it.</summary>
    sealed class Mod : IDisposable
    {
        public readonly Order Game = new();
        public readonly FormKey Misc, Static, Idle, Weapon, Cell, Ref, MastersMisc;
        public readonly byte[] Plugin;
        public string Zip => Path.Combine(Game.Dir, "made up mod.zip");

        static VirtualMachineAdapter Script(string name) => new() { Scripts = { new ScriptEntry { Name = name } } };

        public Mod()
        {
            var b = BuildKit.Plugin.New("MdBase.esm", PluginStyle.Full, "test", "made-up master");
            var mastersMisc = b.MiscItems.AddNew("Md_MastersMisc");
            mastersMisc.Model = new Model { File = @"Md\Part.nif" };
            MastersMisc = mastersMisc.FormKey;
            Game.Save(b);

            var m = BuildKit.Plugin.New("MdMod.esm", PluginStyle.Light, "test", "made-up mod");
            var misc = m.MiscItems.AddNew("Md_Misc");
            misc.VirtualMachineAdapter = Script("Md:Counter");
            misc.Model = new Model { File = @"Md\Part.nif" };
            var part = m.Statics.AddNew("Md_Static");
            part.Model = new Model { File = @"Meshes\md\part.nif" };
            part.Components.Add(new AnimationGraphComponent { ANAM = @"AnimTextData\Tables\Graphs\Md.agx", BNAM = @"Md\Skeleton.rig", CNAM = @"Md\Animations", DNAM = "Md.txt" });
            var idle = m.IdleAnimations.AddNew("Md_Idle");
            idle.BehaviorGraph = @"AnimTextData\Tables\Graphs\Md.agx";
            idle.AnimationFile = @"Actors\Md\Wave.af";
            var weapon = m.Weapons.AddNew("Md_Weapon");
            weapon.Model = new Model { File = @"..\Outside.nif" };
            var cell = new Cell(m) { EditorID = "Md_Cell" };
            var reference = new PlacedObject(m) { Base = misc.ToNullableLink<IPlaceableObjectGetter>(), VirtualMachineAdapter = Script("MdRef") };
            cell.Temporary.Add(reference);
            m.Cells.Records.Add(new CellBlock
            {
                BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
                SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
            });
            m.MiscItems.Add(new MiscItem(MastersMisc, StarfieldRelease.Starfield) { Value = 7, MajorRecordFlagsRaw = 0x4000 });
            (Misc, Static, Idle, Weapon, Cell, Ref) = (misc.FormKey, part.FormKey, idle.FormKey, weapon.FormKey, cell.FormKey, reference.FormKey);
            Game.Save(m);
            Plugin = File.ReadAllBytes(Game.PluginFile("MdMod.esm"));
            File.Delete(Game.PluginFile("MdMod.esm"));   // the mod isn't installed
        }

        /// <summary>The usual download: plugin, archive, loose files. The graph is both loose and in the archive.</summary>
        public Mod Pack(string folder = "", params (string Name, byte[] Data)[] more)
        {
            Write([(folder + "MdMod.esm", Plugin),
                   (folder + "MdMod - Main.ba2", Ba2("Meshes/Md/Part.nif", "scripts\\mdref.pex", "meshes\\animtextdata\\tables\\graphs\\md.agx", "sound\\unused.wem")),
                   (folder + "Scripts/Md/Counter.pex", [1]), (folder + "Meshes/AnimTextData/Tables/Graphs/Md.agx", [2]),
                   (folder + "Meshes/Actors/Md/Wave.af", [3]), .. more]);
            return this;
        }

        public void Write((string Name, byte[] Data)[] entries)
        {
            File.Delete(Zip);
            using var zip = ZipFile.Open(Zip, ZipArchiveMode.Create);
            foreach (var (name, data) in entries)
            {
                using var to = zip.CreateEntry(name).Open();
                to.Write(data);
            }
        }

        public ModContents Open(CancellationToken cancel = default) => Open(Zip, cancel);
        public ModContents Open(string path, CancellationToken cancel = default) => ModContents.Open(path, new() { DataDir = Game.Data }, cancel: cancel);

        /// <summary>The download unpacked by hand, as a mod manager's folder.</summary>
        public string Unpacked()
        {
            var folder = Path.Combine(Game.Dir, "Mods", "Made Up Mod");
            ZipFile.ExtractToDirectory(Zip, folder);
            return folder;
        }

        public void Dispose() => Game.Dispose();
    }

    /// <summary>A general archive with these names. Its file records are empty: only the names are read.</summary>
    static byte[] Ba2(params string[] names) => Ba2(names.Select(n => (n, 0u, 0u)).ToArray());

    /// <summary>Packed is the size in the archive, 0 for a file stored as it is.</summary>
    static byte[] Ba2(params (string Name, uint Packed, uint Size)[] entries)
    {
        var names = entries.Select(e => e.Name).ToArray();
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write("BTDX"u8);
        w.Write(2u);
        w.Write("GNRL"u8);
        w.Write((uint)names.Length);
        w.Write((ulong)(32 + 36 * names.Length));   // where the names start
        w.Write(new byte[8]);
        foreach (var (_, packed, size) in entries)
        {
            w.Write(new byte[24]);
            w.Write(packed);
            w.Write(size);
            w.Write(0u);
        }
        foreach (var n in names.Select(Encoding.UTF8.GetBytes))
        {
            w.Write((ushort)n.Length);
            w.Write(n);
        }
        return file.ToArray();
    }

    static string[] TempFolders() => Directory.GetDirectories(Path.GetTempPath(), "content-explorer-*");

    static IEnumerable<(FormKey, string)> By(ModContents mod, string path, string? archive = null) =>
        mod.NamedBy(mod.Files.Single(f => f.Path == path && f.Archive == archive))!.Select(l => (l.Record.FormKey, l.Kind));

    static ModLink Link(ModContents mod, FormKey key, string kind, int nth = 0) => mod.Links.Where(l => l.Record.FormKey == key && l.Kind == kind).ElementAt(nth);

    [Fact]
    public void Records_lead_to_files_and_files_to_records()
    {
        const string main = "mdmod - main.ba2", graph = @"meshes\animtextdata\tables\graphs\md.agx";
        using var made = new Mod().Pack();
        using var mod = made.Open();
        Assert.Empty(mod.Problems);
        Assert.Equal(["MdBase.esm", "MdMod.esm"], mod.Session!.Plugins);
        Assert.Equal(9, mod.Files.Count);

        Assert.Equal([new ModFile(@"scripts\md\counter.pex", null)], Link(mod, made.Misc, "script").Files.Select(f => f with { DataPath = null, Size = null }));
        Assert.Equal((@"meshes\md\part.nif", main), Link(mod, made.Misc, "model").Files.Select(f => (f.Path, f.Archive)).Single());
        Assert.Equal([null, main], Link(mod, made.Idle, "animation").Files.Select(f => f.Archive));
        Assert.Equal(@"meshes\actors\md\wave.af", Link(mod, made.Idle, "animation", 1).Path);

        Assert.Equal([(made.Misc, "model"), (made.Static, "model")], By(mod, @"meshes\md\part.nif", main));
        Assert.Equal([(made.Ref, "script")], By(mod, @"scripts\mdref.pex", main));   // the reference, not its cell
        Assert.Equal([(made.Static, "animation"), (made.Idle, "animation")], By(mod, graph));
        Assert.Equal([(made.Static, "animation"), (made.Idle, "animation")], By(mod, graph, main));
        Assert.Equal(["mdmod - main.ba2", "mdmod.esm", @"sound\unused.wem"], mod.Files.Where(f => !mod.NamedBy(f)!.Any()).Select(f => f.Path));

        // the two directions hold the same pairs
        Assert.Equal(mod.Links.Sum(l => l.Files.Count), mod.Files.Sum(f => mod.NamedBy(f)!.Count()));
        Assert.Equal([(made.Static, @"meshes\md\skeleton.rig"), (made.Static, @"meshes\responses\md.txt"), (made.Weapon, @"meshes\..\outside.nif")],
            mod.Links.Where(l => l.Files.Count == 0).Select(l => (l.Record.FormKey, l.Path)));
        Assert.DoesNotContain(mod.Links, l => l.Record.FormKey == made.Cell || l.Record.FormKey == made.MastersMisc);
    }

    /// <summary>The plugins' folder is what the game sees as Data. A file above it, or in an archive below it, is
    /// listed, and no record leads to it.</summary>
    [Fact]
    public void Paths_count_from_the_folder_the_plugins_are_in()
    {
        using var made = new Mod().Pack("Made up/Data/", ("scripts/mdref.pex", [4]), ("Made up/Data/Extra/Old.ba2", Ba2("scripts\\mdref.pex")));
        using var mod = made.Open();
        Assert.Empty(mod.Problems);
        Assert.Equal([(made.Misc, "script")], By(mod, @"made up\data\scripts\md\counter.pex"));
        Assert.Equal([(made.Ref, "script")], By(mod, @"scripts\mdref.pex", @"made up\data\mdmod - main.ba2"));
        Assert.Empty(By(mod, @"scripts\mdref.pex"));
        Assert.Empty(By(mod, @"scripts\mdref.pex", @"made up\data\extra\old.ba2"));
    }

    /// <summary>Rules T6 and T7: a name in an archive is text. It is shown with its control characters as codes, and it
    /// isn't followed.</summary>
    [Fact]
    public void Names_in_an_archive_are_only_text()
    {
        using var made = new Mod().Pack("", ("Other.ba2", Ba2(@"..\..\Outside.nif", "C:\\x.nif", "a\r\nRESULT\u001b[2J.nif")), ("Broken.ba2", "not an archive"u8.ToArray()));
        using var mod = made.Open();
        Assert.Equal([@"..\..\outside.nif", @"a\r\nresult\u001b[2j.nif", @"c:\x.nif"], mod.Files.Where(f => f.Archive == "other.ba2").Select(f => f.Path));
        Assert.StartsWith("broken.ba2 can't be read (InvalidDataException: ", Assert.Single(mod.Problems));
        Assert.Contains(mod.Files, f => f.Path == "broken.ba2");
    }

    [Fact]
    public void Nothing_is_left_behind()
    {
        using var made = new Mod().Pack();
        var before = TempFolders();
        using (var mod = made.Open()) Assert.Single(TempFolders().Except(before));
        Assert.Empty(TempFolders().Except(before));

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => made.Open(cancel.Token));
        made.Write([("MdMod.esm", made.Plugin), ("../up.txt", [1])]);
        Assert.Contains("up.txt", Assert.Throws<SessionException>(() => made.Open()).Message);
        File.WriteAllText(made.Zip, "not a zip");
        Assert.StartsWith("made up mod.zip can't be opened: ", Assert.Throws<SessionException>(() => made.Open()).Message);
        Assert.Empty(TempFolders().Except(before));
    }

    static IEnumerable<(string, string?, string?, long?, bool?)> Listed(ModContents mod) => mod.Files.Select(f => (f.Path, f.Archive, f.DataPath, f.Size, f.Compressed));
    static IEnumerable<(FormKey, string, string, int)> Named(ModContents mod) => mod.Links.Select(l => (l.Record.FormKey, l.Kind, l.Path, l.Files.Count));

    /// <summary>A mod manager's folder gives the same files and links as the download it came from. It is read where it is,
    /// and stays.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Data/")]
    public void A_folder_reads_like_its_download(string inside)
    {
        using var made = new Mod().Pack(inside);
        var folder = made.Unpacked();
        var before = TempFolders();
        using var download = made.Open();
        using (var mod = made.Open(folder))
        {
            Assert.Single(TempFolders().Except(before));   // the download's
            Assert.Equal((ModSource.Download, ModSource.Folder), (download.Source, mod.Source));
            Assert.Empty(mod.Problems);
            Assert.Equal(["MdBase.esm", "MdMod.esm"], mod.Session!.Plugins);   // spelled as on disk
            Assert.Equal(9, mod.Files.Count);
            Assert.Equal(Listed(download), Listed(mod));
            Assert.Equal(Named(download), Named(mod));
            Assert.Equal(download.Archives, mod.Archives);
        }
        Assert.Equal(5, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>A plugin comes with the archives that carry its name. Nothing says whose the other files around it are.</summary>
    [Fact]
    public void A_plugin_brings_its_own_archives()
    {
        using var made = new Mod().Pack("", ("Other - Main.ba2", Ba2("scripts\\other.pex")));
        using var mod = made.Open(Path.Combine(made.Unpacked(), "MdMod.esm"));
        Assert.Equal(ModSource.Plugin, mod.Source);
        Assert.Empty(mod.Problems);
        Assert.Equal(["MdBase.esm", "MdMod.esm"], mod.Session!.Plugins);
        Assert.Equal(["mdmod - main.ba2", "mdmod.esm"], mod.Files.Where(f => f.Archive == null).Select(f => f.Path));
        Assert.Equal([new ModArchive("mdmod - main.ba2", "MdMod.esm")], mod.Archives);
        Assert.Equal([(made.Ref, "script")], By(mod, @"scripts\mdref.pex", "mdmod - main.ba2"));
        Assert.Empty(Link(mod, made.Misc, "script").Files);   // the loose script
    }

    [Fact]
    public void A_mod_without_a_plugin_shows_its_files()
    {
        using var made = new Mod();
        made.Write([("My Mod/Scripts/A.pex", [1, 2]), ("My Mod/Some - Main.ba2", Ba2("meshes\\a.nif")), ("readme.txt", [1])]);
        using var mod = made.Open();
        Assert.Null(mod.Session);
        Assert.Empty(mod.Problems);
        Assert.Empty(mod.Links);
        Assert.Equal([(@"meshes\a.nif", @"my mod\some - main.ba2", @"meshes\a.nif", 0, false), (@"my mod\scripts\a.pex", null, @"scripts\a.pex", 2, null),
            (@"my mod\some - main.ba2", null, "some - main.ba2", mod.Files[2].Size, null), ("readme.txt", null, "readme.txt", 1, null)], Listed(mod));
        Assert.Equal([new ModArchive(@"my mod\some - main.ba2", null)], mod.Archives);
    }

    /// <summary>A patch for a mod that isn't installed.</summary>
    [Fact]
    public void A_mod_whose_master_is_not_there_shows_its_files_and_says_why_no_records()
    {
        using var made = new Mod().Pack();
        File.Delete(made.Game.PluginFile("MdBase.esm"));
        var before = TempFolders();
        using (var mod = made.Open())
        {
            Assert.Null(mod.Session);
            Assert.Equal(9, mod.Files.Count);
            Assert.Empty(mod.Links);
            Assert.Equal([new ModArchive("mdmod - main.ba2", "MdMod.esm")], mod.Archives);
            var why = Assert.Single(mod.Problems);
            Assert.StartsWith("No records are shown: ", why);
            Assert.Contains("MdBase.esm", why);
            Assert.EndsWith("every master is in the Data folder or beside its plugin.", why);
            Assert.Equal("not looked for, because the mod's plugins couldn't be opened", Said(mod, @"scripts\md\counter.pex"));
            Assert.Contains(mod.Triage().Findings, f => f.Section == "Plugins");
        }
        Assert.Empty(TempFolders().Except(before));
        made.Write([("MdMod.esm", made.Plugin), ("Aside/MdMod - Main.ba2", Ba2("a.txt"))]);
        using var aside = made.Open();
        Assert.EndsWith("It isn't at the top of the Data folder, where the game looks for archives", Said(aside, @"aside\mdmod - main.ba2"));
    }

    [Fact]
    public void An_installer_with_options_shows_its_files_and_says_why_no_records()
    {
        using var made = new Mod();
        made.Write([("A/MdMod.esm", made.Plugin), ("A/MdMod - Main.ba2", Ba2("scripts\\mdref.pex")), ("B/MdMod.esm", made.Plugin)]);
        using (var mod = made.Open())
        {
            Assert.Null(mod.Session);
            Assert.Equal(4, mod.Files.Count);
            Assert.Equal([new ModArchive(@"a\mdmod - main.ba2", "MdMod.esm")], mod.Archives);
            Assert.Equal("No records are shown, because the plugins are in 2 folders (a, b), as in an installer with options. "
                         + "Unpack it and open the folder you would install, or one plugin", Assert.Single(mod.Problems));
        }
        using var option = made.Open(Path.Combine(made.Unpacked(), "A"));   // what the line says to do
        Assert.Equal([(made.Ref, "script")], By(option, @"scripts\mdref.pex", "mdmod - main.ba2"));
    }

    /// <summary>What the archive rows show: which plugin loads it, and how each file is stored.</summary>
    [Fact]
    public void Archives_say_what_loads_them_and_how_files_are_stored()
    {
        using var made = new Mod().Pack("", ("MdMod - Extra.esm", made_Extra()), ("MdMod - Extra - Main.ba2", Ba2(("a.nif", 10, 100), ("b.nif", 0, 50))),
            ("MdModern - Main.ba2", Ba2("c.nif")), ("MdMod - Cut.ba2", CutRecords()));
        using var mod = made.Open();
        Assert.Equal([new("mdmod - cut.ba2", null), new("mdmod - extra - main.ba2", "MdMod - Extra.esm"), new("mdmod - main.ba2", "MdMod.esm"),
            new("mdmodern - main.ba2", null)], mod.Archives);
        Assert.Equal([("a.nif", 100, true), ("b.nif", 50, false)], mod.Files.Where(f => f.Archive == "mdmod - extra - main.ba2").Select(f => (f.Path, f.Size, f.Compressed)));
        Assert.Equal([("cut.nif", null, null)], mod.Files.Where(f => f.Archive == "mdmod - cut.ba2").Select(f => (f.Path, f.Size, f.Compressed)));
        Assert.StartsWith("mdmod - cut.ba2: only the names of the files in it can be read (InvalidDataException: ", Assert.Single(mod.Problems));

        byte[] made_Extra()
        {
            using var other = new Order();
            other.Save(BuildKit.Plugin.New("MdMod - Extra.esm", PluginStyle.Light, "test", "made-up option"));
            return File.ReadAllBytes(other.PluginFile("MdMod - Extra.esm"));
        }
        static byte[] CutRecords()   // a type the game doesn't have
        {
            var bytes = Ba2("cut.nif");
            "ABCD"u8.CopyTo(bytes.AsSpan(8));
            return bytes;
        }
    }

    /// <summary>Rule T7: a download with a name that leaves its folder is refused, and the message has the name. Nothing is
    /// unpacked beside the temp folder.</summary>
    [Theory]
    [InlineData("../up.txt")]
    [InlineData("a/../../up.txt")]
    [InlineData("..\\up.txt")]
    [InlineData("/up.txt")]
    [InlineData("C:/up.txt")]
    [InlineData("a/up.txt:hidden")]
    [InlineData("a/up.txt.")]
    public void A_name_that_leaves_the_folder_is_refused(string name)
    {
        using var made = new Mod();
        var before = TempFolders();
        made.Write([("MdMod.esm", made.Plugin), (name, [1])]);
        var message = Assert.Throws<SessionException>(() => made.Open()).Message;
        Assert.StartsWith("made up mod.zip can't be opened: ", message);
        Assert.Contains("up.txt", message);
        Assert.Empty(TempFolders().Except(before));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "up.txt")));
    }

    /// <summary>Names Windows keeps for devices are refused on every system.</summary>
    [Theory]
    [InlineData("scripts/nul.pex")]
    [InlineData("con")]
    [InlineData("aux.txt")]
    public void A_device_name_is_refused(string name)
    {
        using var made = new Mod();
        var before = TempFolders();
        made.Write([("MdMod.esm", made.Plugin), (name, [1, 2, 3])]);
        Assert.Contains($"\"{name}\"", Assert.Throws<SessionException>(() => made.Open()).Message);
        Assert.Empty(TempFolders().Except(before));
    }

    internal static void Link(string link, string outside)
    {
        if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, outside]) { RedirectStandardOutput = true })!.WaitForExit();
        else Directory.CreateSymbolicLink(link, outside);
    }

    /// <summary>A link in a mod's folder isn't followed, and the user is told.</summary>
    [Fact]
    public void A_link_is_named_and_not_followed()
    {
        using var made = new Mod().Pack();
        var folder = made.Unpacked();
        var outside = Directory.CreateDirectory(Path.Combine(made.Game.Dir, "Outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "private.txt"), "not the mod's");
        var link = Path.Combine(folder, "Linked");
        Link(link, outside);
        try
        {
            Assert.NotNull(new DirectoryInfo(link).LinkTarget);
            using var mod = made.Open(folder);
            Assert.Equal(9, mod.Files.Count);
            Assert.Equal("linked: not listed, because it is a link (symlink or junction) or behind one. Open the folder it points to", Assert.Single(mod.Problems));
        }
        finally { Directory.Delete(link); }   // a sandbox with a junction in it can't be deleted
    }

    [Fact]
    public void What_is_not_a_mod_is_refused()
    {
        using var made = new Mod().Pack();
        string Why(string path) => Assert.Throws<SessionException>(() => made.Open(path)).Message;
        var text = Path.Combine(made.Game.Dir, "readme.txt");
        File.WriteAllText(text, "");
        Assert.Equal("readme.txt isn't a mod download (.zip, .7z or .rar), a mod's folder or a plugin", Why(text));
        Assert.Equal("gone.zip: no such file or folder", Why(Path.Combine(made.Game.Dir, "gone.zip")));
        File.WriteAllText(made.Game.PluginFile("Starfield.esm"), "");
        Assert.Equal("Data is the game's own folder. Open the load order for the game, or give one mod's folder", Why(made.Game.Data));
        Assert.Equal(Path.GetFileName(made.Game.Dir) + " is the game's own folder. Open the load order for the game, or give one mod's folder", Why(made.Game.Dir));
        var videos = Directory.CreateDirectory(Path.Combine(made.Game.Data, "Video")).FullName; // the game's own are loose files here
        File.WriteAllText(Path.Combine(videos, "intro.bk2"), "");
        Assert.Equal("Video is inside the game's install. Give the mod's own folder, its download, or one plugin", Why(videos));
    }

    /// <summary>A made-up game: a small Starfield.esm and ShatteredSpace.esm, their archives, an INI file, and a mod.</summary>
    internal sealed class Game : IDisposable
    {
        public readonly Order Order = new();
        public readonly FormKey Misc;
        public string Ini => Path.Combine(Order.Dir, "Starfield.ini");
        string Plugins => Path.Combine(Order.Dir, "Game.txt");

        public Game()
        {
            var b = BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up game");
            var misc = b.MiscItems.AddNew("Gm_Misc");
            misc.VirtualMachineAdapter = new() { Scripts = { new ScriptEntry { Name = "Gm:Counter" } } };
            misc.Model = new Model { File = @"Gm\Part.nif" };
            Misc = misc.FormKey;
            Order.Save(b);
            var dlc = BuildKit.Plugin.New("ShatteredSpace.esm", PluginStyle.Full, "test", "made-up expansion");
            dlc.MiscItems.Add(new MiscItem(Misc, StarfieldRelease.Starfield) { Value = 7, MajorRecordFlagsRaw = 0x4000, Model = new Model { File = @"Gm\Gone.nif" } });
            Order.Save(dlc);
            Archive("Starfield - Misc.ba2", Ba2(("Scripts/Gm/Counter.pex", 10, 100), ("meshes\\gm\\part.nif", 0, 50)));
            Archive("Starfield - Voices_de.ba2", Ba2("sound\\voice\\hallo.wem"));
            Archive("ShatteredSpace - Main01.ba2", Ba2("meshes\\gm\\part.nif"));
            Archive("BlueprintShips-Starfield - Localization.ba2", Ba2("strings\\ships.strings"));   // its plugin isn't open
            Archive("SFBGS003 - Main.ba2", Ba2("meshes\\other.nif"));
            Archive("SeBase - Main.ba2", Ba2("scripts\\gm\\counter.pex"));   // a mod's
            Directory.CreateDirectory(Path.Combine(Order.Data, "Scripts", "Gm"));
            File.WriteAllText(Path.Combine(Order.Data, "Scripts", "Gm", "Counter.pex"), "a mod's loose script");
            File.WriteAllText(Ini, "[Archive]\nsResourceStartUpArchiveList=Starfield - Misc.ba2, BlueprintShips-Starfield - Localization.ba2\n");
            File.WriteAllLines(Plugins, ["*ShatteredSpace.esm", "*SeBase.esm"]);
        }

        public void Archive(string name, byte[] bytes) => File.WriteAllBytes(Order.PluginFile(name), bytes);
        public ContentSession Session() => ContentSession.Open(new() { DataDir = Order.Data, PluginsTxt = Plugins });
        public ModContents Open(ContentSession session, CancellationToken cancel = default) => ModContents.OpenGame(session, [Ini], cancel: cancel);
        public void Dispose() => Order.Dispose();
    }

    /// <summary>The game's own plugins and archives are listed, with what loads each. A mod's archive and a loose file in
    /// the Data folder aren't the game's.</summary>
    [Fact]
    public void The_game_lists_its_own_files()
    {
        using var made = new Game();
        using var session = made.Session();
        using var game = made.Open(session);
        Assert.Equal(ModSource.Game, game.Source);
        Assert.Empty(game.Problems);
        Assert.Equal([new("blueprintships-starfield - localization.ba2", "Starfield.ini"), new("sfbgs003 - main.ba2", null), new("shatteredspace - main01.ba2", "ShatteredSpace.esm"),
            new("starfield - misc.ba2", "Starfield.esm"), new("starfield - voices_de.ba2", null)], game.Archives.OrderBy(a => a.Path, StringComparer.Ordinal));
        Assert.Equal([("meshes\\gm\\part.nif", 50, false), ("scripts\\gm\\counter.pex", 100, true)],
            game.Files.Where(f => f.Archive == "starfield - misc.ba2").Select(f => (f.Path, f.Size, f.Compressed)));
        Assert.Equal(["shatteredspace.esm", "starfield.esm"], game.Files.Where(f => f.Path.EndsWith(".esm")).Select(f => f.Path));
        Assert.Equal(5 + 2 + 6, game.Files.Count);
    }

    /// <summary>The game's records aren't joined, and that can't be taken for "no record names it". One record can be asked
    /// for, copy by copy.</summary>
    [Fact]
    public void A_record_of_the_game_gives_its_files_on_demand()
    {
        using var made = new Game();
        using var session = made.Session();
        using var game = made.Open(session);
        Assert.False(game.Joined);
        Assert.Empty(game.Links);
        Assert.All(game.Files, f => Assert.Null(game.NamedBy(f)));

        var misc = session.Index.Find(made.Misc)!.Value;
        Assert.Equal(["Starfield.esm", "ShatteredSpace.esm"], misc.Copies.Select(c => session.Plugins[c.Plugin]));
        var links = game.LinksOf(misc, misc.Copies[0], out var why);
        Assert.Null(why);
        Assert.Equal([("script", "scripts\\gm\\counter.pex"), ("model", "meshes\\gm\\part.nif")], links.Select(l => (l.Kind, l.Path)));
        Assert.Equal(["starfield - misc.ba2"], links[0].Files.Select(f => f.Archive));   // neither the mod's nor the loose one
        Assert.Equal(["shatteredspace - main01.ba2", "starfield - misc.ba2"], links[1].Files.Select(f => f.Archive));
        var gone = Assert.Single(game.LinksOf(misc, misc.Copies[1], out _));   // a partial copy names only its own
        Assert.Equal("meshes\\gm\\gone.nif", gone.Path);
        Assert.Empty(gone.Files);
    }

    static readonly byte[] NoArchive = "not an archive"u8.ToArray();

    /// <summary>A made-up material database that holds one material: its file CRC, "mat\0", its folder CRC.</summary>
    static byte[] Database(string material)
    {
        var id = AssetFiles.MaterialId(material);
        return [.. new byte[4], .. BitConverter.GetBytes((uint)id), .. "mat\0"u8, .. BitConverter.GetBytes((uint)(id >> 32)), .. new byte[4]];
    }

    /// <summary>A general archive with one stored file that can be read.</summary>
    static byte[] Ba2With(string name, byte[] data)
    {
        var file = Ba2((name, 0u, (uint)data.Length));
        BitConverter.GetBytes((ulong)file.Length).CopyTo(file, 32 + 16);   // where its bytes are
        return [.. file, .. data];
    }

    /// <summary>MdNames.esm over MdBase.esm: a static per model path, and a texture set per material path. It overrides the
    /// master's misc item, which names a file that is nowhere.</summary>
    static byte[] Naming(Mod made, string[] models, params string[] materials)
    {
        var m = BuildKit.Plugin.New("MdNames.esm", PluginStyle.Light, "test", "made-up mod");
        foreach (var model in models) m.Statics.AddNew("Md_" + m.Statics.Count).Model = new Model { File = model };
        foreach (var material in materials) m.TextureSets.AddNew("Md_Set" + m.TextureSets.Count).Material = material;
        m.MiscItems.Add(new MiscItem(made.MastersMisc, StarfieldRelease.Starfield) { Model = new Model { File = @"Md\Part.nif" } });
        made.Game.Save(m);
        var bytes = File.ReadAllBytes(made.Game.PluginFile("MdNames.esm"));
        File.Delete(made.Game.PluginFile("MdNames.esm"));
        return bytes;
    }

    static void InData(Mod made, string name, byte[] data)
    {
        var file = Path.Combine([made.Game.Data, .. name.Split('\\')]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, data);
    }

    static Dictionary<string, FileAnswer> Answers(ModContents mod) =>
        mod.Links.Zip(mod.WhereAre(mod.Links)).DistinctBy(x => x.First.Path).ToDictionary(x => x.First.Path, x => x.Second);

    /// <summary>Each place a file can be in has its own answer, and only a file that is nowhere is missing.</summary>
    [Fact]
    public void A_name_in_a_record_leads_to_a_place_or_is_missing()
    {
        using var made = new Mod();
        made.Write([("MdNames.esm", Naming(made, [@"Own\Loose.nif", @"Own\Packed.nif", @"Own\Aside.nif", @"Game\Listed.nif", @"Base\Named.nif", @"Other\Loose.nif", @"Other\Idle.nif", @"No\Where.nif"])),
                    (@"meshes/own/loose.nif", [1]), ("MdNames - Main.ba2", Ba2("meshes\\own\\packed.nif")), ("Extra - Main.ba2", Ba2("meshes\\own\\aside.nif", "meshes\\base\\named.nif"))]);
        InData(made, "Starfield - Meshes01.ba2", Ba2("meshes\\game\\listed.nif"));
        InData(made, "MdBase - Main.ba2", Ba2("meshes\\base\\named.nif"));
        InData(made, "NotOpen - Main.ba2", Ba2("meshes\\other\\idle.nif"));   // no open plugin or INI file loads it
        InData(made, @"meshes\other\loose.nif", [1]);
        File.WriteAllText(Path.Combine(made.Game.Dir, "Starfield.ini"), "[Archive]\nsResourceIndexFileList=Starfield - Meshes01.ba2\n");
        using var mod = made.Open();
        Assert.Empty(mod.Problems);
        var found = Answers(mod);
        Assert.Equal(new(FileState.Found, "in the mod, as a loose file"), found[@"meshes\own\loose.nif"]);
        Assert.Equal(new(FileState.Found, "in the mod's archive mdnames - main.ba2"), found[@"meshes\own\packed.nif"]);
        Assert.Equal(FileState.NotLoaded, found[@"meshes\own\aside.nif"].State);
        Assert.StartsWith("only in the archive extra - main.ba2, which none of the mod's plugins loads", found[@"meshes\own\aside.nif"].Text);
        Assert.Equal(new(FileState.Found, "not in the mod, but in the game's archive Starfield - Meshes01.ba2"), found[@"meshes\game\listed.nif"]);
        Assert.Equal(new(FileState.Found, "not in the mod, but in the archive MdBase - Main.ba2, named after MdBase.esm"), found[@"meshes\base\named.nif"]);
        Assert.Equal(new(FileState.Found, "not in the mod, but loose in the game's Data folder"), found[@"meshes\other\loose.nif"]);
        Assert.Equal(new(FileState.Missing, "not in the mod, nor in the files the game loads with it"), found[@"meshes\other\idle.nif"]);
        Assert.Equal(found[@"meshes\other\idle.nif"], found[@"meshes\no\where.nif"]);
        Assert.Equal(new(FileState.Missing, "not in the mod, nor in the files the game loads with it. The record's copy in MdBase.esm names it too"), found[@"meshes\md\part.nif"]);

        var one = mod.Links.Single(l => l.Path == @"meshes\no\where.nif");
        Assert.Equal(FileState.Missing, Assert.Single(mod.WhereAre(mod.LinksOf(one.Record, one.Copy, out _))).State);
        mod.Dispose();
        Assert.Throws<OperationCanceledException>(() => mod.WhereAre([one]));
    }

    /// <summary>With a plugin the game opens only its Main, Textures and Voices archives, in the mod and elsewhere. An INI
    /// file can list any other.</summary>
    [Fact]
    public void An_archive_with_another_part_in_its_name_does_not_load_with_its_plugin()
    {
        using var made = new Mod();
        made.Write([("MdNames.esm", Naming(made, [@"Own\Numbered.nif", @"Own\Aside.nif", @"Base\Aside.nif", @"Base\Listed.nif", @"Base\Slash.nif"])),
                    ("MdNames - Main01.ba2", Ba2("meshes\\own\\numbered.nif")), ("MdNames - Meshes.ba2", Ba2("meshes\\own\\aside.nif"))]);
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        InData(made, "MdBase - Meshes.ba2", Ba2("meshes\\base\\aside.nif"));
        InData(made, "MdBase - Extra.ba2", Ba2("meshes\\base\\listed.nif"));
        InData(made, "MdBase - Slash.ba2", Ba2("meshes\\base\\slash.nif"));
        // a slash before the name means the Data folder
        File.WriteAllText(Path.Combine(made.Game.Dir, "Starfield.ini"), "[Archive]\nsResourceIndexFileList=MdBase - Extra.ba2, \\MdBase - Slash.ba2\n");
        using var mod = made.Open();
        Assert.Equal([new("mdnames - main01.ba2", "MdNames.esm"), new("mdnames - meshes.ba2", null)], mod.Archives);
        Assert.EndsWith("None of the mod's plugins loads it, so only another plugin or an INI file can. With MdNames.esm the game, going by the names of its own archives, loads only archives whose name goes on with "
                        + "Main or Textures (or one of them numbered from 01) or with Voices_ and a language, and on a PC none whose name ends in _xbox, _ps or _ps5", Said(mod, "mdnames - meshes.ba2"));
        var found = Answers(mod);
        Assert.Equal(FileState.Found, found[@"meshes\own\numbered.nif"].State);
        Assert.Equal(FileState.NotLoaded, found[@"meshes\own\aside.nif"].State);
        Assert.Equal(FileState.Missing, found[@"meshes\base\aside.nif"].State);
        Assert.Equal(FileState.Found, found[@"meshes\base\listed.nif"].State);
        Assert.Equal(FileState.Found, found[@"meshes\base\slash.nif"].State);
    }

    /// <summary>The Creation Kit makes the archives for the consoles beside the PC's. The PC game doesn't open them.</summary>
    [Fact]
    public void A_console_archive_does_not_load_on_a_PC()
    {
        using var made = new Mod();
        made.Write([("MdNames.esm", Naming(made, [@"Own\Pc.nif", @"Own\Xbox.nif", @"Base\Ps.nif"])), ("MdNames - Main.ba2", Ba2(@"meshes\own\pc.nif")),
                    ("MdNames - Main_xbox.ba2", Ba2(@"meshes\own\pc.nif", @"meshes\own\xbox.nif")), ("MdNames - Main01_PS.ba2", Ba2("a.txt")), ("MdNames - Voices_fr_ps.ba2", Ba2("a.txt")), ("MdNames - Voices_en_ps5.ba2", Ba2("a.txt"))]);
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        InData(made, "MdBase - Main_ps.ba2", Ba2(@"meshes\base\ps.nif"));
        using var mod = made.Open();
        Assert.Equal(["mdnames - main.ba2"], mod.Archives.Where(a => a.LoadedBy != null).Select(a => a.Path));
        var found = Answers(mod);
        Assert.Equal(new(FileState.Found, "in the mod's archive mdnames - main.ba2"), found[@"meshes\own\pc.nif"]);
        Assert.Equal(FileState.NotLoaded, found[@"meshes\own\xbox.nif"].State);
        Assert.Equal(FileState.Missing, found[@"meshes\base\ps.nif"].State);
    }

    /// <summary>Most of the game's materials are files only inside a material database, and a mod can bring its own.</summary>
    [Fact]
    public void A_material_can_be_in_a_database()
    {
        using var made = new Mod();
        var plugin = Naming(made, [], @"Materials\Game\Steel.mat", @"Materials\Own\Glass.mat", @"Materials\No\Where.mat");
        made.Write([("MdNames.esm", plugin), ("MdNames - Main.ba2", Ba2With(@"materials\own.cdb", Database(@"materials\own\glass.mat")))]);
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        InData(made, "MdBase - Main.ba2", Ba2With(@"materials\materialsbeta.cdb", Database(@"materials\game\steel.mat")));
        using (var mod = made.Open())
        {
            var found = Answers(mod);
            Assert.Equal([FileState.Found, FileState.Found, FileState.Missing], new[] { "game\\steel", "own\\glass", "no\\where" }.Select(n => found[$"materials\\{n}.mat"].State));
            Assert.Contains("in a material database", found[@"materials\game\steel.mat"].Text);
        }
        // without any database, a material that is no file can't be called missing
        made.Write([("MdNames.esm", plugin)]);
        File.Delete(made.Game.PluginFile("MdBase - Main.ba2"));
        using var none = made.Open();
        var steel = Answers(none)[@"materials\game\steel.mat"];
        Assert.Equal(FileState.NotChecked, steel.State);
        Assert.Contains("no material database", steel.Text);
    }

    /// <summary>Without a Data folder the plugin's own one stands in for it, and no archive of the game belongs there.</summary>
    [Fact]
    public void On_Linux_without_a_Data_folder_a_name_not_found_says_what_to_give()
    {
        if (OperatingSystem.IsWindows()) return;
        using var made = new Mod();
        made.Write([("MdNames.esm", Naming(made, [@"No\Where.nif"]))]);
        var folder = made.Unpacked();
        File.Copy(made.Game.PluginFile("MdBase.esm"), Path.Combine(folder, "MdBase.esm"));
        using var mod = ModContents.Open(folder, new());
        Assert.Equal(new(FileState.NotChecked, "not found, but the game's Data folder isn't known (on Linux, start again with --data \"<the game's Data folder>\")"),
            Answers(mod)[@"meshes\no\where.nif"]);
    }

    /// <summary>What wasn't read or isn't known is "not checked", with the reason, never "missing" (rule C2).</summary>
    [Fact]
    public void What_was_not_read_is_not_called_missing()
    {
        FileAnswer Nowhere(Mod made) { using var mod = made.Open(); return Answers(mod)[@"meshes\no\where.nif"]; }
        using var made = new Mod();
        var plugin = Naming(made, [@"No\Where.nif"]);
        made.Write([("MdNames.esm", plugin)]);
        var answer = Nowhere(made);
        Assert.Equal(FileState.NotChecked, answer.State);
        Assert.Contains("none of the game's archives is in ", answer.Text);

        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        Assert.Equal(FileState.Missing, Nowhere(made).State);
        InData(made, "MdBase - Main.ba2", NoArchive);
        Assert.Equal(new(FileState.NotChecked, "not found, but MdBase - Main.ba2 can't be read"), Nowhere(made));
        File.Delete(made.Game.PluginFile("MdBase - Main.ba2"));
        InData(made, "MdBase - Backup.ba2", NoArchive);   // the game doesn't look for this one
        Assert.Equal(FileState.Missing, Nowhere(made).State);
        made.Write([("MdNames.esm", plugin), ("MdNames - Main.ba2", NoArchive)]);
        Assert.Equal(new(FileState.NotChecked, "not found, but mdnames - main.ba2 can't be read"), Nowhere(made));

        made.Pack();   // sf-mod-check doesn't look for animation files
        using var mod = made.Open();
        var found = Answers(mod);
        Assert.Equal(FileState.NotChecked, found[@"meshes\md\skeleton.rig"].State);
        Assert.Equal(FileState.Found, found[@"meshes\actors\md\wave.af"].State);
        Assert.Equal(FileState.Missing, found[@"meshes\..\outside.nif"].State);
    }

    static DialogTopic Topic(StarfieldMod mod, Quest quest, string name)
    {
        var topic = new DialogTopic(mod) { EditorID = name, Quest = quest.ToLink<IQuestGetter>() };
        quest.DialogTopics.Add(topic);
        return topic;
    }

    /// <summary>A dialogue line with one response, which plays the voice file with this number. The speaker is an NPC, a
    /// voice type, or a form list of voice types.</summary>
    static DialogResponses Line(StarfieldMod mod, DialogTopic topic, uint number, params IStarfieldMajorRecordGetter[] speakers)
    {
        var line = new DialogResponses(mod) { EditorID = $"Md_Line{number & 0xFF:X}", Responses = { new DialogResponse { WEMFile = number } } };
        foreach (var speaker in speakers)
        {
            var (isId, isVoice) = (new GetIsIDConditionData(), new GetIsVoiceTypeConditionData());
            if (speaker is INpcGetter) isId.FirstParameter.Link.SetTo(speaker.FormKey);
            else isVoice.VoiceTypeOrList.Link.SetTo(speaker.FormKey);
            line.Conditions.Add(new ConditionFloat { CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1, Data = speaker is INpcGetter ? isId : isVoice });
        }
        topic.Responses.Add(line);
        return line;
    }

    /// <summary>MdTalk.esm over MdWords.esm, one dialogue line per case; the comments below say which.</summary>
    static byte[] Talking(Mod made)
    {
        var b = BuildKit.Plugin.New("MdWords.esm", PluginStyle.Full, "test", "made-up master with a speaker");
        var mastersVoice = b.VoiceTypes.AddNew("MwVoice");
        var mastersNpc = b.Npcs.AddNew("Mw_Npc");
        mastersNpc.Voice.SetTo(mastersVoice);
        var mastersQuest = b.Quests.AddNew("Mw_Quest");
        var mastersLine = Line(b, Topic(b, mastersQuest, "Mw_Topic"), 0x109);
        made.Game.Save(b);

        var m = BuildKit.Plugin.New("MdTalk.esm", PluginStyle.Light, "test", "made-up dialogue");
        var a = m.VoiceTypes.AddNew("MdVoiceA");
        var npc = m.Npcs.AddNew("Md_Npc");
        npc.Voice.SetTo(a);
        var template = m.Npcs.AddNew("Md_Template");   // no voice type of its own
        var both = m.FormLists.AddNew("Md_Voices");
        both.Items.Add(a.ToLink<IStarfieldMajorRecordGetter>());
        both.Items.Add(m.VoiceTypes.AddNew("MdVoiceB").ToLink<IStarfieldMajorRecordGetter>());
        var quest = m.Quests.AddNew("Md_Quest");
        var topic = Topic(m, quest, "Md_Topic");
        Line(m, topic, 0x101, npc);
        Line(m, topic, 0x102, both);
        Line(m, topic, 0x103, mastersNpc);
        Line(m, topic, 0x02000104);          // nobody is named; the first byte isn't in the file's name
        Line(m, topic, 0x105);
        Line(m, topic, 0x106, npc, template);
        var players = Topic(m, quest, "Md_PlayerTopic");
        Line(m, players, 0x107);
        quest.Scenes.Add(new Scene(m)
        {
            EditorID = "Md_Scene", Quest = quest.ToNullableLink<IQuestGetter>(),
            Actions = [new DialogueSceneAction { AliasID = -2, Topic = players.ToNullableLink<IDialogTopicGetter>() }],
        });
        Line(m, topic, 0x108).SharedDialog.SetTo(topic.Responses[0].FormKey);
        var changed = new Quest(mastersQuest.FormKey, StarfieldRelease.Starfield) { EditorID = "Mw_Quest" };
        var changedTopic = new DialogTopic(mastersQuest.DialogTopics[0].FormKey, StarfieldRelease.Starfield) { EditorID = "Mw_Topic", Quest = changed.ToLink<IQuestGetter>() };
        changedTopic.Responses.Add(new DialogResponses(mastersLine.FormKey, StarfieldRelease.Starfield) { Responses = { new DialogResponse { WEMFile = 0x109 } } });
        changed.DialogTopics.Add(changedTopic);
        m.Quests.Add(changed);
        made.Game.Save(m);
        var bytes = File.ReadAllBytes(made.Game.PluginFile("MdTalk.esm"));
        File.Delete(made.Game.PluginFile("MdTalk.esm"));
        return bytes;
    }

    const string Talk = @"sound\voice\mdtalk.esm\";

    /// <summary>Voice and lip files by voice type and number: "mdvoicea 101" is a voice file with its lip animation, and
    /// "mdvoicea 101 wem" only the voice file.</summary>
    static string[] Voices(params string[] files) => files.Select(f => f.Split(' ')).SelectMany(f =>
        (f.Length > 2 ? f[2..] : ["wem", "ffxanim"]).Select(end => $"{Talk}{f[0]}\\00000{f[1]}.{end}")).ToArray();

    /// <summary>A line whose speakers are known needs a file per voice type, any other line one file in any voice type, and
    /// what sf-mod-check doesn't look for is "not checked".</summary>
    [Fact]
    public void A_dialogue_line_leads_to_its_voice_files()
    {
        const string en = "mdtalk - voices_en.ba2";
        using var made = new Mod();
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        made.Write([("MdTalk.esm", Talking(made)), ("MdTalk - Voices_en.ba2", Ba2(Voices("mdvoicea 101", "mdvoicea 102 wem", "mdvoiceb 104", "mdvoicea 106"))),
                    ("Sound/Voice/MdTalk.esm/MwVoice/00000103.wem", [1]), ("Sound/Voice/MdTalk.esm/MwVoice/00000103.ffxanim", [1])]);
        using var mod = made.Open();
        Assert.Empty(mod.Problems);
        var found = Answers(mod);
        FileAnswer Of(string file) => found[Talk + file];
        Assert.Equal(new(FileState.Found, $"in the mod's archive {en}"), Of(@"mdvoicea\00000101.wem"));
        Assert.Equal(new(FileState.Found, $"in the mod's archive {en}"), Of(@"mdvoicea\00000101.ffxanim"));
        Assert.Equal(FileState.Found, Of(@"mdvoicea\00000102.wem").State);
        Assert.Equal(new(FileState.Missing, "not in the mod, nor in the files the game loads with it. The line plays, but the lips don't move"), Of(@"mdvoicea\00000102.ffxanim"));
        Assert.Equal(new(FileState.Missing, "not in the mod, nor in the files the game loads with it. The line is silent for that voice type"), Of(@"mdvoiceb\00000102.wem"));
        Assert.Equal(new(FileState.Found, "in the mod, as a loose file"), Of(@"mwvoice\00000103.wem"));
        Assert.Equal(FileState.Found, Of(@"*\00000104.wem").State);
        Assert.Equal(new(FileState.Missing, "not in the mod, nor in the files the game loads with it. The line is silent in every voice"), Of(@"*\00000105.wem"));
        Assert.Equal(new(FileState.Found, $"in the mod's archive {en}. One of the line's speakers has no voice type of its own, so the file for that speaker is not checked"), Of(@"mdvoicea\00000106.wem"));
        foreach (var number in new[] { "107", "108" })
            Assert.Equal(new(FileState.NotChecked, "not found. sf-mod-check doesn't look for the voice of a player's line, or of one that uses another line's dialogue"), Of($@"*\00000{number}.wem"));
        Assert.Equal(new(FileState.NotChecked, "not found. The line is from MdWords.esm, and sf-mod-check looks only for the voices of lines a plugin adds itself"), found[@"sound\voice\mdwords.esm\*\00000109.wem"]);
        Assert.Equal(10 + 5, found.Count);   // the .wem and .ffxanim files above and no more: where the voice is missing, no lip animation is asked for

        // the other direction, also for a file in whichever voice type
        var line = mod.Links.Single(l => l.Path == Talk + @"*\00000104.wem");
        Assert.Equal([(line.Record.FormKey, "voice")], By(mod, Talk + @"mdvoiceb\00000104.wem", en));
        Assert.Equal([(line.Record.FormKey, "lip")], By(mod, Talk + @"mdvoiceb\00000104.ffxanim", en));
        Assert.Equal(mod.Links.Sum(l => l.Files.Count), mod.Files.Sum(f => mod.NamedBy(f)!.Count()));
        foreach (var of in mod.Links.GroupBy(l => (l.Record.FormKey, l.Copy)))
            Assert.Equal(of.Select(l => (l.Kind, l.Path, l.Files.Count)), mod.LinksOf(of.First().Record, of.Key.Copy, out _).Select(l => (l.Kind, l.Path, l.Files.Count)));
    }

    /// <summary>The index and sf-mod-check's reading may decode an EditorID's bytes differently, so a line is known by its
    /// FormKey. Its letter is given here as UTF-8 and as Windows-1252.</summary>
    [Theory]
    [InlineData(new byte[] { 0xC3, 0xA9 })]
    [InlineData(new byte[] { (byte)'n', 0xE9 })]
    public void A_line_whose_name_has_an_accent_is_checked_like_the_others(byte[] letter)
    {
        using var made = new Mod();
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        var plugin = Talking(made);
        var at = plugin.AsSpan().IndexOf("Md_Line1\0"u8);
        letter.CopyTo(plugin, at + 6);
        made.Write([("MdTalk.esm", plugin), ("MdTalk - Voices_en.ba2", Ba2(Voices("mdvoicea 101")))]);
        using var mod = made.Open();
        Assert.Empty(mod.Problems);
        var found = Answers(mod);
        Assert.Equal(FileState.Found, found[Talk + @"mdvoicea\00000101.wem"].State);
        Assert.Equal(FileState.Missing, found[Talk + @"mdvoiceb\00000102.wem"].State);
    }

    /// <summary>Each language's archive needs every voice file, and a file outside them counts for all languages.</summary>
    [Fact]
    public void Each_language_is_checked_on_its_own()
    {
        using var made = new Mod();
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        made.Write([("MdTalk.esm", Talking(made)), ("MdTalk - Voices_en.ba2", Ba2(Voices("mdvoicea 101", "mdvoicea 102", "mdvoicea 104", "mdvoicea 106"))),
                    ("MdTalk - Voices_de.ba2", Ba2(Voices("mdvoicea 102 wem", "mdvoiceb 104"))), ("MdTalk - Main.ba2", Ba2(Voices("mwvoice 103", "mdvoicea 106")))]);
        using var mod = made.Open();
        var found = Answers(mod);
        const string but = "not in mdtalk - voices_de.ba2, but in mdtalk - voices_en.ba2. The line ";
        Assert.Equal(new(FileState.Missing, but + "is silent for that voice type in that language"), found[Talk + @"mdvoicea\00000101.wem"]);
        Assert.Equal(new(FileState.Missing, but + "plays, but the lips don't move in that language"), found[Talk + @"mdvoicea\00000102.ffxanim"]);
        // no lip animation is asked for where the voice itself is missing
        Assert.All(new[] { @"mdvoicea\00000101.ffxanim", @"mdvoicea\00000102.wem", @"mwvoice\00000103.wem", @"*\00000104.wem", @"mdvoicea\00000106.wem" }, f => Assert.Equal(FileState.Found, found[Talk + f].State));
    }

    /// <summary>A mod without any voice file may be meant that way, so its lines aren't called missing.</summary>
    [Fact]
    public void Dialogue_without_any_voice_file_is_not_called_missing()
    {
        using var made = new Mod();
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        made.Write([("MdTalk.esm", Talking(made))]);
        using var mod = made.Open();
        var found = Answers(mod);
        Assert.All(found.Values, a => Assert.Equal(FileState.NotChecked, a.State));
        Assert.Equal("not found. The mod has no voice files for this plugin, so its dialogue may be meant to have subtitles only", found[Talk + @"*\00000105.wem"].Text);
    }

    /// <summary>When the voice archive can't be read, that is the reason, and not that the mod has no voice files.</summary>
    [Fact]
    public void Dialogue_beside_a_voice_archive_that_cannot_be_read_says_so()
    {
        using var made = new Mod();
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        made.Write([("MdTalk.esm", Talking(made)), ("MdTalk - Voices_en.ba2", NoArchive)]);
        using var mod = made.Open();
        Assert.Equal(new(FileState.NotChecked, "not found, but mdtalk - voices_en.ba2 can't be read"), Answers(mod)[Talk + @"*\00000105.wem"]);
    }

    /// <summary>The voice files may be in a folder that isn't listed, because it is a link.</summary>
    [Fact]
    public void Dialogue_beside_a_folder_that_is_not_listed_says_so()
    {
        using var made = new Mod();
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        made.Write([("MdTalk.esm", Talking(made))]);
        var folder = made.Unpacked();
        var link = Path.Combine(folder, "Sound");
        Link(link, Directory.CreateDirectory(Path.Combine(made.Game.Dir, "Outside")).FullName);
        try
        {
            using var mod = made.Open(folder);
            Assert.Equal(new(FileState.NotChecked, "not found, but some of the mod's files aren't listed"), Answers(mod)[Talk + @"*\00000105.wem"]);
        }
        finally { Directory.Delete(link); }   // a sandbox with a junction in it can't be deleted
    }

    /// <summary>Voice files outside the mod's own list: loose beside a plugin that is opened alone, and in a master's archive.</summary>
    [Fact]
    public void Voice_files_are_looked_for_outside_the_mod_too()
    {
        using var made = new Mod();
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        InData(made, "MdWords - Main.ba2", Ba2([.. Voices("mdvoicea 105"), @"sound\voice\mdwords.esm\mwvoice\00000109.wem"]));
        made.Write([("MdTalk.esm", Talking(made)), ("Sound/Voice/MdTalk.esm/MdVoiceA/00000101.wem", [1]), ("Sound/Voice/MdTalk.esm/MdVoiceA/00000104.wem", [1])]);
        using var mod = made.Open(Path.Combine(made.Unpacked(), "MdTalk.esm"));
        var found = Answers(mod);
        foreach (var file in new[] { @"mdvoicea\00000101.wem", @"*\00000104.wem" })
        {
            Assert.Equal(FileState.Found, found[Talk + file].State);
            Assert.StartsWith("not in the mod, but loose, as ", found[Talk + file].Text);
            Assert.EndsWith(file[^12..], found[Talk + file].Text);
        }
        foreach (var file in new[] { Talk + @"*\00000105.wem", @"sound\voice\mdwords.esm\*\00000109.wem" })
            Assert.Equal(new(FileState.Found, "not in the mod, but in the archive MdWords - Main.ba2, named after MdWords.esm"), found[file]);
    }

    /// <summary>A line of the game leads to the voice files with its number, and one that isn't found is "not checked".</summary>
    [Fact]
    public void A_dialogue_line_of_the_game_leads_to_its_voice_files()
    {
        using var made = new Game();
        var b = BuildKit.Plugin.New("SFBGS003.esm", PluginStyle.Full, "test", "made-up expansion with dialogue");
        var topic = Topic(b, b.Quests.AddNew("Gm_Quest"), "Gm_Topic");
        var (line, gone) = (Line(b, topic, 0x101).FormKey, Line(b, topic, 0x102).FormKey);
        made.Order.Save(b);
        made.Archive("SFBGS003 - Voices_en.ba2", Ba2(@"sound\voice\sfbgs003.esm\one\00000101.wem", @"sound\voice\sfbgs003.esm\two\00000101.wem", @"sound\voice\sfbgs003.esm\two\00000101.ffxanim", @"sound\voice\starfield.esm\one\00000101.wem"));
        using var session = made.Session();
        using var game = made.Open(session);
        (ModLink Link, FileAnswer Answer)[] Of(FormKey key)
        {
            var entry = session.Index.Find(key)!.Value;
            var links = game.LinksOf(entry, entry.Copies[0], out _);
            return [.. links.Zip(game.WhereAre(links))];
        }
        var voice = Of(line)[0];
        Assert.Equal([@"sound\voice\sfbgs003.esm\one\00000101.wem", @"sound\voice\sfbgs003.esm\two\00000101.wem"], voice.Link.Files.Select(f => f.Path));
        Assert.Equal(new(FileState.Found, "in the game's archive sfbgs003 - voices_en.ba2"), voice.Answer);
        Assert.Equal([("lip", FileState.NotChecked), ("lip", FileState.Found)], Of(line)[1..].Select(x => (x.Link.Kind, x.Answer.State)));
        Assert.Equal(new(FileState.NotChecked, "not found. Who speaks a line isn't looked up for the game's own dialogue"), Assert.Single(Of(gone)).Answer);
    }

    /// <summary>Loose files beside a plugin that is opened alone aren't listed as its own, but a record can lead to them.</summary>
    [Fact]
    public void A_plugin_alone_finds_the_loose_files_beside_it()
    {
        using var made = new Mod().Pack();
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        using var mod = made.Open(Path.Combine(made.Unpacked(), "MdMod.esm"));
        var script = Link(mod, made.Misc, "script");
        Assert.Empty(script.Files);
        var answer = Assert.Single(mod.WhereAre([script]));
        Assert.Equal(FileState.Found, answer.State);
        Assert.StartsWith("not in the mod, but loose, as ", answer.Text);
        Assert.EndsWith("Counter.pex", answer.Text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>With no Data folder known, the plugin's own folder stands in for it, and isn't called the game's.</summary>
    [Fact]
    public void Loose_files_in_a_folder_without_the_game_are_not_called_the_games()
    {
        using var made = new Mod().Pack();
        var folder = made.Unpacked();
        File.Copy(made.Game.PluginFile("MdBase.esm"), Path.Combine(folder, "MdBase.esm"));
        using var mod = ModContents.Open(Path.Combine(folder, "MdMod.esm"), new() { DataDir = folder });
        Assert.StartsWith("not in the mod, but loose, as ", Assert.Single(mod.WhereAre([Link(mod, made.Misc, "script")])).Text);
    }

    /// <summary>A stopped search leaves nothing half known: the next one gives the full answer.</summary>
    [Fact]
    public void A_stopped_search_can_be_asked_again()
    {
        using var made = new Mod();
        made.Write([("MdNames.esm", Naming(made, [@"Base\Named.nif"]))]);
        InData(made, "Starfield - Other.ba2", Ba2("a.txt"));
        InData(made, "MdBase - Main.ba2", Ba2("a.txt"));
        InData(made, "MdBase - Main01.ba2", Ba2("meshes\\base\\named.nif"));
        using var mod = made.Open();
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => mod.WhereAre(mod.Links, new At("Looking for files", stop.Cancel), stop.Token));
        Assert.Equal(FileState.Found, Answers(mod)[@"meshes\base\named.nif"].State);
    }

    /// <summary>For the game's records, a file can also be in a mod's archive of the open load order.</summary>
    [Fact]
    public void A_record_of_the_game_leads_to_a_place()
    {
        using var made = new Game();
        made.Archive("SeBase - Main.ba2", Ba2("meshes\\gm\\gone.nif"));
        using var session = made.Session();
        using var game = made.Open(session);
        var misc = session.Index.Find(made.Misc)!.Value;
        FileAnswer[] Of(int copy) => [.. game.WhereAre(game.LinksOf(misc, misc.Copies[copy], out _))];
        Assert.Equal(new(FileState.Found, "in the game's archive starfield - misc.ba2"), Of(0)[0]);
        Assert.Equal([new(FileState.Found, "in the archive SeBase - Main.ba2, named after SeBase.esm")], Of(1));

        made.Archive("SeBase - Main.ba2", Ba2("a.txt"));
        made.Archive("Starfield - Voices_de.ba2", Ba2("meshes\\gm\\gone.nif"));
        using var again = made.Open(session);
        Assert.Equal([new(FileState.NotLoaded, "only in the archive starfield - voices_de.ba2, which nothing in this load order loads")],
            again.WhereAre(again.LinksOf(misc, misc.Copies[1], out _)));
        made.Archive("Starfield - Voices_de.ba2", Ba2("a.txt"));
        using var none = made.Open(session);
        Assert.Equal([new(FileState.Missing, "not in the game's files, nor in those of the open plugins")], none.WhereAre(none.LinksOf(misc, misc.Copies[1], out _)));
    }

    /// <summary>One record asked for gives what joining gave it.</summary>
    [Fact]
    public void One_record_of_a_mod_gives_its_links()
    {
        using var made = new Mod().Pack();
        using var mod = made.Open();
        Assert.True(mod.Joined);
        foreach (var of in mod.Links.GroupBy(l => (l.Record.FormKey, l.Copy)))
            Assert.Equal(of.Select(l => (l.Kind, l.Path, l.Files.Count)), mod.LinksOf(of.First().Record, of.Key.Copy, out _).Select(l => (l.Kind, l.Path, l.Files.Count)));
    }

    /// <summary>The session stays the caller's, a broken archive is named, and a closed session is said.</summary>
    [Fact]
    public void Closing_the_games_files_leaves_the_load_order_open()
    {
        using var made = new Game();
        made.Archive("Starfield - Broken.ba2", "not an archive"u8.ToArray());
        using var session = made.Session();
        var game = made.Open(session);
        Assert.StartsWith("starfield - broken.ba2 can't be read (InvalidDataException: ", Assert.Single(game.Problems));
        Assert.Null(game.Archives.Single(a => a.Path == "starfield - broken.ba2").LoadedBy);
        game.Dispose();
        var misc = session.Index.Find(made.Misc)!.Value;
        Assert.NotNull(session.View(made.Misc));
        session.Dispose();
        Assert.Throws<OperationCanceledException>(() => game.LinksOf(misc, misc.Copies[0], out _));

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        using var again = made.Session();
        Assert.Throws<OperationCanceledException>(() => made.Open(again, cancel.Token));
    }

    [Fact]
    public void A_load_order_without_the_game_has_no_game_files()
    {
        using var order = new Order();
        using var session = order.Open();
        Assert.Equal("none of the game's own plugins is in this load order, so the game's files can't be listed. Open one with Starfield.esm",
            Assert.Throws<SessionException>(() => ModContents.OpenGame(session, [])).Message);

        using var made = new Game();
        foreach (var archive in Directory.GetFiles(made.Order.Data, "*.ba2")) File.Delete(archive);
        using var bare = made.Session();
        using var game = made.Open(bare);
        Assert.StartsWith("None of the game's archives is in ", Assert.Single(game.Problems));
        Assert.Equal(["shatteredspace.esm", "starfield.esm"], game.Files.Select(f => f.Path));
    }

    /// <summary>The runner writes a line per archive, and the names of the records it is asked for.</summary>
    [Fact]
    public void The_runner_lists_the_games_files()
    {
        using var made = new Game();
        var log = new StringWriter();
        var outDir = Path.Combine(made.Order.Dir, "out");
        string[] args = ["--out", outDir, "--data", made.Order.Data, "--plugin", made.Order.PluginFile("ShatteredSpace.esm"), "--game"];
        Assert.Equal(0, Program.Run([.. args, "--tree", made.Misc.ToString()], log));
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "game.json")));
        var archives = json.RootElement.GetProperty("archives").EnumerateArray().ToList();
        var files = archives.Count + json.RootElement.GetProperty("plugins").GetArrayLength() + archives.Sum(a => a.GetProperty("files").GetInt32());
        Assert.Contains($"RESULT: PASS ({files} files, {archives.Count} archives, {archives.Count(a => a.GetProperty("loadedBy").ValueKind == JsonValueKind.Null)} that nothing here loads, "
                        + "3 file names in 1 records, 0 problems", log.ToString());
        Assert.Equal(2, Program.Run([.. args, "--open-only"], log));
        Assert.Contains("RESULT: STOPPED (--game doesn't go with", log.ToString());
        Assert.Equal(2, Program.Run([.. args, "--tree", "FFFFFF:Starfield.esm"], log));
        Assert.Contains("the load order has no such record", log.ToString());
    }

    sealed class At(string phase, Action what) : IProgress<IndexProgress>
    {
        public void Report(IndexProgress value) { if (value.Phase == phase) what(); }
    }

    /// <summary>A file another program holds stays (on Windows; Linux deletes it). The download names its folder, and the
    /// reason for stopping isn't lost.</summary>
    [Fact]
    public void A_file_in_use_does_not_hide_the_result()
    {
        using var made = new Mod().Pack();
        var before = TempFolders();
        string New() => Assert.Single(TempFolders().Except(before));
        FileStream Hold() => new(Directory.GetFiles(New(), "Wave.af", SearchOption.AllDirectories).Single(), FileMode.Open, FileAccess.Read, FileShare.Read);

        var mod = made.Open();
        var temp = New();
        using (Hold()) mod.Dispose();
        Assert.Equal(OperatingSystem.IsWindows() ? temp : null, mod.LeftBehind);
        if (mod.LeftBehind != null) Directory.Delete(temp, true);

        using var cancel = new CancellationTokenSource();
        FileStream? held = null;
        var stopped = Assert.Throws<OperationCanceledException>(() => ModContents.Open(made.Zip, new() { DataDir = made.Game.Data },
            new At("Reading records", () => { held ??= Hold(); cancel.Cancel(); }), cancel.Token));
        held!.Dispose();
        var leftNow = TempFolders().Except(before).SingleOrDefault();
        Assert.Equal(OperatingSystem.IsWindows(), leftNow != null);
        Assert.Equal(leftNow, ModContents.LeftBehindBy(stopped));
        var log = new StringWriter();
        Assert.Equal(2, Program.Stop(log, stopped));
        Assert.Equal(leftNow != null, log.ToString().Contains($"Note: {leftNow} can't be deleted"));
        foreach (var left in TempFolders().Except(before)) Directory.Delete(left, true);
    }

    static string Said(ModContents mod, string path, string? archive = null) => mod.NamedByText(mod.Files.Single(f => f.Path == path && f.Archive == archive));

    const string Others = "A record of the game or of another mod, a script, a mesh, a material or the game itself may use it";
    const string NoneFound = $"No record of the mod was found that names it. {Others}. Not looked for: a record's sounds, faces, material swaps and animation folders";

    /// <summary>A file that no record names says so, and says no more than is known (rule C2). A plugin, an archive and a
    /// file out of the game's reach have their own reasons.</summary>
    [Fact]
    public void A_file_says_how_many_records_name_it_or_why_none_does()
    {
        const string main = @"made up\data\mdmod - main.ba2";
        using var made = new Mod().Pack("Made up/Data/", ("readme.txt", [1]), ("Made up/Data/Extra/Old.ba2", Ba2("scripts\\mdref.pex")), ("Made up/Data/Other - Main.ba2", Ba2("a.nif")));
        using var mod = made.Open();
        Assert.Equal("1 record names it", Said(mod, @"scripts\mdref.pex", main));
        Assert.Equal("2 records name it", Said(mod, @"meshes\md\part.nif", main));
        Assert.Equal(NoneFound, Said(mod, @"sound\unused.wem", main));
        Assert.Equal("a plugin. It holds records, and none names it", Said(mod, @"made up\data\mdmod.esm"));
        const string archive = "an archive. Records name the files in it, not the archive. ";
        Assert.Equal(archive + "MdMod.esm loads it", Said(mod, main));
        Assert.Equal(archive + "None of the mod's plugins loads it, so only another plugin or an INI file can", Said(mod, @"made up\data\other - main.ba2"));
        Assert.Equal(archive + "It isn't at the top of the Data folder, where the game looks for archives", Said(mod, @"made up\data\extra\old.ba2"));
        Assert.Equal("in an archive that isn't at the top of the Data folder, where the game looks for archives, so no record can lead to it", Said(mod, @"scripts\mdref.pex", @"made up\data\extra\old.ba2"));
        Assert.Equal("outside the folder the plugins are in, so no record can lead to it", Said(mod, "readme.txt"));
        // the words and the list never disagree
        Assert.All(mod.Files, f => Assert.Equal(mod.NamedBy(f)!.Any(), char.IsDigit(mod.NamedByText(f)[0])));
    }

    /// <summary>A plugin whose master isn't there is left out and the others open. It may name the file.</summary>
    [Fact]
    public void A_file_that_no_record_names_says_which_plugin_was_not_looked_in()
    {
        using var made = new Mod();
        made.Write([("MdMod.esm", made.Plugin), ("MdTalk.esm", Talking(made)), ("MdMod - Main.ba2", Ba2("scripts\\mdref.pex", "scripts\\other.pex")),
                    ("sound/voice/starfield.esm/one/00000101.wem", [1])]);
        File.Delete(made.Game.PluginFile("MdWords.esm"));
        using var mod = made.Open();
        Assert.Equal(["MdBase.esm", "MdMod.esm"], mod.Session!.Plugins);
        Assert.Equal("1 record names it", Said(mod, @"scripts\mdref.pex", "mdmod - main.ba2"));
        Assert.Equal(NoneFound.Replace("Not looked for: ", "Not looked for: the records of MdTalk.esm, which couldn't be opened, "), Said(mod, @"scripts\other.pex", "mdmod - main.ba2"));
        Assert.EndsWith("No record of the mod was found that names it. Not looked for: the records of MdTalk.esm, which couldn't be opened", Said(mod, @"sound\voice\starfield.esm\one\00000101.wem"));
    }

    /// <summary>The window's other counts are written the same way on every PC.</summary>
    [Fact]
    public void A_count_does_not_follow_the_PCs_language()
    {
        using var made = new Mod();
        var m = BuildKit.Plugin.New("MdMany.esm", PluginStyle.Medium, "test", "made-up plugin");
        for (int i = 0; i < 1234; i++) m.MiscItems.AddNew($"Md_Misc{i}").Model = new Model { File = @"Md\Part.nif" };
        made.Game.Save(m);
        made.Write([("MdMany.esm", File.ReadAllBytes(made.Game.PluginFile("MdMany.esm"))), ("MdMany - Main.ba2", Ba2("meshes\\md\\part.nif"))]);
        using var mod = made.Open();
        var before = System.Globalization.CultureInfo.CurrentCulture;
        var dots = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();   // Linux may have no German
        dots.NumberFormat.NumberGroupSeparator = ".";
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = dots;
            Assert.Equal("1,234 records name it", Said(mod, @"meshes\md\part.nif", "mdmany - main.ba2"));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    /// <summary>One record that names a file twice counts once.</summary>
    [Fact]
    public void A_record_counts_once_for_a_file()
    {
        using var made = new Mod();
        var m = BuildKit.Plugin.New("MdTwice.esm", PluginStyle.Light, "test", "made-up mod");
        var twice = m.Statics.AddNew("Md_Twice");
        twice.Model = new Model { File = @"Md\One.agx" };
        twice.Components.Add(new AnimationGraphComponent { ANAM = @"Md\One.agx" });
        made.Game.Save(m);
        made.Write([("MdTwice.esm", File.ReadAllBytes(made.Game.PluginFile("MdTwice.esm"))), ("Meshes/Md/One.agx", [1])]);
        using var mod = made.Open();
        Assert.Equal([(twice.FormKey, "model"), (twice.FormKey, "animation")], By(mod, @"meshes\md\one.agx"));
        Assert.Equal("1 record names it", Said(mod, @"meshes\md\one.agx"));
    }

    [Fact]
    public void A_mod_whose_records_are_not_joined_says_so_for_each_file()
    {
        using var made = new Mod();
        made.Write([("My Mod/Scripts/A.pex", [1])]);
        using (var none = made.Open()) Assert.Equal($"The mod has no plugin, so it has no records. {Others}", Said(none, @"my mod\scripts\a.pex"));
        made.Write([("A/MdMod.esm", made.Plugin), ("A/MdMod - Main.ba2", Ba2("scripts\\mdref.pex")), ("B/MdMod.esm", made.Plugin)]);
        using (var options = made.Open())
        {
            Assert.Equal("not looked for, because the mod's plugins are in several folders", Said(options, @"scripts\mdref.pex", @"a\mdmod - main.ba2"));
            Assert.EndsWith(". MdMod.esm loads it", Said(options, @"a\mdmod - main.ba2"));
        }
        using var game = new Game();
        using var session = game.Session();
        using var files = game.Open(session);
        Assert.Equal("not looked for, because reading all the game's records takes too long", Said(files, @"meshes\gm\part.nif", "starfield - misc.ba2"));
        Assert.EndsWith(". Starfield.esm loads it", Said(files, "starfield - misc.ba2"));
        Assert.EndsWith(". Nothing in this load order loads it", Said(files, "starfield - voices_de.ba2"));
        Assert.StartsWith("a plugin. ", Said(files, "starfield.esm"));
    }

    /// <summary>A voice file in another plugin's folder is for a line of that plugin. Any other file there, and one in the
    /// mod's own folder, gets the usual line.</summary>
    [Fact]
    public void A_voice_file_for_another_plugins_line_says_whose_it_is()
    {
        const string theirs = @"sound\voice\starfield.esm\one\", rest = " for a line of starfield.esm, as its folder says. Loaded after that plugin's own file of this name, it replaces it. No record of the mod was found that names it";
        using var made = new Mod().Pack("", [.. new[] { theirs + "00000101.wem", theirs + "00000101.ffxanim", theirs + "hello.wem", @"sound\voice\mdmod.esm\one\00000101.wem", @"sound\voice\notes\one\00000101.wem" }
            .Select(f => (f.Replace('\\', '/'), new byte[] { 1 }))]);
        using var mod = made.Open();
        Assert.Equal("a voice file" + rest, Said(mod, theirs + "00000101.wem"));
        Assert.Equal("a lip animation" + rest, Said(mod, theirs + "00000101.ffxanim"));
        Assert.All(new[] { theirs + "hello.wem", @"sound\voice\mdmod.esm\one\00000101.wem", @"sound\voice\notes\one\00000101.wem" }, f => Assert.Equal(NoneFound, Said(mod, f)));
    }

    /// <summary>The runner writes both directions, and its counts are the report's own (rule T4).</summary>
    [Fact]
    public void The_runner_writes_both_directions()
    {
        using var made = new Mod().Pack();
        var log = new StringWriter();
        var outDir = Path.Combine(made.Game.Dir, "out");
        Assert.Equal(0, Program.Run(["--out", outDir, "--data", made.Game.Data, "--mod", made.Zip], log));
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "mod.json")));
        var files = json.RootElement.GetProperty("files").EnumerateArray().ToList();
        var links = json.RootElement.GetProperty("links").EnumerateArray().ToList();
        Assert.Contains($"RESULT: PASS ({files.Count} files, {files.Count(f => f.GetProperty("namedBy").GetArrayLength() == 0)} that no record names, "
                        + $"{links.Count} file names in records, {links.Count(l => l.GetProperty("files").GetArrayLength() == 0)} not in the mod, "
                        + $"{links.Count(l => l.GetProperty("state").GetString() == "Missing")} missing, {links.Count(l => l.GetProperty("state").GetString() == "NotChecked")} not checked, 0 problems", log.ToString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("findings").ValueKind);   // not asked for
        Assert.Equal(NoneFound, files.Single(f => f.GetProperty("path").GetString() == @"sound\unused.wem").GetProperty("namedByText").GetString());
        Assert.Equal(2, Program.Run(["--out", outDir, "--data", made.Game.Data, "--mod", made.Zip, "--open-only"], log));
        Assert.Contains("RESULT: STOPPED (--mod goes only with", log.ToString());
        Assert.Equal(2, Program.Run(["--out", outDir, "--data", made.Game.Data, "--plugin", made.Game.PluginFile("MdBase.esm"), "--triage"], log));
        Assert.Contains("RESULT: STOPPED (--triage goes only with --mod)", log.ToString());
    }

    [Fact]
    public void The_runner_writes_triages_findings()
    {
        using var made = ForTriage();
        var log = new StringWriter();
        var outDir = Path.Combine(made.Game.Dir, "out");
        Assert.Equal(0, Program.Run(["--out", outDir, "--data", made.Game.Data, "--mod", made.Zip, "--triage"], log));
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "mod.json")));
        var looks = json.RootElement.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("look").GetBoolean()).ToList();
        Assert.Contains($", triage: {looks.Count(l => l)} to look at, {looks.Count(l => !l)} notes, 0 parts incomplete, ", log.ToString());
        Assert.Contains(true, looks);
    }

    /// <summary>The usual download with something for most parts of triage, and a made-up game to compare it with: scripts
    /// that can't be read (loose, and in the archive under a name with an escape character), an archive no plugin loads,
    /// a folder the game doesn't read, and a program file that isn't one.</summary>
    static Mod ForTriage(string folder = "")
    {
        var made = new Mod().Pack(folder, (folder + "Other - Main.ba2", Ba2("scripts\\a\u001b.pex")), (folder + "Docs/readme.txt", [1]), (folder + "SFSE/Plugins/Md.dll", [1]));
        var game = BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up game");
        game.MiscItems.AddNew("Gm_Misc");
        made.Game.Save(game);
        File.WriteAllBytes(made.Game.PluginFile("Starfield - Misc.ba2"), Ba2("scripts\\md\\counter.pex"));   // the mod replaces it
        return made;
    }

    /// <summary>Some lines of triage say how long it took ("in 0.05 s").</summary>
    static string Untimed(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\bin [\d.,]+ s\b", "in a time");
    static ModFinding Untimed(ModFinding f) => f with { Text = Untimed(f.Text) };

    /// <summary>The findings are the ones the triage command writes for the same input, in the same order.</summary>
    [Theory]
    [InlineData("download", "")]
    [InlineData("download", "Made up/Data/")]
    [InlineData("folder", "")]
    [InlineData("folder", "Data/")]
    [InlineData("plugin", "")]
    [InlineData("options", "A/")]   // plugins in two folders, which triage copies together to compare them
    public void Findings_are_what_the_triage_command_says(string kind, string inside)
    {
        using var made = ForTriage(inside);
        if (kind == "options")
        {
            using var zip = ZipFile.Open(made.Zip, ZipArchiveMode.Update);
            using var to = zip.CreateEntry("B/MdBase.esm").Open();
            to.Write(File.ReadAllBytes(made.Game.PluginFile("MdBase.esm")));
        }
        using var apart = new Sandbox();   // the command takes nothing that is in the game's folder
        var isZip = kind is "download" or "options";
        var path = Path.Combine(apart.Dir, isZip ? "made up mod.zip" : "Made Up Mod");
        if (isZip) File.Copy(made.Zip, path); else ZipFile.ExtractToDirectory(made.Zip, path);
        if (kind == "plugin") path = Path.Combine(path, "MdMod.esm");
        var outDir = Path.Combine(apart.Dir, "report");
        Assert.Equal(0, TriageCommand.Run([path, "--game", made.Game.Data, "--out", outDir, "--quiet"], "test", ""));
        using var json = JsonDocument.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(outDir, "*.json"))));
        var command = json.RootElement.GetProperty("findings").EnumerateArray()
            .Select(f => (f.GetProperty("level").GetString() == "LOOK", f.GetProperty("section").GetString(), SafeText.OneLine(f.GetProperty("file").GetString()), Untimed(SafeText.OneLine(f.GetProperty("text").GetString())!))).ToList();

        using var mod = made.Open(path);
        var before = TempFolders();
        var found = mod.Triage();
        Assert.Equal(command, found.Findings.Select(f => (f.Look, (string?)f.Section, (string?)f.File, Untimed(f.Text))));
        Assert.Empty(found.Incomplete);
        Assert.Empty(json.RootElement.GetProperty("incomplete").EnumerateArray());
        Assert.Equal(found.Findings.Select(Untimed), mod.Triage().Findings.Select(Untimed));   // a second run adds nothing to the first
        Assert.Empty(TempFolders().Except(before));
        // each leads to its file, but for those about a folder or the whole mod
        Assert.All(found.Findings, f => Assert.Equal(f.File == "" || f.File.EndsWith('\\'), f.On == null));
        Assert.All(found.Findings.Where(f => f.On != null), f => Assert.Contains(f.On!, mod.Files));
    }

    /// <summary>The triage command's fix is its own --game option, which this app doesn't have.</summary>
    [Fact]
    public void Findings_without_the_game_name_this_apps_option()
    {
        using var made = new Mod().Pack();
        using var mod = made.Open();
        var found = mod.Triage().Findings;
        Assert.DoesNotContain(found, f => f.Text.Contains("--game", StringComparison.Ordinal));
        Assert.Equal(["Plugins", "Replaces vanilla", "Scripts"], found.Where(f => f.Text.Contains("start again with --data", StringComparison.Ordinal)).Select(f => f.Section).Order(StringComparer.Ordinal));

        // a master that may be installed, in a folder nobody named
        using var alone = ModContents.Open(made.Zip, new() { DataDir = Path.Combine(made.Game.Dir, "none") });
        var master = Assert.Single(alone.Triage().Findings, f => f.Text.StartsWith("needs the master MdBase.esm", StringComparison.Ordinal));
        Assert.Contains("isn't in the mod, and no game was found to look for it in (start again with --data", master.Text);
        Assert.DoesNotContain("given game folder", master.Text);
    }

    [Fact]
    public void Findings_lead_to_their_files()
    {
        using var made = ForTriage();
        using var mod = made.Open();
        var found = mod.Triage().Findings;
        (string, string?) On(string section, string file) => found.Where(f => f.Section == section && f.File == file && f.Look).Select(f => (f.On!.Path, f.On.Archive)).Distinct().Single();
        Assert.Equal((@"scripts\md\counter.pex", null), On("Scripts", @"scripts\md\counter.pex"));
        Assert.Equal((@"scripts\md\counter.pex", null), On("Replaces vanilla", @"scripts\md\counter.pex"));
        Assert.Equal((@"scripts\mdref.pex", "mdmod - main.ba2"), On("Scripts", @"mdmod - main.ba2:scripts\mdref.pex"));
        Assert.Equal((@"scripts\a\u001b.pex", "other - main.ba2"), On("Scripts", @"other - main.ba2:scripts\a\u001b.pex"));   // the escape character as a code (rule T6)
        Assert.Equal(("other - main.ba2", null), On("Files", "other - main.ba2"));
        Assert.Equal((@"sfse\plugins\md.dll", null), On("Binaries", @"sfse\plugins\md.dll"));
        Assert.Null(Assert.Single(found, f => f.File == @"docs\").On);
        Assert.DoesNotContain(found, f => f.Text.Contains('\u001b') || f.File.Contains('\u001b'));
    }

    /// <summary>A part of triage that fails is named, and the others still give their findings.</summary>
    [Fact]
    public void A_part_of_triage_that_stops_is_named()
    {
        using var made = ForTriage();
        using var mod = made.Open();
        var whole = mod.Triage();
        var at = TriageCommand.Sections.FindIndex(s => s.Name == "Plugins");
        var real = TriageCommand.Sections[at];
        TriageCommand.Sections[at] = ("Plugins", _ => throw new InvalidDataException("made\nup"));
        try
        {
            var cut = mod.Triage();
            Assert.Equal(@"Plugins: stopped early (InvalidDataException: made\nup)", Assert.Single(cut.Incomplete));
            Assert.Equal(whole.Findings.Where(f => f.Section != "Plugins").Select(Untimed), cut.Findings.Select(Untimed));
            Assert.NotEqual(whole.Findings.Count, cut.Findings.Count);
        }
        finally { TriageCommand.Sections[at] = real; }
    }

    /// <summary>Closing the mod waits for triage, which reads the unpacked files that closing deletes.</summary>
    [Fact]
    public async Task Closing_waits_for_triage()
    {
        using var made = ForTriage();
        var mod = made.Open();
        Task? closing = null;
        bool waited = false;
        mod.Triage(new Now(p =>
        {
            if (closing != null) return;
            closing = Task.Run(mod.Dispose);
            waited = !closing.Wait(300);
        }));
        await closing!;
        Assert.True(waited);
        Assert.Null(mod.LeftBehind);
    }

    [Fact]
    public void Triage_stops_when_asked_and_refuses_the_game()
    {
        using var made = ForTriage();
        var mod = made.Open();
        using var cancel = new CancellationTokenSource();
        var before = TempFolders();
        var parts = new List<string>();
        Assert.Throws<OperationCanceledException>(() => mod.Triage(new Now(p => { parts.Add(p.Plugin); if (parts.Count == 2) cancel.Cancel(); }), cancel.Token));
        Assert.Equal(["Files", "Menu files (SWF)"], parts);
        Assert.Empty(TempFolders().Except(before));
        mod.Dispose();
        Assert.Throws<OperationCanceledException>(() => mod.Triage());

        using var game = new Game();
        using var session = game.Session();
        using var open = game.Open(session);
        Assert.StartsWith("triage looks over a mod, not the game itself", Assert.Throws<SessionException>(() => open.Triage()).Message);
    }

    /// <summary>A file in triage's work folder that another program holds (a virus scanner): the result names the folder,
    /// and so does a triage that was stopped.</summary>
    [Fact]
    public void Triage_names_a_work_folder_that_stays()
    {
        if (!OperatingSystem.IsWindows()) return;   // elsewhere an open file can be deleted
        using var made = ForTriage();
        using var mod = made.Open();
        var before = TempFolders();
        FileStream? held = null;
        Now Hold(Action then) => new(_ =>
        {
            held ??= new(Path.Combine(TempFolders().Except(before).Single(), "held.txt"), FileMode.Create, FileAccess.Write, FileShare.None);
            then();
        });
        string Left()
        {
            held!.Dispose();
            held = null;
            var left = TempFolders().Except(before).Single();
            Directory.Delete(left, true);
            return left;
        }
        var result = mod.Triage(Hold(() => { }));
        Assert.Equal(Left(), result.LeftBehind);
        using var cancel = new CancellationTokenSource();
        var stopped = Assert.Throws<OperationCanceledException>(() => mod.Triage(Hold(cancel.Cancel), cancel.Token));
        Assert.Equal(Left(), ModContents.LeftBehindBy(stopped));
        Assert.Null(mod.Triage().LeftBehind);
    }

    /// <summary>Progress told at once: Progress&lt;T&gt; tells it later, on another thread.</summary>
    sealed class Now(Action<IndexProgress> tell) : IProgress<IndexProgress>
    {
        public void Report(IndexProgress value) => tell(value);
    }
}

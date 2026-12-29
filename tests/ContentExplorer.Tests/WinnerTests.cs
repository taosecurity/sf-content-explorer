using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BuildKit;
using ContentExplorer.Core;
using ContentExplorer.Coverage;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using SfModCheck;
using Order = ContentExplorer.Tests.SessionTests.Order;

namespace ContentExplorer.Tests;

/// <summary>Which copy of a mod's file the game uses, in a made-up load order: WnFirst.esm, WnMod.esm (the mod) and
/// WnLast.esm, after an archive of the game that an INI file lists.</summary>
public class WinnerTests
{
    sealed class Setup : IDisposable
    {
        public readonly Order Game = new();
        public string Folder => Path.Combine(Game.Dir, "Mods", "Made Up Mod");
        public string Ini => Path.Combine(Game.Dir, "Starfield.ini");

        /// <summary>The mod in a folder of its own, and installed: its plugin and archives are in the Data folder too.</summary>
        public Setup(params (string Name, byte[] Data)[] mod)
        {
            foreach (var name in (string[])["WnFirst.esm", "WnMod.esm", "WnLast.esm"])
            {
                var plugin = Plugin.New(name, PluginStyle.Light, "test", "made-up plugin");
                plugin.MiscItems.AddNew("Wn_" + name[..^4]);
                Game.Save(plugin);
            }
            Game.Activate("WnFirst.esm", "WnMod.esm", "WnLast.esm");
            Mod("WnMod.esm", File.ReadAllBytes(Game.PluginFile("WnMod.esm")));
            foreach (var (name, data) in mod)
            {
                Mod(name, data);
                if (name.EndsWith(".ba2")) Data(name, data);
            }
            LooseFilesReplace(false);
        }

        static void Write(string folder, string name, byte[] data)
        {
            var file = Path.Combine([folder, .. name.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
        }
        public void Mod(string name, byte[] data) => Write(Folder, name, data);
        public void Data(string name, byte[] data) => Write(Game.Data, name, data);

        public void LooseFilesReplace(bool yes) => File.WriteAllText(Ini, "[Archive]\nsResourceArchiveList=Starfield - Misc.ba2\n"
            + (yes ? "bInvalidateOlderFiles=1\nsResourceDataDirsFinal=\n" : "sResourceDataDirsFinal=STRINGS\\\n"));

        public ModContents Open(string? path = null) => ModContents.Open(path ?? Folder, new() { DataDir = Game.Data });
        public ModWinners Winners(ModContents mod, SessionInput? where = null)
        {
            using var order = ContentSession.Open(where ?? new() { DataDir = Game.Data, PluginsTxt = Game.PluginsTxt });
            return mod.Winners(mod.Files, order, [Ini]);
        }
        public Dictionary<string, FileWinner> Answers()
        {
            using var mod = Open();
            return ByPath(mod, Winners(mod));
        }
        public void Dispose() => Game.Dispose();
    }

    /// <summary>By path, with the archive before it for a file in one.</summary>
    static Dictionary<string, FileWinner> ByPath(ModContents mod, ModWinners winners) =>
        mod.Files.Zip(winners.Files).ToDictionary(x => (x.First.Archive == null ? "" : x.First.Archive + ":") + x.First.Path, x => x.Second);

    /// <summary>An archive with these names, whose files are empty.</summary>
    static byte[] Typed(string type, params string[] names)
    {
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write("BTDX"u8);
        w.Write(2u);
        w.Write(Encoding.ASCII.GetBytes(type));
        w.Write((uint)names.Length);
        w.Write((ulong)(32 + 36 * names.Length));
        w.Write(new byte[8 + 36 * names.Length]);
        foreach (var n in names.Select(Encoding.UTF8.GetBytes))
        {
            w.Write((ushort)n.Length);
            w.Write(n);
        }
        return file.ToArray();
    }
    static byte[] Ba2(params string[] names) => Typed("GNRL", names);

    const string Main = "wnmod - main.ba2:";
    const string Rule = "a loose file replaces an archive's copy only when an INI file sets bInvalidateOlderFiles=1 and an empty sResourceDataDirsFinal= under [Archive], and the INI files read don't";

    /// <summary>Of the archives, the last one the load order loads wins, and the game's own come first.</summary>
    [Fact]
    public void The_last_archive_wins()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("Meshes/Only.nif", "meshes\\games.nif", "meshes\\both.nif", "meshes\\lost.nif")));
        made.Data("Starfield - Misc.ba2", Ba2("meshes\\games.nif", "meshes\\both.nif", "meshes\\lost.nif"));
        made.Data("WnFirst - Main.ba2", Ba2("meshes\\both.nif"));
        made.Data("WnLast - Main.ba2", Ba2("meshes\\lost.nif"));
        var found = made.Answers();
        Assert.Equal(new(WinState.Wins, "the only copy in this load order", "WnMod - Main.ba2"), found[Main + "meshes\\only.nif"]);
        Assert.Equal(new(WinState.Wins, "overwrites the game's copy in Starfield - Misc.ba2", "WnMod - Main.ba2"), found[Main + "meshes\\games.nif"]);
        Assert.Equal(new(WinState.Wins, "overwrites the game's copy in Starfield - Misc.ba2 and the copy in WnFirst - Main.ba2", "WnMod - Main.ba2"), found[Main + "meshes\\both.nif"]);
        Assert.Equal(new(WinState.Overwritten, "overwritten by the copy in WnLast - Main.ba2", "WnLast - Main.ba2"), found[Main + "meshes\\lost.nif"]);
        Assert.Equal(new(WinState.NoContest, "a plugin. It is in this load order, and each of its records has its own winner", null), found["wnmod.esm"]);
        Assert.Equal(new(WinState.NoContest, "an archive: loaded, named after WnMod.esm", null), found["wnmod - main.ba2"]);

        made.Game.Activate("WnLast.esm", "WnMod.esm", "WnFirst.esm");   // the order decides, not the names
        found = made.Answers();
        Assert.Equal(WinState.Wins, found[Main + "meshes\\lost.nif"].State);
        Assert.Equal(WinState.Overwritten, found[Main + "meshes\\both.nif"].State);
    }

    /// <summary>A loose file beats an archive for sure only with the two INI settings.</summary>
    [Fact]
    public void A_loose_file_beats_an_archive_only_with_the_INI_settings()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("meshes\\a.nif", "meshes\\lost.nif")), ("Meshes\\Mine.nif", [1]), ("Meshes\\Alone.nif", [2]));
        made.Data("Starfield - Misc.ba2", Ba2("meshes\\mine.nif"));
        made.Data("WnLast - Main.ba2", Ba2("meshes\\lost.nif"));
        foreach (var (name, data) in ((string, byte)[])[("Meshes\\Mine.nif", 1), ("Meshes\\Alone.nif", 2), ("Meshes\\A.nif", 3), ("Meshes\\Lost.nif", 4)]) made.Data(name, [data]);
        string In(string name) => Path.Combine(made.Game.Data, "meshes", name);

        void Same(FileWinner expected, FileWinner actual)   // the path's own spelling is the disk's
        {
            Assert.Equal((expected.State, expected.Text), (actual.State, actual.Text));
            Assert.Equal(expected.Winner, actual.Winner, ignoreCase: true);
        }
        var found = made.Answers();
        Same(new(WinState.Uncertain, "overwritten by the loose file in the Data folder, or not: " + Rule, In("a.nif")), found[Main + "meshes\\a.nif"]);
        Same(new(WinState.Overwritten, "overwritten by the copy in WnLast - Main.ba2, or by the loose file in the Data folder", In("lost.nif")), found[Main + "meshes\\lost.nif"]);
        Same(new(WinState.Uncertain, "overwrites the game's copy in Starfield - Misc.ba2, or not: " + Rule, In("mine.nif")), found["meshes\\mine.nif"]);
        Same(new(WinState.Wins, "the only copy in this load order", In("alone.nif")), found["meshes\\alone.nif"]);

        made.LooseFilesReplace(true);
        found = made.Answers();
        Same(new(WinState.Overwritten, "overwritten by the loose file in the Data folder", In("a.nif")), found[Main + "meshes\\a.nif"]);
        Same(new(WinState.Overwritten, "overwritten by the loose file in the Data folder", In("lost.nif")), found[Main + "meshes\\lost.nif"]);
        Same(new(WinState.Wins, "overwrites the game's copy in Starfield - Misc.ba2", In("mine.nif")), found["meshes\\mine.nif"]);
    }

    /// <summary>A copy the load order doesn't have never wins there, and the answer names what the game uses.</summary>
    [Fact]
    public void A_mod_that_is_not_in_the_load_order_wins_nothing()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("meshes\\games.nif", "meshes\\only.nif")), ("Meshes\\Loose.nif", [1]), ("Meshes\\Gone.nif", [1]));
        made.Data("Starfield - Misc.ba2", Ba2("meshes\\games.nif"));
        made.Data("Meshes\\Loose.nif", [2]);   // as long as the mod's, with other contents
        made.Game.Activate("WnFirst.esm", "WnLast.esm");
        var found = made.Answers();
        Assert.Equal(new(WinState.NotThere, "not in this load order: this load order doesn't load the archive. The game uses the game's copy in Starfield - Misc.ba2", "Starfield - Misc.ba2"), found[Main + "meshes\\games.nif"]);
        Assert.Equal(new(WinState.NotThere, "not in this load order: this load order doesn't load the archive. No copy of the file was found there", null), found[Main + "meshes\\only.nif"]);
        Assert.Equal((WinState.NotThere, "not in this load order: the loose file of this name has other contents, so it is another mod's or another version. The game uses the loose file in the Data folder"),
            (found["meshes\\loose.nif"].State, found["meshes\\loose.nif"].Text));
        Assert.Equal(new(WinState.NotThere, "not in this load order: this load order has no loose file of this name. No copy of the file was found there", null), found["meshes\\gone.nif"]);
        Assert.Equal("a plugin. It isn't in this load order", found["wnmod.esm"].Text);
        Assert.Equal("an archive: this load order doesn't load the archive", found["wnmod - main.ba2"].Text);
    }

    /// <summary>The answers are about the installed copy of an archive, and a note says so when it is another version.</summary>
    [Fact]
    public void Another_version_of_an_archive_is_noted()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("meshes\\a.nif", "meshes\\new.nif")));
        using var mod = made.Open();
        Assert.Empty(made.Winners(mod).Notes);
        made.Data("WnMod - Main.ba2", Ba2("meshes\\a.nif"));
        var winners = made.Winners(mod);
        Assert.Equal(["The load order has another version of wnmod - main.ba2 (its size differs), and the answers for the files in it are about that one"], winners.Notes);
        var found = ByPath(mod, winners);
        Assert.Equal(WinState.Wins, found[Main + "meshes\\a.nif"].State);
        Assert.Equal("not in this load order: the WnMod - Main.ba2 of this load order doesn't hold it, so it is another version. No copy of the file was found there", found[Main + "meshes\\new.nif"].Text);
    }

    /// <summary>A texture archive gives the game only textures, in the mod and elsewhere. Another language's voices don't
    /// load.</summary>
    [Fact]
    public void An_archive_the_game_takes_nothing_from_does_not_win()
    {
        using var made = new Setup(("WnMod - Textures.ba2", Typed("DX10", "textures\\a.dds", "meshes\\a.nif")), ("WnMod - Main.ba2", Ba2("meshes\\b.nif")), ("WnMod - Voices_de.ba2", Ba2("sound\\hallo.wem")));
        made.Data("WnLast - Textures.ba2", Typed("DX10", "meshes\\b.nif"));
        made.Data("WnFirst - Main.ba2", Ba2("meshes\\a.nif"));
        var found = made.Answers();
        Assert.Equal(WinState.Wins, found["wnmod - textures.ba2:textures\\a.dds"].State);
        Assert.Equal(new(WinState.NotThere, "not in this load order: the game takes only .dds files from a texture archive. The game uses the copy in WnFirst - Main.ba2", "WnFirst - Main.ba2"), found["wnmod - textures.ba2:meshes\\a.nif"]);
        Assert.Equal(new(WinState.Wins, "the only copy in this load order", "WnMod - Main.ba2"), found[Main + "meshes\\b.nif"]);
        Assert.Equal("not in this load order: the archive holds voices of another language, and English is assumed. No copy of the file was found there", found["wnmod - voices_de.ba2:sound\\hallo.wem"].Text);
    }

    /// <summary>A plugin's archive whose name goes on with another word than the game looks for is loaded only by an INI
    /// file.</summary>
    [Fact]
    public void An_archive_the_game_does_not_look_for_wins_only_when_an_INI_file_lists_it()
    {
        using var made = new Setup(("WnMod - Meshes.ba2", Ba2("meshes\\a.nif")), ("WnMod - Main.ba2", Ba2("meshes\\b.nif")));
        made.Data("WnFirst - Main.ba2", Ba2("meshes\\a.nif"));
        made.Data("WnLast - Meshes.ba2", Ba2("meshes\\b.nif"));
        var found = made.Answers();
        Assert.Equal(new(WinState.NotThere, "not in this load order: this load order doesn't load the archive. The game uses the copy in WnFirst - Main.ba2", "WnFirst - Main.ba2"), found["wnmod - meshes.ba2:meshes\\a.nif"]);
        Assert.Equal("an archive: this load order doesn't load the archive", found["wnmod - meshes.ba2"].Text);
        Assert.Equal(new(WinState.Wins, "the only copy in this load order", "WnMod - Main.ba2"), found[Main + "meshes\\b.nif"]);

        File.WriteAllText(made.Ini, "[Archive]\nsResourceArchiveList=Starfield - Misc.ba2, WnMod - Meshes.ba2\n");
        Assert.StartsWith("an archive: loaded, ", made.Answers()["wnmod - meshes.ba2"].Text);
    }

    /// <summary>A console's archive sorts after the PC's of the same name, and the PC game doesn't open it.</summary>
    [Fact]
    public void A_console_archive_does_not_win()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("meshes\\a.nif")), ("WnMod - Main_xbox.ba2", Ba2("meshes\\a.nif")));
        made.Data("WnLast - Main_ps.ba2", Ba2("meshes\\a.nif"));
        var found = made.Answers();
        Assert.Equal(new(WinState.Wins, "the only copy in this load order", "WnMod - Main.ba2"), found[Main + "meshes\\a.nif"]);
        Assert.Equal(WinState.NotThere, found["wnmod - main_xbox.ba2:meshes\\a.nif"].State);
    }

    /// <summary>The note is about an archive the game can load, not about one of the same name in an options folder.</summary>
    [Fact]
    public void An_archive_the_game_cannot_reach_is_no_other_version()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("meshes\\a.nif")));
        made.Mod("Options\\WnMod - Main.ba2", Ba2("meshes\\a.nif", "meshes\\more.nif"));
        using var mod = made.Open();
        Assert.Empty(made.Winners(mod).Notes);
    }

    /// <summary>An archive that can't be read may hide the winner, but not when it loads before the mod's (rule C2).</summary>
    [Fact]
    public void An_archive_that_cannot_be_read_leaves_the_winner_open()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("meshes\\a.nif")), ("Meshes\\Mine.nif", [1]));
        made.Data("Meshes\\Mine.nif", [1]);
        FileWinner Of(string archive, byte[] data, string path, out IReadOnlyList<string> notes)
        {
            made.Data(archive, data);
            using var mod = made.Open();
            var winners = made.Winners(mod);
            File.Delete(made.Game.PluginFile(archive));
            notes = winners.Notes;
            return ByPath(mod, winners)[path];
        }
        var cut = Ba2("meshes\\a.nif")[..^3];   // its type can be read, and its names can't
        const string open = "the only copy in this load order, as far as can be read: WnLast - Main.ba2 can't be read and may hold a copy that wins";
        Assert.Equal(new(WinState.Uncertain, open, "WnMod - Main.ba2"), Of("WnLast - Main.ba2", cut, Main + "meshes\\a.nif", out var notes));
        Assert.StartsWith("WnLast - Main.ba2 can't be read (", Assert.Single(notes));
        Assert.Equal((WinState.Uncertain, open), Of("WnLast - Main.ba2", "not an archive"u8.ToArray(), Main + "meshes\\a.nif", out _) is var x ? (x.State, x.Text) : default);
        Assert.Equal(WinState.Uncertain, Of("WnFirst - Main.ba2", cut, "meshes\\mine.nif", out _).State);
        Assert.Equal(WinState.Wins, Of("WnFirst - Main.ba2", cut, Main + "meshes\\a.nif", out notes).State);
        Assert.Single(notes);
        Assert.Equal(WinState.Wins, Of("WnLast - Backup.ba2", "not an archive"u8.ToArray(), Main + "meshes\\a.nif", out notes).State);   // the game doesn't look for it
        Assert.Empty(notes);
        made.LooseFilesReplace(true);
        Assert.Equal(WinState.Wins, Of("WnLast - Main.ba2", cut, "meshes\\mine.nif", out _).State);
    }

    /// <summary>In a Mod Organizer 2 profile the first folder that has a loose file wins, and the mod may be one of them.</summary>
    [Fact]
    public void The_first_mod_folder_wins()
    {
        using var made = new Setup();
        var mo2 = Path.Combine(made.Game.Dir, "MO2");
        string In(string mod, string name, byte data)
        {
            var file = Path.Combine(mo2, "mods", mod, "meshes", name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, [data]);
            return file;
        }
        var (lost, won, over) = (In("Mine", "lost.nif", 1), In("Mine", "won.nif", 1), In("Other", "lost.nif", 2));
        made.Data("Meshes\\Won.nif", [3]);
        var profile = Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Default")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\nselected_profile=Default\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "+Other\n+Mine\n");   // the first line has the highest priority
        File.Copy(made.Game.PluginsTxt, Path.Combine(profile, "plugins.txt"));
        using var mod = made.Open(Path.Combine(mo2, "mods", "Mine"));
        var winners = made.Winners(mod, new() { DataDir = made.Game.Data, Mo2 = mo2 });
        var found = ByPath(mod, winners);
        Assert.Equal(new(WinState.Overwritten, $"overwritten by the loose file {over}", over), found["meshes\\lost.nif"]);
        Assert.Equal(new(WinState.Wins, "overwrites the loose file in the Data folder", won), found["meshes\\won.nif"]);
        Assert.StartsWith("The Mod Organizer 2 profile's own INI files aren't read", Assert.Single(winners.Notes));
        Assert.NotEqual(lost, over);
    }

    /// <summary>Opened plugins aren't a load order, and files the game can't reach have no winner.</summary>
    [Fact]
    public void What_cannot_be_told_is_said()
    {
        using var made = new Setup(("Sub\\WnMod - Main.ba2", Ba2("meshes\\a.nif")));
        using (var mod = made.Open())
        {
            var winners = made.Winners(mod, new() { DataDir = made.Game.Data, Plugins = [made.Game.PluginFile("WnMod.esm")] });
            Assert.Equal(["Only some plugins and their masters are open, not a load order, so other mods' copies aren't seen"], winners.Notes);
            Assert.Equal(new(WinState.NoContest, "in an archive that isn't at the top of the Data folder, where the game looks for archives, so the game can't use it", null), ByPath(mod, winners)["sub\\wnmod - main.ba2:meshes\\a.nif"]);
        }
        made.Mod("Options\\WnFirst.esm", File.ReadAllBytes(made.Game.PluginFile("WnFirst.esm")));
        using (var mod = made.Open()) Assert.All(made.Winners(mod).Files, w => Assert.Equal(new(WinState.NoContest, "not known, because the mod's plugins are in several folders", null), w));

        using var closed = made.Open();
        using var order = made.Game.Open();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => closed.Winners(closed.Files, order, [made.Ini], cancel: stop.Token));
        closed.Dispose();
        Assert.Throws<OperationCanceledException>(() => closed.Winners(closed.Files, order, [made.Ini]));
    }

    /// <summary>As with a Mod Organizer 2 profile's plugins.txt, whose mods aren't in the Data folder.</summary>
    [Fact]
    public void A_listed_plugin_that_is_not_there_is_noted()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("meshes\\a.nif")));
        made.Game.Activate("WnFirst.esm", "WnMod.esm", "WnLast.esm", "WnElsewhere.esm");
        using var mod = made.Open();
        var note = Assert.Single(made.Winners(mod).Notes);
        Assert.StartsWith("Its archives are left out, and one may hold a copy that wins: WnElsewhere.esm: listed but not found in Data", note);
    }

    /// <summary>A file's name can hold control characters on Linux (rule T6).</summary>
    [Fact]
    public void A_winners_name_is_escaped() => Assert.DoesNotContain('\u001b', new FileWinner(WinState.Wins, "", "/data/a\u001b[2J.nif").Winner!);

    /// <summary>Files are compared to their last byte.</summary>
    [Fact]
    public void Contents_are_compared_whole()
    {
        using var box = new Sandbox();
        string File_(string name, byte[] data) { var f = Path.Combine(box.Dir, name); File.WriteAllBytes(f, data); return f; }
        var data = new byte[200_000];
        var (a, b) = (File_("a", data), File_("b", data));
        data[^1] = 1;
        var c = File_("c", data);
        Assert.Equal([true, true, false, false, null],
            [FileContest.Same(a, a), FileContest.Same(a, b), FileContest.Same(a, c), FileContest.Same(a, File_("d", [])), FileContest.Same(a, Path.Combine(box.Dir, "gone"))]);
    }

    /// <summary>The runner writes the answers, and its counts are the report's own (rule T4).</summary>
    [Fact]
    public void The_runner_writes_the_winners()
    {
        using var made = new Setup(("WnMod - Main.ba2", Ba2("meshes\\a.nif", "meshes\\lost.nif")));
        made.Data("WnLast - Main.ba2", Ba2("meshes\\lost.nif"));
        var log = new StringWriter();
        var outDir = Path.Combine(made.Game.Dir, "out");
        Program.Run(["--out", outDir, "--data", made.Game.Data, "--mod", made.Folder, "--plugins-txt", made.Game.PluginsTxt], log);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "mod.json")));
        var wins = json.RootElement.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("win")).ToList();
        Assert.Contains("WnLast - Main.ba2", wins.Select(w => w.GetProperty("winner").GetString()));
        Assert.Contains($", in the load order: {string.Join(", ", ((string[])["Wins", "Overwritten", "NoContest"]).Select(s => $"{wins.Count(w => w.GetProperty("state").GetString() == s)} {s}"))}, ", log.ToString());
        Assert.Equal(0, json.RootElement.GetProperty("winnerNotes").GetArrayLength());
    }
}

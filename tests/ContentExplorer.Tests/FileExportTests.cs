using System.IO.Compression;
using System.Text;
using BuildKit;
using ContentExplorer.Core;
using ContentExplorer.Coverage;
using K4os.Compression.LZ4;
using Mutagen.Bethesda;
using SfModCheck;
using Order = ContentExplorer.Tests.SessionTests.Order;

namespace ContentExplorer.Tests;

/// <summary>Copying a mod's own files out, and refusing the game's: a made-up mod, FxMod.esm, and made-up archives with the
/// names of the game's in a made-up Data folder.</summary>
public class FileExportTests
{
    internal sealed class Setup : IDisposable
    {
        public readonly Order Game = new();
        public string Folder => Path.Combine(Game.Dir, "Mods", "Made Up Mod");
        public string Out => Path.Combine(Game.Dir, "Out");

        public Setup(params (string Name, byte[] Data)[] mod)
        {
            var plugin = Plugin.New("FxMod.esm", PluginStyle.Light, "test", "made-up plugin");
            plugin.MiscItems.AddNew("Fx_Misc");
            Game.Save(plugin);
            Mod("FxMod.esm", File.ReadAllBytes(Game.PluginFile("FxMod.esm")));
            File.Delete(Game.PluginFile("FxMod.esm"));
            foreach (var (name, data) in mod) Mod(name, data);
            Data("Starfield - Misc.ba2", Ba2(("Scripts/Games.pex", Same), ("scripts\\changed.pex", Same)));
            Directory.CreateDirectory(Out);
        }

        static void Write(string folder, string name, byte[] data)
        {
            var file = Path.Combine([folder, .. name.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
        }
        public void Mod(string name, byte[] data) => Write(Folder, name, data);
        public void Data(string name, byte[] data) => Write(Game.Data, name, data);
        public ModContents Open(string? path = null) => ModContents.Open(path ?? Folder, new() { DataDir = Game.Data });

        /// <summary>Exports every file of the mod. By path, with the archive before it for a file in one.</summary>
        public Dictionary<string, FileExport> Export()
        {
            using var mod = Open();
            return mod.Export(mod.Files, Out).ToDictionary(e => (e.File.Archive == null ? "" : e.File.Archive + ":") + e.File.Path);
        }
        /// <summary>What is in the output folder: files and folders.</summary>
        public string[] Written() => Directory.EnumerateFileSystemEntries(Out, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Out, f).Replace('/', '\\')).Order(StringComparer.Ordinal).ToArray();
        public void Dispose() => Game.Dispose();
    }

    static readonly byte[] Same = "the game's contents"u8.ToArray();
    static readonly byte[] Other = "the mod's contents."u8.ToArray();   // as long as the game's

    /// <summary>An archive with stored files.</summary>
    internal static byte[] Ba2(params (string Name, byte[] Data)[] files)
    {
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write("BTDX"u8);
        w.Write(2u);
        w.Write("GNRL"u8);
        w.Write((uint)files.Length);
        var data = 32 + 36 * files.Length;
        w.Write((ulong)(data + files.Sum(f => f.Data.Length)));
        w.Write(new byte[8]);
        foreach (var (_, bytes) in files)
        {
            w.Write(new byte[16]);
            w.Write((ulong)data);
            w.Write(0u);
            w.Write((uint)bytes.Length);
            w.Write(0u);
            data += bytes.Length;
        }
        foreach (var (_, bytes) in files) w.Write(bytes);
        foreach (var name in files.Select(f => Encoding.UTF8.GetBytes(f.Name)))
        {
            w.Write((ushort)name.Length);
            w.Write(name);
        }
        return file.ToArray();
    }

    /// <summary>A texture for an archive. Each chunk holds one mip or more.</summary>
    internal sealed record Tex(string Name, int Width, int Height, int Mips, int Format, bool Cube, params byte[][] Chunks);

    /// <summary>A texture archive.</summary>
    /// <param name="how">stored, zlib or lz4</param>
    internal static byte[] Textures(string how, params Tex[] files)
    {
        byte[] Pack(byte[] data)
        {
            if (how == "stored") return data;
            if (how == "lz4")
            {
                var room = new byte[LZ4Codec.MaximumOutputSize(data.Length)];
                return room[..LZ4Codec.Encode(data, room)];
            }
            var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal)) z.Write(data);
            return packed.ToArray();
        }
        var chunks = files.Select(f => f.Chunks.Select(c => (Size: c.Length, Data: Pack(c))).ToArray()).ToArray();
        var header = how == "lz4" ? 36 : 32;
        var at = header + files.Sum(f => 24 + 24 * f.Chunks.Length);
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write("BTDX"u8);
        w.Write(how == "lz4" ? 3u : 2u);
        w.Write("DX10"u8);
        w.Write((uint)files.Length);
        w.Write((ulong)(at + chunks.Sum(f => f.Sum(c => c.Data.Length))));
        w.Write(new byte[8]);
        if (how == "lz4") w.Write(3u);
        foreach (var (f, parts) in files.Zip(chunks))
        {
            w.Write(new byte[13]);
            w.Write((byte)parts.Length);
            w.Write((ushort)24);
            w.Write((ushort)f.Height);
            w.Write((ushort)f.Width);
            w.Write((byte)f.Mips);
            w.Write((byte)f.Format);
            w.Write((ushort)(f.Cube ? 0x801 : 0x800));
            foreach (var (size, data) in parts)
            {
                w.Write((ulong)at);
                w.Write(how == "stored" ? 0u : (uint)data.Length);
                w.Write((uint)size);
                w.Write(new byte[8]);   // the mips, which nothing here reads
                at += data.Length;
            }
        }
        foreach (var (_, data) in chunks.SelectMany(f => f)) w.Write(data);
        foreach (var name in files.Select(f => Encoding.UTF8.GetBytes(f.Name)))
        {
            w.Write((ushort)name.Length);
            w.Write(name);
        }
        return file.ToArray();
    }

    /// <summary>A loose BC1 texture of 8 by 8, with the short header that many programs write or the one with the DX10 part.</summary>
    static byte[] Dds(bool dx10, byte[] picture)
    {
        var h = new byte[dx10 ? 148 : 128];
        void Put(int at, uint v) => BitConverter.GetBytes(v).CopyTo(h, at);
        "DDS "u8.CopyTo(h);
        foreach (var (at, v) in ((int, uint)[])[(4, 124), (8, 0x1007), (12, 8), (16, 8), (76, 32), (80, 4), (108, 0x1000)]) Put(at, v);
        (dx10 ? "DX10"u8 : "DXT1"u8).CopyTo(h.AsSpan(84));
        if (dx10) foreach (var (at, v) in ((int, uint)[])[(128, 71), (132, 3), (140, 1)]) Put(at, v);
        return [.. h, .. picture];
    }

    /// <summary>Picture data that packs well and isn't all the same.</summary>
    static byte[] Picture(int length, int seed) => Enumerable.Range(0, length).Select(i => (byte)(i / 16 * seed)).ToArray();

    const string Tx = "fxmod - textures.ba2:";
    const string Main = "fxmod - main.ba2:";
    const string Never = "the game's own files are never exported";
    const string Unknown = "so it isn't known whether this file is the mod's own";

    [Fact]
    public void The_mods_own_files_are_copied()
    {
        using var made = new Setup(("FxMod - Main.ba2", Ba2(("Meshes/Fx/Part.nif", [1, 2, 3]), ("scripts\\changed.pex", Other))), ("Textures\\Fx\\Color.dds", [4, 5]), ("Read Me.txt", [6]));
        var plugin = File.ReadAllBytes(Path.Combine(made.Folder, "FxMod.esm"));
        var found = made.Export();
        byte[] To(string name) => File.ReadAllBytes(found[name].To!);
        Assert.Equal([1, 2, 3], To(Main + "meshes\\fx\\part.nif"));
        Assert.Equal(Other, To(Main + "scripts\\changed.pex"));   // the game has one with other contents
        Assert.Equal([4, 5], To("textures\\fx\\color.dds"));
        Assert.Equal([6], To("read me.txt"));
        Assert.Equal(plugin, To("fxmod.esm"));
        Assert.Equal(Path.Combine(made.Out, "FxMod - Main.ba2", "Meshes", "Fx", "Part.nif"), found[Main + "meshes\\fx\\part.nif"].To);   // the archive's spelling
        Assert.Equal("Read Me.txt", Path.GetFileName(found["read me.txt"].To));
        // an archive isn't copied whole
        Assert.Equal(new(found["fxmod - main.ba2"].File, null, "it is an archive, and it may hold files of the game. Export the files in it instead"), found["fxmod - main.ba2"]);
        Assert.Equal(5, found.Values.Count(e => e.To != null));
    }

    /// <summary>An archive and its files unpacked beside it: both copies are written.</summary>
    [Fact]
    public void An_archive_and_a_folder_with_its_name_do_not_meet()
    {
        using var made = new Setup(("FxMod - Main.ba2", Ba2(("scripts\\a.pex", Other))), ("FxMod - Main\\scripts\\a.pex", [7]));
        var found = made.Export();
        Assert.Equal(Other, File.ReadAllBytes(found[Main + "scripts\\a.pex"].To!));
        Assert.Equal([7], File.ReadAllBytes(found["fxmod - main\\scripts\\a.pex"].To!));
    }

    /// <summary>A copy of a game file is refused by its contents, in an archive, loose or in an installer's folder, and
    /// nothing is left of it, not even its folder.</summary>
    [Fact]
    public void A_copy_of_a_game_file_is_refused()
    {
        using var made = new Setup(("FxMod - Main.ba2", Ba2(("scripts\\games.pex", Same))), ("Scripts\\Games.pex", Same), ("00 Main\\Scripts\\Games.pex", Same), ("Meshes\\Dlc.nif", Other));
        made.Data("ShatteredSpace - Main01.ba2", Ba2(("meshes\\dlc.nif", Other), ("scripts\\games.pex", Other)));   // another version of it, too
        made.Data("SFBGS003 - Main.ba2", Ba2(("meshes\\dlc.nif", Same)));
        made.Data("Somebody - Main.ba2", Ba2(("fxmod.esm", [])));   // not the game's
        var found = made.Export();
        string Own(string archive) => $"it is the game's own file: its contents are those of the copy in {archive}, and {Never}";
        foreach (var name in (string[])[Main + "scripts\\games.pex", "scripts\\games.pex", "00 main\\scripts\\games.pex"])
            Assert.Equal((null, Own("Starfield - Misc.ba2")), (found[name].To, found[name].Why));
        Assert.Equal(Own("ShatteredSpace - Main01.ba2"), found["meshes\\dlc.nif"].Why);
        Assert.Equal(["FxMod.esm"], made.Written());
    }

    [Fact]
    public void What_has_the_games_name_is_refused()
    {
        using var made = new Setup(("Starfield - Misc.ba2", Ba2(("scripts\\new.pex", Other))), ("Optional\\Starfield.esm", Other), ("ContentResources.zip", Other));
        var found = made.Export();
        Assert.Equal($"it is in starfield - misc.ba2, which is an archive of the game, and {Never}", found["starfield - misc.ba2:scripts\\new.pex"].Why);
        foreach (var name in (string[])["starfield - misc.ba2", "optional\\starfield.esm", "contentresources.zip"])
            Assert.Equal($"it has the name of a file of the game, and {Never}", found[name].Why);
        Assert.All(found.Values.Where(e => e.File.Path != "fxmod.esm"), e => Assert.Null(e.To));
    }

    [Fact]
    public void Nothing_of_the_game_is_exported()
    {
        using var made = new Setup();
        made.Game.Save(Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up game"));
        using var session = ContentSession.Open(new() { DataDir = made.Game.Data, Plugins = [made.Game.PluginFile("Starfield.esm")] });
        using var game = ModContents.OpenGame(session, []);
        var found = game.Export(game.Files, made.Out);
        Assert.Contains(found, e => e.File is { Archive: "starfield - misc.ba2", Path: "scripts\\games.pex" });
        Assert.All(found, e => Assert.Equal((null, $"it is the game's, and {Never}"), (e.To, e.Why)));
        Assert.Empty(made.Written());
    }

    /// <summary>What can't be compared isn't called the mod's own (rule C2).</summary>
    [Fact]
    public void A_file_whose_game_copy_cannot_be_read_is_refused()
    {
        using var made = new Setup(("Scripts\\Changed.pex", Other), ("Textures\\Wall.dds", Dds(true, Picture(32, 3))), ("Textures\\Odd.dds", [1]), ("Textures\\Mine.dds", [2]));
        var damaged = Ba2(("scripts\\changed.pex", Same));
        BitConverter.GetBytes(1_000_000ul).CopyTo(damaged, 32 + 16);   // its bytes are past the end
        made.Data("Starfield - Misc.ba2", damaged);
        var textures = Textures("stored", new Tex("textures\\wall.dds", 8, 8, 1, 71, false, Picture(32, 3)), new Tex("textures\\odd.dds", 8, 8, 1, 71, false, Picture(32, 5)));
        BitConverter.GetBytes(1_000_000ul).CopyTo(textures, 32 + 24);
        made.Data("Starfield - Textures01.ba2", textures);
        var found = made.Export();
        Assert.Equal($"the game's file of this name can't be read (its data at byte 1000000 runs past the end of the archive), {Unknown}", found["scripts\\changed.pex"].Why);
        Assert.Equal($"the game's file of this name can't be read (its data at byte 1000000 runs past the end of the archive), {Unknown}", found["textures\\wall.dds"].Why);
        Assert.Equal($"the file can't be read (its .dds header isn't one this app knows), {Unknown}", found["textures\\odd.dds"].Why);
        Assert.Equal(["fxmod.esm", "textures", "textures\\mine.dds"], made.Written().Select(f => f.ToLowerInvariant()));   // a folder is spelled as on the disk only on Linux

        // an archive that can't be read may hold any of them
        Directory.Delete(made.Out, true);
        Directory.CreateDirectory(made.Out);
        made.Data("Starfield - Misc.ba2", Other);
        found = made.Export();
        Assert.All(found.Values.Where(e => e.File.Path is not ("textures\\wall.dds" or "textures\\odd.dds")), e =>
        {
            Assert.StartsWith("the game's archive Starfield - Misc.ba2 can't be read (", e.Why);
            Assert.EndsWith(Unknown, e.Why);
        });
        foreach (var archive in Directory.GetFiles(made.Game.Data, "*.ba2")) File.Delete(archive);
        Assert.All(made.Export().Values, e => Assert.Equal($"none of the game's archives is in {made.Game.Data}, {Unknown}", e.Why));
        Assert.Empty(made.Written());
    }

    /// <summary>Steam's usual folder is a Windows path, so on Linux naming it helps nobody.</summary>
    [Fact]
    public void On_Linux_without_a_Data_folder_the_refusal_says_what_to_give()
    {
        if (OperatingSystem.IsWindows()) return;
        using var made = new Setup(("Read Me.txt", [6]));
        using var mod = ModContents.Open(made.Folder, new());
        var found = mod.Export(mod.Files, made.Out);
        Assert.Equal(2, found.Count);
        Assert.All(found, e => Assert.Equal($"the game's Data folder isn't known (on Linux, start again with --data \"<the game's Data folder>\"), {Unknown}", e.Why));
        Assert.Empty(made.Written());
    }

    [Fact]
    public void A_file_the_mod_cannot_give_is_not_written()
    {
        var damaged = Ba2(("scripts\\bad.pex", Other), ("scripts\\good.pex", Other), ("read me.txt", Other));
        BitConverter.GetBytes(1_000_000ul).CopyTo(damaged, 32 + 16);
        using var made = new Setup(("FxMod - Main.ba2", damaged), ("Read Me.txt", Same));
        var found = made.Export();
        Assert.Equal("it can't be copied (its data at byte 1000000 runs past the end of the archive)", found[Main + "scripts\\bad.pex"].Why);
        // a file that is both loose and in the archive: both are there
        Assert.Equal(Same, File.ReadAllBytes(Path.Combine(made.Out, "Read Me.txt")));
        Assert.Equal(Other, File.ReadAllBytes(Path.Combine(made.Out, "FxMod - Main.ba2", "read me.txt")));
        Assert.Contains("FxMod - Main.ba2\\scripts\\good.pex", made.Written());
        Assert.DoesNotContain("FxMod - Main.ba2\\scripts\\bad.pex", made.Written());
    }

    [Fact]
    public void A_file_that_left_its_archive_since_the_mod_was_opened_does_not_stop_the_others()
    {
        using var made = new Setup(("FxMod - Main.ba2", Ba2(("scripts\\gone.pex", Other), ("scripts\\kept.pex", Other))));
        using var mod = made.Open();
        made.Mod("FxMod - Main.ba2", Ba2(("scripts\\kept.pex", Other)));
        var found = mod.Export(mod.Files.Where(f => f.Archive != null).ToList(), made.Out);
        Assert.Equal(["the archive has changed since the mod was opened, and the file isn't in it any more. Open the mod again", null], found.Select(f => f.Why));
        Assert.Contains("FxMod - Main.ba2\\scripts\\kept.pex", made.Written());
    }

    /// <summary>A name in an archive never leads out of the picked folder (rule T7).</summary>
    [Fact]
    public void A_name_that_is_a_path_elsewhere_is_refused()
    {
        using var made = new Setup();
        (string, string)[] names = [("..\\out.txt", "climbs out"), ("a\\..\\..\\out.txt", "climbs out"), ("C:\\out.txt", "a drive"), ("\\out.txt", "root of a drive"),
                                    ("scripts\\con.pex", "device name"), ("a.txt.", "ends in a dot"), ("a\u0001.txt", "control character")];
        made.Mod("FxMod - Main.ba2", Ba2(names.Select(n => (n.Item1, Other)).ToArray()));
        var before = Directory.GetFiles(made.Game.Dir, "*", SearchOption.AllDirectories).Length;
        using var mod = made.Open();
        var found = mod.Export(mod.Files.Where(f => f.Archive != null).ToList(), made.Out);
        Assert.Equal(names.Length, found.Count);
        Assert.All(names, n => Assert.Contains(found, e => e.To == null && e.Why!.Contains(n.Item2)));
        Assert.Equal(before, Directory.GetFiles(made.Game.Dir, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(made.Written());
    }

    /// <summary>The same bytes as sf-mod-check's ba2 extract writes.</summary>
    [Theory]
    [InlineData("stored")]
    [InlineData("zlib")]
    [InlineData("lz4")]
    public void A_texture_in_an_archive_is_exported_as_a_whole_dds_file(string how)
    {
        byte[][] mips = [Picture(512, 3), Picture(128, 5), Picture(48, 7)];
        var archive = Textures(how, new Tex("Textures/Fx/Color.dds", 32, 16, 5, 98, false, mips), new Tex("textures\\fx\\sky.dds", 8, 8, 1, 71, true, Picture(192, 9)));
        using var made = new Setup(("FxMod - Textures.ba2", archive));
        var found = made.Export();
        var color = File.ReadAllBytes(found[Tx + "textures\\fx\\color.dds"].To!);
        Assert.Equal(Path.Combine(made.Out, "FxMod - Textures.ba2", "Textures", "Fx", "Color.dds"), found[Tx + "textures\\fx\\color.dds"].To);
        Assert.Equal("DDS "u8, color.AsSpan(0, 4));
        Assert.Equal([16, 32, 5, 98], new[] { 12, 16, 28, 128 }.Select(at => BitConverter.ToInt32(color, at)));   // height, width, mips, format
        Assert.Equal(mips.SelectMany(m => m), color[148..]);
        var sky = File.ReadAllBytes(found[Tx + "textures\\fx\\sky.dds"].To!);
        Assert.Equal(4, BitConverter.ToInt32(sky, 136));   // a cube map
        Assert.Equal(Picture(192, 9), sky[148..]);

        var theirs = Path.Combine(made.Game.Dir, "extract");
        Assert.Equal(0, Ba2Command.Run(["extract", Path.Combine(made.Folder, "FxMod - Textures.ba2"), "*", "--out", theirs, "--quiet"], "test", "test"));
        Assert.Equal(File.ReadAllBytes(Path.Combine(theirs, "Textures", "Fx", "Color.dds")), color);
        Assert.Equal(File.ReadAllBytes(Path.Combine(theirs, "textures", "fx", "sky.dds")), sky);
    }

    [Fact]
    public void A_folder_of_textures_is_exported_with_its_folders()
    {
        Tex Of(string name) => new(name, 8, 8, 1, 71, false, Picture(32, 3));
        using var made = new Setup(("FxMod - Textures.ba2", Textures("zlib", Of("textures\\fx\\a.dds"), Of("textures\\fx\\deep\\b.dds"), Of("textures\\other\\c.dds"))));
        using var mod = made.Open();
        var found = mod.Export(mod.Files.Where(f => f.Path.StartsWith("textures\\fx\\", StringComparison.Ordinal)).ToList(), made.Out);
        Assert.All(found, e => Assert.Null(e.Why));
        const string top = "FxMod - Textures.ba2";
        Assert.Equal([top, $"{top}\\textures", $"{top}\\textures\\fx", $"{top}\\textures\\fx\\a.dds", $"{top}\\textures\\fx\\deep", $"{top}\\textures\\fx\\deep\\b.dds"], made.Written());
    }

    /// <summary>Rule T7, as for the files of a general archive.</summary>
    [Fact]
    public void A_texture_with_an_unsafe_name_is_refused()
    {
        (string, string)[] names = [("..\\out.dds", "climbs out"), ("textures\\..\\..\\out.dds", "climbs out"), ("C:\\out.dds", "a drive"), ("\\\\server\\share\\out.dds", "a network path"),
                                    ("textures\\a.dds:stream", "a stream"), ("textures\\CON.dds", "device name")];
        using var made = new Setup(("FxMod - Textures.ba2", Textures("stored", names.Select(n => new Tex(n.Item1, 8, 8, 1, 71, false, Picture(32, 3))).ToArray())));
        var before = Directory.GetFiles(made.Game.Dir, "*", SearchOption.AllDirectories).Length;
        using var mod = made.Open();
        var found = mod.Export(mod.Files.Where(f => f.Archive != null).ToList(), made.Out);
        Assert.Equal(names.Length, found.Count);
        Assert.All(names, n => Assert.Contains(found, e => e.To == null && e.Why!.Contains(n.Item2)));
        Assert.Equal(before, Directory.GetFiles(made.Game.Dir, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(made.Written());
    }

    /// <summary>Sizes in an archive are whatever its maker wrote.</summary>
    [Fact]
    public void A_texture_whose_record_claims_too_much_is_refused_before_it_is_read()
    {
        const int half = 600_000_000;   // two of them are over the limit, and one isn't
        var archive = Textures("zlib", new Tex("textures\\sum.dds", 8, 8, 2, 71, false, Picture(32, 3), Picture(32, 5)), new Tex("textures\\end.dds", 8, 8, 2, 71, false, Picture(32, 3), Picture(32, 5)));
        foreach (var chunk in (int[])[56, 80, 128]) BitConverter.GetBytes(half).CopyTo(archive, chunk + 12);
        BitConverter.GetBytes(1_000_000ul).CopyTo(archive, 152);
        using var made = new Setup(("FxMod - Textures.ba2", archive));
        using var mod = made.Open();
        var chosen = mod.Files.Where(f => f.Archive != null).ToList();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = mod.Export(chosen, made.Out).ToDictionary(e => e.File.Path, e => e.Why);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 50_000_000);
        Assert.Equal("it can't be copied (it is larger than 1,073,741,824 bytes)", found["textures\\sum.dds"]);
        Assert.Equal("it can't be copied (its data at byte 1000000 runs past the end of the archive)", found["textures\\end.dds"]);
        Assert.Empty(made.Written());
    }

    /// <summary>The picture counts, not how it is packed or which header it has.</summary>
    [Fact]
    public void A_copy_of_a_game_texture_is_refused()
    {
        var (wall, icon) = (Picture(40, 3), Picture(32, 5));
        using var made = new Setup(
            ("FxMod - Textures.ba2", Textures("lz4", new Tex("textures\\wall.dds", 8, 8, 2, 71, false, wall), new Tex("textures\\icon.dds", 8, 8, 1, 71, false, icon))),
            ("FxMod - Main.ba2", Ba2(("textures\\wall.dds", Dds(false, wall)))),
            ("Textures\\Wall.dds", Dds(true, wall)), ("00 Main\\Textures\\Wall.dds", Dds(false, wall)));
        made.Data("Starfield - Textures01.ba2", Textures("zlib", new Tex("Textures/Wall.dds", 8, 8, 2, 72, false, wall[..32], wall[32..])));
        made.Data("Starfield - Interface.ba2", Ba2(("textures\\icon.dds", Dds(false, icon))));
        var found = made.Export();
        string Own(string archive) => $"it is the game's own file: it holds the same picture as the copy in {archive}, and {Never}";
        foreach (var name in (string[])[Tx + "textures\\wall.dds", Main + "textures\\wall.dds", "textures\\wall.dds", "00 main\\textures\\wall.dds"])
            Assert.Equal((null, Own("Starfield - Textures01.ba2")), (found[name].To, found[name].Why));
        Assert.Equal(Own("Starfield - Interface.ba2"), found[Tx + "textures\\icon.dds"].Why);
        Assert.Equal(["FxMod.esm"], made.Written());
    }

    [Fact]
    public void A_changed_game_texture_is_exported()
    {
        var (game, mine, larger) = (Picture(32, 3), Picture(32, 5), Picture(128, 3));
        using var made = new Setup(
            ("FxMod - Textures.ba2", Textures("lz4", new Tex("textures\\wall.dds", 8, 8, 1, 71, false, mine), new Tex("textures\\floor.dds", 16, 16, 1, 71, false, larger))),
            ("Textures\\Wall.dds", Dds(false, mine)), ("Textures\\Floor.dds", Dds(true, larger)));
        made.Data("Starfield - Textures01.ba2", Textures("zlib", new Tex("textures\\wall.dds", 8, 8, 1, 71, false, game), new Tex("textures\\floor.dds", 8, 8, 1, 71, false, game)));
        var found = made.Export();
        Assert.Equal(mine, File.ReadAllBytes(found[Tx + "textures\\wall.dds"].To!)[148..]);
        Assert.Equal(larger, File.ReadAllBytes(found[Tx + "textures\\floor.dds"].To!)[148..]);
        Assert.Equal(Dds(false, mine), File.ReadAllBytes(found["textures\\wall.dds"].To!));
        Assert.Equal(Dds(true, larger), File.ReadAllBytes(found["textures\\floor.dds"].To!));
    }

    [Fact]
    public void A_texture_in_a_console_archive_is_refused_with_the_reason()
    {
        var textures = Textures("stored", new Tex("textures\\a.dds", 8, 8, 1, 71, false, Picture(32, 3)));
        using var made = new Setup(("FxMod - Textures_xbox.ba2", textures), ("FxMod - Textures_PS.ba2", textures), ("FxMod - Main_xbox.ba2", Ba2(("scripts\\a.pex", Other))));
        var found = made.Export();
        foreach (var archive in (string[])["fxmod - textures_xbox.ba2", "fxmod - textures_ps.ba2"])
            Assert.Equal((null, "it is a texture in a console archive, which may hold it in the console's own layout, and then it looks scrambled on a PC"),
                (found[archive + ":textures\\a.dds"].To, found[archive + ":textures\\a.dds"].Why));
        Assert.Equal(Other, File.ReadAllBytes(found["fxmod - main_xbox.ba2:scripts\\a.pex"].To!));
    }

    [Fact]
    public void Stopping_leaves_no_half_written_texture()
    {
        using var made = new Setup(("FxMod - Textures.ba2", Textures("zlib", new Tex("textures\\a.dds", 1024, 1024, 1, 98, false, Picture(1 << 20, 3)))));
        using var mod = made.Open();
        var chosen = mod.Files.Where(f => f.Archive != null).ToList();
        using var stop = new CancellationTokenSource();
        var copying = new SessionTests.Watch(p => { if (p.Phase == "Exporting files") stop.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => mod.Export(chosen, made.Out, copying, stop.Token));
        Assert.DoesNotContain(made.Written(), f => f.EndsWith(".dds", StringComparison.Ordinal));
        var again = Directory.CreateDirectory(Path.Combine(made.Game.Dir, "Again")).FullName;
        Assert.Null(Assert.Single(mod.Export(chosen, again)).Why);
    }

    /// <summary>The folder must be empty, and outside the game's and the mod's (rule T5).</summary>
    [Fact]
    public void Only_an_empty_folder_elsewhere_is_written_to()
    {
        using var made = new Setup();
        using var mod = made.Open();
        string Refusal(string folder) => Assert.Throws<SessionException>(() => mod.Export(mod.Files, folder)).Message;
        string New(params string[] parts) => Directory.CreateDirectory(Path.Combine(parts)).FullName;
        Assert.Contains("is in the folder used as the game's Data folder", Refusal(New(made.Game.Data, "New")));
        Assert.Contains("is in the open mod's own folder", Refusal(New(made.Folder, "New")));
        Assert.Contains("doesn't exist", Refusal(Path.Combine(made.Game.Dir, "None")));
        File.WriteAllText(Path.Combine(made.Out, "mine.txt"), "mine");
        Assert.Contains("isn't empty", Refusal(made.Out));
        Assert.Equal(["mine.txt"], made.Written());
        Assert.Null(Assert.Single(mod.Export(mod.Files, New(made.Folder + " 2"))).Why);   // its name only starts like the mod's

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => mod.Export(mod.Files, New(made.Game.Dir, "Other"), cancel: stop.Token));
        // asked for while a file is being copied: it isn't finished, and no half of it stays
        using var late = new CancellationTokenSource();
        var copying = new SessionTests.Watch(p => { if (p.Phase == "Exporting files") late.Cancel(); });
        var half = New(made.Game.Dir, "Half");
        Assert.ThrowsAny<OperationCanceledException>(() => mod.Export(mod.Files, half, copying, late.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(half));
        mod.Dispose();
        Assert.Throws<OperationCanceledException>(() => mod.Export([], New(made.Game.Dir, "Other")));
    }

    [Fact]
    public void The_runner_exports_and_says_what_it_refused()
    {
        using var made = new Setup(("FxMod - Main.ba2", Ba2(("scripts\\games.pex", Same), ("scripts\\mine.pex", Other))));
        (int Code, string Log, string Out) Run(params string[] args)
        {
            var (log, dir) = (new StringWriter(), Path.Combine(made.Game.Dir, "run" + Guid.NewGuid().ToString("N")));
            return (Program.Run(["--out", dir, "--data", made.Game.Data, .. args], log), log.ToString(), dir);
        }
        var one = Run("--mod", made.Folder, "--export", "FxMod - Main.ba2:Scripts\\Mine.pex");
        Assert.Contains("1 files exported, 0 not, ", one.Log);
        Assert.Equal(0, one.Code);
        Assert.Equal(Other, File.ReadAllBytes(Path.Combine(one.Out, "exported", "FxMod - Main.ba2", "scripts", "mine.pex")));
        var all = Run("--mod", made.Folder, "--export", "*");
        Assert.Contains("RESULT: LOOK (", all.Log);
        Assert.Contains("2 files exported, 2 not, ", all.Log);
        Assert.Contains("Not exported: fxmod - main.ba2:scripts\\games.pex: it is the game's own file", all.Log);
        Assert.Equal(1, all.Code);
        Assert.Contains("RESULT: STOPPED (--export none.txt: there is no such file)", Run("--mod", made.Folder, "--export", "none.txt").Log);
        var again = new StringWriter(); // stops before the slow parts
        Assert.Equal(2, Program.Run(["--out", all.Out, "--data", made.Game.Data, "--mod", made.Folder, "--triage", "--plugins-txt", Path.Combine(made.Game.Dir, "none.txt"), "--export", "*"], again));
        Assert.Contains("exported isn't empty", again.ToString());

        made.Game.Save(Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up game"));
        string[] game = ["--plugin", made.Game.PluginFile("Starfield.esm"), "--export", "starfield - misc.ba2:scripts\\games.pex"];
        Assert.Contains("RESULT: STOPPED (--export goes only with", Run(game).Log);
        var refused = Run([.. game, "--game"]);
        Assert.Contains($"it is the game's, and {Never}", refused.Log);
        Assert.Equal(1, refused.Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(refused.Out, "exported")));
    }

    /// <summary>Cleaning and Spriggit ask OutputFolder with the open mod's session.</summary>
    [Fact]
    public void Nothing_is_written_into_the_folder_of_the_open_mod()
    {
        using var made = new Setup();
        using var mod = made.Open();
        var inside = Directory.CreateDirectory(Path.Combine(made.Folder, "cleaned")).FullName;
        Assert.Contains("is in the open mod's own folder", OutputFolder.Problem(mod.Session!, inside));
        Assert.Null(OutputFolder.Problem(mod.Session!, made.Out));
        using var plugin = made.Open(Path.Combine(made.Folder, "FxMod.esm"));
        Assert.Null(OutputFolder.Problem(plugin.Session!, inside)); // the folder around a lone plugin isn't known to be a mod's
    }
}

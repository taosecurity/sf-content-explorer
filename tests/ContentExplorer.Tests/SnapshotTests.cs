using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildKit;
using ContentExplorer.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck;

namespace ContentExplorer.Tests;

/// <summary>The copied sf-mod-check code is unchanged and gives the same answers as the released program.</summary>
public class SnapshotTests
{
    /// <summary>What tools\update_snapshot.py recorded: every copied file is there, unchanged, and nothing was added.</summary>
    [Fact]
    public void The_copied_files_match_the_recorded_list()
    {
        var vendor = Path.Combine(Repo.Root, "vendor");
        var folder = Path.Combine(vendor, "sf-mod-check");
        using var list = JsonDocument.Parse(File.ReadAllText(Path.Combine(vendor, "sf-mod-check.files.json")));
        var recorded = list.RootElement.GetProperty("files").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
        var here = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(
            f => Path.GetRelativePath(folder, f).Replace('\\', '/'),
            f => (string?)Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f))));
        Assert.NotEmpty(recorded);
        Assert.Equal(recorded.OrderBy(f => f.Key, StringComparer.Ordinal), here.OrderBy(f => f.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void The_library_says_the_version_of_the_copied_files() =>
        Assert.Contains($"<Version>{ProgramVersion.Current}</Version>", File.ReadAllText(Path.Combine(Repo.Root, "vendor", "sf-mod-check", "src", "sfmodcheck.csproj")));

    /// <summary>TreeBase.esm (full) holds a misc item (name, value, a keyword link) and a recipe (a component, a
    /// condition). TreeMod.esm (light) overrides the recipe in full and the misc item as a partial form that holds
    /// only its EditorID and a new value, so the misc item's keyword comes from TreeBase.esm (rule T2). A second misc item
    /// has a size and a model, and its partial form in TreeMod.esm holds only the model's light layer.</summary>
    sealed class Game : Sandbox
    {
        public string Data => Path.Combine(Dir, "Data");
        public string PluginsTxt => Path.Combine(Dir, "Plugins.txt");
        public readonly FormKey Misc, Recipe, Part;

        public Game()
        {
            Directory.CreateDirectory(Data);
            var write = new WriteOptions { GapCheck = false, FixEffects = false };
            var b = Plugin.New("TreeBase.esm", PluginStyle.Full, "test", "made-up base");
            var keyword = b.Keywords.AddNew("TR_Keyword");
            var misc = b.MiscItems.AddNew("TR_Misc");
            misc.Name = "Made-up part";
            misc.Value = 25;
            misc.Keywords = [keyword.ToLink<IKeywordGetter>()];
            Misc = misc.FormKey;
            var recipe = b.ConstructibleObjects.AddNew("TR_Recipe");
            recipe.CreatedObject.SetTo(misc.FormKey);
            recipe.ConstructableComponents = [new ConstructibleObjectComponent { Component = misc.ToLink<IItemGetter>(), RequiredCount = 3 }];
            var isAlias = new GetIsAliasRefConditionData { FirstParameter = 4 };
            recipe.Conditions.Add(new ConditionFloat { Data = isAlias, ComparisonValue = 1 });
            Recipe = recipe.FormKey;
            var part = b.MiscItems.AddNew("TR_Part");
            (part.ObjectBounds, part.Model) = (new() { Second = new(4, 5, 6) }, new() { File = "tr\\part.nif", LightLayer = 7 });
            Part = part.FormKey;
            using (var g = new GameData(Data)) PluginWriter.Write(b, Data, g, write);

            var mod = Plugin.New("TreeMod.esm", PluginStyle.Light, "test", "made-up mod");
            using (var g = new GameData(Data))
            {
                var from = g.Open("TreeBase.esm");
                mod.ConstructibleObjects.GetOrAddAsOverride(from.ConstructibleObjects.First()).ConstructableComponents![0].RequiredCount = 8;
                mod.MiscItems.Add(new MiscItem(Misc, StarfieldRelease.Starfield) { EditorID = "TR_Misc", Value = 40, MajorRecordFlagsRaw = 0x4000 });
                mod.MiscItems.Add(new MiscItem(Part, StarfieldRelease.Starfield) { EditorID = "TR_Part", Model = new() { LightLayer = 9 } });
                PluginWriter.Write(mod, Data, g, write);
            }
            // Mutagen always writes a misc item's size: take out all but the two fields the partial form holds
            var file = Path.Combine(Data, "TreeMod.esm");
            var bytes = File.ReadAllBytes(file);
            var header = bytes[..(24 + BitConverter.ToInt32(bytes, 4))];
            File.WriteAllBytes(file, PluginEdit.Rewrite(bytes, header, (rec, stored) => rec.Sig != "MISC" || (rec.Flags & 0x4000) != 0 ? null
                : new PluginEdit.RecordChange(rec.FormId, body => PluginEdit.PackFields(Subrecords.Parse(body, out _).Where(f => f.Type is "EDID" or "FLLD"))) { Flags = rec.Flags | 0x4000 }));
            File.WriteAllLines(PluginsTxt, ["*TreeBase.esm", "*TreeMod.esm"]);
        }

        public string CoreTree(FormKey key)
        {
            var unread = new List<string>();
            using var session = ContentSession.Open(new() { DataDir = Data, PluginsTxt = PluginsTxt });
            Assert.Equal(["TreeBase.esm", "TreeMod.esm"], session.Plugins);
            var tree = session.Tree(key, unread, out _);
            Assert.Empty(unread);
            return Text(tree);
        }

        public string ReleasedTree(string exe, FormKey key)
        {
            var start = new ProcessStartInfo(exe, ["find", key.ToString(), "--full", "--json", "--data", Data, "--plugins", PluginsTxt])
            {
                RedirectStandardOutput = true,
            };
            start.Environment["SFMODCHECK_CACHE_DIR"] = Caches;
            start.Environment.Remove("SFMODCHECK_MIRROR");
            using var run = Process.Start(start)!;
            var output = run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            Assert.Equal(0, run.ExitCode);
            return Text(JsonNode.Parse(output)!["matches"]![0]!["tree"]);
        }

        static string Text(JsonNode? tree)
        {
            Assert.NotNull(tree);
            return tree.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n";
        }
    }

    /// <summary>The trees in Expected\ were printed by the released sf-mod-check 0.41.0. To check them against the
    /// program again, set SCE_SFMODCHECK_EXE to its path; set SCE_WRITE_EXPECTED=1 as well to write them anew.</summary>
    [Theory]
    [InlineData("misc")]
    [InlineData("recipe")]
    [InlineData("part")]
    public void A_made_up_record_gives_the_released_programs_tree(string record)
    {
        using var game = new Game();
        var key = record switch { "misc" => game.Misc, "part" => game.Part, _ => game.Recipe };
        var file = Path.Combine(Repo.Root, "tests", "ContentExplorer.Tests", "Expected", $"tree-{record}.json");
        if (Environment.GetEnvironmentVariable("SCE_SFMODCHECK_EXE") is { Length: > 0 } exe)
        {
            var released = game.ReleasedTree(exe, key);
            if (Environment.GetEnvironmentVariable("SCE_WRITE_EXPECTED") == "1") File.WriteAllText(file, released);
            Assert.Equal(released, File.ReadAllText(file));
        }
        Assert.Equal(File.ReadAllText(file), game.CoreTree(key));
    }
}

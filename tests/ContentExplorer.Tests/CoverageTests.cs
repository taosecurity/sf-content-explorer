using System.Text.Json;
using System.Text.Json.Nodes;
using BuildKit;
using ContentExplorer.Coverage;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Order = ContentExplorer.Tests.SessionTests.Order;

namespace ContentExplorer.Tests;

/// <summary>The coverage runner, on made-up plugins.</summary>
public class CoverageTests
{
    static readonly string[] AllPlugins = ["SeBase.esm", "SeMedium.esm", "SeLight.esm", "SePatch.esm"];

    static (int Exit, string Log) Run(Order order, params string[] more)
    {
        var log = new StringWriter();
        var exit = Program.Run(["--data", order.Data, "--plugins-txt", order.PluginsTxt, "--out", Out(order), .. more], log);
        return (exit, log.ToString());
    }

    static string Out(Order order) => Path.Combine(order.Dir, "out");
    static string ReportFile(Order order, string plugin) => Path.Combine(Out(order), plugin + ".json");
    static PluginReport Report(Order order, string plugin) =>
        JsonSerializer.Deserialize<PluginReport>(File.ReadAllText(ReportFile(order, plugin)), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public void Every_record_of_every_plugin_is_counted_and_gives_a_tree()
    {
        using var order = new Order();
        var (exit, log) = Run(order);
        Assert.Equal((0, true), (exit, log.Contains("RESULT: PASS (4 plugins walked, 0 kept")));
        using var session = order.Open();
        for (int p = 0; p < AllPlugins.Length; p++)
        {
            var report = Report(order, AllPlugins[p]);
            // the file's own count, written by Mutagen, is of records and groups
            Assert.Equal(report.CountInFile, (uint)(report.HeadersCounted + report.GroupsCounted));
            Assert.Equal((session.Index.CountIn(p), session.Index.CountIn(p), session.Index.CountIn(p)), (report.Records, report.HeadersCounted, report.Trees));
            Assert.Equal(report.Records, report.Types.Values.Sum(t => t.Records));
            Assert.Empty(report.Findings);
            Assert.Equal(0, report.Types.Values.Sum(t => t.NotDecoded));
            Assert.All(report.Types.Values, t => Assert.Equal(t.Fields, t.Signatures.Values.Sum(s => s.Count)));
            Assert.All(report.Types, t => Assert.Equal(t.Key, session.Index.Find(FormKey.Factory(t.Value.Slowest))!.Value.Type));
            Assert.All(report.Types.Values, t => Assert.InRange(t.SlowestMs, double.Epsilon, t.TreeMs + t.RawMs + 0.001));
        }
        Assert.Equal(1, Report(order, "SeBase.esm").Types["MISC"].Signatures["FULL"].Count);
        using var open = JsonDocument.Parse(File.ReadAllText(Path.Combine(Out(order), "open.json")));
        Assert.Equal(session.Index.Count, open.RootElement.GetProperty("records").GetInt32());
        Assert.Equal(3, open.RootElement.GetProperty("plugins")[3].GetProperty("types").GetProperty("MISC").GetInt32());
    }

    /// <summary>In file order, a cell's references follow the cell, and a quest's records the quest.</summary>
    [Fact]
    public void A_plugins_records_come_in_file_order()
    {
        using var order = new Order();
        using var session = order.Open();
        for (int p = 0; p < AllPlugins.Length; p++)
        {
            var records = session.Index.In(p).ToList();
            Assert.Equal(session.Index.CountIn(p), records.Count);
            Assert.Equal(records.Select(r => r.Copy.Offset).Order(), records.Select(r => r.Copy.Offset));
            Assert.All(records, r => Assert.Contains(r.Copy, r.Entry.Copies));
            Assert.All(records, r => Assert.Equal(p, r.Copy.Plugin));
        }
    }

    /// <summary>Rule T2: the tree of the partial winner has the earlier copy's keyword and its own value, and the tree of
    /// the earlier plugin its own value.</summary>
    [Fact]
    public void A_tree_is_the_record_as_that_plugin_leaves_it()
    {
        using var order = new Order();
        using var session = order.Open();
        var misc = session.Index.Find(order.Misc)!.Value;
        string Tree(int plugin) => FindTree.Json(session.TreeAt(misc, plugin, [])!.Value.Nodes).ToJsonString();
        Assert.Contains("\"25\"", Tree(0));
        Assert.Contains("\"40\"", Tree(3));
        Assert.Contains("Se_Keyword", Tree(3));
        Assert.Equal(session.Tree(order.Misc, [], out _)!.ToJsonString(), Tree(3));
        Assert.Null(session.TreeAt(misc, 1, []));   // SeMedium.esm has no copy
    }

    [Fact]
    public void A_stopped_run_goes_on_where_it_was()
    {
        using var order = new Order();
        Assert.Equal(0, Run(order, "--only", "sebase.esm").Exit);
        Assert.False(File.Exists(ReportFile(order, "SeLight.esm")));
        var first = File.ReadAllBytes(ReportFile(order, "SeBase.esm"));
        File.WriteAllText(ReportFile(order, "SeMedium.esm"), "{ \"format\":");   // cut off
        Assert.Contains("(3 plugins walked, 1 kept", Run(order).Log);
        Assert.Equal(first, File.ReadAllBytes(ReportFile(order, "SeBase.esm")));

        // after a change in one plugin all are walked again: the trees of the others can hold its fields and names
        order.Change("SeLight.esm", "Se_LightMisc", fields => fields.Append(("FULL", "Made-up name\0"u8.ToArray())));
        Assert.Contains("(4 plugins walked, 0 kept", Run(order).Log);
        Assert.Contains("(0 plugins walked, 4 kept", Run(order).Log);
        Assert.Equal(1, Report(order, "SeLight.esm").Types["MISC"].Signatures["FULL"].Count);
        // so is every plugin of another load order, whose names and earlier copies can differ
        order.Activate("SeBase.esm", "SeMedium.esm");
        Assert.Contains("(2 plugins walked, 0 kept", Run(order).Log);
        Assert.Empty(Directory.GetFiles(Out(order), "*.part"));
    }

    [Fact]
    public void What_cannot_be_read_or_is_not_decoded_is_listed()
    {
        using var order = new Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));       // Mutagen can't read it
        order.Change("SeMedium.esm", "Se_MediumMisc", fields => fields.Append(("ZZZZ", [1])).Append(("ZZZZ", [2])));
        order.Change("SeLight.esm", "Se_LightMisc", fields => fields.Select(f => f.Type == "OBND" ? ("OBND", new byte[2]) : f).Append(("EDID", "Se_Second\0"u8.ToArray())));
        var (exit, log) = Run(order);
        Assert.Equal(1, exit);
        Assert.Contains("RESULT: LOOK", log);

        var patch = Report(order, "SePatch.esm");
        var noTree = patch.Findings.Single(f => f.Kind == FindingKind.NoTree);
        Assert.Equal(("MISC", order.Light.ToString()), (noTree.Type, Assert.Single(noTree.Records)));
        Assert.NotEqual("no reason given", noTree.Reason);
        Assert.Equal((3, 2), (patch.Records, patch.Trees));
        Assert.Contains($"LOOK: SePatch.esm: 1 MISC: no tree ({noTree.Reason})", log);

        var medium = Report(order, "SeMedium.esm").Types["MISC"];
        Assert.Equal((2, 2, 2), (medium.NotDecoded, medium.Signatures["ZZZZ"].Count, medium.Signatures["ZZZZ"].NotDecoded));
        Assert.DoesNotContain("LOOK: SeMedium.esm", log);   // for the coverage report, not a failure

        var light = Report(order, "SeLight.esm");
        Assert.Contains(light.Findings, f => f.Kind == FindingKind.ReadInPart);
        Assert.Contains(light.Findings, f => f.Kind == FindingKind.EditorId);   // the index takes the first EDID, Mutagen the last
        Assert.Contains("EditorID differs from Mutagen's", log);
    }

    /// <summary>The partial copy leaves its keyword and name to the earlier copy, which Mutagen can't read, so its tree
    /// lacks them.</summary>
    [Fact]
    public void A_partial_copy_over_one_that_cannot_be_read_is_listed()
    {
        using var order = new Order();
        order.Change("SeBase.esm", "Se_Misc", fields => fields.Append(("BFCB", [])));
        order.Change("SeLight.esm", "Se_LightMisc", fields => fields.Append(("BFCB", [])));   // under a whole copy: no harm
        Run(order, "--only", "SePatch.esm");
        var finding = Assert.Single(Report(order, "SePatch.esm").Findings);
        Assert.Equal((FindingKind.EarlierCopy, order.Misc.ToString()), (finding.Kind, Assert.Single(finding.Records)));
        Assert.Contains(Report(order, "SePatch.esm").Failures(), f => f.Contains("SeBase.esm: MISC"));
    }

    /// <summary>The same partial copy, with a whole copy between the two: the game takes nothing from the unreadable one.</summary>
    [Fact]
    public void A_copy_under_a_whole_one_is_not_missed()
    {
        using var order = new Order();
        var mid = Plugin.New("SeMid.esm", PluginStyle.Full, "test", "made-up whole copy");
        mid.MiscItems.Add(new MiscItem(order.Misc, StarfieldRelease.Starfield) { EditorID = "Se_MidMisc", Model = new Model { File = @"Whole\Part.nif" }, Value = 30 });
        order.Save(mid);
        order.Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SeMid.esm", "SePatch.esm");
        order.Change("SeBase.esm", "Se_Misc", fields => fields.Append(("BFCB", [])));
        Run(order, "--only", "SePatch.esm");
        Assert.Empty(Report(order, "SePatch.esm").Findings);
        Run(order, "--tree", order.Misc.ToString());
        Assert.Contains(@"Whole\\Part.nif", File.ReadAllText(Path.Combine(Out(order), TreeFile(order.Misc))));

        // the whole copy can't be read either: it is the one the tree lacks
        order.Change("SeMid.esm", "Se_MidMisc", fields => fields.Append(("BFCB", [])));
        Run(order, "--only", "SePatch.esm");
        Assert.StartsWith("SeMid.esm: MISC", Assert.Single(Report(order, "SePatch.esm").Findings).Reason);
    }

    /// <summary>Mutagen's parser ends at a furniture record's STOP field, so the mark can't see what follows it.</summary>
    [Fact]
    public void Fields_after_STOP_in_furniture_are_counted()
    {
        using var order = new Order();
        var mod = Plugin.New("SeSeat.esm", PluginStyle.Full, "test", "made-up seat");
        mod.Furniture.AddNew("Se_Seat");
        mod.MiscItems.AddNew("Se_Part");
        order.Save(mod);
        (string, byte[])[] more = [("STOP", []), ("ZZZZ", [1])];
        order.Change("SeSeat.esm", "Se_Seat", fields => fields.Where(f => f.Type != "STOP").Concat(more));
        order.Change("SeSeat.esm", "Se_Part", fields => fields.Concat(more));
        order.Activate("SeSeat.esm");
        Run(order);
        var types = Report(order, "SeSeat.esm").Types;
        Assert.Equal((0, 1), (types["FURN"].Signatures["ZZZZ"].NotDecoded, types["FURN"].Signatures["ZZZZ"].AfterStop));
        Assert.Equal((1, 0), (types["MISC"].Signatures["ZZZZ"].NotDecoded, types["MISC"].Signatures["ZZZZ"].AfterStop));
        Assert.Equal(0, types["FURN"].Signatures["STOP"].AfterStop);
    }

    [Fact]
    public void Trees_cut_at_a_cap_are_listed()
    {
        using var order = new Order();
        var (nodes, depth) = (FindTree.MaxNodes, FindTree.MaxDepth);
        try
        {
            FindTree.MaxNodes = 3;
            Run(order, "--only", "SeBase.esm");
            Assert.Contains(Report(order, "SeBase.esm").Findings, f => f.Kind == FindingKind.TooMany && f.Records.Contains(order.Misc.ToString()));
            (FindTree.MaxNodes, FindTree.MaxDepth) = (nodes, 0);
            Directory.Delete(Out(order), true);
            Run(order, "--only", "SeBase.esm");
            Assert.Contains(Report(order, "SeBase.esm").Findings, f => f.Kind == FindingKind.TooDeep && f.Records.Contains(order.Misc.ToString()));
        }
        finally { (FindTree.MaxNodes, FindTree.MaxDepth) = (nodes, depth); }
    }

    /// <summary>The index stops at a header it can't take and says so; the separate count goes on, so the two differ.</summary>
    [Fact]
    public void A_record_the_index_misses_is_found_by_the_separate_count()
    {
        using var order = new Order();
        var file = order.PluginFile("SeLight.esm");
        var bytes = File.ReadAllBytes(file);
        var record = PluginEdit.Layout(bytes).Records.Single();
        "mi$c"u8.CopyTo(bytes.AsSpan((int)record.Offset));
        File.WriteAllBytes(file, bytes);
        order.Activate("SeLight.esm");
        var (exit, log) = Run(order);
        Assert.Equal(1, exit);
        Assert.Contains("LOOK: SeLight.esm: mi$c: the file has 1 records and the index 0", log);

        File.WriteAllBytes(file, bytes[..^3]);
        Assert.Contains("3 bytes past the end", HeaderCount.Of(file).Problem);
    }

    [Fact]
    public void Only_opening_writes_the_timings_and_no_report()
    {
        using var order = new Order();
        var (exit, log) = Run(order, "--open-only");
        Assert.Equal((0, true), (exit, log.Contains("RESULT: OPENED (4 plugins")));
        Assert.Equal(["open.json"], Directory.GetFiles(Out(order)).Select(Path.GetFileName));
    }

    /// <summary>A plugin that couldn't be opened must not pass as a smaller load order that is fine.</summary>
    [Fact]
    public void A_plugin_left_out_makes_the_run_fail()
    {
        using var order = new Order();
        File.Delete(order.PluginFile("SeLight.esm"));   // a master of SePatch.esm
        var (exit, log) = Run(order, "--open-only");
        Assert.Equal(1, exit);
        Assert.Contains("RESULT: OPENED (2 plugins", log);
        Assert.Contains(log.Split('\n'), l => l.StartsWith("Problem: ") && l.Contains("SePatch.esm") && l.Contains("SeLight.esm"));
        (exit, log) = Run(order);
        Assert.Equal((1, true), (exit, log.Contains("RESULT: LOOK (2 plugins walked")));
    }

    [Fact]
    public void The_separate_count_says_where_it_stops()
    {
        using var order = new Order();
        var file = order.PluginFile("SeLight.esm");
        var bytes = File.ReadAllBytes(file);
        var whole = HeaderCount.Of(file);
        Assert.Equal((1, null), (whole.Records, whole.Problem));

        File.WriteAllBytes(file, [.. bytes, 1, 2, 3]);
        var tail = HeaderCount.Of(file);
        Assert.Equal((1, "the last 3 bytes are no header"), (tail.Records, tail.Problem));

        File.WriteAllBytes(file, [.. bytes, .. bytes]);   // a second file header after the first file's records
        var twice = HeaderCount.Of(file);
        Assert.Equal((1, $"a wrong header at {bytes.Length}"), (twice.Records, twice.Problem));
    }

    /// <summary>Rule T2 again: the partial winner's tree, with the earlier copy's keyword, and the plugins that hold a copy.</summary>
    [Fact]
    public void A_records_tree_is_written_as_json()
    {
        using var order = new Order();
        var (exit, log) = Run(order, "--tree", order.Misc.ToString(), "--tree", order.Quest.ToString());
        Assert.Equal((0, true), (exit, log.Contains("RESULT: PASS (2 of 2 trees written, 0 problems)")));
        Assert.Equal(["open.json", TreeFile(order.Misc), TreeFile(order.Quest)], Directory.GetFiles(Out(order)).Select(Path.GetFileName).Order(StringComparer.Ordinal).OrderBy(f => f != "open.json"));
        var written = JsonNode.Parse(File.ReadAllText(Path.Combine(Out(order), TreeFile(order.Misc))))!;
        using var session = order.Open();
        Assert.Equal(session.Tree(order.Misc, [], out _)!.ToJsonString(), written["tree"]!.ToJsonString());
        Assert.Equal(0, (int?)written["treeNotShown"]);
        Assert.Contains("Se_Keyword", written["tree"]!.ToJsonString());
        Assert.Equal((order.Misc.ToString(), "MISC", "SePatch.esm"), ((string?)written["formKey"], (string?)written["type"], (string?)written["winner"]));
        Assert.Equal(["SeBase.esm", "SePatch.esm"], written["plugins"]!.AsArray().Select(p => (string?)p));
    }

    [Fact]
    public void A_cut_tree_says_so_and_does_not_pass()
    {
        using var order = new Order();
        var nodes = FindTree.MaxNodes;
        try
        {
            FindTree.MaxNodes = 3;
            var (exit, log) = Run(order, "--tree", order.Misc.ToString());
            var left = (int?)JsonNode.Parse(File.ReadAllText(Path.Combine(Out(order), TreeFile(order.Misc))))!["treeNotShown"];
            Assert.True(left > 0);
            Assert.Contains($"LOOK: {order.Misc}: the tree leaves out {left} values", log);
            Assert.Equal((1, true), (exit, log.Contains("RESULT: LOOK (1 of 1 trees written")));
        }
        finally { FindTree.MaxNodes = nodes; }
    }

    static string TreeFile(FormKey key) => $"{key.IDString()}-{key.ModKey.FileName}.tree.json";

    [Fact]
    public void A_tree_that_cannot_be_made_is_not_written()
    {
        using var order = new Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));       // Mutagen can't read it
        var (exit, log) = Run(order, "--tree", order.Light.ToString(), "--tree", "0FFFFF:SeBase.esm");
        Assert.Equal(1, exit);
        Assert.Contains("(0 of 2 trees written", log);
        Assert.Contains($"LOOK: SePatch.esm: MISC {order.Light} can't be read", log);
        Assert.Contains("LOOK: 0FFFFF:SeBase.esm: the load order has no such record", log);
        Assert.Equal(["open.json"], Directory.GetFiles(Out(order)).Select(Path.GetFileName));
    }

    [Fact]
    public void Wrong_options_are_refused_with_the_reason()
    {
        using var order = new Order();
        string Refused(params string[] args)
        {
            var log = new StringWriter();
            Assert.Equal(2, Program.Run(args, log));
            return log.ToString();
        }
        Assert.Contains("unknown option --quick", Refused("--quick"));
        Assert.Contains("--out needs a value", Refused("--out"));
        Assert.Contains("give --out", Refused("--out", Out(order)));
        Assert.Contains("not a FormKey", Refused("--out", Out(order), "--data", order.Data, "--plugins-txt", order.PluginsTxt, "--tree", "Se_Misc"));
        Assert.Contains("not a FormKey", Refused("--out", Out(order), "--data", order.Data, "--plugins-txt", order.PluginsTxt, "--tree", "000800:..\\Other.esm"));   // a name with a folder part never becomes a file name
        Assert.Contains("doesn't go with", Refused("--out", Out(order), "--data", order.Data, "--plugins-txt", order.PluginsTxt, "--tree", order.Misc.ToString(), "--open-only"));
        Assert.Contains("NoSuch.esm", Refused("--out", Out(order), "--data", order.Data, "--plugin", order.PluginFile("NoSuch.esm")));
        var (exit, log) = Run(order, "--only", "NoSuch.esm");
        Assert.Equal((2, true), (exit, log.Contains("no such plugin")));
    }
}

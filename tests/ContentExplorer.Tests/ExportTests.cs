using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BuildKit;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using AppProgram = ContentExplorer.App.Program;

namespace ContentExplorer.Tests;

/// <summary>Exports, in Core and through the export command, on made-up plugins. "find" is the snapshot's own
/// FindCommand, run on the same load order.</summary>
public class ExportTests
{
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    static (string Out, string Error) Captured(int expected, Func<int> run)
    {
        var (stdout, stderr) = (Console.Out, Console.Error);
        using var o = new StringWriter();
        using var e = new StringWriter();
        Console.SetOut(o);
        Console.SetError(e);
        int code;
        try { code = run(); }
        finally { Console.SetOut(stdout); Console.SetError(stderr); }
        Assert.True(code == expected, $"exit code {code}, not {expected}: {o}{e}");
        return (o.ToString(), e.ToString());
    }

    static string Find(SessionTests.Order order, FormKey key, params string[] more) =>
        Captured(0, () => FindCommand.Run([key.ToString(), "--full", "--data", order.Data, "--plugins", order.PluginsTxt, .. more], "0", "")).Out;

    /// <summary>Runs the export command, checks its exit code, and gives what it wrote to error.</summary>
    static string Export(SessionTests.Order order, int expected, params string[] args) =>
        Captured(expected, () => AppProgram.Main(["export", .. args, "--data", order.Data, "--plugins", order.PluginsTxt, "--log", Path.Combine(order.Dir, "e.log")])).Error;

    static (string Text, ExportResult Result) Write(ContentSession session, string query, ExportFormat format)
    {
        var to = new StringWriter();
        var rows = RecordExport.Find(session, query, out var error);
        Assert.Null(error);
        var result = RecordExport.Write(session, rows!, format, query, to);
        return (to.ToString(), result);
    }

    /// <summary>Order, with SeMore.esm after it: a form list (links to any type), a misc item with a keyword link that
    /// names a quest and one that names nothing, a recipe for Se_Misc (whose winning copy has no EditorID), a topic with
    /// a line, a climate, a weather, texts with control characters, Se_Keyword's FormKey used again for a misc item, and the two
    /// records whose fields find names otherwise than Mutagen: a quest with conditions, and a projectile.</summary>
    static SessionTests.Order More()
    {
        var order = new SessionTests.Order();
        FormKey keyword;
        using (var session = order.Open()) keyword = session.Index.FindEditorId("Se_Keyword").Single().FormKey;
        var mod = Plugin.New("SeMore.esm", PluginStyle.Full, "test", "made-up links");
        var list = mod.FormLists.AddNew("Se_List");
        list.Items.Add(order.Misc.ToLink<IStarfieldMajorRecordGetter>());
        list.Items.Add(order.Quest.ToLink<IStarfieldMajorRecordGetter>());
        var odd = mod.MiscItems.AddNew("Se_Odd\u001bId");
        odd.Name = "=1+1\r\n\"two\", lines";
        odd.Keywords = [order.Quest.ToLink<IKeywordGetter>(), new FormKey("SeBase.esm", 0xABCDE).ToLink<IKeywordGetter>(), keyword.ToLink<IKeywordGetter>()];
        var recipe = mod.ConstructibleObjects.AddNew("Se_Recipe");
        recipe.CreatedObject.SetTo(order.Misc);
        recipe.ConstructableComponents = [new ConstructibleObjectComponent { Component = order.Light.ToLink<IItemGetter>(), RequiredCount = 3 }];
        foreach (var made in new[] { mod.Keys.AddNew("Se_Key").FormKey, order.WeaponMod }) // Mutagen has no recipe for a key
            mod.ConstructibleObjects.AddNew("Se_RecipeFor" + made.ID).CreatedObject.SetTo(made);
        mod.Climates.AddNew("Se_Climate");
        mod.Weathers.AddNew("Se_Weather");
        var quest = mod.Quests.AddNew("Se_TalkQuest");
        quest.UnusedConditions = [new ConditionFloat { Data = new GetRandomPercentConditionData(), ComparisonValue = 41 }];
        mod.Projectiles.AddNew("Se_Shot").Type = Projectile.TypeEnum.Beam;
        var topic = new DialogTopic(mod) { EditorID = "Se_TalkTopic" };
        var line = new DialogResponses(mod);
        line.Responses.Add(new DialogResponse { ResponseText = "Hello\u001b there" });
        topic.Responses.Add(line);
        quest.DialogTopics.Add(topic);
        mod.MiscItems.Add(new MiscItem(keyword, StarfieldRelease.Starfield) { EditorID = "Se_Reused" });
        // a partial copy that sets one script value over a whole copy's, and one that no whole copy sets
        var part = Plugin.New("SeScripts.esm", PluginStyle.Full, "test", "made-up partial quest");
        ScriptEntry Script(params (string Name, int Value)[] values) =>
            new() { Name = "Se_Script", Properties = [.. values.Select(v => new ScriptIntProperty { Name = v.Name, Data = v.Value })] };
        var talk = quest.DeepCopy(new Quest.TranslationMask(true) { DialogTopics = false });
        talk.MajorRecordFlagsRaw = 0x4000;
        talk.VirtualMachineAdapter = new() { Scripts = [Script(("Count", 20), ("Other", 30)), new ScriptEntry { Name = "Se_Second" }] };
        part.Quests.Add(talk);
        quest.VirtualMachineAdapter = new() { Scripts = [Script(("Count", 10))] };
        order.Save(mod);
        order.Save(part);
        order.Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SePatch.esm", "SeMore.esm", "SeScripts.esm");
        return order;
    }

    /// <summary>Adds two copies of a misc item with a model: SeModel.esm holds its mesh and its light layer, and SePart.esm,
    /// a partial form, only the light layer. Mutagen reads both into one field, so the partial form's mesh reads as empty.</summary>
    static FormKey AddHeldInPart(SessionTests.Order order)
    {
        MiscItem Item(FormKey key, uint layer) => new(key, StarfieldRelease.Starfield) { EditorID = "Se_Mug", Model = new() { File = "se\\mug.nif", LightLayer = layer } };
        var whole = Plugin.New("SeModel.esm", PluginStyle.Full, "test", "made-up model");
        var mug = new FormKey(whole.ModKey, 0x900);
        whole.MiscItems.Add(Item(mug, 7));
        order.Save(whole);
        var part = Plugin.New("SePart.esm", PluginStyle.Full, "test", "made-up partial form");
        part.MiscItems.Add(Item(mug, 9));
        order.Save(part);
        order.Change("SePart.esm", "Se_Mug", fields => fields.Where(f => f.Type is "EDID" or "FLLD"), 0x4000);
        File.AppendAllLines(order.PluginsTxt, ["*SeModel.esm", "*SePart.esm"]);
        return mug;
    }

    static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal) + start.Length;
        return text[from..text.IndexOf(end, from, StringComparison.Ordinal)].TrimEnd('\r', '\n');
    }

    [Fact]
    public void Every_record_exports_the_entry_and_the_text_that_find_gives()
    {
        using var order = More();
        var mug = AddHeldInPart(order);
        using var session = order.Open();
        var all = Enumerable.Range(0, session.Index.Count).ToList();
        var written = new StringWriter();
        var result = RecordExport.Write(session, all, ExportFormat.Json, "all", written);
        Assert.Equal((all.Count, 0), (result.Records, result.Problems.Count));
        var json = written.ToString();
        var ours = JsonNode.Parse(json)!;
        Assert.Equal("complete", (string?)ours["result"]);
        var links = new List<string>();
        foreach (var row in all)
        {
            var key = session.Index[row].FormKey;
            var find = Find(order, key, "--json", "--max", "0"); // no field cut, as in the export
            var entry = JsonNode.Parse(find)!["matches"]![0]!;
            // what Mutagen shows as a field and is none: the app leaves it out (RecordTrees.IsField)
            string[] none = (string?)entry["type"] switch { "CLMT" => ["PhaseLength"], "WTHR" => ["CloudTextures"], "QUST" => ["QuestSubGroupTriggerSpecs"], _ => [] };
            foreach (var name in none)
            {
                Assert.True(entry["tree"]!.AsObject().Remove(name), name);
                foreach (var part in new[] { "fields", "entries" }) entry[part]!.AsObject().Remove(name);
            }
            Assert.Equal(entry.ToJsonString(Indented), ours["matches"]![row]!.ToJsonString(Indented));
            if (none.Length == 0) Assert.Contains(Between(find, "\"matches\": [", "\n  ],"), json); // to the byte, as printed
            links.Add(entry["tree"]!.ToJsonString());
            Assert.Equal(links[^1], session.Tree(key, [], out _)!.ToJsonString());

            // the same lines, but for the heading, the result, and the word for who shows the values
            var text = Write(session, key.ToString(), ExportFormat.Text).Text;
            var lines = Find(order, key).Replace("; find shows", "; the export shows").Replace("so find shows", "so the export shows").Replace(", and find shows that", ", and the export shows that").Split(Environment.NewLine)[1..^2].ToList();
            foreach (var name in none)
                while (lines.FindIndex(l => l.TrimStart().StartsWith(name + ":", StringComparison.Ordinal) || l.TrimStart() == name) is >= 0 and var at)
                    do lines.RemoveAt(at); // with what is under it
                    while (at < lines.Count && lines[at].Length - lines[at].TrimStart().Length > 4);
            Assert.Equal(lines, text.Split(Environment.NewLine)[1..^1]);
            Assert.DoesNotContain('\u001b', text);
        }
        // the links that test the naming are there: a keyword by its older copy, and FormKeys alone for the others
        Assert.Contains(links, l => l.Contains("Se_Keyword [") && l.Contains($"\"[{order.Quest}]\"") && l.Contains("\"[0ABCDE:SeBase.esm]\""));
        Assert.Contains(links, l => l.Contains($"\"[{order.Misc}]\"") && l.Contains("Se_LightRenamed ["));
        Assert.Contains(links, l => l.Contains($"\"CreatedObject\":\"Se_WeaponMod [{order.WeaponMod}]\""));
        Assert.DoesNotContain(links, l => l.Contains("Se_Key ["));
        Assert.Contains(Write(session, "Se_TalkTopic", ExportFormat.Text).Text.Split(Environment.NewLine), l => l.EndsWith(@"1: ""Hello\u001b there"""));
        // and a field that a partial form holds only part of
        Assert.Equal("Model.File", (string?)ours["matches"]!.AsArray().Single(m => m!["heldInPart"] != null)!["heldInPart"]![0]!["leavesOut"]);
        var held = Write(session, mug.ToString(), ExportFormat.Text).Text;
        Assert.Contains("  held in part: Model: the partial form in SePart.esm leaves out Model.File, which SeModel.esm's copy has", held);
        Assert.Contains("File: (left out by the partial form in SePart.esm; SeModel.esm's copy has it)", held);
    }

    [Fact]
    public void A_text_export_has_every_line_and_says_when_values_are_missing()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeLong.esm", PluginStyle.Full, "test", "made-up long list");
        var list = mod.FormLists.AddNew("Se_LongList");
        for (int i = 0; i < 2100; i++) list.Items.Add(order.Misc.ToLink<IStarfieldMajorRecordGetter>());
        order.Save(mod);
        order.Activate("SeBase.esm", "SeLong.esm");
        using var session = order.Open();
        var text = Write(session, "Se_LongList", ExportFormat.Text).Text;
        Assert.Contains("[2099]:", text);
        Assert.DoesNotContain("not shown", text);
        var was = FindTree.MaxNodes;
        try
        {
            FindTree.MaxNodes = 100;
            (text, var cut) = Write(session, "Se_LongList", ExportFormat.Text);
            Assert.Contains("more values not shown", text);
            Assert.Matches(@"^FLST .*SeLong\.esm: [0-9,]+ of its values are left out", Assert.Single(cut.Problems));
            Assert.Equal((1, 1), (Write(session, "Se_LongList", ExportFormat.Json).Result.Problems.Count, cut.Records));
            Assert.DoesNotContain("--json", text); // find's option, not ours
        }
        finally { FindTree.MaxNodes = was; }
    }

    /// <summary>Texts of 2,000 characters are whole, longer ones are cut, and the JSON has 2,000 lines of a topic, all by
    /// find's own code. Mutagen fails on a note's data when the file doesn't say which kind it is.</summary>
    [Fact]
    public void An_export_names_the_records_that_are_not_in_it_in_full()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeFull.esm", PluginStyle.Full, "test", "made-up long texts");
        mod.Messages.AddNew("Se_Whole").Description = new string('a', 2000);
        mod.Messages.AddNew("Se_CutText").Description = new string('a', 2001);
        var quest = mod.Quests.AddNew("Se_LongQuest");
        DialogTopic Topic(string name, int lines, string text)
        {
            var topic = new DialogTopic(mod) { EditorID = name };
            for (int i = 0; i < lines; i++)
            {
                var line = new DialogResponses(mod);
                line.Responses.Add(new DialogResponse { ResponseText = text });
                topic.Responses.Add(line);
            }
            quest.DialogTopics.Add(topic);
            return topic;
        }
        Topic("Se_CutLine", 1, new string('b', 2001));
        Topic("Se_Topic2001", 2001, "Hello");
        mod.Notes.AddNew("Se_NoKind").Data = new NoteVoice();
        mod.MiscItems.AddNew("Se_WholeBytes").FLAG = new byte[64];
        mod.MiscItems.AddNew("Se_CutBytes").FLAG = new byte[65];
        order.Save(mod);
        order.Change("SeFull.esm", "Se_NoKind", fields => fields.Where(f => f.Type != "DNAM"));
        order.Activate("SeBase.esm", "SeFull.esm");
        using var session = order.Open();
        string[] Problems(string query, ExportFormat format) => [.. Write(session, query, format).Result.Problems];

        foreach (var format in new[] { ExportFormat.Text, ExportFormat.Json })
        {
            Assert.Empty(Problems("Se_Whole", format));
            Assert.Matches(@"^MESG .*SeFull\.esm: 1 of its texts is cut, because an export has at most 2,000 characters of a text$", Assert.Single(Problems("Se_CutText", format)));
            Assert.Empty(Problems("Se_WholeBytes", format));
            Assert.Matches(@"^MISC .*: 1 of its values is cut, because an export has at most 64 bytes of a value that is only bytes$", Assert.Single(Problems("Se_CutBytes", format)));
            Assert.Matches(@"^DIAL .*: 1 of its texts is cut", Assert.Single(Problems("Se_CutLine", format)));
            Assert.Matches(@"^NOTE .*: 1 of its values can't be read$", Assert.Single(Problems("Se_NoKind", format)));
        }
        Assert.Empty(Problems("Se_Topic2001", ExportFormat.Text));
        Assert.Matches(@"^DIAL .*: 1 of its lines is left out, because a JSON export has at most 2,000 of a topic$", Assert.Single(Problems("Se_Topic2001", ExportFormat.Json)));
    }

    /// <summary>SeTalk.esm has a topic with three lines, and SeTalk2.esm has a whole copy of it with one more. find's code
    /// takes the lines from both copies.</summary>
    [Fact]
    public void A_topic_whose_lines_cannot_all_be_read_makes_the_export_incomplete()
    {
        using var order = new SessionTests.Order();
        FormKey quest = default, topic = default;
        void Talk(string file, params string[] texts)
        {
            var mod = Plugin.New(file, PluginStyle.Full, "test", "made-up talk");
            var q = new Quest(quest.IsNull ? mod.GetNextFormKey() : quest, StarfieldRelease.Starfield) { EditorID = "Se_LineQuest" };
            var t = new DialogTopic(topic.IsNull ? mod.GetNextFormKey() : topic, StarfieldRelease.Starfield) { EditorID = "Se_LineTopic" };
            (quest, topic) = (q.FormKey, t.FormKey);
            foreach (var text in texts)
            {
                var line = new DialogResponses(mod) { EditorID = "Se_" + text };
                line.Responses.Add(new DialogResponse { ResponseText = text });
                t.Responses.Add(line);
            }
            q.DialogTopics.Add(t);
            mod.Quests.Add(q);
            order.Save(mod);
        }
        Talk("SeTalk.esm", "One", "Two", "Three");
        Talk("SeTalk2.esm", "Four");
        order.Activate("SeBase.esm", "SeTalk.esm", "SeTalk2.esm");
        string[] Problems()
        {
            using var session = order.Open();
            return [.. Write(session, "Se_LineTopic", ExportFormat.Json).Result.Problems.Concat(Write(session, "Se_LineTopic", ExportFormat.Text).Result.Problems).Distinct()];
        }
        Assert.Empty(Problems());
        order.Change("SeTalk.esm", "Se_Two", fields => fields.Append(("BFCB", [])));
        Assert.Equal([$"DIAL {topic}: 1 of its lines in SeTalk.esm can't be read"], Problems());
        order.Change("SeTalk.esm", "Se_LineTopic", fields => fields.Append(("BFCB", [])));
        Assert.Equal([$"DIAL {topic}: 3 of its lines in SeTalk.esm can't be read"], Problems());
    }

    [Fact]
    public void Csv_has_a_line_per_record_and_no_formulas()
    {
        using var order = More();
        using (var session = order.Open())
        {
            var (text, result) = Write(session, "type:MISC", ExportFormat.Csv);
            var lines = text.Split(Environment.NewLine)[..^1];
            Assert.Equal(result.Records + 1, lines.Length);
            Assert.Equal("FormID,EditorID,Name,Type,Plugin", lines[0]);
            Assert.Contains($"0x{session.Index.Find(order.Misc)!.Value.FormId},Se_Misc,Made-up part,MISC,SePatch.esm", lines);
            Assert.EndsWith(@",Se_Odd\u001bId,""'=1+1\r\n""""two"""", lines"",MISC,SeMore.esm", lines.Single(l => l.Contains("Se_Odd")));
        }
        var mod = Plugin.New("SeSign.esm", PluginStyle.Full, "test", "made-up names");
        foreach (var start in "+-@") mod.MiscItems.AddNew("Se_Sign").Name = $"{start}cmd";
        order.Save(mod);
        order.Activate("SeBase.esm", "SeSign.esm");
        using var signs = order.Open();
        var names = Write(signs, "Se_Sign", ExportFormat.Csv).Text.Split(Environment.NewLine)[1..^1].Select(l => l.Split(',')[2]);
        Assert.Equal(["'+cmd", "'-cmd", "'@cmd"], names);
    }

    [Fact]
    public void A_query_is_a_FormKey_or_a_filter()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        FormKey[]? Keys(string query) => RecordExport.Find(session, query, out _)?.Select(r => session.Index[r].FormKey).ToArray();
        Assert.Equal([order.Misc], Keys(order.Misc.ToString())!);
        Assert.Equal([], Keys("ABCDEF:SeBase.esm")!);
        Assert.Equal([order.Medium, order.Light], Keys("Se_*Renamed")!);
        Assert.Null(RecordExport.Find(session, "plugin:None.esm", out var error));
        Assert.Contains("None.esm", error);
        Assert.Null(RecordExport.QueryProblem("ABCDEF:SeBase.esm"));
        Assert.Contains("isn't a record type", RecordExport.QueryProblem("type:QUESTS"));

        // a word to look for, though Mutagen takes it for a FormKey
        var mod = Plugin.New("SeNull.esm", PluginStyle.Full, "test", "made-up null");
        var key = mod.MiscItems.AddNew("Se_NullPart").FormKey;
        order.Save(mod);
        order.Activate("SeBase.esm", "SeNull.esm");
        using var nulls = order.Open();
        Assert.Equal([key], RecordExport.Find(nulls, "null", out _)!.Select(r => nulls.Index[r].FormKey));
    }

    /// <summary>A translated plugin, whose file has numbers in place of texts, without its Strings files. A number of 0 is no
    /// text.</summary>
    [Fact]
    public void Texts_that_are_not_in_the_Strings_files_make_an_export_incomplete()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeLocal.esm", PluginStyle.Full, "test", "made-up translated plugin");
        foreach (var id in new[] { "Se_NoText", "Se_NoNumber" })
        {
            var message = mod.Messages.AddNew(id);
            (message.Name, message.Description) = ("Name", "Description");
        }
        var quest = mod.Quests.AddNew("Se_LocalQuest");
        var topic = new DialogTopic(mod) { EditorID = "Se_LocalTopic" };
        var line = new DialogResponses(mod) { EditorID = "Se_LocalLine" };
        line.Responses.Add(new DialogResponse { ResponseText = "Hello" });
        topic.Responses.Add(line);
        quest.DialogTopics.Add(topic);
        order.Save(mod);
        order.Activate("SeBase.esm", "SeLocal.esm");
        using (var session = order.Open()) Assert.Empty(Write(session, "plugin:SeLocal.esm", ExportFormat.Json).Result.Problems);

        var file = order.PluginFile("SeLocal.esm");
        var bytes = File.ReadAllBytes(file);
        var header = bytes[..(24 + BitConverter.ToInt32(bytes, 4))];
        header[8] |= (byte)Flags.Localized;
        File.WriteAllBytes(file, PluginEdit.Rewrite(bytes, header, (rec, stored) =>
        {
            var fields = Subrecords.Parse(PluginEdit.Body(bytes, rec), out _).ToList();
            var number = BitConverter.GetBytes(fields.Exists(f => f.Type == "EDID" && Encoding.ASCII.GetString(f.Data).StartsWith("Se_NoNumber")) ? 0 : 7);
            return new PluginEdit.RecordChange(rec.FormId, null)
            {
                Replace = PluginEdit.PackFields(fields.Select(f => f.Type is "FULL" or "DESC" or "NAM1" ? new(f.Type, number) : f)), Flags = rec.Flags,
            };
        }));
        using var local = order.Open();
        string[] Problems(string query, ExportFormat format) => [.. Write(local, query, format).Result.Problems];
        Assert.Matches(@"^MESG .*: its name can't be read, or is missing from its plugin's Strings files$", Assert.Single(Problems("type:MESG", ExportFormat.Csv)));
        foreach (var format in new[] { ExportFormat.Text, ExportFormat.Json })
        {
            Assert.Matches(@"^MESG .*: 2 of its texts are missing from its plugin's Strings files$", Assert.Single(Problems("type:MESG", format)));
            Assert.Matches(@"^DIAL .*: 1 of the texts of its lines are missing from the Strings files of SeLocal\.esm$", Assert.Single(Problems("Se_LocalTopic", format)));
        }
    }

    /// <summary>Mutagen prints the error to the standard output when a scene has a field that it doesn't know there.</summary>
    [Fact]
    public void An_error_that_Mutagen_prints_does_not_mix_with_the_records()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeScene.esm", PluginStyle.Full, "test", "made-up scene");
        var quest = mod.Quests.AddNew("Se_SceneQuest");
        var scene = new Scene(mod) { EditorID = "Se_Scene" };
        scene.Actions = [new TimerSceneAction { Name = "Se_Action", Index = 1 }];
        quest.Scenes.Add(scene);
        order.Save(mod);
        order.Change("SeScene.esm", "Se_Action", fields => fields.SelectMany(f => f.Type == "INAM" ? [f, ("PAQO", new byte[4])] : new[] { f }));
        order.Activate("SeBase.esm", "SeScene.esm");
        var (output, error) = Captured(ExitCodes.Incomplete, () => AppProgram.Main(["export", "plugin:SeScene.esm", "--json", "--data", order.Data, "--plugins", order.PluginsTxt,
            "--log", Path.Combine(order.Dir, "e.log")]));
        Assert.Empty(output); // the records go past Console.Out, straight to the output
        Assert.Contains("RESULT: INCOMPLETE", error);
        Assert.Contains("PAQO", File.ReadAllText(Path.Combine(order.Dir, "e.log")));
    }

    /// <summary>Windows allows characters in a file name that change what a terminal shows.</summary>
    [Fact]
    public void A_plugins_file_name_is_safe_to_print_everywhere()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeOdd.esm", PluginStyle.Full, "test", "made-up name");
        mod.FormLists.AddNew("Se_OddList").Items.Add(mod.MiscItems.AddNew("Se_OddItem").ToLink<IStarfieldMajorRecordGetter>());
        order.Save(mod);
        const string name = "SeOdd\u202e\u009b.esm";
        File.Move(order.PluginFile("SeOdd.esm"), order.PluginFile(name));
        order.Activate("SeBase.esm", name);
        using var session = order.Open();
        var text = Write(session, "Se_OddList", ExportFormat.Text).Text;
        Assert.Matches(@"\[0\]: .*SeOdd\\u202e\\u009b\.esm\]", text);
        Assert.DoesNotContain(text, c => c is '\u202e' or '\u009b');
    }

    [Fact]
    public void A_record_that_cannot_be_read_makes_the_export_incomplete()
    {
        using var order = new SessionTests.Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        var file = Path.Combine(order.Dir, "out.json");
        var error = Export(order, ExitCodes.Incomplete, "type:MISC", "--json", "--out", file);
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Equal("incomplete", (string?)json["result"]);
        Assert.StartsWith("SePatch.esm: MISC", (string?)Assert.Single(json["problems"]!.AsArray()));
        Assert.Equal(2, json["matches"]!.AsArray().Count); // the result line counts what is in the file
        Assert.Contains("problem: SePatch.esm: MISC", error);
        Assert.Contains("RESULT: INCOMPLETE (exported 2 of 3 records", error);
        // what the terminal showed is in the log too
        var log = File.ReadAllLines(Path.Combine(order.Dir, "e.log"));
        foreach (var line in error.Split(Environment.NewLine).Where(l => l.StartsWith("note: ") || l.StartsWith("problem: ")))
            Assert.Contains(log, l => l.EndsWith($" WARN  {line}") || l.EndsWith($" WARN  {line[(line.IndexOf(' ') + 1)..]}"));
        Assert.Contains(log, l => l.Contains(" INFO  Opened 4 plugins ("));
        Export(order, ExitCodes.Incomplete, "type:MISC", "--out", file);
        Assert.Contains($"problems:{Environment.NewLine}  SePatch.esm: MISC", File.ReadAllText(file));
    }

    /// <summary>Se_Misc's winning copy holds no name, so the one before it counts. The other two winning copies hold one.</summary>
    [Fact]
    public void A_name_that_cannot_be_read_makes_a_csv_incomplete()
    {
        using var order = new SessionTests.Order();
        var name = Encoding.UTF8.GetBytes("Made-up name\0");
        order.Change("SePatch.esm", "Se_MediumRenamed", fields => fields.Append(("FULL", name)));
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("FULL", name)).Append(("BFCB", [])));
        var file = Path.Combine(order.Dir, "out.csv");
        var error = Export(order, ExitCodes.Incomplete, "type:MISC", "--csv", "--out", file);
        Assert.Contains($"problem: MISC {order.Light}: its name can't be read", error);
        Assert.Contains("RESULT: INCOMPLETE (exported 3 of 3 records", error);
        var lines = File.ReadAllLines(file);
        Assert.Contains(lines, l => l.EndsWith(",Se_LightRenamed,,MISC,SePatch.esm"));
        Assert.Contains(lines, l => l.EndsWith(",Se_MediumRenamed,Made-up name,MISC,SePatch.esm"));
        Assert.Contains(lines, l => l.EndsWith(",Se_Misc,Made-up part,MISC,SePatch.esm"));
    }

    [Fact]
    public void The_command_writes_the_file_and_ends_with_a_result_line()
    {
        using var order = More();
        var file = Path.Combine(order.Dir, "my records.csv");
        File.WriteAllText(file, "old");
        Assert.Contains($"RESULT: EXPORTED 1 record to {file} in ", Export(order, ExitCodes.Ok, "Se_Misc", "--csv", "--out", file));
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(file)[..3]); // for Excel
        Assert.Equal(["EditorID", "Se_Misc"], File.ReadAllLines(file).Select(l => l.Split(',')[1]));
        Assert.Contains("RESULT: EXPORTED", Export(order, ExitCodes.Ok, "Se_Misc", "--json", "--out", file));
        Assert.Equal((byte)'{', File.ReadAllBytes(file)[0]);

        Assert.Contains("RESULT: NOTHING EXPORTED (no record matches Nope* in 6 plugins", Export(order, ExitCodes.NothingFound, "Nope*", "--out", file));
        Assert.Contains("RESULT: NOT EXPORTED (type:QUESTS", Export(order, ExitCodes.BadArguments, "type:QUESTS", "--out", file));
        File.Delete(order.PluginsTxt);
        Assert.Contains("RESULT: NOT EXPORTED (", Export(order, ExitCodes.BadArguments, "Se_Misc", "--out", file));
        Assert.Equal((byte)'{', File.ReadAllBytes(file)[0]); // still the last export
        Assert.Single(Directory.EnumerateFiles(order.Dir, "my records*"));
    }

    [Fact]
    public void A_stop_leaves_the_old_file_as_it_was()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var file = Path.Combine(order.Dir, "out.txt");
        File.WriteAllText(file, "old");
        using var stop = new CancellationTokenSource();
        var rows = new StopAt(stop, Enumerable.Range(0, session.Index.Count).ToList(), 2);
        Assert.Throws<OperationCanceledException>(() => RecordExport.ToFile(session, rows, ExportFormat.Text, "all", file, stop.Token));
        Assert.Equal("old", File.ReadAllText(file));
        Assert.Single(Directory.EnumerateFiles(order.Dir, "out.txt*"));
    }

    /// <summary>Rows that ask for the stop when a certain one is read.</summary>
    sealed class StopAt(CancellationTokenSource stop, List<int> rows, int at) : IReadOnlyList<int>
    {
        public int this[int index] => rows[index];
        public int Count => rows.Count;
        public IEnumerator<int> GetEnumerator()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (i == at) stop.Cancel();
                yield return rows[i];
            }
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void An_export_never_writes_over_a_plugin_another_file_of_the_run_or_into_Data()
    {
        using var order = new SessionTests.Order();
        var plugin = order.PluginFile("SeBase.esm");
        var before = File.ReadAllBytes(plugin);
        var files = Directory.GetFileSystemEntries(order.Data);
        string Refused(string file) => Export(order, ExitCodes.BadArguments, "Se_Misc", "--out", file);
        Assert.Contains("not a .esm file", Refused(plugin));
        var copy = Path.Combine(order.Dir, "notes.txt");
        File.Copy(plugin, copy);
        Assert.Contains("already a plugin", Refused(copy));
        Assert.Contains("the game's Data folder", Refused(Path.Combine(order.Data, "records.txt")));
        Assert.Contains("the game's Data folder", Refused(Path.Combine(order.Data, "Sub", "..", "records.txt")));
        Assert.Contains("a load order", Refused(order.PluginsTxt));
        Assert.Contains("the same file as the log file", Refused(Path.Combine(order.Dir, "e.log")));
        Assert.Contains("is a folder", Refused(order.Dir));
        Assert.Contains("a folder that doesn't exist", Refused(Path.Combine(order.Dir, "none", "records.txt")));
        if (OperatingSystem.IsWindows())
        {
            var open = Path.Combine(order.Dir, "open.csv");
            using var spreadsheet = new FileStream(open, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            Assert.Contains("Close the program that has it open", Refused(open));
        }
        else // Windows needs a right for links that tests don't have
        {
            File.CreateSymbolicLink(Path.Combine(order.Dir, "link.txt"), plugin);
            Assert.Contains("not a .esm file", Refused(Path.Combine(order.Dir, "link.txt")));
            Directory.CreateSymbolicLink(Path.Combine(order.Dir, "linked"), order.Data);
            Assert.Contains("the game's Data folder", Refused(Path.Combine(order.Dir, "linked", "records.txt")));
        }
        Assert.Equal(before, File.ReadAllBytes(plugin));
        Assert.Equal(files, Directory.GetFileSystemEntries(order.Data));
    }

    /// <summary>With Mod Organizer the Data folder is known only when the load order is open.</summary>
    [Fact]
    public void The_Data_folder_that_Mod_Organizer_names_is_refused_too()
    {
        using var order = new SessionTests.Order();
        var mo2 = Path.Combine(order.Dir, "MO2");
        var profile = Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Default")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"),
            $"[General]\nselected_profile=Default\ngamePath=@ByteArray({order.Dir.Replace("\\", "\\\\")})\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "");
        File.Move(order.PluginsTxt, Path.Combine(profile, "plugins.txt"));
        var file = Path.Combine(order.Data, "records.txt");
        var error = Captured(ExitCodes.BadArguments, () =>
            AppProgram.Main(["export", "Se_Misc", "--mo2", mo2, "--out", file, "--log", Path.Combine(order.Dir, "e.log")])).Error;
        Assert.Contains("Opened 4 plugins", error);
        Assert.Contains("the game's Data folder", error);
        Assert.False(File.Exists(file));
    }

    /// <summary>Mod Organizer's settings can name another game folder, so Steam's usual one is no reason to refuse a file
    /// before they are read.</summary>
    [Fact]
    public void With_mo2_and_no_data_the_refusal_names_the_folder_in_use()
    {
        using var order = new SessionTests.Order();
        var mo2 = Path.Combine(order.Dir, "MO2");
        var profile = Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Default")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"),
            $"[General]\nselected_profile=Default\ngamePath=@ByteArray({order.Dir.Replace("\\", "\\\\")})\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "");
        File.Move(order.PluginsTxt, Path.Combine(profile, "plugins.txt"));
        var file = Path.Combine(order.Data, "records.txt");
        string[] args = ["export", "Se_Misc", "--mo2", mo2, "--out", file, "--log", Path.Combine(order.Dir, "e.log")];

        Assert.Null(ExportCommand.DataDirBeforeOpening(CommandLine.Parse(args).Options!));
        Assert.Null(RecordExport.Problem(file, "--out", ExportFormat.Text, null, []));
        Assert.Contains($"is in the folder used as the game's Data folder ({order.Data})", Captured(ExitCodes.BadArguments, () => AppProgram.Main(args)).Error);
        Assert.False(File.Exists(file));
        // known before the load order opens: --data, and Steam's usual folder without Mod Organizer
        Assert.Equal(order.Data, ExportCommand.DataDirBeforeOpening(CommandLine.Parse([.. args, "--data", order.Data]).Options!));
        Assert.Equal(DataFolder.Default, ExportCommand.DataDirBeforeOpening(CommandLine.Parse(["export", "Se_Misc", "--out", file]).Options!));
    }

    /// <summary>With Steam and Game Pass there are two, and only one is open.</summary>
    [Fact]
    public void Another_copy_of_the_games_Data_folder_is_refused_too()
    {
        using var box = new Sandbox();
        var data = Directory.CreateDirectory(Path.Combine(box.Dir, "Other", "Data")).FullName;
        var empty = Directory.CreateDirectory(Path.Combine(data, "New")).FullName;
        File.WriteAllText(Path.Combine(data, "Starfield.esm"), "");
        Assert.Contains("which holds Starfield.esm as the game's Data folder does", RecordExport.Problem(Path.Combine(data, "records.txt"), "--out", ExportFormat.Text, null, []));
        Assert.Contains("which holds Starfield.esm as the game's Data folder does", OutputFolder.Problem((string?)null, empty));
        Assert.Contains("which holds Starfield.esm as the game's Data folder does", OutputFolder.Problem((string?)null, data));
        Assert.Null(RecordExport.Problem(Path.Combine(box.Dir, "Other", "records.txt"), "--out", ExportFormat.Text, null, []));
    }

    /// <summary>As with <c>subst X:</c>. The drive's root, which holds the temp folder, stands in for the Data folder.</summary>
    [Fact]
    public void Nothing_is_written_when_the_Data_folder_is_the_root_of_a_drive()
    {
        using var box = new Sandbox();
        var folder = Directory.CreateDirectory(Path.Combine(box.Dir, "empty")).FullName;
        var root = Path.GetPathRoot(folder)!;
        Assert.Contains("is in the folder used as the game's Data folder", OutputFolder.Problem(root, folder));
        Assert.Contains("is in the folder used as the game's Data folder", RecordExport.Problem(Path.Combine(folder, "records.txt"), "--out", ExportFormat.Text, root, []));
        var other = Directory.CreateDirectory(Path.Combine(box.Dir, "emp")).FullName; // its name only starts the same
        Assert.Null(OutputFolder.Problem(other, folder));
        Assert.Null(RecordExport.Problem(Path.Combine(folder, "records.txt"), "--out", ExportFormat.Text, other, []));
    }

    /// <summary>Most of them have no plugin names, so their lines don't give them away. The profile's Plugins.txt can also
    /// be opened by itself.</summary>
    [Theory]
    [InlineData("modlist.txt")]
    [InlineData("plugins.txt")]
    [InlineData("loadorder.txt")]
    [InlineData("archives.txt")]
    [InlineData("lockedorder.txt")]
    public void The_files_of_a_Mod_Organizer_profile_are_never_written_over(string name)
    {
        using var order = new SessionTests.Order();
        var mo2 = Path.Combine(order.Dir, "MO2");
        var profile = Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Default")).FullName;
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\nselected_profile=Default\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "-Made-up mod\n");
        File.WriteAllText(Path.Combine(profile, "archives.txt"), "Made-up - Main.ba2\n");
        File.WriteAllText(Path.Combine(profile, "lockedorder.txt"), "# made up\n");
        File.Copy(order.PluginsTxt, Path.Combine(profile, "loadorder.txt"));
        File.Move(order.PluginsTxt, Path.Combine(profile, "plugins.txt"));
        var file = Path.Combine(profile, name);
        var before = File.ReadAllBytes(file);
        foreach (var opened in new[] { ("--mo2", mo2), ("--plugins", Path.Combine(profile, "plugins.txt")) })
        {
            var error = Captured(ExitCodes.BadArguments, () =>
                AppProgram.Main(["export", "Se_Misc", "--data", order.Data, opened.Item1, opened.Item2, "--out", file, "--log", Path.Combine(order.Dir, "e.log")])).Error;
            Assert.Contains("NOT EXPORTED", error);
            if (name is not ("plugins.txt" or "loadorder.txt")) Assert.Contains($"the Mod Organizer 2 profile's {name}", error); // those two are refused earlier
            Assert.Equal(before, File.ReadAllBytes(file));
        }
    }

    /// <summary>sf-mod-check reads past a component Mutagen doesn't know, so the export has to name it, as find does, and isn't
    /// complete.</summary>
    [Fact]
    public void An_export_names_a_component_Mutagen_doesnt_know()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeShip.esm", PluginStyle.Full, "test", "made-up ship");
        var ship = mod.GenericBaseForms.AddNew("Se_Ship");
        ship.Components.Add(new FullNameComponent { Name = "Made-up ship" });
        order.Save(mod);
        var file = order.PluginFile("SeShip.esm");
        var bytes = File.ReadAllBytes(file);
        var header = bytes[..(24 + BitConverter.ToInt32(bytes, 4))];
        File.WriteAllBytes(file, PluginEdit.Rewrite(bytes, header, (rec, _) => rec.Sig != "GBFM" ? null : new PluginEdit.RecordChange(rec.FormId, body =>
        {
            var fields = Subrecords.Parse(body, out var problem);
            Assert.Null(problem);
            var at = fields.FindLastIndex(f => f.Type == "BFCE") + 1;
            Assert.True(at > 0, "the ship has a component");
            fields.InsertRange(at, [("BFCB", [.. "BejMadeUp_Component"u8, 0]), ("BFCE", [])]);
            return PluginEdit.PackFields(fields);
        })));
        order.Activate("SeBase.esm", "SeShip.esm");

        const string NotRead = "not read: the component BejMadeUp_Component in SeShip.esm, which Mutagen doesn't know";
        var text = Path.Combine(order.Dir, "ship.txt");
        const string Problem = "the component BejMadeUp_Component in SeShip.esm isn't in the export, because Mutagen doesn't know it";
        var error = Export(order, ExitCodes.Incomplete, "Se_Ship", "--out", text);
        Assert.Contains(Problem, error);
        Assert.Contains("RESULT: INCOMPLETE (exported 1 of 1 record", error);
        Assert.Contains(NotRead, File.ReadAllText(text));
        var json = Path.Combine(order.Dir, "ship.json");
        Export(order, ExitCodes.Incomplete, "Se_Ship", "--json", "--out", json);
        var written = JsonNode.Parse(File.ReadAllText(json))!;
        Assert.NotNull(written["matches"]![0]!["componentsNotRead"]);
        Assert.Equal("incomplete", (string?)written["result"]);
        Assert.EndsWith(Problem, (string?)Assert.Single(written["problems"]!.AsArray()));
    }

    /// <summary>In a real terminal (a console without a window), through the terminal helper. The export can't end before
    /// Ctrl+C, because nobody reads the rest of its output until then.</summary>
    [Fact]
    public async Task Ctrl_C_stops_an_export_that_the_terminal_helper_started()
    {
        if (!OperatingSystem.IsWindows()) return; // the helper is for Windows only
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeMany.esm", PluginStyle.Full, "test", "made-up big mod");
        for (int i = 0; i < 1500; i++) mod.MiscItems.AddNew($"Se_Many{i}");
        order.Save(mod);
        order.Activate("SeBase.esm", "SeMany.esm");
        static ProcessStartInfo Start(string exe, params string[] args) => new(Path.Combine(AppContext.BaseDirectory, exe), args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var helper = Process.Start(Start("ContentExplorer.Launcher.exe", "export", "Se_Many*", "--json", "--data", order.Data,
            "--plugins", order.PluginsTxt, "--log", Path.Combine(order.Dir, "e.log")))!;
        var error = helper.StandardError.ReadToEndAsync();
        Assert.NotEqual(-1, helper.StandardOutput.Read()); // it is writing now
        using (var keys = Process.Start(Start("SpriggitStandIn.exe", "ctrl-c", helper.Id.ToString()))!)
        {
            await keys.WaitForExitAsync();
            Assert.Equal(0, keys.ExitCode);
        }
        await Task.Delay(500); // the helper would be gone by now, and the export would go on
        await helper.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(60));
        await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Contains("RESULT: STOPPED (the output is not complete)", await error);
        Assert.Equal(ExitCodes.Failed, helper.ExitCode);
    }

    [Theory]
    [InlineData("export")]
    [InlineData("export", "--json")]
    [InlineData("export", "")]
    [InlineData("export", "Bej*", "--json", "--csv")]
    [InlineData("export", "Bej*", "--out")]
    [InlineData("export", "Bej*", "more")]
    [InlineData("--json")]
    [InlineData("--out", "x.json")]
    [InlineData("paths", "--json", "--out", "x.json")]
    public void Export_arguments_that_make_no_sense_are_refused(params string[] args) => Assert.False(CommandLine.Parse(args).Ok);

    [Fact]
    public void Export_takes_any_text_as_its_query_and_help_lists_every_exit_code()
    {
        var o = CommandLine.Parse(["export", "--json", "paths", "--out=a.json", "--data", "D"]).Options!;
        Assert.Equal((Command.Export, "paths", true, "a.json", "D"), (o.Command, o.Query, o.Json, o.OutFile, o.DataDir));
        Assert.True(CommandLine.Parse(["export", "Bej*"]).UsesTerminal);
        Assert.Equal(Command.Help, CommandLine.Parse(["export", "--help"]).Options!.Command);
        foreach (var code in typeof(ExitCodes).GetFields().Select(f => (int)f.GetRawConstantValue()!))
            Assert.Matches(new Regex($@"^\s+{code}  \w", RegexOptions.Multiline), CommandLine.HelpText);
        Assert.Contains("Steam's usual folder on Windows", CommandLine.HelpText);   // Linux has none
    }
}

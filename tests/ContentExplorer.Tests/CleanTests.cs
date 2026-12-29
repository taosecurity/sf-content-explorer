using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using static ContentExplorer.Core.CellState;

namespace ContentExplorer.Tests;

/// <summary>The clean preview and cleaning, in Core and in the window. The stand-in for sf-mod-check runs its real clean code.</summary>
public sealed class CleanTests
{
    static readonly string Program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "SfModCheckStandIn.exe" : "SfModCheckStandIn");

    /// <summary>Starfield.esm (made up; clean undeletes only with a master of that name), ClGone.esm and ClBase.esm, in
    /// folders of their own as a mod manager has them, and ClMod.esm: an exact copy of ClGone's only record, seven of
    /// ClBase's, a changed one, a new one, and a cell of Starfield.esm with a deleted reference of that file and one of
    /// its own. Cleaning drops ClGone.esm, so ClBase.esm gets another place in the master list.</summary>
    sealed class Order : Sandbox
    {
        public string Data => Path.Combine(Dir, "Data");
        public string Mod => Path.Combine(Dir, "mods", "ClMod.esm");
        public FormKey Gone, Deleted, OwnDeleted, Changed, New;
        public readonly List<FormKey> Same = [];
        string Notes => Path.Combine(Dir, "notes.txt");

        public Order()
        {
            var game = Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up game");
            var thing = game.MiscItems.AddNew("Cl_Thing");
            var there = new PlacedObject(game) { Base = thing.ToNullableLink<IPlaceableObjectGetter>() };
            Deleted = there.FormKey;
            var room = new Cell(game) { EditorID = "Cl_Cell" };
            room.Temporary.Add(there);
            game.Cells.Add(Block(room));
            Save(game, Data);
            var gone = Plugin.New("ClGone.esm", PluginStyle.Full, "test", "made-up master");
            var goneItem = gone.MiscItems.AddNew("Cl_Gone");
            Gone = goneItem.FormKey;
            Save(gone, Path.Combine(Dir, "gone"));
            var b = Plugin.New("ClBase.esm", PluginStyle.Full, "test", "made-up master");
            var items = Enumerable.Range(0, 8).Select(i => b.MiscItems.AddNew($"Cl_Item{i}")).ToList();
            foreach (var item in items) item.Value = 5;
            Save(b, Path.Combine(Dir, "base"));

            var mod = Plugin.New("ClMod.esm", PluginStyle.Full, "test", "made-up mod");
            mod.MiscItems.Add((MiscItem)goneItem.DeepCopy());
            foreach (var item in items) mod.MiscItems.Add((MiscItem)item.DeepCopy());
            mod.MiscItems.Single(i => i.FormKey == items[0].FormKey).Value = 6;
            Changed = items[0].FormKey;
            Same.AddRange(items.Skip(1).Select(i => i.FormKey));
            New = mod.MiscItems.AddNew("Cl_New").FormKey;
            var own = new PlacedObject(mod) { Base = thing.ToNullableLink<IPlaceableObjectGetter>() };
            OwnDeleted = own.FormKey;
            var cell = (Cell)room.DeepCopy();
            cell.Temporary.Add(own);
            mod.Cells.Add(Block(cell));
            Save(mod, Path.Combine(Dir, "mods"), "Starfield.esm", "ClGone.esm", "ClBase.esm");
            // as the Creation Kit stores a deleted reference: only its base is left
            var bytes = File.ReadAllBytes(Mod);
            File.WriteAllBytes(Mod, PluginEdit.Rewrite(bytes, bytes[..(24 + BitConverter.ToInt32(bytes, 4))], (rec, stored) => rec.Sig != "REFR" ? null
                : new PluginEdit.RecordChange(rec.FormId, null)
                {
                    Replace = PluginEdit.PackFields(Subrecords.Parse(PluginEdit.Body(bytes, rec), out _).Where(f => f.Type == "NAME")), Flags = rec.Flags | Flags.Deleted,
                }));
            Environment.SetEnvironmentVariable("SFMODCHECK_STANDIN_NOTES", Notes);
        }

        /// <summary>Gives the plugin's own item a name that is in a string table beside the plugin, as in a translated mod.</summary>
        public void Localize(string name)
        {
            var bytes = File.ReadAllBytes(Mod);
            var header = bytes[..(24 + BitConverter.ToInt32(bytes, 4))];
            header[8] |= (byte)Flags.Localized;
            File.WriteAllBytes(Mod, PluginEdit.Rewrite(bytes, header, (rec, stored) =>
            {
                var fields = Subrecords.Parse(PluginEdit.Body(bytes, rec), out _).ToList();
                if (!fields.Exists(f => f.Type == "EDID" && System.Text.Encoding.ASCII.GetString(f.Data).StartsWith("Cl_New"))) return null;
                fields.Insert(1, new("FULL", BitConverter.GetBytes(1)));
                return new PluginEdit.RecordChange(rec.FormId, null) { Replace = PluginEdit.PackFields(fields), Flags = rec.Flags };
            }));
            byte[] text = [.. System.Text.Encoding.UTF8.GetBytes(name), 0];
            var strings = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Mod)!, "Strings")).FullName;
            // one entry: its number and its place in the text
            File.WriteAllBytes(Path.Combine(strings, "ClMod_en.strings"), [.. new[] { 1, text.Length, 1, 0 }.SelectMany(BitConverter.GetBytes), .. text]);
        }

        /// <summary>Another version of ClBase.esm, which has the value that ClMod.esm gives the changed item.</summary>
        public void OldBase(string dir)
        {
            var old = Plugin.New("ClBase.esm", PluginStyle.Full, "test", "made-up master");
            for (int i = 0; i < 8; i++) old.MiscItems.AddNew($"Cl_Item{i}").Value = i == 0 ? 6 : 5;
            using var g = new GameData(dir);
            PluginWriter.Write(old, dir, g, new() { GapCheck = false, FixEffects = false });
        }

        static CellBlock Block(Cell cell) => new()
        {
            BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [cell] }],
        };

        void Save(StarfieldMod mod, string dir, params string[] masters)
        {
            Directory.CreateDirectory(dir);
            var all = Directory.CreateDirectory(Path.Combine(Dir, "all")).FullName; // BuildKit wants the masters together
            using var g = new GameData(all);
            foreach (var m in masters) g.Open(m);
            var how = new WriteOptions { GapCheck = false, FixEffects = false };
            if (masters.Length > 0) how = new() { GapCheck = false, FixEffects = false, Masters = masters.Select(m => ModKey.FromFileName(m)).ToList() };
            PluginWriter.Write(mod, dir, g, how);
            File.Copy(Path.Combine(dir, mod.ModKey.FileName), Path.Combine(all, mod.ModKey.FileName));
        }

        public string Folder(string name) => Directory.CreateDirectory(Path.Combine(Dir, name)).FullName;

        public static void How(string how) => Environment.SetEnvironmentVariable("SFMODCHECK_STANDIN", how);

        /// <summary>The stand-in's temp folder, then its arguments.</summary>
        public string[] Started => File.ReadAllLines(Notes);
        public bool Ran => File.Exists(Notes);

        public async Task Waiting()
        {
            for (int i = 0; !File.Exists(Notes + ".waiting"); i++, await Task.Delay(20)) Assert.True(i < 1500, "the stand-in didn't start");
            File.Delete(Notes + ".waiting");
        }

        public SessionInput What(string? plugin = null) => new()
        {
            DataDir = Data, Plugins = [plugin ?? Mod], MastersDirs = [Path.Combine(Dir, "gone"), Path.Combine(Dir, "base")],
        };

        public override void Dispose()
        {
            How("");
            Environment.SetEnvironmentVariable("SFMODCHECK_STANDIN_NOTES", null);
            base.Dispose();
        }
    }

    static CleanPreview Preview(ContentSession session, string plugin = "ClMod.esm") =>
        Cleaner.Preview(Program, session, session.Plugins.ToList().IndexOf(plugin));

    [Fact]
    public void Every_record_that_cleaning_changes_is_marked_and_nothing_stays_behind()
    {
        using var order = new Order();
        using var session = ContentSession.Open(order.What());
        Assert.Empty(session.Problems);
        var before = StandIn.TempFolders();
        var hash = SHA256.HashData(File.ReadAllBytes(order.Mod));
        var preview = Preview(session);

        // more ITMs than the five that the program's report lists
        var expected = order.Same.Append(order.Gone).Select(k => (Key: k, Mark: CleanMark.Itm))
            .Append((Key: order.Deleted, Mark: CleanMark.Undeleted)).Append((Key: order.OwnDeleted, Mark: CleanMark.StillDeleted));
        Assert.Equal(expected.Select(e => (session.Index.Find(e.Key)!.Value.Row, e.Mark)).OrderBy(e => e.Item1), preview.Marks.Select(m => (m.Key, m.Value)).OrderBy(m => m.Key));
        Assert.Equal((8, 1, false), (preview.Removed, preview.Undeleted, preview.AlreadyClean));
        Assert.Equal("Master(s) no longer needed, which cleaning drops: ClGone.esm", Assert.Single(preview.Notes));

        Assert.Equal(before, StandIn.TempFolders());
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(order.Mod)));
        Assert.Equal([order.Mod], Directory.GetFiles(Path.GetDirectoryName(order.Mod)!));
        Assert.Contains("content-explorer-", order.Started[0]); // its temp files go with ours, also when it is stopped
        Assert.Equal(["clean", order.Mod, "--out"], order.Started[1..4]);
        Assert.StartsWith(Path.TrimEndingDirectorySeparator(order.Started[0]), order.Started[4]);
    }

    [Fact]
    public void A_clean_plugin_has_no_mark_and_a_wrong_count_is_said()
    {
        using var order = new Order();
        using (var session = ContentSession.Open(order.What(Path.Combine(order.Dir, "base", "ClBase.esm"))))
        {
            var preview = Preview(session, "ClBase.esm");
            Assert.True(preview.AlreadyClean);
            Assert.Empty(preview.Marks);
        }
        Order.How("miscount");
        using var mod = ContentSession.Open(order.What());
        Assert.Equal("Not every record could be marked: sf-mod-check removes 8 and brings back 7, and the list marks 8 and 1.", Preview(mod).Notes[0]);
    }

    /// <summary>The program calls a plugin cleaned too when only its header had to be set right.</summary>
    [Fact]
    public void A_plugin_that_only_needs_its_header_fixed_says_so()
    {
        using var order = new Order();
        var file = Path.Combine(order.Dir, "base", "ClBase.esm");
        var bytes = File.ReadAllBytes(file);
        Assert.Equal("HEDR", System.Text.Encoding.ASCII.GetString(bytes, 24, 4));
        var (count, next) = (BitConverter.ToInt32(bytes, 34), BitConverter.ToInt32(bytes, 38));
        BitConverter.GetBytes(count + 5).CopyTo(bytes, 34);
        BitConverter.GetBytes(0x801).CopyTo(bytes, 38);
        File.WriteAllBytes(file, bytes);
        using var session = ContentSession.Open(order.What(file));
        var preview = Preview(session, "ClBase.esm");
        Assert.Equal((0, 0, false), (preview.Removed, preview.Undeleted, preview.AlreadyClean));
        Assert.Equal($"Cleaning sets the plugin's header right: its record count ({count + 5} becomes {count}), the number for its next new record ({0x801} becomes {next}).", Assert.Single(preview.Notes));
    }

    [Fact]
    public void A_refusal_and_another_program_say_why()
    {
        using var order = new Order();
        using var session = ContentSession.Open(order.What());
        var before = StandIn.TempFolders();
        // an official plugin: it stops before there is a report
        var official = Assert.Throws<SessionException>(() => { Preview(session, "Starfield.esm"); });
        Assert.Equal("sf-mod-check can't clean Starfield.esm: Starfield.esm is an official plugin, and clean never changes those.", official.Message);
        Assert.Contains("Starfield.esm is an official plugin, and clean never changes those.", official.Details);
        Order.How("old");
        var old = Assert.Throws<SessionException>(() => { Preview(session); });
        Assert.Contains("0.38.1 or later", old.Message);
        Assert.Equal(2, old.Details.Count);
        Assert.StartsWith("RESULT: made-up", old.Details[1]);
        Assert.All(old.Details, l => Assert.DoesNotContain('\u001b', l));
        Assert.Equal(before, StandIn.TempFolders());
    }

    /// <summary>0.38.0 can remove a real change, so it must not write even one file.</summary>
    [Fact]
    public void An_earlier_version_is_not_run()
    {
        using var order = new Order();
        using var session = ContentSession.Open(order.What());
        Order.How("0.38.0");
        var to = order.Folder("out");
        foreach (var run in new Action[] { () => Preview(session), () => Cleaner.Clean(Program, session, session.Plugins.ToList().IndexOf("ClMod.esm"), to) })
            Assert.StartsWith("sf-mod-check 0.38.0 isn't used for cleaning, because it can remove a real change. Get 0.38.1 or later", Assert.Throws<SessionException>(run).Message);
        Assert.False(order.Ran);
        Assert.Empty(Directory.GetFileSystemEntries(to));
    }

    [Fact]
    public void A_plugin_that_cannot_be_cleaned_gives_the_reports_reason()
    {
        using var order = new Order();
        using var session = ContentSession.Open(order.What());
        Order.How("lost");
        var refused = Assert.Throws<SessionException>(() => { Preview(session); });
        Assert.StartsWith("sf-mod-check can't clean ClMod.esm: its master ClGone.esm", refused.Message);
        Assert.Contains("--masters-dir", refused.Message);
    }

    /// <summary>As with Mod Organizer when an old copy of a master is still in the Data folder: with that one, the changed
    /// record would count as an exact copy too.</summary>
    [Fact]
    public void A_plugin_is_cleaned_against_the_masters_that_are_open()
    {
        using var order = new Order();
        order.OldBase(order.Data);
        using (var session = ContentSession.Open(order.What()))
        {
            var preview = Preview(session);
            Assert.Equal(8, preview.Removed);
            Assert.DoesNotContain(session.Index.Find(order.Changed)!.Value.Row, preview.Marks.Keys);
        }

        // with several plugins opened by hand, no order of the folders gives the open masters
        var mods = Path.GetDirectoryName(order.Mod)!;
        File.Copy(Path.Combine(order.Dir, "base", "ClBase.esm"), Path.Combine(mods, "ClBase.esm"));
        order.OldBase(Path.Combine(order.Dir, "gone"));
        using var two = ContentSession.Open(new() { DataDir = order.Data, Plugins = [order.Mod, Path.Combine(order.Dir, "gone", "ClGone.esm")] });
        var refused = Assert.Throws<SessionException>(() => { Preview(two); });
        Assert.Contains($"against {Path.Combine(order.Dir, "gone", "ClBase.esm")}, but {Path.Combine(mods, "ClBase.esm")} is the one that is open", refused.Message);
    }

    /// <summary>The program would read the new file, and the marks and the grid still show the records of the old one.</summary>
    [Fact]
    public void A_plugin_or_master_that_was_saved_again_is_not_cleaned()
    {
        using var order = new Order();
        foreach (var file in new[] { order.Mod, Path.Combine(order.Dir, "base", "ClBase.esm") })
        {
            using var session = ContentSession.Open(order.What());
            var was = File.GetLastWriteTimeUtc(file);
            File.SetLastWriteTimeUtc(file, was.AddMinutes(1));
            var refused = Assert.Throws<SessionException>(() => { Preview(session); });
            Assert.Equal($"The file of {Path.GetFileName(file)} has changed since it was opened here. Open the load order again, then clean.", refused.Message);
            Assert.Throws<SessionException>(() => { Clean(session, order.Folder("out")); });
            Assert.False(order.Ran);
            Assert.Empty(Directory.GetFileSystemEntries(order.Folder("out")));
        }
        using var again = ContentSession.Open(order.What());
        Assert.Equal(8, Preview(again).Removed);
    }

    static CleanResult Clean(ContentSession session, string folder, string plugin = "ClMod.esm") =>
        Cleaner.Clean(Program, session, session.Plugins.ToList().IndexOf(plugin), folder);

    /// <summary>The copy is finished and proven then, so nobody must be told to delete it.</summary>
    [Fact]
    public async Task A_stop_after_the_program_has_finished_comes_too_late()
    {
        using var order = new Order();
        using var session = ContentSession.Open(order.What());
        var folder = order.Folder("out");
        using var cancel = new CancellationTokenSource();
        Task<CleanResult> cleaning;
        var reading = (Lock)typeof(ContentSession).GetField("reading", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(session)!;
        reading.Enter(); // the copy can't be opened until this is let go
        try
        {
            cleaning = Task.Run(() => Cleaner.Clean(Program, session, session.Plugins.ToList().IndexOf("ClMod.esm"), folder, null, cancel.Token));
            // the program's end can't be seen from here, only that it has written its last file and none of its name runs
            for (int i = 0; !File.Exists(Path.Combine(folder, "clean-report.html")) || System.Diagnostics.Process.GetProcessesByName("SfModCheckStandIn").Length > 0; i++, Thread.Sleep(20))
                Assert.True(i < 1500, "the stand-in didn't end");
            Thread.Sleep(1000);
            cancel.Cancel();
        }
        finally { reading.Exit(); }
        var result = await cleaning.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((Path.Combine(folder, "ClMod.esm"), true), (result.Copy, result.Shown));
    }

    static string[] Texts(FieldRow row) => row.Cells.Select(c => string.Concat(c.Select(p => p.Text))).ToArray();

    [Fact]
    public void The_cleaned_copy_is_the_programs_own_and_stands_beside_the_original()
    {
        using var order = new Order();
        using var session = ContentSession.Open(order.What());
        var before = StandIn.TempFolders();
        var hash = SHA256.HashData(File.ReadAllBytes(order.Mod));
        Assert.Single(session.ViewCopies(order.New)!.Columns);
        var folder = order.Folder("out");
        var result = Clean(session, folder);

        Assert.Equal((Path.Combine(folder, "ClMod.esm"), Path.Combine(folder, "clean-report.html"), true), (result.Copy, result.Report, result.Shown));
        Assert.Equal(Preview(session).Marks.OrderBy(m => m.Key), result.Found.Marks.OrderBy(m => m.Key));
        Assert.Equal(["diff", "gap", "check"], result.Proofs);
        Assert.Contains("ClGone.esm", result.Found.Notes[0]);
        Assert.All(result.Found.Notes.Skip(1), n => Assert.Matches("^Proof (diff|gap|check): passed\\. .", n));
        var direct = order.Folder("direct");
        var ran = ProgramRunner.Run(Program, ["clean", order.Mod, "--out", direct, "--data", order.Data, "--masters-dir", Path.Combine(order.Dir, "gone"), "--masters-dir", Path.Combine(order.Dir, "base")]);
        Assert.Equal(0, ran.ExitCode);
        Assert.Equal(File.ReadAllBytes(Path.Combine(direct, "ClMod.esm")), File.ReadAllBytes(result.Copy!));
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(order.Mod)));
        Assert.Equal([order.Mod], Directory.GetFiles(Path.GetDirectoryName(order.Mod)!));
        Assert.Equal(before, StandIn.TempFolders());

        // an ITM: gone, and the master's copy counts, which is the same
        var same = session.ViewCopies(order.Same[0])!;
        Assert.Empty(same.Problems);
        Assert.Equal([new("ClBase.esm", false, false, true, null), new("ClMod.esm", true, false, true, 0), new("ClMod.esm (cleaned)", false, false, true, 1, Cleaned: true, Removed: true)], same.Compared);
        Assert.DoesNotContain(same.Rows, r => r.Differs);
        Assert.Equal(["5", "5", "5"], Texts(same.Rows.Single(r => r.Name == "Value")));
        // a real change stays, although its master has another number in the copy
        var changed = session.ViewCopies(order.Changed)!;
        Assert.Equal(new("ClMod.esm (cleaned)", false, false, true, 1, Cleaned: true), changed.Compared[2]);
        var value = changed.Rows.Single(r => r.Name == "Value");
        Assert.Equal(["5", "6", "6"], Texts(value));
        Assert.Equal([None, Changed, Same], value.States);
        // the deleted reference is back, with what its master has
        var back = session.ViewCopies(order.Deleted)!;
        Assert.Empty(back.Problems);
        Assert.False(back.Compared[2].Removed);
        Assert.Contains(back.Rows, r => r.States[2] is Changed or Added);
        // a record that only the plugin has gets the column too
        var own = session.ViewCopies(order.New)!;
        Assert.Equal([new("ClMod.esm", true, false, true, null), new("ClMod.esm (cleaned)", false, false, true, 0, Cleaned: true)], own.Compared);
        Assert.DoesNotContain(own.Rows, r => r.Differs);

        // cleaned again somewhere else: the newer copy shows, and the files are free when the session is closed
        var again = Clean(session, order.Folder("again"));
        File.Delete(result.Copy!);
        Assert.Equal(3, session.ViewCopies(order.Changed)!.Compared.Count);
        session.Dispose();
        File.Delete(again.Copy!);
    }

    /// <summary>As a virus scanner does with a new file.</summary>
    [Fact]
    public void A_good_copy_that_another_program_locks_is_not_called_a_failure()
    {
        using var order = new Order();
        using var session = ContentSession.Open(order.What());
        Order.How("say");
        var copy = Path.Combine(order.Folder("out"), "ClMod.esm");
        FileStream? held = null;
        CleanResult result;
        try
        {
            result = Cleaner.Clean(Program, session, session.Plugins.ToList().IndexOf("ClMod.esm"), Path.GetDirectoryName(copy)!,
                line => { if (line == "stand-in: finished") held = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.None); });
            Assert.NotNull(held);
        }
        finally { held?.Dispose(); }
        Assert.Equal((copy, false), (result.Copy, result.Shown));
        Assert.Equal((8, 1, false), (result.Found.Removed, result.Found.Undeleted, result.Found.AlreadyClean));
        Assert.Empty(result.Found.Marks);
        Assert.Equal(["diff", "gap", "check"], result.Proofs);
        Assert.Contains(result.Found.Notes, n => n.StartsWith("The cleaned copy is good, but its records can't be marked in the list, because it or the original can't be read here ("));
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void A_translated_plugins_text_shows_in_the_copy_too()
    {
        using var order = new Order();
        order.Localize("Made-up name");
        using var session = ContentSession.Open(order.What());
        Assert.True(Clean(session, order.Folder("out")).Shown);
        var name = session.ViewCopies(order.New)!.Rows.Single(r => r.Name == "Name");
        Assert.Equal(["Made-up name", "Made-up name"], Texts(name));
        Assert.Equal([None, Same], name.States);
    }

    /// <summary>CoBase.esm, Co1.esm (a partial form with a new value), Co2.esm (an ITM), Co3.esm, and Co4.esm, which has
    /// Co3.esm as a master.</summary>
    [Fact]
    public void Without_the_ITM_the_copy_before_it_counts_and_later_copies_keep_their_places()
    {
        using var order = new SessionTests.Order();
        FormKey other = default;
        var key = CompareTests.Misc(order,
            (_, copy) => { copy.Clear(); (copy.EditorID, copy.Value, copy.MajorRecordFlagsRaw) = ("Co_Misc", 40, 0x4000); },
            (_, _) => { },
            (mod, copy) => { copy.Value = 60; other = mod.MiscItems.AddNew("Co_Other").FormKey; },
            (mod, copy) => { copy.Value = 61; mod.MiscItems.Add(new MiscItem(other, StarfieldRelease.Starfield) { EditorID = "Co_Other" }); });
        using var session = order.Open();
        Assert.True(Clean(session, Directory.CreateDirectory(Path.Combine(order.Dir, "out")).FullName, "Co2.esm").Shown);
        var view = session.Compare(key)!;
        Assert.Empty(view.Problems);
        Assert.Equal(["CoBase.esm", "Co1.esm", "Co2.esm", "Co2.esm (cleaned)", "Co3.esm", "Co4.esm"], view.Columns.Select(c => c.Plugin));
        Assert.Equal([null, 0, 0, 2, 0, 4], view.Columns.Select(c => c.ComparedWith));
        Assert.Equal([5], Enumerable.Range(0, 6).Where(i => view.Columns[i].Winner));
        var value = view.Rows.Single(r => r.Name == "Value");
        Assert.Equal(["25", "40", "25", "40", "60", "61"], Texts(value));
        Assert.Equal([None, Changed, Same, Changed, Changed, Changed], value.States);
        // what the partial form keeps is compared with the ITM's own
        Assert.Equal([None, Kept, Same, Same, Same, Same], view.Rows.Single(r => r.Name == "Name").States);
        // the load order is as it was
        Assert.Equal(5, session.Index.Find(key)!.Value.Copies.Count);
        Assert.Equal(["CoBase.esm", "Co1.esm"], session.Compare(session.Index.Find(key)!.Value.FormKey)!.Columns.Take(2).Select(c => c.Plugin));
    }

    [Fact]
    public void Only_an_empty_folder_outside_the_game_is_used_and_a_failure_deletes_nothing()
    {
        using var order = new Order();
        using var session = ContentSession.Open(order.What());
        void Refused(string folder, string why)
        {
            Assert.Contains(why, Assert.Throws<SessionException>(() => { Clean(session, folder); }).Message);
            Assert.False(order.Ran);
        }
        Refused(order.Data, "in the folder used as the game's Data folder");
        Refused(Directory.CreateDirectory(Path.Combine(order.Data, "sub")).FullName, "in the folder used as the game's Data folder");
        Refused(Path.GetDirectoryName(order.Mod)!, "isn't empty");
        Refused(Path.Combine(order.Dir, "nowhere"), "doesn't exist");
        Assert.True(File.Exists(order.Mod));

        foreach (var (how, says, leaves) in new[]
                 { ("lost", "can't clean ClMod.esm: its master ClGone.esm", true), ("old", "0.38.1 or later", false), ("unproven", "0.38.1 or later", true) }) // a refusal leaves its report
        {
            Order.How(how);
            var folder = order.Folder(how);
            Assert.Contains(says, Assert.Throws<SessionException>(() => { Clean(session, folder); }).Message);
            Assert.True(order.Ran);
            Assert.Equal(leaves, OutputFolder.Left(folder) != null);
        }
        Assert.Single(session.ViewCopies(order.New)!.Columns);

        Order.How("");
        using var clean = ContentSession.Open(order.What(Path.Combine(order.Dir, "base", "ClBase.esm")));
        var to = order.Folder("out");
        var none = Clean(clean, to, "ClBase.esm");
        Assert.Equal((null, Path.Combine(to, "clean-report.html"), false, true), (none.Copy, none.Report, none.Shown, none.Found.AlreadyClean));
        Assert.False(File.Exists(Path.Combine(to, "ClBase.esm")));
        Assert.True(File.Exists(none.Report));
    }

    static T Find<T>(MainWindow w, string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;

    static MainWindow Show(Order order, string program)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(order.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var settings = store.Load();
        settings.SfModCheckProgram = program;
        var w = new MainWindow(new AppSession(new CliOptions { DataDir = order.Data }, Logger.Null, store, settings));
        w.Show();
        return w;
    }

    /// <summary>So that a failed test says what failed, and not that a file is still open.</summary>
    sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    static async Task Click(MainWindow w, string item = "PreviewClean")
    {
        Find<MenuItem>(w, item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await w.Exporting;
        await w.Filtering;
        Dispatcher.UIThread.RunJobs();
    }

    static string Said(MainWindow w) => Find<TextBlock>(w, "ExportStatus").Text!;
    static RecordList Listed(MainWindow w) => (RecordList)Find<ListBox>(w, "Records").ItemsSource!;

    /// <summary>The marks on the screen.</summary>
    static List<string> Shown(MainWindow w) => Find<ListBox>(w, "Records").GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible && t.Text is "ITM" or "undelete" or "deleted").Select(t => t.Text!).Order(StringComparer.Ordinal).ToList();

    [AvaloniaFact]
    public async Task The_record_list_shows_the_marks_until_another_load_order_opens()
    {
        using var order = new Order();
        var w = Show(order, "");
        Assert.False(Find<MenuItem>(w, "CleanPlugin").IsEnabled);
        await w.OpenAsync(order.What());
        await Click(w);
        Assert.Equal("This needs the sf-mod-check command-line program. Pick it in Settings, Outside programs.", Said(w));
        w.Close();

        w = Show(order, Program);
        await w.OpenAsync(order.What());
        await w.Filtering;
        var only = Find<CheckBox>(w, "CleanOnly");
        Assert.False(only.IsVisible);
        await Click(w); // none is selected: the opened one
        Assert.Equal("Cleaning ClMod.esm would remove 8 record(s) that are the same as in a master (ITMs), and bring back 1 deleted reference(s) as disabled ones. " +
                     "The record list marks them, with any record that stays deleted. No plugin was changed.", Said(w));
        Assert.Contains("ClGone.esm", Assert.Single(Find<ListBox>(w, "ExportProblems").ItemsSource!.Cast<string>()));
        Assert.True(only is { IsVisible: true, IsChecked: true });
        Assert.Equal(10, Listed(w).Records);
        Assert.Equal([.. Enumerable.Repeat("ITM", 8), "deleted", "undelete"], Shown(w));

        only.IsChecked = false;
        await w.Filtering;
        Assert.Equal(w.OpenSession!.Index.Count, Listed(w).Records);
        Listed(w).OpenAll();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("ITM", Shown(w)); // the marks stay in the whole list

        only.IsChecked = true;
        await w.OpenAsync(order.What());
        await w.Filtering;
        Assert.False(only.IsVisible);
        Assert.Equal(w.OpenSession!.Index.Count, Listed(w).Records);
        Listed(w).OpenAll();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(Shown(w));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Cancel_and_closing_the_window_stop_a_preview_and_leave_nothing()
    {
        using var order = new Order();
        var w = Show(order, Program);
        await w.OpenAsync(order.What());
        var before = StandIn.TempFolders();
        Order.How("wait");
        var running = Click(w);
        await order.Waiting();
        Assert.All(["PreviewClean", "CleanPlugin", "ExportMenu"], item => Assert.False(Find<MenuItem>(w, item).IsEnabled));
        Assert.True(Find<MenuItem>(w, "ToolsMenu").IsEnabled); // the tools in it work on their own
        Assert.True(File.Exists(Path.Combine(order.Started[0], "half.esm")));
        Find<Button>(w, "ExportStop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await running;
        Assert.Equal("The clean preview was cancelled. No plugin was changed.", Said(w));
        Assert.Equal(before, StandIn.TempFolders());
        Assert.All(["PreviewClean", "CleanPlugin", "ExportMenu"], item => Assert.True(Find<MenuItem>(w, item).IsEnabled));

        running = Click(w);
        await order.Waiting();
        w.Close();
        Assert.Equal(before, StandIn.TempFolders()); // at once: the program may end right after
        await running;
    }

    [AvaloniaFact]
    public async Task Cleaning_asks_first_and_shows_the_copy_in_the_record_view()
    {
        using var order = new Order();
        var w = Show(order, Program);
        using var close = new CloseAtEnd(w);
        await w.OpenAsync(order.What());
        await w.Filtering;
        w.Go(order.Same[0]);
        await w.Viewing;
        var asked = new List<string>();
        var answer = false;
        w.Asker = (text, _) => { asked.Add(text); return Task.FromResult(answer); };
        var folder = order.Folder("out");
        w.FolderPicker = _ => Task.FromResult<string?>(order.Data);
        await Click(w, "CleanPlugin");
        Assert.StartsWith("No cleaned copy was written, and no plugin was changed. ", Said(w));
        Assert.Contains("Data folder", Said(w));
        Assert.Empty(asked);
        w.FolderPicker = _ => Task.FromResult<string?>(null);
        await Click(w, "CleanPlugin");
        w.FolderPicker = _ => Task.FromResult<string?>(folder);
        await Click(w, "CleanPlugin");
        Assert.Equal($"sf-mod-check will write a cleaned copy of ClMod.esm, with its report, into {folder}. The plugin itself isn't changed.", Assert.Single(asked));
        Assert.False(order.Ran);

        answer = true;
        Find<TabControl>(w, "RightTabs").SelectedItem = Find<TabItem>(w, "FileTab"); // cleaning isn't a pick: the tab stays
        await Click(w, "CleanPlugin");
        await w.Viewing;
        Dispatcher.UIThread.RunJobs();
        Assert.Same(Find<TabItem>(w, "FileTab"), Find<TabControl>(w, "RightTabs").SelectedItem);
        Find<TabControl>(w, "RightTabs").SelectedItem = Find<TabItem>(w, "RecordTab");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Cleaned ClMod.esm: 8 record(s) that are the same as in a master (ITMs) removed, 1 deleted reference(s) brought back as disabled ones. " +
                     $"Every proof passed (diff, gap, check). The cleaned copy is {Path.Combine(folder, "ClMod.esm")}. The report is {Path.Combine(folder, "clean-report.html")}. " +
                     "The original wasn't changed. Pick one of its records to see the copy beside the original." +
                     (OperatingSystem.IsWindows() ? " It stays open for that: you can copy the file now, and move it after you open something else or close this window." : ""), Said(w));
        if (OperatingSystem.IsWindows())
        {
            var copy = Path.Combine(folder, "ClMod.esm");
            File.Copy(copy, Path.Combine(order.Dir, "copied.esm"));
            Assert.ThrowsAny<IOException>(() => File.Move(copy, Path.Combine(order.Dir, "moved.esm")));
        }
        Assert.Equal(4, Find<ListBox>(w, "ExportProblems").ItemsSource!.Cast<string>().Count());
        Assert.Equal(10, Listed(w).Records);
        Assert.Contains("ITM", Shown(w)); // not all ten fit beside the notes
        // the record that was in the view has the new column at once
        var headings = Find<RecordGrid>(w, "Fields").GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("ClMod.esm (cleaned), record removed, so the copy before it counts", headings);

        await Click(w, "CleanPlugin"); // the same folder again
        Assert.Contains("isn't empty", Said(w));
        w.FolderPicker = _ => Task.FromResult<string?>(order.Folder("clean"));
        await w.OpenAsync(order.What(Path.Combine(order.Dir, "base", "ClBase.esm")));
        await Click(w, "CleanPlugin");
        Assert.Equal($"ClBase.esm is already clean, so no copy was written. The report is {Path.Combine(order.Dir, "clean", "clean-report.html")}.", Said(w));
    }

    [AvaloniaFact]
    public async Task Cancel_and_closing_the_window_delete_nothing_in_the_picked_folder()
    {
        using var order = new Order();
        var w = Show(order, Program);
        await w.OpenAsync(order.What());
        var folder = order.Folder("out");
        w.Asker = (_, _) => Task.FromResult(true);
        w.FolderPicker = _ => Task.FromResult<string?>(folder);
        var before = StandIn.TempFolders();
        Order.How("wait");
        var running = Click(w, "CleanPlugin");
        await order.Waiting();
        var mine = Path.Combine(folder, "mine.txt");
        File.WriteAllText(mine, "mine"); // the user works on meanwhile
        Find<Button>(w, "ExportStop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await running;
        Assert.Equal($"Cleaning was cancelled. What the program wrote is still in {folder}, and it isn't a finished result: delete it, or pick another folder next time.", Said(w));
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Equal(before, StandIn.TempFolders());

        w.FolderPicker = _ => Task.FromResult<string?>(order.Folder("out2"));
        running = Click(w, "CleanPlugin");
        await order.Waiting();
        w.Close();
        Assert.Equal(before, StandIn.TempFolders()); // at once: the program may end right after
        await running;
    }

    [AvaloniaFact]
    public void The_programs_window_keeps_the_path_of_sf_mod_check()
    {
        using var order = new Order();
        var w = Show(order, "");
        Find<MenuItem>(w, "OutsidePrograms").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var p = w.ProgramsOpen!;
        p.SfModCheck.Text = "sf-mod-check.exe";
        Assert.Contains("isn't the full path", p.Wrong);
        p.SfModCheck.Text = $"\"{Program}\"";
        Assert.Null(p.Wrong);
        p.Close();
        w.Close();
        Assert.Equal(Program, new SettingsStore(new AppPaths(Path.Combine(order.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null).Load().SfModCheckProgram);
    }
}

using BuildKit;
using ContentExplorer.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using static ContentExplorer.Core.CellState;

namespace ContentExplorer.Tests;

/// <summary>All copies of a record side by side, on made-up plugins.</summary>
public sealed class CompareTests
{
    private const int PartialForm = 0x4000;

    private static string[] Texts(FieldRow row) => row.Cells.Select(c => string.Concat(c.Select(p => p.Text))).ToArray();
    private static void Check(FieldRow row, string[] texts, CellState[] states)
    {
        Assert.Equal(texts, Texts(row));
        Assert.Equal(states, row.States);
    }

    private static FieldRow Row(CompareView view, string name) => view.Rows.Single(r => r.Name == name);
    private static FieldRow Under(FieldRow row, string name) => row.Children.Single(r => r.Name == name);
    private static IEnumerable<FieldRow> All(IEnumerable<FieldRow> rows) => rows.SelectMany(r => All(r.Children).Prepend(r));

    /// <summary>One plugin per change, each after the ones before, all with a copy of the record that make adds to
    /// CoBase.esm. The names are CoBase.esm, Co1.esm, Co2.esm and so on.</summary>
    internal static FormKey Copies<T>(SessionTests.Order order, Func<StarfieldMod, T> make, Func<StarfieldMod, IGroup<T>> group,
        params Action<StarfieldMod, T>[] changes) where T : class, IStarfieldMajorRecordInternal
    {
        var b = Plugin.New("CoBase.esm", PluginStyle.Full, "test", "made-up base");
        var record = make(b);
        order.Save(b);
        var names = new List<string> { "SeBase.esm", "CoBase.esm" };
        foreach (var change in changes)
        {
            var mod = Plugin.New($"Co{names.Count - 1}.esm", PluginStyle.Full, "test", "made-up copy");
            var copy = (T)(object)record.DeepCopy();
            group(mod).Add(copy);
            change(mod, copy);
            order.Save(mod);
            names.Add(mod.ModKey.FileName);
        }
        order.Activate([.. names]);
        return record.FormKey;
    }

    internal static FormKey Misc(SessionTests.Order order, params Action<StarfieldMod, MiscItem>[] changes) => Copies(order, b =>
    {
        var misc = b.MiscItems.AddNew("Co_Misc");
        (misc.Name, misc.Value, misc.Weight) = ("Made-up part", 25, 1.5f);
        misc.ObjectBounds = new() { First = new(1, 2, 3), Second = new(4, 5, 6) };
        return misc;
    }, m => m.MiscItems, changes);

    private static void Drop(SessionTests.Order order, string plugin, string text, string type) => order.Change(plugin, text, fields =>
    {
        Assert.Contains(fields, f => f.Type == type);
        return fields.Where(f => f.Type != type);
    });

    /// <summary>Rule T2: the patch's copy is a partial form with a new value, and its file holds no size.</summary>
    [Fact]
    public void A_partial_winner_keeps_the_fields_it_leaves_out()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order, (_, copy) =>
        {
            copy.Clear();
            (copy.EditorID, copy.Value, copy.MajorRecordFlagsRaw) = ("Co_Thin", 40, PartialForm);
        });
        Drop(order, "Co1.esm", "Co_Thin", "OBND");
        using var session = order.Open();
        var view = session.Compare(key)!;
        Assert.Empty(view.Problems);
        Assert.Equal([new("CoBase.esm", false, false, true, null), new("Co1.esm", true, true, true, 0)], view.Columns);
        Assert.Equal(session.View(key)!.Title, view.Title);
        Assert.Equal(["EditorID", "Name"], view.Rows.Take(2).Select(r => r.Name));

        Check(Row(view, "EditorID"), ["Co_Misc", "Co_Thin"], [None, Changed]);
        Check(Row(view, "Name"), ["Made-up part", "Made-up part"], [None, Kept]);
        Check(Row(view, "Value"), ["25", "40"], [None, Changed]);
        // Mutagen gives an empty size for the partial copy, which isn't a change
        var size = Row(view, "ObjectBounds");
        Assert.Equal([None, Kept], size.States);
        Check(Under(size, "First"), ["1, 2, 3", "1, 2, 3"], [None, Kept]);
        Assert.False(size.Differs);
        Assert.True(Row(view, "Value").Differs);

        // the last column is what the record view shows
        var last = All(view.Rows).Where(r => r.Cells[1].Count > 0).Select(r => (r.Name, Texts(r)[1]));
        Assert.Equal(All(session.View(key)!.Rows).Where(r => r.Cells[0].Count > 0).Select(r => (r.Name, Texts(r)[0])), last);
    }

    /// <summary>The second copy takes the name and the keywords away, and the third, a partial form, says nothing about them.</summary>
    [Fact]
    public void A_partial_copy_is_not_said_to_remove_what_an_earlier_one_removed()
    {
        using var order = new SessionTests.Order();
        var key = Copies(order, b =>
        {
            var misc = b.MiscItems.AddNew("Co_Misc");
            (misc.Name, misc.Keywords) = ("Made-up part", [b.Keywords.AddNew("Co_Keyword").ToLink<IKeywordGetter>()]);
            return misc;
        }, m => m.MiscItems,
            (_, copy) => (copy.Name, copy.Keywords) = (null, null),
            (_, copy) => { copy.Clear(); (copy.EditorID, copy.MajorRecordFlagsRaw) = ("Co_Misc", PartialForm); });
        using var session = order.Open();
        var view = session.Compare(key)!;
        Check(Row(view, "Name"), ["Made-up part", "", ""], [None, Missing, None]);
        Assert.Equal([None, Missing, None], Row(view, "Keywords").States);
    }

    [Fact]
    public void A_change_inside_a_field_marks_only_what_changed()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order, (_, copy) => copy.ObjectBounds = new() { First = new(1, 2, 3), Second = new(7, 8, 9) }, (_, _) => { });
        using var session = order.Open();
        var view = session.Compare(key)!;
        var size = Row(view, "ObjectBounds");
        Assert.Equal([None, Changed, Same], size.States);
        Assert.Equal([None, Same, Same], Under(size, "First").States);
        Check(Under(size, "Second"), ["4, 5, 6", "7, 8, 9", "4, 5, 6"], [None, Changed, Same]);
        Assert.Equal(["ObjectBounds"], view.Rows.Where(r => r.Differs).Select(r => r.Name));
    }

    /// <summary>The third copy has the second one's plugin as a master, the fourth hasn't.</summary>
    [Fact]
    public void A_copy_is_compared_with_the_one_it_was_built_on()
    {
        using var order = new SessionTests.Order();
        IFormLinkGetter<IKeywordGetter>? link = null;
        var key = Misc(order,
            (mod, copy) => { link = mod.Keywords.AddNew("Co_Keyword").ToLink<IKeywordGetter>(); copy.Value = 40; },
            (_, copy) => { copy.Keywords = [link!]; copy.Value = 40; },
            (_, copy) => copy.Weight = 2);
        using var session = order.Open();
        var view = session.Compare(key)!;
        Assert.Equal([null, 0, 1, 0], view.Columns.Select(c => c.ComparedWith));
        Check(Row(view, "Value"), ["25", "40", "40", "25"], [None, Changed, Same, Same]);
        Assert.Equal([None, None, Added, None], Row(view, "Keywords").States);
        Assert.Equal([None, None, Added, None], Assert.Single(Row(view, "Keywords").Children).States);
        Assert.Equal([None, Same, Same, Changed], Row(view, "Weight").States);
    }

    [Fact]
    public void A_default_the_file_does_not_hold_is_missing_and_not_a_change()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order, (_, copy) => copy.EditorID = "Co_NoSize");
        Drop(order, "Co1.esm", "Co_NoSize", "OBND");
        using (var session = order.Open())
        {
            var size = Row(session.Compare(key)!, "ObjectBounds");
            Assert.Equal([None, Missing], size.States);
            Check(Under(size, "First"), ["1, 2, 3", "0, 0, 0 (not in the file)"], [None, Missing]);
        }
        Drop(order, "CoBase.esm", "Co_Misc", "DATA");
        using var other = order.Open();
        Check(Row(other.Compare(key)!, "Value"), ["0 (not in the file)", "25"], [None, Added]);
    }

    /// <summary>Base, a whole copy Mutagen can't read, and a copy built on it.</summary>
    [Fact]
    public void A_copy_that_cannot_be_read_is_an_empty_column()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order, (_, copy) => (copy.EditorID, copy.Value) = ("Co_Bad", 30), (_, copy) => copy.Value = 40);
        order.Change("Co1.esm", "Co_Bad", fields => fields.Append(("BFCB", [])));
        using var session = order.Open();
        var view = session.Compare(key)!;
        Assert.Equal([true, false, true], view.Columns.Select(c => c.Read));
        Assert.Equal([null, null, 0], view.Columns.Select(c => c.ComparedWith));
        Assert.All(All(view.Rows), r => Assert.Equal((0, None), (r.Cells[1].Count, r.States[1])));
        Check(Row(view, "Value"), ["25", "", "40"], [None, None, Changed]);
        Assert.Equal(["Value"], view.Rows.Where(r => r.Differs).Select(r => r.Name));
        Assert.Equal(2, view.Problems.Count);
        Assert.StartsWith("Co1.esm: MISC", view.Problems[0]);
        Assert.StartsWith("Co1.esm can't be compared", view.Problems[1]);
    }

    /// <summary>A recipe with 7 iron and 2 lead: a copy asks for 3 lead and 3,997 credits instead.</summary>
    [Fact]
    public void List_entries_line_up_by_what_they_name()
    {
        using var order = new SessionTests.Order();
        MiscItem? iron = null, lead = null, credits = null;
        ConstructibleObjectComponent Part(MiscItem item, uint count) => new() { Component = item.ToLink<IItemGetter>(), RequiredCount = count };
        var key = Copies(order, b =>
        {
            (iron, lead, credits) = (b.MiscItems.AddNew("Co_Iron"), b.MiscItems.AddNew("Co_Lead"), b.MiscItems.AddNew("Co_Credits"));
            var recipe = b.ConstructibleObjects.AddNew("Co_Recipe");
            recipe.ConstructableComponents = [Part(iron, 7), Part(lead, 2)];
            return recipe;
        }, m => m.ConstructibleObjects,
            (_, copy) => copy.ConstructableComponents = [Part(credits!, 3997), Part(lead!, 3)],
            (_, copy) => copy.ConstructableComponents = [Part(lead!, 2), Part(iron!, 7)]);
        using var session = order.Open();
        var parts = Row(session.Compare(key)!, "ConstructableComponents");
        Check(parts, ["(2 entries)", "(2 entries)", "(2 entries)"], [None, Changed, Reordered]);
        Assert.Equal(["[0]", "[1]", "[2]"], parts.Children.Select(r => r.Name));
        FieldRow Of(string item) => parts.Children.Single(r => Texts(Under(r, "Component")).Any(t => t.StartsWith(item + " [")));
        Check(Under(Of("Co_Iron"), "RequiredCount"), ["7", "", "7"], [None, Missing, Same]);
        Check(Under(Of("Co_Lead"), "RequiredCount"), ["2", "3", "2"], [None, Changed, Same]);
        Check(Under(Of("Co_Credits"), "RequiredCount"), ["", "3997", ""], [None, Added, None]);
        Assert.Equal([None, Changed, Same], Of("Co_Lead").States);
    }

    /// <summary>SFBGS00D.esm names its master starfield.esm: the same plugin, so the same links.</summary>
    [Fact]
    public void Entries_line_up_when_a_plugin_spells_its_master_in_other_letters()
    {
        using var order = new SessionTests.Order();
        var key = Copies(order, b =>
        {
            var (credits, word) = (b.MiscItems.AddNew("Co_Credits"), b.Keywords.AddNew("Co_Word"));
            var recipe = b.ConstructibleObjects.AddNew("Co_Recipe");
            recipe.ConstructableComponents = [new() { Component = credits.ToLink<IItemGetter>(), RequiredCount = 10000 }];
            recipe.RecipeFilters = [word.ToLink<IKeywordGetter>()];
            return recipe;
        }, m => m.ConstructibleObjects, (_, copy) => copy.ConstructableComponents![0].RequiredCount = 25000);
        var file = order.PluginFile("Co1.esm");
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file));
        Assert.Contains("CoBase.esm", text);
        File.WriteAllBytes(file, System.Text.Encoding.Latin1.GetBytes(text.Replace("CoBase.esm", "cobase.esm")));
        using var session = order.Open();
        var view = session.Compare(key)!;
        Check(Under(Assert.Single(Row(view, "ConstructableComponents").Children), "RequiredCount"), ["10000", "25000"], [None, Changed]);
        Assert.Equal([None, Same], Assert.Single(Row(view, "RecipeFilters").Children).States);
    }

    [Fact]
    public void Links_and_conditions_line_up_with_their_equals()
    {
        using var order = new SessionTests.Order();
        ConditionFloat Is(int alias, float value) => new() { Data = new GetIsAliasRefConditionData { FirstParameter = alias }, ComparisonValue = value };
        IFormLinkGetter<IKeywordGetter>[] words = [];
        var key = Copies(order, b =>
        {
            words = Enumerable.Range(0, 3).Select(i => b.Keywords.AddNew($"Co_Word{i}").ToLink<IKeywordGetter>()).ToArray();
            var recipe = b.ConstructibleObjects.AddNew("Co_Recipe");
            recipe.RecipeFilters = [words[0], words[1]];
            recipe.Conditions.AddRange([Is(1, 1), Is(2, 1), Is(3, 1)]);
            return recipe;
        }, m => m.ConstructibleObjects, (_, copy) =>
        {
            copy.RecipeFilters = [words[2], words[1]];
            copy.Conditions.Clear();
            copy.Conditions.AddRange([Is(9, 1), Is(1, 1), Is(2, 1), Is(3, 0)]);   // one more in front, the last one changed
        });
        using var session = order.Open();
        var view = session.Compare(key)!;
        var filters = Row(view, "RecipeFilters");
        Assert.Equal(3, filters.Children.Count);
        Assert.Equal([Added, Missing, Same], filters.Children.OrderBy(r => r.States[1] == Same).ThenBy(r => r.States[1]).Select(r => r.States[1]));
        Assert.Equal([Added, Same, Same, Changed], Row(view, "Conditions").Children.Select(r => r.States[1]));
        Assert.Equal([None, Changed], Row(view, "Conditions").States);
    }

    /// <summary>Mutagen's Unused members aren't in the tree, so a difference there would be a mark with nothing to see.</summary>
    [Fact]
    public void Padding_is_no_difference()
    {
        using var order = new SessionTests.Order();
        MiscItem? item = null;
        LeveledItemEntry Entry(byte unused) => new() { Level = 1, Unused = unused, Reference = item!.ToLink<IItemGetter>(), Count = 1 };
        var key = Copies(order, b =>
        {
            item = b.MiscItems.AddNew("Co_Item");
            var list = b.LeveledItems.AddNew("Co_List");
            list.Entries = [Entry(0)];
            return list;
        }, m => m.LeveledItems, (_, copy) => copy.Entries = [Entry(7)]);
        using var session = order.Open();
        var view = session.Compare(key)!;
        Assert.Equal([None, Same], Row(view, "Entries").States);
        Assert.DoesNotContain(view.Rows, r => r.Differs);
    }

    [Fact]
    public void Subrecords_Mutagen_has_no_code_for_are_compared_by_their_bytes()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order,
            (_, copy) => copy.EditorID = "Co_A",
            (_, copy) => { copy.Clear(); (copy.EditorID, copy.MajorRecordFlagsRaw) = ("Co_B", PartialForm); });
        order.Change("CoBase.esm", "Co_Misc", fields => fields.Concat([("ZZZZ", [1, 2]), ("YYYY", [5])]));
        order.Change("Co1.esm", "Co_A", fields => fields.Concat([("ZZZZ", [1, 3]), ("ZZZZ", [9])]));
        using var session = order.Open();
        var view = session.Compare(key)!;
        Assert.Empty(view.Problems);
        var first = Row(view, "ZZZZ (not decoded)");
        Assert.Equal([None, Changed, Kept], first.States);
        Assert.StartsWith("(2 bytes) ", Texts(first)[0]);
        Assert.Equal([None, Added, Kept], Row(view, "ZZZZ [2] (not decoded)").States);
        Assert.Equal([None, Missing, None], Row(view, "YYYY (not decoded)").States);
        Assert.Equal(3, view.Rows.Count(r => r.Name.EndsWith("(not decoded)")));   // none for what Mutagen reads
    }

    /// <summary>With a cap of one node per field, the entries of a list aren't in the tree, so nobody knows which are missing.</summary>
    [Fact]
    public void What_is_past_the_size_limit_is_not_called_missing()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var was = FindTree.MaxNodes;
        try
        {
            FindTree.MaxNodes = 1;
            var words = Row(session.Compare(order.Misc)!, "Keywords");
            Assert.Equal([None, Kept], words.States);
            var left = Assert.Single(words.Children);
            Assert.Equal("(not shown)", left.Name);
            Check(left, ["1 more value(s) are past the size limit", "1 more value(s) are past the size limit"], [None, Kept]);
            Assert.False(words.Differs);
        }
        finally { FindTree.MaxNodes = was; }
    }

    /// <summary>A later copy that is past the size limit is read again field by field, which must not touch the columns before it.</summary>
    [Fact]
    public void A_default_stays_marked_beside_a_later_copy_past_the_size_limit()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order, (_, copy) => copy.Value = 40);
        Drop(order, "CoBase.esm", "Co_Misc", "DATA");
        using var session = order.Open();
        var was = FindTree.MaxNodes;
        try
        {
            FindTree.MaxNodes = 1;
            Check(Row(session.Compare(key)!, "Value"), ["0 (not in the file)", "40"], [None, Added]);
        }
        finally { FindTree.MaxNodes = was; }
    }

    /// <summary>The whole list is compared, also the part that isn't shown, so an equal one is no difference.</summary>
    [Fact]
    public void What_is_past_the_size_limit_differs_only_when_the_field_does()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order,
            (_, copy) => copy.Value = 40,
            (mod, copy) => copy.Keywords = [mod.Keywords.AddNew("Co_Other").ToLink<IKeywordGetter>()]);
        using var session = order.Open();
        var was = FindTree.MaxNodes;
        try
        {
            FindTree.MaxNodes = 1;
            var bounds = Row(session.Compare(key)!, "ObjectBounds");
            Assert.Equal([None, Same, Same], bounds.States);
            Assert.Equal([None, Same, Same], bounds.Children.Single(r => r.Name == "(not shown)").States);
            Assert.False(bounds.Differs);
        }
        finally { FindTree.MaxNodes = was; }
    }

    /// <summary>Mutagen fails on a note's data when the file doesn't say which kind it is.</summary>
    [Fact]
    public void A_value_that_cannot_be_read_is_not_compared()
    {
        using var order = new SessionTests.Order();
        var key = Copies(order, b =>
        {
            var note = b.Notes.AddNew("Co_Note");
            note.Data = new NoteVoice();
            return note;
        }, m => m.Notes, (_, copy) => copy.EditorID = "Co_NoKind", (_, _) => { });
        Drop(order, "Co1.esm", "Co_NoKind", "DNAM");
        using var session = order.Open();
        var data = Row(session.Compare(key)!, "Data");
        Assert.StartsWith("(unreadable", Texts(data)[1]);
        Assert.Equal([None, NotCompared, None], data.States);   // the others hold a note with nothing in it
        Assert.True(data.Differs);
    }

    /// <summary>A translated plugin has numbers in place of texts. Without its Strings files nobody knows the texts.</summary>
    [Fact]
    public void A_text_that_is_not_in_the_Strings_files_is_not_called_missing()
    {
        using var order = new SessionTests.Order();
        var key = Copies(order, b =>
        {
            var message = b.Messages.AddNew("Co_Message");
            (message.Name, message.Description) = ("Name", "Description");
            message.MenuButtons.Add(new MessageButton { Text = "Yes" });
            return message;
        }, m => m.Messages, (_, _) => { }, (_, _) => { });
        order.Localize("Co1.esm", "Co_Message", 7);
        using (var session = order.Open())
        {
            var view = session.Compare(key)!;
            foreach (var row in new[] { Row(view, "Name"), Row(view, "Description"), All(view.Rows).Single(r => r.Name == "Text") })
            {
                Assert.Equal("(not in the Strings files)", Texts(row)[1]);
                Assert.Equal([None, NotCompared, Same], row.States); // Co2.esm isn't built on Co1.esm
            }
            Assert.Equal("Co1.esm: 3 of its texts aren't in its Strings files, so they can't be shown or compared", Assert.Single(view.Problems));
        }

        order.Localize("Co2.esm", "Co_Message", 0); // the number 0 means no text
        order.Activate("SeBase.esm", "CoBase.esm", "Co2.esm");
        using (var session = order.Open())
        {
            var view = session.Compare(key)!;
            Assert.Equal([None, Missing], Row(view, "Name").States);
            Assert.Empty(view.Problems);
        }

        // one copy, so the plain view
        order.Localize("CoBase.esm", "Co_Message", 7);
        order.Activate("SeBase.esm", "CoBase.esm");
        using var alone = order.Open();
        Assert.Equal("CoBase.esm: 3 of its texts aren't in its Strings files, so they can't be shown", Assert.Single(alone.ViewCopies(key)!.Problems));
    }

    [Fact]
    public void Text_from_a_plugin_is_safe_to_print()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order, (_, copy) => copy.Name = "Part\r\n\u001b[31m [000800:SeBase.esm]");
        using var session = order.Open();
        var name = Row(session.Compare(key)!, "Name");
        Assert.DoesNotContain(Texts(name)[1], char.IsControl);
        Assert.Null(Assert.Single(name.Cells[1]).Link);
    }

    [Fact]
    public void Copies_of_different_types_are_shown_and_not_compared()
    {
        using var order = new SessionTests.Order();
        var key = Misc(order);
        var mod = Plugin.New("CoGun.esm", PluginStyle.Full, "test", "made-up reuse of a FormID");
        mod.Weapons.Add(new Weapon(key, StarfieldRelease.Starfield) { EditorID = "Co_Gun" });
        order.Save(mod);
        order.Activate("SeBase.esm", "CoBase.esm", "CoGun.esm");
        using var session = order.Open();
        var view = session.Compare(key)!;
        Assert.Contains("different record types", Assert.Single(view.Problems));
        Check(Row(view, "EditorID"), ["Co_Misc", "Co_Gun"], [None, None]);
        Assert.All(view.Columns, c => Assert.Null(c.ComparedWith));
        Assert.DoesNotContain(view.Rows, r => r.Differs);
    }

    [Fact]
    public void One_copy_no_copy_and_a_stop()
    {
        using var order = new SessionTests.Order();
        var session = order.Open();
        var one = session.Compare(order.Quest)!;
        Assert.Null(Assert.Single(one.Columns).ComparedWith);
        Assert.True(one.Columns[0].Winner);
        Assert.NotEmpty(one.Rows);
        Assert.DoesNotContain(one.Rows, r => r.Differs);
        Assert.Null(session.Compare(FormKey.Factory("000800:Other.esm")));
        Assert.Throws<OperationCanceledException>(() => session.Compare(order.Misc, new CancellationToken(true)));
        session.Dispose();
        Assert.Throws<OperationCanceledException>(() => session.Compare(order.Misc));
    }
}

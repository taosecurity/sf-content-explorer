using BuildKit;
using ContentExplorer.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;

namespace ContentExplorer.Tests;

/// <summary>The filter, on made-up plugins (SessionTests.Order): SeBase.esm is plugin 0, SeMedium.esm 1, SeLight.esm 2
/// and SePatch.esm 3, which overrides one misc item of each of the others.</summary>
public sealed class RecordFilterTests
{
    private const string AllMisc = "Se_LightRenamed Se_MediumRenamed Se_Misc";

    /// <summary>The EditorIDs found, sorted; a record without one is its type in brackets.</summary>
    private static string Found(ContentSession session, string text, FilterSwitches? switches = null)
    {
        var result = RecordFilter.Run(session.Index, text, switches);
        Assert.Null(result.Error);
        var rows = result.Rows!;
        Assert.Equal(rows.Order(), rows);
        // the count the window shows and the records it lists come from the same rows
        Assert.Equal(rows.Count, RecordList.Of(session.Index, rows).Records);
        return string.Join(" ", rows.Select(r => session.Index[r]).Select(e => e.EditorId ?? $"[{e.Type}]").Order(StringComparer.Ordinal));
    }

    [Theory]
    // wildcards: the whole EditorID, in any letter case
    [InlineData("se_m*", "Se_MediumRenamed Se_Misc")]
    [InlineData("Se_M?sc", "Se_Misc")]
    [InlineData("*Renamed", "Se_LightRenamed Se_MediumRenamed")]
    [InlineData("Renamed*", "")]
    // the EditorID an override leaves behind is not the record's
    [InlineData("Se_LightMisc", "")]
    // a plain word is part of the EditorID or the name
    [InlineData("renamed", "Se_LightRenamed Se_MediumRenamed")]
    [InlineData("made-up", "Se_Inside Se_Misc Se_Quest Se_Topic Se_WeaponMod")]
    [InlineData("\"up part\"", "Se_Misc")]
    // one field
    [InlineData("name:\"Made-up r*\"", "Se_Inside")]
    [InlineData("name:sight", "Se_WeaponMod")]
    [InlineData("edid:sight", "")]
    [InlineData("name:/up (part|quest)$/", "Se_Misc Se_Quest")]
    // regex on the EditorID
    [InlineData("/^se_(misc|quest)$/", "Se_Misc Se_Quest")]
    [InlineData("/part/", "")]
    [InlineData("/^Se_(Light|Medium) ?Renamed$/", "Se_LightRenamed Se_MediumRenamed")]
    // type
    [InlineData("type:misc", AllMisc)]
    [InlineData("type:MISC type:QUST", "Se_LightRenamed Se_MediumRenamed Se_Misc Se_Quest")]
    [InlineData("type:QUS?", "Se_Quest")]
    // plugin: the records it holds
    [InlineData("plugin:sepatch.esm", AllMisc)]
    [InlineData("plugin:SeLight.esm", "Se_LightRenamed")]
    [InlineData("plugin:SeLight.esm plugin:SeMedium.esm", "Se_LightRenamed Se_MediumRenamed")]
    [InlineData("plugin:SeM*", "Se_MediumRenamed")]
    // combinations
    [InlineData("Se_* type:MISC plugin:SeMedium.esm", "Se_MediumRenamed")]
    [InlineData("Se_* name:part", "Se_Misc")]
    [InlineData("type:QUST renamed", "")]
    public void The_text_picks_the_records(string text, string expected)
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        Assert.Equal(expected, Found(session, text));
    }

    [Fact]
    public void A_FormID_pattern_looks_at_the_FormID_column()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        Assert.Equal("Se_Misc", Found(session, $"00{order.Misc.ID:X6}"));
        Assert.Equal("Se_Misc", Found(session, $"id:00{order.Misc.ID:X6}"));
        // as a CSV export writes it
        Assert.Equal("Se_Misc", Found(session, $"0x00{order.Misc.ID:X6}"));
        Assert.Equal("Se_Misc", Found(session, $"id:0x00{order.Misc.ID:x6}"));
        Assert.Contains("Se_Misc", Found(session, $"0x00{order.Misc.ID:X6}"[..9] + "?"));
        Assert.Equal("", Found(session, "0x0")); // part of a name, as in Guard_0x8
        Assert.Equal("Se_MediumRenamed", Found(session, "fd00*"));
        Assert.Equal("Se_LightRenamed", Found(session, "FE000*"));
        Assert.Equal("Se_LightRenamed", Found(session, "id:FE*"));
        // without a digit it is an EditorID pattern
        Assert.Equal("", Found(session, "FE*"));
    }

    [Fact]
    public void Without_game_FormIDs_the_FormKey_is_matched()
    {
        using var order = new SessionTests.Order();
        using var session = ContentSession.Open(new() { DataDir = order.Data, Plugins = [order.PluginFile("SeLight.esm")] });
        Assert.Equal("Se_LightMisc", Found(session, "id:*:SeLight.esm"));
        Assert.Equal("Se_LightMisc", Found(session, $"{order.Light.ID:X6}:SeLight.esm"));
    }

    [Fact]
    public void The_switches_keep_new_records_overrides_or_the_selected_plugins()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        FilterSwitches Kind(RecordKind kind, params int[] selected) => new() { Kind = kind, SelectedPlugins = selected.Length == 0 ? null : selected };

        Assert.Equal(AllMisc, Found(session, "", Kind(RecordKind.Overrides)));
        var added = Found(session, "", Kind(RecordKind.New));
        Assert.Contains("Se_Quest", added);
        Assert.DoesNotContain("Se_Misc", added);
        Assert.Equal(session.Index.Count - 3, added.Split(' ').Length);

        // the selected plugin's own records, overridden or not, and what it overrides
        Assert.Equal("Se_MediumRenamed", Found(session, "", Kind(RecordKind.All, 1)));
        Assert.Equal("Se_MediumRenamed", Found(session, "", Kind(RecordKind.New, 1)));
        Assert.Equal("", Found(session, "", Kind(RecordKind.Overrides, 1)));
        Assert.Equal(AllMisc, Found(session, "", Kind(RecordKind.Overrides, 3)));
        Assert.Equal("", Found(session, "", Kind(RecordKind.New, 3)));
        Assert.Equal("Se_LightRenamed Se_MediumRenamed", Found(session, "", Kind(RecordKind.All, 1, 2)));

        // plugin: and the selection both hold
        Assert.Equal("Se_LightRenamed", Found(session, "plugin:SeLight.esm", Kind(RecordKind.All, 1, 2)));
        Assert.Equal("", Found(session, "plugin:SeLight.esm", Kind(RecordKind.All, 1)));
        Assert.Equal("", Found(session, "", new() { SelectedPlugins = [] }));
        Assert.Equal("Se_Quest", Found(session, "type:QUST", Kind(RecordKind.New)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_filter_filters_nothing(string text)
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        Assert.Equal(new FilterResult(null, null), RecordFilter.Run(session.Index, text));
    }

    /// <summary>In a load order the list shows the game's FormIDs, and the record view shows FormKeys.</summary>
    [Fact]
    public void A_FormKey_finds_its_record_in_a_load_order()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        Assert.NotNull(session.Index.Find(order.Light)!.Value.FormId);
        foreach (var filter in new[] { $"{order.Light}", $"id:{order.Light}", $"{order.Light} type:MISC", order.Light.ToString().ToLowerInvariant() })
            Assert.Equal("Se_LightRenamed", Found(session, filter));
        Assert.Equal("", Found(session, "ABCDEF:SeLight.esm"));
        Assert.Equal("", Found(session, "SeLight.esm")); // no part of a FormID
    }

    /// <summary>A FormID of letters only is no field name.</summary>
    [Theory]
    [InlineData("ABCDEF:Starfield.esm")]
    [InlineData("abcdef:Starfield.esm")]
    public void A_FormKey_of_letters_is_not_taken_for_a_field(string text) => Assert.Null(RecordFilter.Problem(text));

    [Theory]
    [InlineData("/Se_(/", "isn't a regular expression")]
    [InlineData("/Se_", "isn't closed. Add a /")]
    [InlineData("//", "empty regular expression")]
    [InlineData("name:\"Made-up", "isn't closed. Add a \"")]
    [InlineData("typ:QUST", "there is no typ: field. Use edid:, name:, id:, type: or plugin:.")]
    [InlineData("type:", "type: needs a value")]
    [InlineData("\"\"", "needs a value")]
    [InlineData("type:QUESTS", "isn't a record type")]
    [InlineData("plugin:SeNone.esm", "no open plugin is named SeNone.esm")]
    [InlineData("Se_* plugin:SePatch", "no open plugin is named SePatch.")]
    public void A_bad_filter_says_what_is_wrong(string text, string says)
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var result = RecordFilter.Run(session.Index, text);
        Assert.Null(result.Rows);
        Assert.Contains(says, result.Error);
    }

    [Theory]
    [InlineData("\"\u001b[31m")]
    [InlineData("/\u001b(/")]
    [InlineData("/\u001b")]
    [InlineData("type:\u001b")]
    [InlineData("plugin:\u001b.esm")]
    public void A_bad_filter_message_shows_control_characters_as_codes(string text)
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var error = RecordFilter.Run(session.Index, text).Error;
        Assert.NotNull(error);
        Assert.DoesNotContain(error, char.IsControl);
    }

    [Fact]
    public void A_regex_that_runs_too_long_is_stopped()
    {
        using var order = new SessionTests.Order();
        var mod = Plugin.New("SeLong.esm", PluginStyle.Full, "test", "made-up long name");
        mod.MiscItems.AddNew(new string('a', 60) + "!");
        order.Save(mod);
        order.Activate("SeLong.esm");
        using var session = order.Open();
        var result = RecordFilter.Run(session.Index, @"/^(\w+\d?)*$/");
        Assert.Null(result.Rows);
        Assert.Contains("takes too long", result.Error);
    }

    /// <summary>The rows are read in batches of 4,096 on several threads, and come back in the index's order.</summary>
    [Fact]
    public void A_list_of_many_batches_keeps_every_match_in_order()
    {
        using var order = new SessionTests.Order();
        var m = Plugin.New("SeMany.esm", PluginStyle.Full, "test", "made-up plugin with many items");
        const int Items = 10_000;
        for (int i = 0; i < Items; i++) m.MiscItems.AddNew($"Many_{i:D5}");
        order.Save(m);
        order.Activate("SeBase.esm", "SeMany.esm");
        using var session = order.Open();
        var index = session.Index;
        string[] Ids(string filter)
        {
            var result = RecordFilter.Run(index, filter);
            Assert.Null(result.Error);
            Assert.Equal(result.Rows!.Order(), result.Rows!);
            return result.Rows!.Select(r => index[r].EditorId!).ToArray();
        }
        Assert.Equal(Enumerable.Range(0, Items).Select(i => $"Many_{i:D5}"), Ids("Many_"));
        Assert.Equal(["Many_00007", "Many_05007"], Ids("/[05]007$/"));
        var last = index.FindEditorId("Many_09999").Single();
        Assert.Equal(["Many_09999"], Ids(last.FormKey.ToString()));
        Assert.Equal(["Many_09999"], Ids($"{last.FormKey.ID:x6}:semany"));
        Assert.Equal(["Many_09999"], Ids($"id:{last.FormId}"));
    }

    [Fact]
    public void A_filter_can_be_cancelled()
    {
        using var order = new SessionTests.Order();
        using var session = order.Open();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => RecordFilter.Run(session.Index, "Se*", cancel: stop.Token));
    }
}

using BuildKit;
using ContentExplorer.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using Order = ContentExplorer.Tests.SessionTests.Order;

namespace ContentExplorer.Tests;

/// <summary>The raw view of a record's copies, and the "not decoded" mark, on made-up plugins.</summary>
public class RawViewTests
{
    static RawView Winner(ContentSession session, FormKey key) => session.Raw(key, session.Index.Find(key)!.Value.Winner);

    static string[] NotDecoded(RawView view) => view.Fields.Where(f => !f.Decoded).Select(f => f.Type).ToArray();

    /// <summary>Every copy in the load order shows the same subrecords as sf-mod-check's own parser finds in the file, and
    /// all are decoded, because Mutagen wrote them (cells, worldspaces, quests, game settings and weapon mods too).</summary>
    [Fact]
    public void Every_copy_shows_all_its_subrecords()
    {
        using var order = new Order();
        using var session = order.Open();
        for (int row = 0; row < session.Index.Count; row++)
        {
            var entry = session.Index[row];
            foreach (var copy in entry.Copies)
            {
                var bytes = File.ReadAllBytes(order.PluginFile(session.Plugins[copy.Plugin]));
                var view = session.Raw(entry.FormKey, copy);
                Assert.Equal((session.Plugins[copy.Plugin], null, null), (view.Plugin, view.Problem, view.NotRead));
                Assert.Equal(BitConverter.ToUInt16(bytes, (int)copy.Offset + 20), view.FormVersion);
                var body = bytes.AsSpan((int)copy.Offset + 24, (int)copy.Size);
                Assert.Equal(body, view.Body.Span);
                Assert.Equal(Subrecords.Parse(body, out _).Select(f => (f.Type, Convert.ToHexString(f.Data))),
                             view.Fields.Select(f => (f.Type, Convert.ToHexString(f.Data.Span))));
                Assert.Empty(NotDecoded(view));
            }
        }
        // a partial copy shows what it holds itself, not the earlier copy's fields
        var misc = session.Index.Find(order.Misc)!.Value;
        Assert.Contains(session.Raw(order.Misc, misc.Copies[0]).Fields, f => f.Type == "FULL");
        Assert.DoesNotContain(session.Raw(order.Misc, misc.Winner).Fields, f => f.Type == "FULL");
    }

    /// <summary>Unknown subrecords (one empty, one twice, one too big for a 16-bit size) are shown where they are and marked;
    /// the known ones around them stay decoded and Mutagen still opens the record. The same in a compressed record.</summary>
    [Theory]
    [InlineData(0u)]
    [InlineData(Flags.Compressed)]
    public void Unknown_subrecords_are_marked(uint flags)
    {
        using var order = new Order();
        var big = Enumerable.Range(0, 70_000).Select(i => (byte)i).ToArray();
        order.Change("SeLight.esm", "Se_LightMisc", fields =>
        [
            fields[0], ("ZZZY", []), ("ZZZZ", [1, 2, 3]), .. fields[1..], ("ZZZX", big), ("ZZZZ", [4]), ("FULL", "Made-up name\0"u8.ToArray()),
        ], flags);
        using var session = order.Open();
        var copy = session.Index.Find(order.Light)!.Value.Copies[0];
        Assert.Equal(flags != 0, copy.IsCompressed);
        Assert.NotNull(session.Read(order.Light, copy, out _));
        var view = session.Raw(order.Light, copy);
        Assert.Null(view.Problem);
        Assert.Null(view.NotRead);
        Assert.Equal(["ZZZY", "ZZZZ", "ZZZX", "ZZZZ"], NotDecoded(view));
        Assert.Equal("EDID", view.Fields[0].Type);
        Assert.Equal("FULL", view.Fields[^1].Type);

        var last = view.Fields[^2];
        Assert.Equal("ZZZZ"u8, view.Body.Span.Slice(last.Offset, 4));
        Assert.Equal([4], last.Data.ToArray());
        var overflow = view.Fields.Single(f => f.Type == "ZZZX");
        Assert.True(overflow.SizeInXxxx);
        Assert.Equal(big, overflow.Data.ToArray());
        Assert.Equal("ZZZX"u8, view.Body.Span.Slice(overflow.Offset, 4));
    }

    /// <summary>The mark depends on the record type: Mutagen 0.55.0 reads OPDS in a misc item and drops it in a hazard
    /// (it knows the signature there only inside a component).</summary>
    [Fact]
    public void A_signature_known_elsewhere_is_not_decoded_where_Mutagen_drops_it()
    {
        using var order = new Order();
        var mod = Plugin.New("SeHazard.esm", PluginStyle.Full, "test", "made-up hazard");
        var misc = mod.MiscItems.AddNew("Se_PaletteMisc");
        misc.ObjectPaletteDefaults = new ObjectPaletteDefaults();
        var hazard = mod.Hazards.AddNew("Se_Hazard");
        order.Save(mod);
        byte[] palette = [];
        order.Change("SeHazard.esm", "Se_PaletteMisc", fields => { palette = fields.Single(f => f.Type == "OPDS").Data; return fields; });
        order.Change("SeHazard.esm", "Se_Hazard", fields => fields.Append(("OPDS", palette)));
        order.Activate("SeHazard.esm");
        using var session = order.Open();
        Assert.Empty(NotDecoded(Winner(session, misc.FormKey)));
        Assert.Equal(["OPDS"], NotDecoded(Winner(session, hazard.FormKey)));
    }

    [Fact]
    public void A_record_Mutagen_cannot_read_shows_in_raw_with_the_reason()
    {
        using var order = new Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        using var session = order.Open();
        var copy = session.Index.Find(order.Light)!.Value.Winner;
        Assert.Null(session.Read(order.Light, copy, out var why));
        var view = session.Raw(order.Light, copy);
        Assert.False(string.IsNullOrEmpty(why));
        Assert.StartsWith(why!, view.NotRead);
        Assert.True(view.NotRead!.Length > why!.Length + 3, view.NotRead); // and it says what is wrong
        Assert.Null(view.Problem);
        Assert.Equal("BFCB", view.Fields[^1].Type);
        Assert.Contains(view.Fields, f => f.Type == "EDID" && f.Preview == "\"Se_LightRenamed\"");
        Assert.All(view.Fields, f => Assert.False(f.Decoded));
    }

    /// <summary>Mutagen's quick view opens this record, but its parser reads past the too short OBND field and fails later:
    /// the fields before OBND are decoded, that one and the rest are not, and the reason is given.</summary>
    [Fact]
    public void A_field_Mutagen_stops_in_is_marked_with_those_after_it()
    {
        using var order = new Order();
        order.Change("SeLight.esm", "Se_LightMisc", fields => fields.Select(f => f.Type == "OBND" ? ("OBND", new byte[2]) : f).Append(("FULL", "Made-up name\0"u8.ToArray())));
        using var session = order.Open();
        var copy = session.Index.Find(order.Light)!.Value.Copies[0];
        Assert.NotNull(session.Read(order.Light, copy, out _));
        var view = session.Raw(order.Light, copy);
        Assert.NotNull(view.NotRead);
        var bounds = view.Fields.ToList().FindIndex(f => f.Type == "OBND");
        Assert.True(bounds > 0);
        Assert.All(view.Fields.Take(bounds), f => Assert.True(f.Decoded));
        Assert.All(view.Fields.Skip(bounds), f => Assert.False(f.Decoded));
    }

    [Fact]
    public void Damaged_data_is_shown_up_to_the_bad_spot()
    {
        using var order = new Order();
        order.ChangeBody("SeLight.esm", "Se_LightMisc", body => [.. body, .. "ZZZZ"u8, 200, 0, 1, 2]);
        using (var session = order.Open())
        {
            var copy = session.Index.Find(order.Light)!.Value.Copies[0];
            var view = session.Raw(order.Light, copy);
            Assert.Contains("ZZZZ", view.Problem);
            Assert.Contains("200 bytes", view.Problem);
            Assert.Equal("EDID", view.Fields[0].Type);
            Assert.True(view.Fields.Count > 1);
            Assert.NotNull(view.NotRead);
            Assert.Empty(NotDecoded(view));   // the fields before it are fine
        }
        Directory.Delete(order.Data, true);   // the raw view let the plugin go
    }

    /// <summary>Every byte of every subrecord is in the lines, marked in words; bytes past a damaged spot are too.</summary>
    [Fact]
    public void The_lines_hold_every_byte_and_say_what_is_not_decoded()
    {
        using var order = new Order();
        var big = Enumerable.Range(0, 70_000).Select(i => (byte)i).ToArray();
        order.Change("SeLight.esm", "Se_LightMisc", fields => fields.Append(("ZZZX", big)).Append(("ZZZY", [])));
        using var session = order.Open();
        var view = session.Raw(order.Light, session.Index.Find(order.Light)!.Value.Copies[0]);
        var lines = new RawLines(view);
        Assert.Equal(view.Fields.Sum(f => 1 + (f.Data.Length + 15) / 16), lines.Count);
        var headings = lines.Where(l => l.IsHeading).ToList();
        Assert.Equal(view.Fields.Select(f => f.Type), headings.Select(l => l.Signature));
        Assert.Equal(["not decoded", "not decoded"], headings.Where(l => l.NotDecoded).Select(l => l.Mark));
        Assert.All(headings.Where(l => !l.NotDecoded), l => Assert.Equal("decoded", l.Mark));
        var overflow = headings.Single(l => l.Signature == "ZZZX");
        Assert.Equal("70,000 bytes (XXXX)", overflow.Size);
        var at = ((System.Collections.IList)lines).IndexOf(overflow);
        var first = lines[at + 1];
        Assert.StartsWith("00 01 02 03", first.Text);
        Assert.Equal($"0x{view.Fields.Single(f => f.Type == "ZZZX").Offset + 6:X4}", first.Offset);
        Assert.StartsWith("60 61", lines[at + 1 + (69_984 / 16)].Text); // the last full line: 69,984 % 256 = 96
        Assert.Throws<ArgumentOutOfRangeException>(() => lines[lines.Count]);
    }

    /// <summary>What the find box leaves in the Raw tab.</summary>
    [Fact]
    public void Holding_finds_a_text_in_types_values_and_bytes()
    {
        using var order = new Order();
        var bytes = new byte[64];
        "OverTheLineEnd"u8.CopyTo(bytes.AsSpan(12)); // 16 bytes a line, so it goes on in the second
        (bytes[40], bytes[41], bytes[42]) = (0xDD, 0x08, 0x61);
        order.Change("SeLight.esm", "Se_LightMisc", fields => fields.Append(("ZZZX", bytes)).Append(("ZZZY", [0xDD, 0x08])));
        using var session = order.Open();
        var lines = new RawLines(session.Raw(order.Light, session.Index.Find(order.Light)!.Value.Copies[0]));
        string[] Found(string text) => lines.Holding(text).Select(l => l.IsHeading ? l.Signature : l.Text).ToArray();
        Assert.Null(lines.Found);

        // a type keeps all its lines
        Assert.Equal(["ZZZX", "ZZZY"], lines.Holding("zzz").Where(l => l.IsHeading).Select(l => l.Signature));
        Assert.Equal(2, lines.Holding("zzz").Found);
        Assert.Equal(1 + 4 + 1 + 1, lines.Holding("zzz").Count);
        Assert.Equal("EDID", Found("se_light")[0]); // its value

        // bytes as letters, over the end of a line, and as hex: only the lines they are on
        var over = Found("overtheLINEend");
        Assert.Equal((3, "ZZZX"), (over.Length, over[0]));
        Assert.EndsWith("Over", over[1]);
        Assert.Contains("TheLineEnd", over[2]);
        Assert.Equal(["ZZZX", "ZZZY"], lines.Holding("dd 08").Where(l => l.IsHeading).Select(l => l.Signature));
        Assert.Equal(4, lines.Holding("dd 08").Count);
        Assert.Empty(lines.Holding("dd 08 41")); // 61 is another byte, although it is the same letter
        Assert.Equal(0, lines.Holding("not in it").Found);
    }

    [Fact]
    public void The_bytes_after_a_damaged_spot_are_in_the_lines()
    {
        using var order = new Order();
        order.ChangeBody("SeLight.esm", "Se_LightMisc", body => [.. body, .. "ZZZZ"u8, 200, 0, 1, 2]);
        using var session = order.Open();
        var lines = new RawLines(session.Raw(order.Light, session.Index.Find(order.Light)!.Value.Copies[0]));
        var rest = lines.Single(l => l.Signature == "(rest)");
        Assert.Equal(("8 bytes", "not decoded"), (rest.Size, rest.Mark));
        Assert.StartsWith("5A 5A 5A 5A C8 00 01 02", lines[lines.Count - 1].Text);
    }

    [Fact]
    public void Every_kind_of_record_has_a_parser()
    {
        var records = typeof(MiscItem).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } && typeof(IMajorRecord).IsAssignableFrom(t)).ToList();
        Assert.Contains(typeof(WeaponModification), records);
        Assert.All(records, t => Assert.NotNull(RawReader.MakeParser(t)));
    }

    /// <summary>Rule T6: control characters from the file never reach the shown text.</summary>
    [Fact]
    public void Text_from_the_file_is_escaped()
    {
        using var order = new Order();
        order.Change("SeLight.esm", "Se_LightMisc", fields => fields.Append(("Z\x1bZ\r", "red\t\nline\0"u8.ToArray())));
        using var session = order.Open();
        var field = session.Raw(order.Light, session.Index.Find(order.Light)!.Value.Copies[0]).Fields[^1];
        Assert.Equal("Z?Z?", field.Type);
        Assert.False(field.Decoded);
        Assert.DoesNotContain(field.Preview, char.IsControl);
    }

    /// <summary>Found on the game's 319805: its FNAM showed as a multiplication sign and a 1.</summary>
    [Fact]
    public void Four_bytes_that_look_like_text_show_as_a_number_first()
    {
        using var order = new SessionTests.Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("ZZZA", [0xC3, 0x97, 0x31, 0x00])).Append(("ZZZB", [0x41, 0x42, 0x43, 0x44, 0x00])));
        using var session = order.Open();
        var fields = Winner(session, order.Light).Fields;
        Assert.Equal("0x003197C3, or the text \"\u00D71\"", fields.Single(f => f.Type == "ZZZA").Preview);
        Assert.Equal("\"ABCD\"", fields.Single(f => f.Type == "ZZZB").Preview);
    }
}

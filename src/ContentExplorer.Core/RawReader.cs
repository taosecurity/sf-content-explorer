using System.Buffers.Binary;
using System.Reflection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>Reads a copy's subrecords from the plugin file, and asks Mutagen's own parser which of them it has code for.
/// Mutagen skips a subrecord it doesn't know without a word, unless ThrowOnUnknownSubrecord is set: then it stops there.
/// So each copy is parsed with that set, and the subrecord it stops at is marked, cut out, and the rest parsed again.</summary>
sealed class RawReader(LoadOrderSetup loadOrder) : IDisposable
{
    const int HeaderSize = 24, XxxxSize = 10;

    sealed class OpenPlugin(PluginInfo info, LoadOrder<IModMasterStyledGetter> styles)
    {
        // The file isn't always held open (Mutagen reads some plugins from a copy in memory), so it can be saved again.
        readonly (long, DateTime) opened = Stamp(info.Path);
        public bool Changed => Stamp(info.Path) != opened;

        static (long, DateTime) Stamp(string path)
        {
            var file = new FileInfo(path);
            return (file.Length, file.LastWriteTimeUtc);
        }

        public readonly Lazy<RawFile> File = new(() => new RawFile(info.Path));
        public readonly Lazy<ParsingMeta> Meta = new(() => ParsingMeta.Factory(
            new BinaryReadParameters { MasterFlagsLookup = styles, ThrowOnUnknownSubrecord = true },
            GameRelease.Starfield, new ModPath(info.Mod.ModKey, info.Path)));
    }

    internal delegate IMajorRecordGetter Parser(MutagenFrame frame, TypedParseParams how);

    readonly OpenPlugin[] plugins = Open(loadOrder);
    readonly Dictionary<Type, Parser> parsers = [];
    readonly Lock gate = new();
    bool closed;

    static OpenPlugin[] Open(LoadOrderSetup loadOrder)
    {
        var styles = new LoadOrder<IModMasterStyledGetter>(loadOrder.Plugins.Select(p => (IModMasterStyledGetter)p.Mod));
        return loadOrder.Plugins.Select(p => new OpenPlugin(p, styles)).ToArray();
    }

    /// <param name="copy">the copy to show</param>
    /// <param name="read">the copy as Mutagen reads it, or null</param>
    /// <param name="why">why it is null</param>
    public RawView Read(RecordCopy copy, IMajorRecordGetter? read, string? why)
    {
        lock (gate)
        {
            // the files are mapped into memory: reading one after Dispose would end the program
            ObjectDisposedException.ThrowIf(closed, typeof(ContentSession));
            var name = loadOrder.Plugins[copy.Plugin].FileName;
            try
            {
                // the copy's place is from the file as it was: reading past the end of a shorter one would end the program
                if (plugins[copy.Plugin].Changed)
                    return new() { Plugin = name, Copy = copy, Problem = "the plugin file was saved again after it was opened here. Open the load order again to read it", NotRead = why };
                var file = plugins[copy.Plugin].File.Value;
                var header = file.Span(copy.Offset, HeaderSize).ToArray();
                var formVersion = file.U16(copy.Offset + 20);
                var stored = file.Span(copy.Offset + HeaderSize, checked((int)copy.Size));
                byte[] body;
                if (!copy.IsCompressed) body = stored.ToArray();
                else if (Subrecords.Decompress(stored, out var bad) is { } unpacked) body = unpacked;
                else return new() { Plugin = name, Copy = copy, FormVersion = formVersion, Problem = $"the record is compressed but {bad}", NotRead = why };

                var (fields, _, problem) = RecordLayouts.Parse(body, int.MaxValue);
                var decoded = new bool[fields.Count];
                if (read != null) why = Mark(plugins[copy.Plugin].Meta.Value, ParserOf(read.Registration.ClassType), header, body, fields, decoded);
                // a record left out at opening: run its parser again to say what is wrong with it (nothing counts as decoded)
                else if (why == RecordReader.CantRead && Classes.Value.TryGetValue(copy.Type, out var type)
                    && Mark(plugins[copy.Plugin].Meta.Value, ParserOf(type), header, body, fields, new bool[fields.Count]) is { } real)
                    why = $"{why} ({real})";
                return new()
                {
                    Plugin = name, Copy = copy, FormVersion = formVersion, Body = body, Problem = problem, NotRead = why,
                    Fields = fields.Select((f, i) => new RawField(f.Sig, (int)f.Offset, body.AsMemory((int)f.Offset + 6, (int)f.Size), f.Big,
                        PreviewOf(f, body), decoded[i])).ToList(),
                };
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                return new() { Plugin = name, Copy = copy, Problem = $"the record can't be read from the file ({RecordReader.Reason(e)})", NotRead = why };
            }
        }
    }

    /// <summary>The number first for 4 bytes that the snapshot shows as text: a FormID of the game ends in a zero byte too,
    /// as a text does (C3 97 31 00 is 003197C3 and a multiplication sign with a 1).</summary>
    static string PreviewOf(LayoutField field, byte[] body) => field is { Size: 4, Preview: ['"', ..] }
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"0x{BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan((int)field.Offset + 6)):X8}, or the text {field.Preview}")
        : field.Preview;

    /// <summary>Sets decoded for each field Mutagen has code for. Returns why the parser fails on the rest, or null; then
    /// the fields after the longest run it can read stay not decoded (it can fail far past the field that misled it).</summary>
    static string? Mark(ParsingMeta meta, Parser parse, byte[] header, byte[] body, List<LayoutField> fields, bool[] decoded)
    {
        // the parser gets the unpacked data
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)) & ~Flags.Compressed);
        Array.Fill(decoded, true);
        while (true)
        {
            var data = new MemoryStream(HeaderSize + body.Length);
            data.Write(header);
            var left = new List<(int Field, int At)>();   // the fields still in the data, and where each starts there
            int from = 0;
            for (int i = 0; i < fields.Count; i++)
            {
                var end = (int)(fields[i].Offset + 6 + fields[i].Size);
                if (decoded[i])
                {
                    left.Add((i, (int)data.Position));   // with an XXXX field before it, where that one starts
                    data.Write(body, from, end - from);
                }
                from = end;
            }
            var goodEnd = (int)data.Position;
            data.Write(body, from, body.Length - from);   // what follows the last good field
            var bytes = data.ToArray();
            if (Fails(meta, parse, bytes, out var at) is not { } error) return null;
            if (error is SubrecordException { Message: "Unexpected subrecord" }
                && left.FindIndex(f => f.At == at || (fields[f.Field].Big && f.At + XxxxSize == at)) is >= 0 and var unknown)
            {
                decoded[left[unknown].Field] = false;
                continue;
            }
            var good = left.Count;
            while (good > 0 && Fails(meta, parse, bytes[..(good == left.Count ? goodEnd : left[good].At)], out _) != null) good--;
            if (good < left.Count) Array.Fill(decoded, false, left[good].Field, fields.Count - left[good].Field);
            return RecordReader.Reason(error);
        }
    }

    /// <summary>The error Mutagen's parser gives for a record (header and unpacked data) and where it was, or null.</summary>
    static Exception? Fails(ParsingMeta meta, Parser parse, byte[] record, out long at)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), (uint)(record.Length - HeaderSize));
        var stream = new MutagenMemoryReadStream(record, meta);
        Exception? error = null;
        try { parse(new MutagenFrame(stream), default); }
        catch (Exception e) when (Fatal.Recoverable(e)) { error = e; }
        at = stream.Position;
        return error;
    }

    /// <summary>The record class of each record type. A type that several classes share (GMST, OMOD) is left out.</summary>
    static readonly Lazy<Dictionary<string, Type>> Classes = new(() => typeof(MiscItem).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } && typeof(IMajorRecord).IsAssignableFrom(t))
        .SelectMany(t => (Checker.SigsOf(t) ?? []).Select(sig => (Sig: sig, Type: t)))
        .GroupBy(p => p.Sig)
        .Where(g => g.Count() == 1)
        .ToDictionary(g => g.Key, g => g.Single().Type));

    Parser ParserOf(Type record) => parsers.TryGetValue(record, out var parser) ? parser : parsers[record] = MakeParser(record);

    /// <summary>Mutagen's own CreateFromBinary for a record class (MiscItem).</summary>
    internal static Parser MakeParser(Type record) =>
        (record.GetMethod("CreateFromBinary", BindingFlags.Public | BindingFlags.Static, [typeof(MutagenFrame), typeof(TypedParseParams)])
            ?? throw new InvalidOperationException($"Mutagen has no parser for {record.Name}")).CreateDelegate<Parser>();

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            foreach (var p in plugins)
                if (p.File.IsValueCreated) p.File.Value.Dispose();
        }
    }
}

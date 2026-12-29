using System.Collections;
using System.Globalization;
using System.Text;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>One line of the raw view: a subrecord's heading, or 16 of its bytes, safe to print.</summary>
/// <param name="Signature">the subrecord's type on its heading; empty on a line of bytes</param>
/// <param name="Offset">where the heading or the first byte of the line is in the record's unpacked data</param>
/// <param name="Size">the number of bytes, on a heading</param>
/// <param name="Mark">"decoded" or "not decoded", on a heading</param>
/// <param name="Text">a heading's short view of the value, or the bytes in hex and as characters</param>
public sealed record RawLine(string Signature, string Offset, string Size, string Mark, string Text, bool NotDecoded, bool IsHeading);

/// <summary>Every subrecord of a raw view as lines: its heading, then all its bytes, 16 to a line. A line is made when
/// it is asked for, so a record of many megabytes costs only what is looked at.</summary>
public sealed class RawLines : IReadOnlyList<RawLine>, IList
{
    const int Wide = 16, HeaderSize = 6;

    /// <param name="Field">the subrecord, or null for bytes that couldn't be split into subrecords</param>
    readonly record struct Block(RawField? Field, int Offset, int DataAt, ReadOnlyMemory<byte> Data);

    readonly List<Block> blocks = [];
    readonly List<int> starts = [];
    readonly int[]? kept;   // of a list that Holding made: which of all the lines it has

    public RawLines(RawView view)
    {
        var end = 0;
        foreach (var f in view.Fields)
        {
            Add(new(f, f.Offset, f.Offset + HeaderSize, f.Data));
            end = f.Offset + HeaderSize + f.Data.Length;
        }
        if (view.Problem != null && end < view.Body.Length) Add(new(null, end, end, view.Body[end..]));
    }

    RawLines(RawLines all, int[] kept, int found)
    {
        (blocks, starts, this.kept, Count, Found) = (all.blocks, all.starts, kept, kept.Length, found);
    }

    void Add(Block block)
    {
        blocks.Add(block);
        starts.Add(Count);
        Count += LinesOf(block);
    }

    static int LinesOf(Block block) => 1 + (int)(((long)block.Data.Length + Wide - 1) / Wide);

    public int Count { get; private set; }

    /// <summary>How many subrecords hold the text that Holding was asked for, or null.</summary>
    public int? Found { get; }

    /// <summary>Only the subrecords that hold a text, in their type, their value or their bytes. The bytes are searched as
    /// characters and, for a text such as "DD 08 00", as hex, also where a line ends in between. A subrecord whose type
    /// or value holds it keeps all its lines, any other only those the text is on. Letter case doesn't matter.</summary>
    public RawLines Holding(string text)
    {
        var searches = new[] { (Letters(text), false), (HexBytes(text), true) };
        var lines = new List<int>();
        var found = 0;
        for (int b = 0; b < blocks.Count; b++)
        {
            var (block, start) = (blocks[b], starts[b]);
            var heading = Heading(block);
            if (block.Field != null && (heading.Signature.Contains(text, StringComparison.OrdinalIgnoreCase) || heading.Text.Contains(text, StringComparison.OrdinalIgnoreCase)))
            {
                lines.AddRange(Enumerable.Range(start, LinesOf(block)));
                found++;
                continue;
            }
            var on = new SortedSet<int>();
            foreach (var (bytes, hex) in searches)
                for (int at = 0; bytes != null && (at = IndexOf(block.Data.Span, bytes, at, hex)) >= 0; at++)
                    for (int line = at / Wide; line <= (at + bytes.Length - 1) / Wide; line++) on.Add(line);
            if (on.Count == 0) continue;
            lines.Add(start);
            lines.AddRange(on.Select(line => start + 1 + line));
            found++;
        }
        return new(this, [.. lines], found);
    }

    static byte Small(byte b) => b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;

    static byte[]? Letters(string text) => text.All(c => c is >= ' ' and < (char)0x7F) ? [.. text.Select(c => Small((byte)c))] : null;

    // "DD 08": two hex digits for each byte, with spaces between; one pair alone is taken as letters only
    static byte[]? HexBytes(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && parts.All(p => p.Length == 2 && p.All(char.IsAsciiHexDigit)) ? [.. parts.Select(p => Convert.ToByte(p, 16))] : null;
    }

    // without exact, text is in small letters, and a byte that is a capital letter counts as its small one
    static int IndexOf(ReadOnlySpan<byte> data, byte[] text, int from, bool exact)
    {
        for (int at = from; at <= data.Length - text.Length; at++)
        {
            int i = 0;
            while (i < text.Length && (exact ? data[at + i] : Small(data[at + i])) == text[i]) i++;
            if (i == text.Length) return at;
        }
        return -1;
    }

    public RawLine this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (kept != null) index = kept[index];
            var at = starts.BinarySearch(index);
            if (at < 0) at = ~at - 1;
            var block = blocks[at];
            return index == starts[at] ? Heading(block) : Bytes(block, (index - starts[at] - 1) * Wide);
        }
    }

    static string Hex(int offset) => "0x" + offset.ToString("X4", CultureInfo.InvariantCulture);

    static RawLine Heading(Block block)
    {
        var size = string.Create(CultureInfo.InvariantCulture, $"{block.Data.Length:N0} bytes");
        if (block.Field is not { } f) return new("(rest)", Hex(block.Offset), size, "not decoded", "not split into subrecords", true, true);
        if (f.SizeInXxxx) size += " (XXXX)";
        return new(SafeText.OneLine(f.Type), Hex(block.Offset), size, f.Decoded ? "decoded" : "not decoded",
            SafeText.OneLine(f.Preview), !f.Decoded, true);
    }

    static RawLine Bytes(Block block, int from)
    {
        var bytes = block.Data.Span.Slice(from, Math.Min(Wide, block.Data.Length - from));
        var text = new StringBuilder();
        foreach (var b in bytes) text.Append(b.ToString("X2", CultureInfo.InvariantCulture)).Append(' ');
        text.Append(' ', (Wide - bytes.Length) * 3 + 1);
        foreach (var b in bytes) text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
        return new("", Hex(block.DataAt + from), "", "", text.ToString(), block.Field is not { Decoded: true }, false);
    }

    public IEnumerator<RawLine> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    // The window's list control takes an IList, and reads only the lines it shows.
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
    bool IList.IsReadOnly => true;
    bool IList.IsFixedSize => true;
    bool IList.Contains(object? value) => ((IList)this).IndexOf(value) >= 0;
    int IList.IndexOf(object? value)
    {
        // lines are made as they are asked for, so this compares what they say
        if (value is not RawLine line) return -1;
        for (int i = 0; i < Count; i++)
            if (this[i] == line) return i;
        return -1;
    }
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    void ICollection.CopyTo(Array array, int index)
    {
        foreach (var line in this) array.SetValue(line, index++);
    }
}

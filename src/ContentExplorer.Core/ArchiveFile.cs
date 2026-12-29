using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>One file out of an archive, a texture as the whole .dds file that <c>sf-mod-check ba2 extract</c> writes.</summary>
static class ArchiveFile
{
    // private in the snapshot, whose files are never edited; the texture tests fail when a new snapshot changes it
    static readonly Func<Ba2Command.Texture, byte[]> DdsHeader =
        typeof(Ba2Command).GetMethod("DdsHeader", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Func<Ba2Command.Texture, byte[]>>();

    /// <summary>The file's bytes. Throws InvalidDataException with the reason when its record can't be right or it is over
    /// MaxPackedInMemory, and IOException when the archive can't be read.</summary>
    public static byte[] Bytes(Stream archive, Ba2Command.Index index, Ba2Command.Item item)
    {
        const long max = Ba2Command.MaxPackedInMemory;
        if (item.Texture == null) return Ba2Command.EntryBytes(archive, index, item, max);
        // the sizes are the archive's word: all are checked before there is room made for any
        if (item.Size > max) throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"it is larger than {max:N0} bytes"));
        foreach (var c in item.Texture.Chunks)
            if (c.Offset > (ulong)archive.Length || c.Offset + (c.Packed != 0 ? c.Packed : (ulong)c.Size) > (ulong)archive.Length)
                throw new InvalidDataException($"its data at byte {c.Offset} runs past the end of the archive");
        var file = new byte[item.Size];
        var header = DdsHeader(item.Texture);
        header.CopyTo(file, 0);
        var at = header.Length;
        // EntryBytes takes only general archives, but a chunk is stored as a file in one is
        var general = index with { Type = "GNRL" };
        foreach (var c in item.Texture.Chunks)
        {
            Ba2Command.EntryBytes(archive, general, new(item.RawName, item.Name, c.Offset, c.Packed, c.Size), max).CopyTo(file, at);
            at += (int)c.Size;
        }
        return file;
    }

    public const int LongestDdsHeader = 148;

    /// <summary>Where the picture data starts in a .dds file, given its first bytes. Throws InvalidDataException when the
    /// header isn't one of the two usual forms.</summary>
    public static int DdsHeaderSize(ReadOnlySpan<byte> file)
    {
        if (file.Length >= 128 && file.StartsWith("DDS "u8) && BinaryPrimitives.ReadUInt32LittleEndian(file[4..]) == 124)
        {
            if (!file[84..].StartsWith("DX10"u8)) return 128;
            if (file.Length >= LongestDdsHeader) return LongestDdsHeader;
        }
        throw new InvalidDataException("its .dds header isn't one this app knows");
    }
}

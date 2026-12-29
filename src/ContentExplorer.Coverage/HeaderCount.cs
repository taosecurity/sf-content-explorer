using System.Buffers.Binary;
using System.Text;

namespace ContentExplorer.Coverage;

/// <summary>Counts a plugin's record headers by type. The index is a raw walk itself, so this shares no code with it:
/// it steps from header to header through the whole file and doesn't look at what group a record is in.</summary>
sealed record HeaderCount(SortedDictionary<string, int> Types, int Groups, string? Problem)
{
    const int HeaderSize = 24;

    public int Records => Types.Values.Sum();

    public static HeaderCount Of(string path)
    {
        var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int groups = 0;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var header = new byte[HeaderSize];
        long at = 0;
        for (bool first = true; at < file.Length; first = false)
        {
            file.Position = at;
            if (file.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) < HeaderSize)
                return new(types, groups, $"the last {file.Length - at} bytes are no header");
            var type = Encoding.Latin1.GetString(header, 0, 4);
            if (first != (type == "TES4")) return new(types, groups, $"a wrong header at {at}");
            if (type == "GRUP")
            {
                groups++;
                at += HeaderSize;   // its records follow
                continue;
            }
            if (!first) types[type] = types.GetValueOrDefault(type) + 1;
            at += HeaderSize + BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        }
        return new(types, groups, at == file.Length ? null : $"the last record ends {at - file.Length} bytes past the end of the file");
    }
}

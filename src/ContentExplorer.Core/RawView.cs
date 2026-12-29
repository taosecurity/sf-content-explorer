namespace ContentExplorer.Core;

/// <summary>One subrecord as it is stored.</summary>
/// <param name="Type">the signature, any byte that isn't a letter, a digit or '_' shown as '?'</param>
/// <param name="Offset">where its header starts in the record's unpacked data</param>
/// <param name="Data">its bytes, without the header</param>
/// <param name="SizeInXxxx">its size came from the XXXX field before it, which isn't listed on its own</param>
/// <param name="Preview">a short one-line view of the bytes</param>
/// <param name="Decoded">Mutagen has code that reads it; false is the "not decoded" mark</param>
public sealed record RawField(string Type, int Offset, ReadOnlyMemory<byte> Data, bool SizeInXxxx, string Preview, bool Decoded);

/// <summary>One plugin's copy of a record straight from the file: every subrecord in file order, whether or not Mutagen
/// can read the record. A partial copy shows only what it holds itself.</summary>
public sealed class RawView
{
    public required string Plugin { get; init; }
    public required RecordCopy Copy { get; init; }
    public ushort FormVersion { get; init; }
    /// <summary>The record's data after its header, unpacked when the file stores it compressed.</summary>
    public ReadOnlyMemory<byte> Body { get; init; }
    public IReadOnlyList<RawField> Fields { get; init; } = [];
    /// <summary>Why the subrecords stop before the end of the data, or can't be listed at all; else null.</summary>
    public string? Problem { get; init; }
    /// <summary>Why Mutagen can't read the record, or where it stops reading it; else null.</summary>
    public string? NotRead { get; init; }
}

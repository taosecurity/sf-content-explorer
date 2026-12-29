using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>What became of one file that was to be exported.</summary>
/// <param name="To">the file that was written, or null</param>
/// <param name="Why">why nothing was written for it, or null</param>
public sealed record FileExport(ModFile File, string? To, string? Why);

// Export: copies of a mod's own files. A file of the game is refused, and so is one that can't be told from the game's.
public sealed partial class ModContents
{
    /// <summary>A chosen file on its way out.</summary>
    /// <param name="Name">its name under the picked folder, in its own spelling</param>
    /// <param name="GamePath">the path the game would ask for, also for a file in one of an installer's folders</param>
    /// <param name="FromTextures">it is in a texture archive</param>
    sealed record Outgoing(string Name, string GamePath, long Size, bool FromTextures, Func<Stream> Open);

    /// <summary>Copies files of the mod into an empty folder, each under its path in the mod. The files of an
    /// archive go into a folder with the archive's whole name (.ba2 too, which no folder of the mod can have there), because a
    /// mod may have the same file loose. All are looked at
    /// before the first is written, and a refused one leaves nothing on the disk. Refused are the game's own
    /// files: everything when the game is the source, everything in an archive of the game, and a file with the same
    /// contents as the game's copy at the same place (for a texture, the same picture under any header). So is a file whose game copy can't be read, because it isn't known to
    /// be the mod's own. Not recognized is a game file at another place in the mod, and one the game doesn't keep in its
    /// archives (its videos). An archive isn't copied whole: it may hold the game's files. It reads the names in all of the
    /// game's archives, which takes seconds, so ask for many files at once. Throws SessionException when the folder can't be
    /// used, and OperationCanceledException when the mod is closed or cancel is asked for; what is written by then stays
    /// (OutputFolder.Left).</summary>
    /// <param name="chosen">files of this mod</param>
    public IReadOnlyList<FileExport> Export(IReadOnlyList<ModFile> chosen, string folder, IProgress<IndexProgress>? progress = null, CancellationToken cancel = default)
    {
        lock (mod)
        {
            ThrowIfClosed();
            if (FolderProblem(folder) is { } bad) throw new SessionException(bad);
            var why = new string?[chosen.Count];
            var going = new Outgoing?[chosen.Count];
            var listed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var f in mod.Files) listed.TryAdd(SafeText.OneLine(f), f);
            var opened = new Dictionary<string, Packed>(StringComparer.Ordinal);
            for (int i = 0; i < chosen.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                if ((why[i] = GamesByName(chosen[i])) != null) continue;
                try { going[i] = chosen[i].Archive == null ? LooseOut(chosen[i], listed[chosen[i].Path], out why[i]) : PackedOut(chosen[i], listed[chosen[i].Archive!], opened, out why[i]); }
                catch (Exception e) when (CantRead(e)) { why[i] = $"it can't be read ({SafeText.OneLine(e.Message)})"; }
            }
            CompareWithGame(going, why, progress, cancel);

            var target = DiffCommand.RealPath(folder)!;   // OutputFolder refused a folder that has none
            var result = new List<FileExport>();
            for (int i = 0; i < chosen.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report(new("Exporting files", chosen[i].Path, i, chosen.Count));
                string? to = null;
                if (why[i] == null) why[i] = Ba2Command.Escapes(target, going[i]!.Name, out to) ?? Write(going[i]!, to!, cancel);
                result.Add(new(chosen[i], why[i] == null ? to : null, why[i]));
            }
            return result;
        }
    }

    /// <summary>Why Export can't write into this folder, or null when it can.</summary>
    public string? FolderProblem(string folder) => OutputFolder.Problem(mod.DataDir, folder, OwnFolder);

    static bool CantRead(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException;

    /// <summary>Why a file is refused by where it is and what it is called, or null.</summary>
    string? GamesByName(ModFile file)
    {
        const string never = "the game's own files are never exported";
        var name = RelPath.FileName(file.Archive ?? file.Path);
        if (Source == ModSource.Game) return $"it is the game's, and {never}";
        if (ReleaseNeeds.IsOfficialArchive(name) || file.Archive == null && Checker.IsOfficial(name))
            return file.Archive != null ? $"it is in {name}, which is an archive of the game, and {never}" : $"it has the name of a file of the game, and {never}";
        return file.Archive == null && file.Path.EndsWith(".ba2", StringComparison.Ordinal) ? "it is an archive, and it may hold files of the game. Export the files in it instead" : null;
    }

    /// <summary>A loose file's path in the mod, with its name as it is on the disk.</summary>
    string OwnName(string full) => Path.Combine(Path.GetRelativePath(mod.Root, Path.GetDirectoryName(full)!), NameOnDisk(full));

    /// <param name="listed">its name in mod.Files, which Path shows with control characters as codes</param>
    Outgoing? LooseOut(ModFile file, string listed, out string? why)
    {
        if ((why = Ba2Command.UnsafeReason(listed)) != null) return null;
        var full = mod.Full(listed);
        return new(OwnName(full), TriageFiles.GamePath(mod, file.DataPath ?? listed), new FileInfo(full).Length, false, () => File.OpenRead(full));
    }

    /// <summary>An archive of the mod that was read, and the files in it by their Path.</summary>
    sealed record Packed(Ba2Command.Index Index, Dictionary<string, Ba2Command.Item> Items);

    /// <param name="listed">the archive's name in mod.Files</param>
    /// <param name="opened">the archives read so far, by their Path</param>
    Outgoing? PackedOut(ModFile file, string listed, Dictionary<string, Packed> opened, out string? why)
    {
        if ((why = Ba2Command.UnsafeReason(listed)) != null) return null;
        var full = mod.Full(listed);
        if (!opened.TryGetValue(listed, out var archive))
        {
            opened[listed] = archive = new(Ba2Command.Read(full), new(StringComparer.Ordinal));
            foreach (var i in archive.Index.Items) archive.Items.TryAdd(SafeText.OneLine(i.Name), i);
        }
        if (!archive.Items.TryGetValue(file.Path, out var item))
        {
            why = "the archive has changed since the mod was opened, and the file isn't in it any more. Open the mod again";
            return null;
        }
        why = item.Texture != null && PluginArchives.IsConsole(listed)
            ? "it is a texture in a console archive, which may hold it in the console's own layout, and then it looks scrambled on a PC"
            : Ba2Command.UnsafeReason(item.RawName);
        return why != null ? null : new(Path.Combine(OwnName(full), item.RawName), item.Name, item.Size, item.Texture != null, () =>
        {
            using var from = File.OpenRead(full);
            return new MemoryStream(ArchiveFile.Bytes(from, archive.Index, item));
        });
    }

    /// <summary>Says why for each file that is the game's own by its contents, or may be. Every archive of the game counts,
    /// also one that nothing loads, and so does each copy when several hold the file.</summary>
    void CompareWithGame(Outgoing?[] going, string?[] why, IProgress<IndexProgress>? progress, CancellationToken cancel)
    {
        const string unknown = "so it isn't known whether this file is the mod's own";
        var at = Enumerable.Range(0, going.Length).Where(i => why[i] == null).ToLookup(i => going[i]!.GamePath, StringComparer.Ordinal);
        if (at.Count == 0) return;
        List<string> archives;
        try { archives = VanillaIndex.OfficialArchives(mod.DataDir); }
        catch (Exception e) when (CantRead(e)) { throw new SessionException($"the game's files can't be listed: {SafeText.OneLine(e.Message)}", e); }
        var gap = archives.Count > 0 ? null
            : NoDataFolder ?? $"none of the game's archives is in {SafeText.OneLine(mod.DataDir)}";
        for (int a = 0; a < archives.Count; a++)
        {
            cancel.ThrowIfCancellationRequested();
            var shown = SafeText.OneLine(archives[a]);
            progress?.Report(new("Comparing with the game's files", shown, a, archives.Count));
            try
            {
                var file = Path.Combine(mod.DataDir, archives[a]);
                var index = Ba2Command.Read(file);
                using var game = File.OpenRead(file);
                foreach (var item in index.Items)
                    foreach (var i in at[item.Name].Where(i => why[i] == null))
                    {
                        cancel.ThrowIfCancellationRequested();   // a texture can take a while to unpack
                        why[i] = SameAsGame(going[i]!, game, index, item) is not { } same ? null
                            : same == "" ? $"it is the game's own file: {(IsTexture(item) ? "it holds the same picture as" : "its contents are those of")} the copy in {shown}, and the game's own files are never exported"
                            : $"{same}, {unknown}";
                    }
            }
            catch (Exception e) when (CantRead(e)) { gap ??= $"the game's archive {shown} can't be read ({SafeText.OneLine(e.Message)})"; }
        }
        if (gap == null) return;
        foreach (var i in at.SelectMany(g => g)) why[i] ??= $"{gap}, {unknown}";
    }

    static bool IsTexture(Ba2Command.Item item) => item.Name.EndsWith(".dds", StringComparison.Ordinal);

    /// <summary>Null when the contents differ, "" when they are the same, else what can't be read. Of a texture only the
    /// picture data counts: programs write different headers for the same picture.</summary>
    static string? SameAsGame(Outgoing file, Stream game, Ba2Command.Index index, Ba2Command.Item item)
    {
        // two textures out of texture archives get headers of the same length
        if (file.Size != item.Size && (!IsTexture(item) || file.FromTextures && item.Texture != null)) return null;
        var what = "the game's file of this name";
        try
        {
            var theirs = ArchiveFile.Bytes(game, index, item).AsSpan();
            if (IsTexture(item)) theirs = theirs[ArchiveFile.DdsHeaderSize(theirs)..];
            what = "the file";
            using var from = file.Open();
            if (IsTexture(item))
            {
                var head = new byte[ArchiveFile.LongestDdsHeader];
                from.Position = ArchiveFile.DdsHeaderSize(head.AsSpan(0, from.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)));
            }
            if (from.Length - from.Position != theirs.Length) return null;
            var own = new byte[theirs.Length];
            from.ReadExactly(own);
            return theirs.SequenceEqual(own) ? "" : null;
        }
        catch (Exception e) when (CantRead(e)) { return $"{what} can't be read ({SafeText.OneLine(e.Message)})"; }
    }

    /// <summary>Writes one file, whole or not at all, also when it is stopped. Returns why not, or null.</summary>
    static string? Write(Outgoing file, string to, CancellationToken cancel)
    {
        bool made = false;
        try
        {
            using var from = file.Open();
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using var written = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
            made = true;
            from.CopyToAsync(written, cancel).GetAwaiter().GetResult(); // CopyTo can't be stopped
            return null;
        }
        catch (OperationCanceledException) when (made)
        {
            File.Delete(to);
            throw;
        }
        catch (Exception e) when (CantRead(e))
        {
            if (made) File.Delete(to);
            return $"it can't be copied ({SafeText.OneLine(e.Message)})";
        }
    }
}

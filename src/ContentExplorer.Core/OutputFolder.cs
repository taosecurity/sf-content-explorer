using ContentExplorer.Core.Cli;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>The rules for a folder that the user picked and an outside program, or an export of a mod's files, writes into.
/// The folder must be empty, so nothing is ever replaced or mixed with something else; that rules out every plugin's own
/// folder too.</summary>
public static class OutputFolder
{
    /// <summary>Why nothing can be written to this folder, or null when it can be used.</summary>
    public static string? Problem(ContentSession session, string folder) => Problem(session.DataDir, folder, session.ModDir);

    /// <param name="dataDir">the Data folder in use, or null when nothing is open</param>
    /// <param name="modFolder">the open mod's own folder, where nothing is written either</param>
    public static string? Problem(string? dataDir, string folder, string? modFolder = null)
    {
        var shown = SafeText.OneLine(folder);
        if (!Directory.Exists(folder)) return $"The folder {shown} doesn't exist. Make it first, or pick another.";
        if (DiffCommand.RealPath(folder, out var whyNot) is not { } real) return $"The folder {shown} can't be checked: {SafeText.OneLine(whyNot)}. Pick another.";
        if (Refused(shown, real, dataDir, modFolder, ". Pick a folder somewhere else.") is { } refused) return refused;
        try
        {
            return Directory.EnumerateFileSystemEntries(folder).Any() ? $"{shown} isn't empty. Pick a new or empty folder." : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"The folder {shown} can't be read ({SafeText.OneLine(e.Message)}). Pick another."; }
    }

    /// <summary>Why a tool can't write a new file here, or null when it can. An existing file is never replaced.</summary>
    /// <param name="pluginFolders">the folders of the open plugins; a folder inside one of them is allowed</param>
    internal static string? FileProblem(string? dataDir, string file, IEnumerable<string> pluginFolders, string? modFolder)
    {
        var shown = SafeText.OneLine(file);
        if (Directory.Exists(file)) return $"{shown} is a folder. Give a file name.";
        if (DiffCommand.RealPath(file, out var whyNot) is not { } real) return $"{shown} can't be checked: {SafeText.OneLine(whyNot)}. Give another file.";
        if (Refused(shown, real, dataDir, modFolder, ". Give a file somewhere else.") is { } refused) return refused;
        var folder = Path.GetDirectoryName(real);
        if (pluginFolders.Any(p => Path.TrimEndingDirectorySeparator(DiffCommand.RealPath(p) ?? p).Equals(folder, StringComparison.OrdinalIgnoreCase)))
            return $"{shown} is in the folder of an open plugin, and nothing is written there. Give a file somewhere else.";
        if (!Directory.Exists(folder)) return $"{shown} is in a folder that doesn't exist. Make the folder first, or give another file.";
        return File.Exists(real) ? $"{shown} exists already, and nothing is replaced. Give a new file name." : null;
    }

    /// <summary>Why nothing is written at a real path: it is in the Data folder, in the open mod's own folder, or in another copy
    /// of the game's Data folder. Null when it is in none.</summary>
    /// <param name="shown">the path as the message names it</param>
    /// <param name="instead">how the message ends: what to do about it</param>
    internal static string? Refused(string shown, string real, string? dataDir, string? modFolder, string instead) =>
        dataDir != null && IsInData(real, dataDir) ? $"{shown} is in the folder used as the game's Data folder ({SafeText.OneLine(dataDir)}), and nothing is written there{instead}"
        : modFolder != null && IsUnder(real, DiffCommand.RealPath(modFolder) ?? modFolder) ? $"{shown} is in the open mod's own folder, and nothing is written there{instead}"
        : LogFormat.GameFolder(Path.EndsInDirectorySeparator(real) ? real : real + Path.DirectorySeparatorChar) is { } game
            ? $"{shown} is in {SafeText.OneLine(game)}, which holds Starfield.esm as the game's Data folder does, and nothing is written there{instead}"
        : null;

    /// <summary>Whether a real path is the Data folder or is in it, in any letter case. Data can be the root of a drive
    /// (subst X:), whose path already ends in a separator.</summary>
    static bool IsInData(string real, string dataDir)
    {
        static string Closed(string path) => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
        return Closed(real).StartsWith(Closed(DiffCommand.RealPath(dataDir) ?? Path.GetFullPath(dataDir)), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a file or folder is another folder or is in it. Both are real paths.</summary>
    static bool IsUnder(string path, string top) =>
        Path.GetRelativePath(top, path) is var way && way != ".." && !way.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(way);

    /// <summary>What to tell the user after a program failed or was stopped, or null when it left nothing. The app deletes
    /// nothing there: the user may have put files into the folder meanwhile.</summary>
    public static string? Left(string folder)
    {
        try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } // the folder is gone
        return $"What the program wrote is still in {SafeText.OneLine(folder)}, and it isn't a finished result: delete it, or pick another folder next time.";
    }
}

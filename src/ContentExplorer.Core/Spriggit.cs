using System.Text.Json;
using System.Text.RegularExpressions;
using BuildKit;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>What a Spriggit folder says about itself.</summary>
/// <param name="Package">the Spriggit package that reads it, one of <see cref="Spriggit.Packages"/></param>
/// <param name="Version">the package's version</param>
/// <param name="Plugin">the file name of the plugin it was made from</param>
public sealed record SpriggitFolder(string Package, string Version, string Plugin);

/// <summary>Turns a plugin into a folder of text files and back, with the user's own Spriggit command-line program
/// (https://github.com/Mutagen-Modding/Spriggit). Spriggit needs another Mutagen than this app, so it runs on its own.</summary>
public static partial class Spriggit
{
    public const string Yaml = "Spriggit.Yaml.Starfield", Json = "Spriggit.Json.Starfield";

    /// <summary>The only packages used. Spriggit downloads and runs the package it is told to, so a folder from somebody
    /// else must not name another one.</summary>
    public static readonly IReadOnlyList<string> Packages = [Yaml, Json];

    /// <summary>The newest release of Spriggit's packages when this app was made.</summary>
    public const string UsualVersion = "0.41.0";

    const string MetaFile = "spriggit-meta.json";

    [GeneratedRegex(@"\A[0-9]{1,9}(\.[0-9]{1,9}){1,3}(-[0-9A-Za-z.-]{1,100})?\z")]
    private static partial Regex VersionText();

    /// <summary>Whether a text is one package version (0.41.0), and nothing else Spriggit's command line could take.</summary>
    public static bool IsVersion(string? text) => text != null && VersionText().IsMatch(text);

    /// <summary>What the user is told before Spriggit runs: what it downloads and runs, and its known faults.</summary>
    public static string About(string package, string version) =>
        $"Spriggit uses its package {package} {version}. If this PC doesn't have it yet, Spriggit downloads it from the internet " +
        "(nuget.org, or the package sources set on this PC), keeps it in your temp folder and runs it. That needs the .NET SDK. " +
        "A package of version 0.35.1 or older also makes Spriggit download that old program from github.com." +
        (version == "0.41.0"
            ? "\n\nKnown faults of 0.41.0, so keep the plugin file too: it leaves out parts of some records (all but the first tint " +
              "(makeup) layer of an NPC, entries of some terminal menus, sources of a ship's components), it repeats an object " +
              "template of some armor, and it can't export a plugin when one of its masters needs a master the plugin doesn't list."
            : "");

    /// <summary>What a Spriggit folder says about itself, or null with what is wrong.</summary>
    public static SpriggitFolder? Read(string folder, out string? why)
    {
        var shown = SafeText.OneLine(folder);
        var file = Path.Combine(folder, MetaFile);
        why = null;
        if (!File.Exists(file))
        {
            why = $"{shown} isn't a Spriggit folder: it has no {MetaFile}. Pick the folder that holds that file.";
            return null;
        }
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            string Text(string name) => json.RootElement.TryGetProperty(name, out var value) ? value.ToString() : "";
            var (package, version, plugin, release) = (Text("PackageName"), Text("Version"), Text("ModKey"), Text("Release"));
            var known = Packages.FirstOrDefault(p => p.Equals(package, StringComparison.OrdinalIgnoreCase));
            if (known == null || release != "Starfield")
                why = $"{shown} wasn't made by Spriggit for Starfield: its {MetaFile} names the package \"{SafeText.OneLine(package)}\" and the game " +
                      $"\"{SafeText.OneLine(release)}\", and only {string.Join(" and ", Packages)} are used.";
            else if (!IsVersion(version))
                why = $"the {MetaFile} in {shown} names \"{SafeText.OneLine(version)}\" as the package's version, which isn't one.";
            else if (!GameData.IsPlainPluginName(plugin) || Path.GetExtension(plugin).ToLowerInvariant() is not (".esm" or ".esp" or ".esl"))
                why = $"the {MetaFile} in {shown} names \"{SafeText.OneLine(plugin)}\" as the plugin, which isn't a plugin's file name.";
            else return new(known, version, plugin);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            why = $"the {MetaFile} in {shown} can't be read ({SafeText.OneLine(e.Message)}).";
        }
        return null;
    }

    /// <summary>Why a plugin of the load order can't be exported to this folder, or null when it can.</summary>
    public static string? ExportProblem(ContentSession session, int plugin, string folder)
    {
        if (OutputFolder.Problem(session, folder) is { } bad) return bad;
        // Spriggit looks for the masters in one folder only
        const string only = "Spriggit looks for a plugin's masters in the Data folder only, and";
        foreach (var master in session.MastersOf(plugin))
        {
            var taken = Path.Combine(session.DataDir, master);
            if (!File.Exists(taken)) return $"{only} {SafeText.OneLine(master)} isn't in {SafeText.OneLine(session.DataDir)}.";
            var at = session.Plugins.ToList().FindIndex(p => p.Equals(master, StringComparison.OrdinalIgnoreCase));
            if (at >= 0 && session.PathOf(at) is var open && !open.Equals(taken, StringComparison.OrdinalIgnoreCase))
                return $"{only} it would take {SafeText.OneLine(taken)}, but {SafeText.OneLine(open)} is the one that is open.";
        }
        return null;
    }

    /// <summary>Writes a plugin of the load order as text files into a folder ExportProblem allows. Throws SessionException when
    /// Spriggit fails; after that or a stop, OutputFolder.Left says whether the folder holds something.</summary>
    /// <param name="line">told each line Spriggit prints, from another thread</param>
    /// <returns>how many files there are</returns>
    public static int Export(string program, string package, string version, ContentSession session, int plugin, string folder,
        Action<string>? line = null, CancellationToken cancel = default)
    {
        if (ExportProblem(session, plugin, folder) is { } bad) throw new SessionException(bad); // it may have changed since it was picked
        Run(program, ["serialize", "-i", session.PathOf(plugin), "-o", Path.GetFullPath(folder), "-g", "Starfield", "-p", package, "-v", version, "-d", session.DataDir],
            Path.Combine(folder, MetaFile), line, cancel);
        return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count();
    }

    /// <summary>Rebuilds the plugin of a Spriggit folder in a temp folder and opens it with its masters. The temp folder is
    /// deleted when the session is closed, or at once when this throws: SessionException when Spriggit fails or the plugin
    /// can't be opened, OperationCanceledException when cancel is asked for.</summary>
    /// <param name="where">where the masters are (DataDir, MastersDirs); Spriggit itself looks in DataDir only</param>
    public static ContentSession Open(string program, SpriggitFolder what, string folder, SessionInput where,
        IProgress<IndexProgress>? progress = null, Action<string>? line = null, CancellationToken cancel = default)
    {
        if (!OperatingSystem.IsWindows() && where.DataDir == null)
            throw new SessionException($"Spriggit needs the game's Data folder, and it isn't known: {ContentSession.LinuxFix}.");
        var temp = TempFolder.Create();
        var data = Path.GetFullPath(where.DataDir ?? DataFolder.Default);
        try
        {
            var plugin = Path.Combine(temp, what.Plugin);
            progress?.Report(new("Running Spriggit", what.Plugin, 0, 0));
            Run(program, ["deserialize", "-i", Path.GetFullPath(folder), "-o", plugin, "-p", what.Package, "-v", what.Version, "-d", data],
                plugin, text =>
                {
                    progress?.Report(new("Running Spriggit", text, 0, 0));
                    line?.Invoke(text);
                }, cancel, $" It needs every master of {SafeText.OneLine(what.Plugin)} in {SafeText.OneLine(data)}, and looks nowhere else.");
            var session = ContentSession.Open(new() { DataDir = where.DataDir, MastersDirs = where.MastersDirs, Plugins = [plugin] }, progress, cancel);
            session.OwnTempDir(temp, $"{what.Plugin} and its masters, from the Spriggit folder {folder}");
            return session;
        }
        catch
        {
            if (TempFolder.Delete(temp) is { } left) line?.Invoke(TempFolder.LeftText(left));
            throw;
        }
    }

    // Spriggit's exit code alone isn't trusted: the file it writes last has to be there too.
    static void Run(string program, string[] args, string made, Action<string>? line, CancellationToken cancel, string needs = "")
    {
        var ended = ProgramRunner.Run(program, args, line, cancel);
        if (ended.ExitCode == 0 && File.Exists(made)) return;
        throw new SessionException(ended.ExitCode == 0
            ? $"Spriggit ended without an error but didn't write {SafeText.OneLine(Path.GetFileName(made))}. Check in Settings that the program is Spriggit.CLI."
            : $"Spriggit failed (exit code {ended.ExitCode}). What it printed is listed below.{needs}") { Details = ended.LastLines };
    }
}

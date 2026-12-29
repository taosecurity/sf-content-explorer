using System.Text.RegularExpressions;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>Which archives the game opens by itself with a plugin. sf-mod-check's release command goes by this rule, but its
/// list of the archives that load takes every "plugin - *.ba2".</summary>
static partial class PluginArchives
{
    // LoadedPart in sf-mod-check's ReleaseRules.cs, which can't be called from here. That one also takes the console archives
    // that the Creation Kit makes beside the PC's (_xbox, _ps), because it checks their names too. The rule comes from how the
    // game's own archives are named. No run of the game has proven it.
    [GeneratedRegex(@"^(?:(main|textures)(0[1-9]|[1-9][0-9])?|voices_[a-z][a-z0-9_]*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LoadedPart();

    /// <summary>Whether an archive is made for a console, going by its name.</summary>
    public static bool IsConsole(string archive) => AssetIndex.ConsoleArchive(archive);

    /// <summary>What LoadedPart and IsConsole say, for the user.</summary>
    public const string Rule = "the game, going by the names of its own archives, loads only archives whose name goes on with Main or Textures (or one of them numbered from 01) or with Voices_ and a language, and on a PC none whose name ends in _xbox, _ps or _ps5";

    /// <summary>Both are file names without a folder.</summary>
    public static bool IsLoadedWith(string plugin, string archive)
    {
        var start = Path.GetFileNameWithoutExtension(plugin) + " - ";
        return archive.StartsWith(start, StringComparison.OrdinalIgnoreCase) && !IsConsole(archive) && LoadedPart().IsMatch(Path.GetFileNameWithoutExtension(archive)[start.Length..]);
    }

    /// <summary>The index's archives, and those it couldn't read, without the ones that only carry a plugin's name. The game's
    /// own stay.</summary>
    public static (List<AssetIndex.LoadedArchive> Archives, List<(string Archive, string Why)> Unreadable) InLoadOrder(
        AssetIndex index, IReadOnlyList<string> plugins, IReadOnlyList<string> inis, IReadOnlySet<string> official)
    {
        var listed = AssetIndex.IniArchives(inis).Select(a => RelPath.FileName(a.Name)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Loads(string name) => official.Contains(name) || listed.Contains(name) || plugins.Any(p => IsLoadedWith(p, name));
        return (index.ArchivesInLoadOrder().Where(a => Loads(Path.GetFileName(a.Path))).ToList(), index.Unreadable.Where(u => Loads(u.Archive)).ToList());
    }
}

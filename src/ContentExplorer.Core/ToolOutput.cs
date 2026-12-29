using ContentExplorer.Core.Cli;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>What a run of a tool's command writes, and which places it may write to.</summary>
public static class ToolOutput
{
    /// <summary>Whether to ask before this run. A preview counts too, because it can still write a report.</summary>
    public static bool Writes(ToolCommand command, IReadOnlyList<Given> given) => command.Writes != ToolWrites.Nothing || Places(given).Any();

    /// <summary>Each option that names a place to write to, with that place.</summary>
    public static IEnumerable<(ToolValue Option, string Place)> Places(IReadOnlyList<Given> given) =>
        Given.All(given).Where(g => g.Of.Output).SelectMany(g => g.Values, (g, place) => (g.Of, place));

    /// <param name="session">the open load order or plugins, or null</param>
    /// <param name="mod">the open mod, or null; it can be open without a session</param>
    public static string? Problem(ToolCommand command, IReadOnlyList<Given> given, ContentSession? session, ModContents? mod) =>
        Problem(command, given, session?.DataDir ?? mod?.DataDir,
            (session == null ? [] : Enumerable.Range(0, session.Plugins.Count).Select(session.PathOf)).Concat(mod is { Source: ModSource.Plugin } ? [mod.InputPath] : []).Select(p => Path.GetDirectoryName(p)!),
            session?.ModDir ?? mod?.OwnFolder);

    /// <summary>Why this run must not start because of where it would write, or null. Ask again right before the run: a
    /// folder may have changed. Call it with what CommandLineOf.Args took.</summary>
    /// <param name="pluginFolders">the folders of the open plugins</param>
    internal static string? Problem(ToolCommand command, IReadOnlyList<Given> given, string? dataDir, IEnumerable<string> pluginFolders, string? modFolder)
    {
        var places = Places(given).ToList();
        // the tool may have a place of its own for it, but then nobody has looked at that place
        if (command.WritesTo is { } to && command.Writes != ToolWrites.Nothing && places.All(p => p.Option.Name != to)) return $"Say where it writes: {to} is needed.";
        var closed = pluginFolders.Distinct().ToList();
        foreach (var (at, (option, place)) in places.Index())
        {
            var folder = option.Accepts.All(IsFolder) || option.Accepts.Any(IsFolder) && Directory.Exists(place);
            if ((folder ? OutputFolder.Problem(dataDir, place, modFolder) : OutputFolder.FileProblem(dataDir, place, closed, modFolder)) is { } bad) return $"{option.Name}: {bad}";
            if (places.Take(at).FirstOrDefault(p => OutGuard.SameFile(p.Place, place)).Option is { } other) return $"{option.Name} and {other.Name} name the same place. Give each its own.";
        }
        return null;
    }

    public static bool IsFolder(ToolValueType type) => type is ToolValueType.Folder or ToolValueType.DataFolder or ToolValueType.Mo2Folder;
}

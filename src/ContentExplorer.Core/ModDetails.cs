using SfModCheck;

namespace ContentExplorer.Core;

// What the detail pane says about one file of a mod: for a script or a binary, the facts in sf-mod-check's triage tables.
// Every text in them comes from the mod, so each goes through SafeText.OneLine here. A script is named and its calls are
// listed; no source is made.
public static class ModDetails
{
    const string NoFacts = "Triage lists no facts for this file.";

    static string Extension(ModFile file) => Path.GetExtension(file.Path);
    internal static bool IsScript(ModFile file) => Extension(file) == ".pex";
    internal static bool IsBinary(ModFile file) => Extension(file) is ".dll" or ".exe" or ".asi";

    /// <summary>The file's name, size and place.</summary>
    public static string Title(ModFile file)
    {
        var size = file.Size is { } n ? FormattableString.Invariant($"{n:N0} {(n == 1 ? "byte" : "bytes")}") : "size unknown";
        return $"{file.Path}\n{(file.Archive == null ? "loose" : "in " + file.Archive)}, {size}";
    }

    /// <summary>Why the pane has no facts for this file, or null when triage's result would give some.</summary>
    public static string? NoDetails(ModFile file, ModSource source) =>
        !IsScript(file) && !IsBinary(file) ? "Details are made for scripts (.pex) and binaries (.dll, .exe, .asi)."
        : source == ModSource.Game ? "Triage looks over a mod, not the game itself, so only the game's file names are listed."
        : IsBinary(file) && file.Archive != null ? "Triage reads only loose binaries, not one inside an archive."
        : null;

    /// <summary>The lines for a script or binary. NoDetails says for which files there are none.</summary>
    public static IReadOnlyList<string> Lines(ModTriage triage, ModFile file)
    {
        var key = file.Archive == null ? file.Path : $"{file.Archive}:{file.Path}";
        List<Dictionary<string, string>> Rows(string title, string column) => triage.Tables
            .Where(t => t.Title == title)
            .SelectMany(t => t.Rows.Where(r => SafeText.OneLine(r[t.Columns.IndexOf(column)]) == key)
                .Select(r => t.Columns.Zip(r).ToDictionary(c => c.First, c => SafeText.OneLine(c.Second))))
            .ToList();
        var lines = new List<string>();

        if (IsScript(file))
        {
            if (Rows("Scripts", "Script") is not [var script, ..]) lines.Add(NoFacts);
            else if (script["Functions called"] == "(not read)") lines.Add("Triage couldn't read this script.");
            else
            {
                lines.Add($"Script: {script["Name"]}");
                lines.Add($"Parent: {(script["Parent"] == "" ? "none" : script["Parent"])}");
                lines.Add($"Calls: {script["Calls"]}");
                lines.Add($"Logs with Debug.Trace: {script["Logs"]}");
                var called = script["Functions called"].Split("; ", StringSplitOptions.RemoveEmptyEntries);
                lines.Add(called.Length == 0 ? "Functions it calls: none" : "Functions it calls:");
                lines.AddRange(called.Select(c => "    " + c));
                var worth = Rows("Calls worth a look", "Script");
                lines.Add(worth.Count == 0 ? "Calls worth a look: none" : "Calls worth a look:");
                lines.AddRange(worth.Select(w => $"    {w["Level"]}  in {w["In"]}: {w["Call"]}{(w["Detail"] == "" ? "" : ", " + w["Detail"])}"));
            }
        }
        else
        {
            if (Rows("Binaries", "File") is not [var binary, ..]) lines.Add(NoFacts);
            else
            {
                lines.AddRange(binary.Where(c => c.Key != "File" && c.Value != "").Select(c => $"{c.Key}: {c.Value}"));
                foreach (var plugin in Rows("SFSE plugins", "File"))
                {
                    lines.Add("SFSE plugin version data:");
                    lines.AddRange(plugin.Where(c => c.Key != "File" && c.Value != "").Select(c => $"    {c.Key}: {c.Value}"));
                }
                var imports = Rows("Imports", "File");
                lines.Add(imports.Count == 0 ? "Imports: none listed" : "Imports:");
                lines.AddRange(imports.Select(i => $"    {i["DLL"]} ({i["Count"]}): {i["Functions"]}"));
            }
        }
        if (triage.Findings.Any(f => f.On == file)) lines.AddRange(ModFindings.On(triage, file));
        return lines;
    }
}

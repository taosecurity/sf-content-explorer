using System.Globalization;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>One record that a run lists.</summary>
/// <param name="Text">its FormKey and what else the tool says about it, safe to show</param>
public sealed record ToolRecord(FormKey Key, string Text);

/// <summary>What a run of a listed command gave back that the window can open, by the "returns" of the tool's list.</summary>
/// <param name="Records">null when the command returns no list of records with these options</param>
/// <param name="Note">why records or files are missing here, or null</param>
/// <param name="Plugins">the full path of each new plugin</param>
/// <param name="Reports">the full path of each HTML report</param>
public sealed record ToolResults(IReadOnlyList<ToolRecord>? Records, string? Note, IReadOnlyList<string> Plugins, IReadOnlyList<string> Reports)
{
    /// <summary>Call it after the run, with what the run was given: its places were new or empty, so what is there came from it.</summary>
    public static ToolResults Of(ToolCommand command, IReadOnlyList<Given> given, ToolRunResult ended)
    {
        var returns = Returned(command, given);
        try
        {
            // the ending is checked too: whatever the list calls it, a program is never opened as a report
            var reports = returns.Where(r => r.Kind == "html").SelectMany(r => Files(r, given)).Where(f => Ends(f, ".html", ".htm")).Distinct().ToList();
            if (ended.Exit.Result == "failed") return new(null, null, [], reports);
            var plugins = NewPlugins(returns, given).Distinct().ToList();
            var records = ListOf(returns.Find(r => r is { Kind: "json", Records: not null }), given, ended, out var note);
            return new(records, note, plugins, reports);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(null, $"What the tool wrote can't be read ({SafeText.OneLine(e.Message)}).", [], []);
        }
    }

    /// <summary>Whether a run that ended as failed wrote a plugin and still ends with an OK or INCOMPLETE result line: the
    /// plugin is there, but something was left out of it.</summary>
    public static bool Incomplete(ToolCommand command, IReadOnlyList<Given> given, string output)
    {
        var result = output.Split('\n').Select(l => l.TrimEnd('\r')).LastOrDefault(l => l.StartsWith("RESULT: ", StringComparison.Ordinal));
        if (result == null || !(result.StartsWith("RESULT: OK", StringComparison.Ordinal) || result.StartsWith("RESULT: INCOMPLETE", StringComparison.Ordinal))) return false;
        try { return NewPlugins(Returned(command, given), given).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>What the command returns with the options that the run was given.</summary>
    static List<ToolReturn> Returned(ToolCommand command, IReadOnlyList<Given> given)
    {
        var names = Given.All(given).Select(g => g.Of.Name).ToHashSet();
        return command.Returns.Where(r => r.With.All(names.Contains)).ToList();
    }

    static IEnumerable<string> NewPlugins(List<ToolReturn> returns, IReadOnlyList<Given> given) =>
        returns.Where(r => r.Kind == "plugin").SelectMany(r => Files(r, given)).Where(f => Ends(f, ".esm", ".esp", ".esl"));

    /// <summary>The plugin that a new one was made from: the only one that the command was given. Null when nobody can say.</summary>
    public static string? Original(ToolCommand command, IReadOnlyList<Given> given) =>
        given.Where(g => command.Arguments.Contains(g.Of) && g.Of.Accepts.Contains(ToolValueType.Plugin)).SelectMany(g => g.Values).ToList() is [var one]
            && Ends(one, ".esm", ".esp", ".esl") ? CommandLineOf.FullPath(one) : null;

    static bool Ends(string file, params string[] endings) => endings.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>The files of one return, in the place the run was given. Only names that are right in that folder are
    /// compared with the list's, so a name with a folder in it finds nothing. A link can lead elsewhere, so it is left out.</summary>
    static List<string> Files(ToolReturn from, IReadOnlyList<Given> given)
    {
        if (ToolOutput.Places(given).FirstOrDefault(p => p.Option.Name == from.Where).Place is not { } named) return [];
        var place = CommandLineOf.FullPath(named);
        IEnumerable<string> files = from.File == null ? File.Exists(place) ? [place] : []
            : Directory.Exists(place) ? Directory.EnumerateFiles(place).Where(f => FileSystemName.MatchesSimpleExpression(from.File, Path.GetFileName(f))) : [];
        return files.Where(f => new FileInfo(f).LinkTarget == null).Order(StringComparer.Ordinal).ToList();
    }

    static List<ToolRecord>? ListOf(ToolReturn? from, IReadOnlyList<Given> given, ToolRunResult ended, out string? note)
    {
        note = null;
        if (from == null) return null;
        var output = ended.Output;
        if (from.Where != "stdout")
        {
            if (Files(from, given) is not [var file, ..]) return null;
            if (new FileInfo(file).Length > ToolRun.MaxOutput)
            {
                note = $"{SafeText.OneLine(file)} is too big for its records to be listed here.";
                return null;
            }
            output = File.ReadAllText(file);
        }
        else if (ended.CutNote != null)
        {
            note = "Its records can't be listed, because the output was cut.";
            return null;
        }
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(output));
            using var json = JsonDocument.ParseValue(ref reader); // only the first value: a RESULT line can follow it
            var list = json.RootElement;
            foreach (var step in from.Records!.Split('.')) list = list.GetProperty(step);
            var (records, without) = (new List<ToolRecord>(), 0);
            foreach (var entry in list.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("formKey", out var text) && text.ValueKind == JsonValueKind.String && FormKey.TryFactory(text.GetString(), out var key))
                    records.Add(new(key, Shown(key, entry)));
                else without++;
            if (without > 0) note = string.Create(CultureInfo.InvariantCulture, $"{without:N0} of the entries have no FormKey, so they aren't listed.");
            return records;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            note = "Its records can't be listed, because the output isn't what the tool's list says.";
            return null;
        }
    }

    /// <summary>The FormKey and the entry's other short values, in the tool's own words and order.</summary>
    static string Shown(FormKey key, JsonElement entry)
    {
        const int longest = 300;
        var values = entry.EnumerateObject().Where(v => v.Name != "formKey" && v.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number).Select(v => $"{v.Name}: {v.Value}");
        var text = SafeText.OneLine($"{key}   {string.Join(", ", values)}".TrimEnd());
        return text.Length <= longest ? text : text[..longest] + "...";
    }
}

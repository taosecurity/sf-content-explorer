using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>What a tool answered when it was asked for its command list.</summary>
public enum ListState
{
    Read,
    /// <summary>It has none, or none that can be read.</summary>
    None,
    /// <summary>Its list has a higher format version than this app knows. Nothing in it is guessed.</summary>
    Newer,
}

/// <summary>What a command writes. Unknown counts as writing.</summary>
public enum ToolWrites { Nothing, File, Folder, Unknown }

/// <summary>The types of value of the format. A type this app doesn't know is read as Text.</summary>
public enum ToolValueType { Plugin, Archive, Folder, File, LoadOrder, Mo2Folder, DataFolder, Record, RecordType, Text, Integer, Number, Choice, Switch, Group }

/// <summary>An argument, an option or a part of a group. Every text but a choice's value and a default is safe to show.</summary>
public sealed record ToolValue
{
    /// <summary>With its dashes when it is an option.</summary>
    public required string Name { get; init; }
    public required IReadOnlyList<ToolValueType> Accepts { get; init; }
    public string Help { get; init; } = "";
    public bool Required { get; init; }
    public bool Repeatable { get; init; }
    public string? Default { get; init; }
    public string? ValueName { get; init; }
    /// <summary>One character: the value can hold several entries with this between them.</summary>
    public string? Separator { get; init; }
    /// <summary>The option names a file or folder that the tool writes. Also set for the option in writesTo.</summary>
    public bool Output { get; init; }
    public string? BelongsTo { get; init; }
    public IReadOnlyList<string> Needs { get; init; } = [];
    public IReadOnlyList<string> Excludes { get; init; } = [];
    public IReadOnlyList<string> RecordTypes { get; init; } = [];
    public IReadOnlyList<string> Extensions { get; init; } = [];
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public IReadOnlyList<(string Value, string? Help)> Choices { get; init; } = [];
    public IReadOnlyList<ToolValue> Parts { get; init; } = [];

    public bool IsSwitch => Accepts[0] == ToolValueType.Switch;
    public bool IsGroup => Accepts[0] == ToolValueType.Group;
}

/// <param name="Kind">text, json, tsv, html, markdown, plugin or files; a kind this app doesn't know is text</param>
/// <param name="Where">stdout, or the option that names the file or folder</param>
/// <param name="Records">for json: the path to an array whose entries have a formKey</param>
public sealed record ToolReturn(string Kind, string Where, IReadOnlyList<string> With, string? File, string? Records);

/// <param name="Result">ok, attention or failed; ToolRun also makes "incomplete"</param>
public sealed record ToolExitCode(int Code, string Result, string Meaning);

/// <summary>One command of a tool.</summary>
/// <param name="Name">its words with a space between them; empty for a tool without command words</param>
/// <param name="OneOf">groups of names: exactly one of each must be given</param>
/// <param name="WritesTo">the option that sets where it writes, or null</param>
/// <param name="Preview">the switch that makes a run a preview, with what the preview still writes, or null</param>
public sealed record ToolCommand(string Name, string Summary, string? Help, IReadOnlyList<ToolValue> Arguments, IReadOnlyList<ToolValue> Options,
    IReadOnlyList<IReadOnlyList<string>> OneOf, ToolWrites Writes, string? WritesTo, (string Option, ToolWrites Writes)? Preview,
    IReadOnlyList<ToolReturn> Returns, IReadOnlyList<ToolExitCode> ExitCodes);

/// <summary>The answer to "tool commands --json", in the PMT command list format
/// (https://taosecurity.github.io/starfield-pmt-guide/appendix/command-list.html, the only home of its rules).</summary>
/// <param name="Why">why there is no list to use, or null</param>
/// <param name="LeftOut">one line for the log about each command that can't be used</param>
public sealed partial record CommandList(ListState State, string? Why, string Tool, string ToolVersion, IReadOnlyList<ToolCommand> Commands, IReadOnlyList<string> LeftOut)
{
    public const int Version = 1;
    /// <summary>The most characters of an answer that are read.</summary>
    public const int MaxOutput = 4_000_000;
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    /// <summary>Runs the tool to get its list. Call it only for a tool the user just picked. Throws SessionException when
    /// the tool can't be started, and OperationCanceledException when cancel is asked for.</summary>
    /// <param name="longest">for tests, a shorter wait</param>
    public static CommandList Ask(string program, CancellationToken cancel = default, TimeSpan? longest = null)
    {
        var limit = longest ?? Longest;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stop.CancelAfter(limit);
        ProgramResult answer;
        try { answer = ProgramRunner.Run(program, ["commands", "--json"], null, stop.Token, keepOutput: true, maxOutput: MaxOutput); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return No(string.Create(CultureInfo.InvariantCulture, $"it didn't finish its answer in {limit.TotalSeconds:0} seconds, so it was stopped"));
        }
        return answer.Cut
            ? No(string.Create(CultureInfo.InvariantCulture, $"its answer is longer than {MaxOutput:N0} characters"))
            : Read(answer.ExitCode, answer.Output!);
    }

    static CommandList No(string why, IReadOnlyList<string>? leftOut = null) =>
        new(ListState.None, $"This tool has no command list that can be read: {why}.", "", "", [], leftOut ?? []);

    /// <summary>Reads an answer.</summary>
    public static CommandList Read(int exitCode, string output)
    {
        if (exitCode != 0) return No(string.Create(CultureInfo.InvariantCulture, $"it ended with exit code {exitCode}"));
        try
        {
            using var json = JsonDocument.Parse(output);
            var top = json.RootElement;
            if (top.ValueKind != JsonValueKind.Object || !top.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != "pmt-command-list")
                return No("its answer is something else");
            if (!top.TryGetProperty("formatVersion", out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out var version) || version < 1)
                return No("its list doesn't say which version of the format it has");
            if (version > Version)
                return new(ListState.Newer, string.Create(CultureInfo.InvariantCulture,
                    $"This tool is newer than this app can read: its command list has format version {version}, and this app reads version {Version}."), "", "", [], []);

            var (commands, leftOut, names) = (new List<ToolCommand>(), new List<string>(), new HashSet<string>());
            var (tool, toolVersion) = (Line(top, "tool"), Line(top, "toolVersion"));
            foreach (var (at, entry) in Items(top, "commands").Index())
            {
                var shown = string.Create(CultureInfo.InvariantCulture, $"command {at + 1}");
                try
                {
                    var name = Text(entry, "name");
                    shown = $"the command \"{SafeText.OneLine(name)}\"";
                    if (!CommandName().IsMatch(name)) throw new FormatException("its name has something other than letters, digits and dashes");
                    var command = Command(name, entry);
                    if (!names.Add(name)) throw new FormatException("the list has two with this name");
                    commands.Add(command);
                }
                catch (Exception e) when (e is FormatException or InvalidOperationException) // the second: a text that isn't valid Unicode
                {
                    leftOut.Add($"{tool} {toolVersion}: {shown} is left out, because {SafeText.OneLine(e.Message)}");
                }
            }
            return commands.Count == 0 ? No("none of its commands can be used", leftOut) : new(ListState.Read, null, tool, toolVersion, commands, leftOut);
        }
        catch (JsonException) { return No("its answer isn't JSON"); }
        catch (Exception e) when (e is FormatException or InvalidOperationException) { return No(SafeText.OneLine(e.Message)); }
    }

    static ToolCommand Command(string name, JsonElement from)
    {
        var arguments = Items(from, "arguments").Select(a => Value(a, Word())).ToList();
        var options = Items(from, "options").Select(o => Value(o, OptionName(), option: true)).ToList();
        var writesTo = OptionalText(from, "writesTo");
        (string Option, ToolWrites Writes)? preview = from.TryGetProperty("preview", out var p) ? (Text(p, "option"), Writes(p)) : null;
        var oneOf = Items(from, "oneOf").Select(Strings).ToList();
        var returns = Items(from, "returns").Select(r => new ToolReturn(
            Text(r, "kind") is "json" or "tsv" or "html" or "markdown" or "plugin" or "files" ? Text(r, "kind") : "text",
            Text(r, "where"), Strings(r, "with"), OptionalText(r, "file"), OptionalText(r, "records"))).ToList();

        // a name that leads nowhere means that a rule of the command, or its place, isn't known
        var known = new HashSet<string>();
        foreach (var value in arguments.Concat(options))
            if (!known.Add(value.Name)) throw new FormatException($"two of its values are named {value.Name}");
        var optionNames = options.Select(o => o.Name).ToHashSet();
        string?[] mustBeOptions = [writesTo, preview?.Option, .. options.Select(o => o.BelongsTo), .. returns.Select(r => r.Where).Where(w => w != "stdout")];
        var lost = mustBeOptions.OfType<string>().Where(n => !optionNames.Contains(n))
            .Concat(arguments.Concat(options).SelectMany(v => v.Needs.Concat(v.Excludes)).Concat(oneOf.SelectMany(g => g)).Concat(returns.SelectMany(r => r.With)).Where(n => !known.Contains(n)))
            .FirstOrDefault();
        if (lost != null) throw new FormatException($"it refers to {lost}, which it doesn't have");

        // a preview that isn't passed on would be a real run
        if (preview is var (dry, _) && options.Find(o => o.Name == dry) is not { IsSwitch: true, BelongsTo: null }) throw new FormatException($"its preview {dry} isn't a switch of the command itself");
        options = options.Select(o => o.Name == writesTo ? o with { Output = true } : o).ToList();
        if (options.Find(o => o.Output && (o.IsSwitch || o.IsGroup)) is { } odd) throw new FormatException($"{odd.Name} should name one place to write to");
        return new(name, Line(from, "summary"), OptionalLine(from, "help"), arguments, options, oneOf, Writes(from), writesTo, preview, returns,
            Items(from, "exitCodes").Select(c => new ToolExitCode(
                c.ValueKind == JsonValueKind.Object && c.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var n) ? n : throw new FormatException("one of its exit codes isn't a number"),
                Text(c, "result") is "ok" or "attention" ? Text(c, "result") : "failed", Line(c, "meaning"))).ToList());
    }

    static ToolWrites Writes(JsonElement from) => (from.TryGetProperty("writes", out var writes) && writes.ValueKind == JsonValueKind.String ? writes.GetString() : null) switch
    {
        "nothing" => ToolWrites.Nothing,
        "file" => ToolWrites.File,
        "folder" => ToolWrites.Folder,
        _ => ToolWrites.Unknown,
    };

    static ToolValue Value(JsonElement from, Regex allowed, bool option = false)
    {
        var name = Text(from, "name");
        if (!allowed.IsMatch(name)) throw new FormatException($"the name \"{name}\" in it has something other than letters, digits and dashes");
        var accepts = Strings(from, "accepts").Select(Type).Distinct().ToList();
        if (accepts.Count == 0) throw new FormatException($"it doesn't say what {name} accepts");
        var alone = accepts.Contains(ToolValueType.Switch) || accepts.Contains(ToolValueType.Group);
        if (alone && (!option || accepts.Count > 1)) throw new FormatException($"{name} accepts types that don't go together");
        if (!option && Flag(from, "output")) throw new FormatException($"{name} is marked as a place to write to, and only an option can be one");
        var value = new ToolValue
        {
            Name = name, Accepts = accepts, Help = Line(from, "help"), Required = Flag(from, "required"), Repeatable = Flag(from, "repeatable"),
            Default = Passed(OptionalText(from, "default"), name), ValueName = OptionalLine(from, "valueName"), Separator = Passed(OptionalText(from, "separator"), name),
            Output = option && Flag(from, "output"), BelongsTo = option ? OptionalText(from, "belongsTo") : null,
            Needs = Strings(from, "needs"), Excludes = Strings(from, "excludes"),
            RecordTypes = Strings(from, "recordTypes").Select(t => SafeText.OneLine(t)).ToList(), Extensions = Strings(from, "extensions").Select(t => SafeText.OneLine(t)).ToList(),
            Minimum = Number(from, "minimum"), Maximum = Number(from, "maximum"),
            Choices = Items(from, "choices").Select(c => (Passed(Text(c, "value"), name)!, OptionalLine(c, "help"))).ToList(),
            Parts = accepts[0] == ToolValueType.Group ? Items(from, "parts").Select(part => Value(part, Word())).ToList() : [],
        };
        if (value.IsGroup && value.Parts.Count == 0) throw new FormatException($"it doesn't say which values {name} takes");
        if (accepts.Contains(ToolValueType.Choice) && value.Choices.Count == 0) throw new FormatException($"it doesn't say which choices {name} has");
        if (value.Separator is { Length: not 1 }) throw new FormatException($"the separator of {name} isn't one character");
        return value;
    }

    static ToolValueType Type(string name) => name switch
    {
        "plugin" => ToolValueType.Plugin,
        "archive" => ToolValueType.Archive,
        "folder" => ToolValueType.Folder,
        "file" => ToolValueType.File,
        "load-order" => ToolValueType.LoadOrder,
        "mo2-folder" => ToolValueType.Mo2Folder,
        "data-folder" => ToolValueType.DataFolder,
        "record" => ToolValueType.Record,
        "record-type" => ToolValueType.RecordType,
        "integer" => ToolValueType.Integer,
        "number" => ToolValueType.Number,
        "choice" => ToolValueType.Choice,
        "switch" => ToolValueType.Switch,
        "group" => ToolValueType.Group,
        _ => ToolValueType.Text,
    };

    /// <summary>A text that goes to the tool as it is, so it can't be shown with codes in it.</summary>
    static string? Passed(string? text, string name) =>
        text == SafeText.OneLine(text) ? text : throw new FormatException($"a value of {name} has a line break or a hidden character");

    static IEnumerable<JsonElement> Items(JsonElement from, string name)
    {
        if (from.ValueKind != JsonValueKind.Object) throw new FormatException($"the entry that should hold {name} isn't an object");
        if (!from.TryGetProperty(name, out var list)) return [];
        return list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : throw new FormatException($"{name} isn't a list");
    }

    static IReadOnlyList<string> Strings(JsonElement from, string name) => Items(from, name).Select(e => Str(e, name)).ToList();
    static IReadOnlyList<string> Strings(JsonElement list) =>
        list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(e => Str(e, "oneOf")).ToList() : throw new FormatException("oneOf isn't a list of lists");

    static string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new FormatException($"{name} isn't text");
    static string? OptionalText(JsonElement from, string name) => from.ValueKind != JsonValueKind.Object ? throw new FormatException($"the entry that should hold {name} isn't an object")
        : from.TryGetProperty(name, out var e) ? Str(e, name) : null;
    static string Text(JsonElement from, string name) => OptionalText(from, name) ?? throw new FormatException($"{name} is missing");
    static string? OptionalLine(JsonElement from, string name) => SafeText.OneLine(OptionalText(from, name));
    static string Line(JsonElement from, string name) => SafeText.OneLine(Text(from, name));

    static bool Flag(JsonElement from, string name) => from.TryGetProperty(name, out var e)
        && (e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : throw new FormatException($"{name} isn't true or false"));

    static double? Number(JsonElement from, string name) => !from.TryGetProperty(name, out var e) ? null
        : e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var number) ? number : throw new FormatException($"{name} isn't a number");

    [GeneratedRegex(@"\A([A-Za-z0-9][A-Za-z0-9-]*( [A-Za-z0-9][A-Za-z0-9-]*)*)?\z")] private static partial Regex CommandName();
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9-]*\z")] private static partial Regex Word();
    [GeneratedRegex(@"\A--?[A-Za-z0-9][A-Za-z0-9-]*\z")] private static partial Regex OptionName();
}

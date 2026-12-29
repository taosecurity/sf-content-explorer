using System.Globalization;
using System.Text;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>One value that was filled in for a command: an argument, or one use of an option.</summary>
/// <param name="Values">none for a switch, one for each part of a group, one or more for an argument that can be
/// repeated, and one for anything else</param>
/// <param name="With">the options that belong to this use of the option</param>
public sealed record Given(ToolValue Of, IReadOnlyList<string> Values, IReadOnlyList<Given>? With = null)
{
    internal static IEnumerable<Given> All(IEnumerable<Given> given) => given.SelectMany(g => All(g.With ?? []).Prepend(g));
}

/// <summary>Makes a tool's command line from what was filled in, as a list for ProgramRunner and as one line to copy.</summary>
public static class CommandLineOf
{
    /// <summary>The arguments: the words of the command's name, its arguments, then its options in the list's order. Null
    /// with the problem when something is missing or doesn't fit. The tool still checks what it gets.</summary>
    public static IReadOnlyList<string>? Args(ToolCommand command, IReadOnlyList<Given> given, out string? problem)
    {
        problem = Problem(command, given);
        if (problem != null) return null;
        List<string> args = [.. command.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        foreach (var argument in command.Arguments)
            foreach (var use in given.Where(g => g.Of.Name == argument.Name)) args.AddRange(use.Values.Select(v => Final(argument, v)));
        AddOptions(null, given);
        return args;

        void AddOptions(string? owner, IReadOnlyList<Given> level)
        {
            foreach (var option in command.Options.Where(o => o.BelongsTo == owner))
                foreach (var use in level.Where(g => g.Of.Name == option.Name))
                {
                    args.Add(option.Name);
                    args.AddRange(use.Values.Select((v, at) => Final(option.IsGroup ? option.Parts[at] : option, v)));
                    AddOptions(option.Name, use.With ?? []);
                }
        }
    }

    static string? Problem(ToolCommand command, IReadOnlyList<Given> given)
    {
        var names = Given.All(given).Select(g => g.Of.Name).ToHashSet();
        if (Level(command.Arguments.Concat(command.Options.Where(o => o.BelongsTo == null)), given, "") is { } wrong) return wrong;
        if (command.Arguments.SkipWhile(a => names.Contains(a.Name)).ToList() is [var first, .. var later] && later.Find(a => names.Contains(a.Name)) is { } after)
            return $"{after.Name} can't be given without {first.Name}, because the tool tells them apart by their order.";
        foreach (var group in command.OneOf)
            if (group.Count(names.Contains) != 1) return $"Give exactly one of these: {string.Join(", ", group)}.";
        foreach (var one in Given.All(given).Select(g => g.Of))
        {
            if (one.Needs.Count > 0 && !one.Needs.Any(names.Contains)) return $"{one.Name} also needs {string.Join(" or ", one.Needs)}.";
            if (one.Excludes.FirstOrDefault(names.Contains) is { } other) return $"{one.Name} can't be given together with {other}.";
        }
        return null;

        string? Level(IEnumerable<ToolValue> values, IReadOnlyList<Given> level, string where)
        {
            foreach (var value in values)
            {
                var uses = level.Where(g => g.Of.Name == value.Name).ToList();
                if (value.Required && uses.Count == 0) return $"{value.Name} is needed{where}." + (value is { BelongsTo: not null, Accepts: [ToolValueType.Text] } ? $" If the tool's help allows an empty text, {ByHand}." : "");
                var argument = command.Arguments.Contains(value);
                if (!value.Repeatable && (uses.Count > 1 || argument && uses.Any(u => u.Values.Count > 1))) return $"{value.Name} can be given only once{where}.";
                foreach (var use in uses)
                {
                    var wanted = value.IsSwitch ? 0 : value.IsGroup ? value.Parts.Count : 1;
                    if (argument ? use.Values.Count == 0 : use.Values.Count != wanted) return $"{value.Name} doesn't have all its values.";
                    foreach (var (at, text) in use.Values.Index())
                        if (ValueProblem(value.IsGroup ? value.Parts[at] : value, text) is { } bad) return value.IsGroup ? $"{value.Name}: {bad}" : bad;
                    if (Level(command.Options.Where(o => !argument && o.BelongsTo == value.Name), use.With ?? [], $" with each {value.Name}") is { } deeper) return deeper;
                }
            }
            return null;
        }
    }

    public static bool IsPath(ToolValueType type) => type is ToolValueType.Plugin or ToolValueType.Archive or ToolValueType.Folder or ToolValueType.File
        or ToolValueType.LoadOrder or ToolValueType.Mo2Folder or ToolValueType.DataFolder;

    static string[] Entries(ToolValue of, string value) => of.Separator == null ? [value] : value.Split(of.Separator);

    static string? ValueProblem(ToolValue of, string value)
    {
        if (value.Length == 0) return $"{of.Name} has no value.";
        foreach (var entry in Entries(of, value))
        {
            var problems = of.Accepts.Select(type => TypeProblem(of, type, entry)).ToList();
            if (of.Output) problems = [PathProblem(entry)]; // whatever its type is called
            if (!problems.Contains(null)) return $"{of.Name}: {SafeText.OneLine(entry)} {problems[0]}.";
        }
        // -5 is a number, but no tool has it as an option
        var number = of.Accepts.Any(t => t is ToolValueType.Integer or ToolValueType.Number && TypeProblem(of, t, value) == null);
        return value[0] == '-' && !number ? $"{of.Name}: {SafeText.OneLine(value)} starts with a dash, so the tool could take it for an option. If its help allows that, {ByHand}." : null;
    }

    const string ByHand = "type the command under \"Run with arguments\"";

    /// <summary>A limit as people write it: 0.000001, not 1E-06.</summary>
    public static string Plain(double limit) => limit.ToString("0.###############", CultureInfo.InvariantCulture);

    static string? PathProblem(string text) => Path.IsPathFullyQualified(text) ? null : "isn't a full path";

    static string? TypeProblem(ToolValue of, ToolValueType type, string text)
    {
        if (IsPath(type)) return PathProblem(text);
        switch (type)
        {
            case ToolValueType.Choice:
                return of.Choices.Any(c => c.Value == text) ? null : $"isn't one of {string.Join(", ", of.Choices.Select(c => c.Value))}";
            case ToolValueType.Integer when !long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _):
                return "isn't a whole number";
            case ToolValueType.Integer or ToolValueType.Number:
                const NumberStyles plain = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
                if (!double.TryParse(text, plain, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return "isn't a number (use a point for decimals)";
                if (number < of.Minimum) return $"is less than {Plain(of.Minimum.Value)}";
                return number > of.Maximum ? $"is more than {Plain(of.Maximum.Value)}" : null;
            default:
                return null;
        }
    }

    /// <summary>The value as the tool gets it. A path is written the same way from every folder.</summary>
    static string Final(ToolValue of, string value) => !of.Output && !of.Accepts.Any(IsPath) ? value
        : string.Join(of.Separator, Entries(of, value).Select(e => Path.IsPathFullyQualified(e) ? FullPath(e) : e));

    /// <summary>A full path, written its shortest way.</summary>
    public static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>The same run as one line, to paste into PowerShell on Windows or into a shell elsewhere. Null with the
    /// problem when a value can't be written that way. The run itself never uses this text.</summary>
    public static string? Copied(string program, IReadOnlyList<string> args, out string? problem) =>
        OperatingSystem.IsWindows() ? ForPowerShell(program, args, out problem) : ForShell(program, args, out problem);

    internal static string? ForPowerShell(string program, IReadOnlyList<string> args, out string? problem)
    {
        problem = Uncopied(args) ?? args.Select(a =>
            // Windows PowerShell 5.1 passes these on changed, or not at all
            a.Length == 0 ? "An empty value can't be copied, because Windows PowerShell leaves it out"
            : a.Contains('"') ? $"{SafeText.OneLine(a)} has a double quote in it, which Windows PowerShell passes on wrongly"
            : a.EndsWith('\\') && a.Any(char.IsWhiteSpace) ? $"{SafeText.OneLine(a)} has a space in it and ends with a backslash, which Windows PowerShell passes on wrongly" : null).FirstOrDefault(p => p != null);
        if (problem != null) return null;
        var line = new StringBuilder("&");
        foreach (var arg in args.Prepend(program))
        {
            line.Append(" '");
            foreach (var c in arg) line.Append(c, c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B' ? 2 : 1); // each of these ends a text in single quotes
            line.Append('\'');
        }
        return line.ToString();
    }

    internal static string? ForShell(string program, IReadOnlyList<string> args, out string? problem)
    {
        problem = Uncopied(args);
        return problem != null ? null : string.Join(' ', args.Prepend(program).Select(a => $"'{a.Replace("'", @"'\''")}'"));
    }

    static string? Uncopied(IReadOnlyList<string> args) => args.FirstOrDefault(a => a != SafeText.OneLine(a)) is { } bad
        ? $"{SafeText.OneLine(bad)} has a line break or a hidden character in it" : null;
}

using System.Globalization;
using System.Text;
using ContentExplorer.Core.Logging;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>How a run of a tool ended.</summary>
/// <param name="Exit">the exit code with what it means</param>
/// <param name="Output">its standard output as it was printed, not safe to show</param>
/// <param name="CutNote">said when Output is only the start, or null</param>
public sealed record ToolRunResult(ToolExitCode Exit, string Output, string? CutNote);

/// <summary>Runs a tool from the Tools menu. Its output goes to the caller line by line, and to the log. Both kinds of run
/// throw SessionException when the tool isn't started, and OperationCanceledException after a cancel has stopped it with
/// every program it started.</summary>
public static class ToolRun
{
    /// <summary>The most characters of standard output that a result keeps.</summary>
    public const int MaxOutput = 20_000_000;

    /// <summary>Runs one command of the tool's list.</summary>
    /// <param name="session">the open load order or plugins, or null; their folders are no place to write to</param>
    /// <param name="mod">the open mod, or null; its folder is no such place either</param>
    /// <param name="line">told each line it prints, safe to show, from other threads</param>
    public static ToolRunResult Run(string program, ToolCommand command, IReadOnlyList<Given> given, ContentSession? session, ModContents? mod, Logger log,
        Action<string>? line = null, CancellationToken cancel = default)
    {
        var args = CommandLineOf.Args(command, given, out var problem);
        // asked again here, because a folder may have changed since the user said yes
        if ((problem ?? ToolOutput.Problem(command, given, session, mod)) is { } bad) throw new SessionException(bad);
        // a run that wrote its plugin and left some records out ends as failed by the list (sf-mod-check patch, exit code 2)
        return Run(program, args!, given, (code, output) => Meaning(command, code) is { Result: "failed" } exit && ToolResults.Incomplete(command, given, output)
            ? exit with { Result = "incomplete" } : Meaning(command, code), log, line, cancel);
    }

    /// <summary>Runs the tool with arguments that the user typed (see Split). Nobody can say what such a run writes, or
    /// where, so ask first, every time. The tool runs in its own folder: a path that isn't a full path starts there.</summary>
    public static ToolRunResult RunTyped(string program, IReadOnlyList<string> args, Logger log, Action<string>? line = null, CancellationToken cancel = default) =>
        Run(program, args, [], (code, _) => code == 0
            ? new(code, "ok", "The tool reports no problem.")
            : new(code, "failed", "The tool failed, or it found something. Its own help says what this exit code means."), log, line, cancel);

    /// <summary>What an exit code of this command means. One that isn't in the list counts as failed.</summary>
    public static ToolExitCode Meaning(ToolCommand command, int code) =>
        command.ExitCodes.FirstOrDefault(e => e.Code == code) ?? new(code, "failed", "The tool's list doesn't name this exit code, so the run counts as failed.");

    /// <summary>Splits typed text into arguments: at spaces, tabs and line breaks, but not between two double quotes. The
    /// quotes themselves are left out, and nothing else has a special meaning. Null with the problem when a quote has no
    /// second one.</summary>
    public static IReadOnlyList<string>? Split(string typed, out string? problem)
    {
        var args = new List<string>();
        var (arg, quoted) = ((StringBuilder?)null, false);
        foreach (var c in typed)
        {
            if (c == '"') (quoted, arg) = (!quoted, arg ?? new());
            else if (quoted || c is not (' ' or '\t' or '\r' or '\n')) (arg ??= new()).Append(c);
            else if (arg != null)
            {
                args.Add(arg.ToString());
                arg = null;
            }
        }
        if (arg != null) args.Add(arg.ToString());
        problem = quoted ? "A double quote has no second one. Put one at the start and one at the end of a value with spaces." : null;
        return quoted ? null : args;
    }

    /// <summary>What to tell the user after a run was stopped or failed: which of its output places hold something. Null when
    /// none does. Every place was new or empty before the run, so what is there came from it.</summary>
    public static string? Left(IReadOnlyList<Given> given)
    {
        var left = ToolOutput.Places(given).Select(p => File.Exists(p.Place)
            ? $"The tool wrote {SafeText.OneLine(p.Place)}, and it may not be finished: check it or delete it."
            : OutputFolder.Left(p.Place) == null ? null : $"The tool wrote into {SafeText.OneLine(p.Place)}, and it may not be finished: check it or delete it.").OfType<string>().ToList();
        return left.Count == 0 ? null : string.Join(" ", left);
    }

    static ToolRunResult Run(string program, IReadOnlyList<string> args, IReadOnlyList<Given> given, Func<int, string, ToolExitCode> meaning, Logger log, Action<string>? line, CancellationToken cancel)
    {
        var name = Path.GetFileNameWithoutExtension(program);
        log.Info($"Running {program} {string.Join(' ', args.Select(a => $"\"{a}\""))}");
        ProgramResult ended;
        try
        {
            ended = ProgramRunner.Run(program, args, text =>
            {
                if (!string.IsNullOrWhiteSpace(text)) log.Info($"{name}: {text}");
                line?.Invoke(text);
            }, cancel, keepOutput: true, maxOutput: MaxOutput, lineToo: true);
        }
        catch (OperationCanceledException)
        {
            log.Warning($"{name} was stopped. {Left(given)}".TrimEnd()); // here, because the window may be closed by now
            throw;
        }
        var exit = meaning(ended.ExitCode, ended.Output!);
        var said = string.Create(CultureInfo.InvariantCulture, $"{name} ended with exit code {exit.Code} ({exit.Result}): {exit.Meaning}");
        if (exit.Result == "failed") log.Warning($"{said} {Left(given)}".TrimEnd());
        else if (exit.Result == "incomplete") log.Warning(said);
        else log.Info(said);
        var cut = ended.Cut ? string.Create(CultureInfo.InvariantCulture, $"The output is longer than {MaxOutput:N0} characters, so only its start was kept.") : null;
        if (cut != null) log.Warning($"{name}: {cut}");
        return new(exit, ended.Output!, cut);
    }
}

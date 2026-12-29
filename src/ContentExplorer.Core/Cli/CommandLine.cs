using System.Globalization;
using System.Text;

namespace ContentExplorer.Core.Cli;

// This file and ProductInfo.cs are also compiled into the terminal helper (ContentExplorer.Launcher), so they use
// nothing else from Core.

public enum Command
{
    /// <summary>No command: open the window.</summary>
    Gui,
    /// <summary>Print where the settings and the log are, then exit.</summary>
    Paths,
    /// <summary>Write records as text, JSON or CSV, then exit.</summary>
    Export,
    Help,
    Version,
}

/// <summary>Process exit codes.</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    /// <summary>The program stopped with an error, or the user stopped it.</summary>
    public const int Failed = 1;
    /// <summary>The arguments can't be used, or what they name can't be opened.</summary>
    public const int BadArguments = 2;
    /// <summary>An export's query matches no record.</summary>
    public const int NothingFound = 3;
    /// <summary>An export was written, but not every record is in it in full.</summary>
    public const int Incomplete = 4;
    /// <summary>The terminal helper couldn't find or start the program, or on Linux a system library is missing.</summary>
    public const int StartFailed = 5;
}

public sealed record CliOptions
{
    public Command Command { get; init; } = Command.Gui;
    public bool Verbose { get; init; }
    public string? LogFile { get; init; }

    /// <summary>What to export: a FormKey or a filter.</summary>
    public string? Query { get; init; }
    public bool Json { get; init; }
    public bool Csv { get; init; }
    /// <summary>The file an export goes to, or null for the terminal.</summary>
    public string? OutFile { get; init; }

    // What is opened (none given: the game's own Plugins.txt). Core checks the paths and the combinations.
    public string? DataDir { get; init; }
    public string? PluginsTxt { get; init; }
    public string? Mo2 { get; init; }
    public string? Mo2Profile { get; init; }
    public IReadOnlyList<string> Plugins { get; init; } = [];
    public IReadOnlyList<string> MastersDirs { get; init; } = [];

    /// <summary>The same with a full path for each thing that is opened.</summary>
    public CliOptions WithFullPaths()
    {
        static string? Full(string? path) => path == null ? null : Path.GetFullPath(path);
        return this with
        {
            DataDir = Full(DataDir), PluginsTxt = Full(PluginsTxt), Mo2 = Full(Mo2),
            Plugins = [.. Plugins.Select(Path.GetFullPath)], MastersDirs = [.. MastersDirs.Select(Path.GetFullPath)],
        };
    }
}

public sealed record ParseResult(CliOptions? Options, string? Error)
{
    public bool Ok => Error == null;

    /// <summary>True when this run prints to the terminal: an error, --verbose, or any command but opening the window.
    /// The windowed program borrows the terminal then, and the terminal helper waits for it.</summary>
    public bool UsesTerminal => !Ok || Options!.Verbose || Options.Command != Command.Gui;
}

/// <summary>How a line of the log starts, and which files --log can't name. It is here, and not in Logger, so the terminal
/// helper knows about a refusal too and waits for its text.</summary>
public static class LogFormat
{
    public const string Time = "yyyy-MM-dd HH:mm:ss.fff";
    /// <summary>One for each LogLevel, in its order and all of one length.</summary>
    public static IReadOnlyList<string> Labels { get; } = ["DEBUG", "INFO ", "WARN ", "ERROR"];

    /// <summary>Why the log can't go to this file, or null. A log is added to, so an existing file must be one that
    /// this app started; and nothing is written into the game's Data folder.</summary>
    public static string? Problem(string file)
    {
        try
        {
            var full = Path.GetFullPath(file);
            if (GameFolder(full) is { } folder)
                return $"--log {file} is in {folder}, which holds Starfield.esm as the game's Data folder does, and no log is written there. Give a file in another folder.";
            if (!File.Exists(full)) return null;
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = new byte[Time.Length + Labels[0].Length + 2];
            var text = Encoding.Latin1.GetString(start, 0, stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false));
            return text.Length == 0 || IsLine(text) ? null
                : $"--log {file} exists and isn't a log of this app, so it is left alone. Give a new file name.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"--log {file} can't be used ({e.Message}). Give another file name.";
        }
    }

    /// <summary>The folder above this path that holds Starfield.esm, as the game's Data folder does, or null.</summary>
    internal static string? GameFolder(string full)
    {
        for (var folder = Path.GetDirectoryName(full); folder != null; folder = Path.GetDirectoryName(folder))
            if (File.Exists(Path.Combine(folder, "Starfield.esm"))) return folder;
        return null;
    }

    private static bool IsLine(string text) => text.Length == Time.Length + Labels[0].Length + 2
        && DateTime.TryParseExact(text[..Time.Length], Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
        && Labels.Any(l => text.EndsWith($" {l} ", StringComparison.Ordinal));
}

/// <summary>A small parser. Accepts --opt value and --opt=value.</summary>
public static class CommandLine
{
    public static ParseResult Parse(IReadOnlyList<string> args)
    {
        var o = new CliOptions();
        var seen = new HashSet<string>();
        for (int i = 0; i < args.Count; i++)
        {
            string name = args[i];
            string? inline = null;
            if (o is { Command: Command.Export, Query: null } && !name.StartsWith('-')) // any text, also one that is a command's name
            {
                o = o with { Query = name };
                continue;
            }
            int eq = name.IndexOf('=');
            if (name.StartsWith("--") && eq > 2) (name, inline) = (name[..eq], name[(eq + 1)..]);

            if (inline != null && name is ("--help" or "--version" or "--json" or "--csv" or "--verbose")) return Fail($"{name} takes no value. Leave out '={inline}'.");
            switch (name)
            {
                case "-h" or "--help" or "help": o = o with { Command = Command.Help }; break;
                case "--version" or "version": o = o with { Command = Command.Version }; break;
                case "paths": o = o with { Command = Command.Paths }; break;
                case "export" when o.Command == Command.Gui: o = o with { Command = Command.Export }; break;
                case "--json": o = o with { Json = true }; break;
                case "--csv": o = o with { Csv = true }; break;
                case "-v" or "--verbose": o = o with { Verbose = true }; break;
                case "--log":
                {
                    string? file = inline ?? (i + 1 < args.Count ? args[++i] : null);
                    // A log is added to, so it must never be able to name a plugin or an archive.
                    if (file == null || !file.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                        return Fail($"--log needs a file name that ends in .log, as in --log explorer.log (got '{file}').");
                    if (LogFormat.Problem(file) is { } problem) return Fail(problem);
                    o = o with { LogFile = file };
                    break;
                }
                case "--data" or "--plugins" or "--mo2" or "--profile" or "--plugin" or "--masters-dir" or "--out":
                {
                    // a following option is not a value, so a forgotten value can't swallow it
                    string? value = inline ?? (i + 1 < args.Count && !args[i + 1].StartsWith("--") ? args[++i] : null);
                    if (string.IsNullOrWhiteSpace(value)) return Fail($"{name} needs a value, as in {name} \"...\".");
                    if (name is not ("--plugin" or "--masters-dir") && !seen.Add(name)) return Fail($"{name} was given twice; give it once.");
                    o = name switch
                    {
                        "--data" => o with { DataDir = value },
                        "--plugins" => o with { PluginsTxt = value },
                        "--mo2" => o with { Mo2 = value },
                        "--profile" => o with { Mo2Profile = value },
                        "--out" => o with { OutFile = value },
                        "--plugin" => o with { Plugins = [.. o.Plugins, value] },
                        _ => o with { MastersDirs = [.. o.MastersDirs, value] },
                    };
                    break;
                }
                default:
                    return Fail($"Unknown option or argument '{args[i]}'.");
            }
        }
        if (o.Command == Command.Export)
        {
            if (string.IsNullOrWhiteSpace(o.Query)) return Fail("export needs to know which records, as in export \"Bej*\" or export 01295A:Starfield.esm.");
            if (o.Json && o.Csv) return Fail("--json and --csv can't go together; give one of them.");
        }
        else if (o.Command is Command.Gui or Command.Paths && (o.Json || o.Csv || o.OutFile != null))
            return Fail("--json, --csv and --out go with export, as in export \"Bej*\" --json --out records.json.");
        return new ParseResult(o, null);
    }

    private static ParseResult Fail(string message) => new(null, message);

    public const string HelpText = $"""
        {ProductInfo.Name}: browse Starfield plugins and mods. Read-only: it never changes a plugin.

        In the window you can also export a mod's own files (textures from its archives as .dds) and run your other
        tools from the Tools menu, which asks before a tool's command that can write files. No command here does these.

        Usage:
          {ProductInfo.Command}                  open the window on your load order (the game's Plugins.txt)
          {ProductInfo.Command} export QUERY     write records as text, JSON or CSV
          {ProductInfo.Command} paths            show where the settings, the log and the cache are
          {ProductInfo.Command} --version | --help

        Export (QUERY is a FormKey, 01295A:Starfield.esm, or a filter as in the window: "Bej* type:QUST"):
          --json              JSON; without it and --csv, text
          --csv               one line per record: FormID, EditorID, name, type, winning plugin
          --out FILE          write to FILE (it is replaced when the export is complete); without it, to the terminal
        The result line and any problems go to the terminal's error output, so they never mix with the records.
        In a CSV file, a cell that starts with =, +, - or @ gets an apostrophe in front, so a spreadsheet doesn't run it
        as a formula, and a line break shows as \r\n or \n. A load order's FormIDs are written 0x..., so a spreadsheet keeps
        them; with --plugin they are written as number:plugin.

        What the window or the export opens (give at most one of --plugins, --mo2 or --plugin):
          --plugins FILE      the load order in this Plugins.txt
          --mo2 DIR           a Mod Organizer 2 instance folder (the one with ModOrganizer.ini)
          --profile NAME      the MO2 profile (with --mo2; default: the selected one)
          --plugin FILE       this plugin and its masters; repeat it for more plugins
          --masters-dir DIR   one more folder to look for masters in (with --plugin; repeatable)
          --data DIR          the game's Data folder (default: MO2's, or Steam's usual folder on Windows)

        Logging and troubleshooting:
          Each start of the window and each export writes every step to a new log file, named for the date and time.
          'paths' shows the folder.
          -v, --verbose       also print the log to the terminal
          --log FILE.log      write the log to FILE.log instead: a new file, or an earlier log of this
                              program, which is added to
        No log is cut or deleted, so delete the ones you don't need.

        Exit codes:
          0  ok
          1  stopped with an error (an unexpected one is in the log), or by you
          2  bad arguments, or an export's plugins can't be opened
          3  export: no record matches
          4  export: INCOMPLETE, written, but some records aren't in it in full (they are listed)
          5  the terminal helper couldn't find or start the program, or on Linux a system library is missing
        """;
}

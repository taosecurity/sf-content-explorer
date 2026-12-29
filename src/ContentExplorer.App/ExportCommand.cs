using System.Diagnostics;
using System.Globalization;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using SfModCheck;

namespace ContentExplorer.App;

/// <summary>The export command: opens the load order, writes the records, and ends with a RESULT line. The records go to
/// the file or to output, everything else to error.</summary>
internal static class ExportCommand
{
    public static int Run(CliOptions o, Logger log, string settingsFile, TextWriter output, TextWriter error)
    {
        int End(int code, string result)
        {
            error.WriteLine(SafeText.OneLine($"RESULT: {result}"));
            log.Info($"{result}. Exiting with code {code}.");
            return code;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onStop = (_, e) =>
        {
            e.Cancel = !stop.IsCancellationRequested; // a second Ctrl+C ends the program at once
            stop.Cancel();
        };
        Console.CancelKeyPress += onStop;
        try
        {
            return Export(o, log, settingsFile, output, error, End, stop.Token);
        }
        catch (SessionException e)
        {
            return End(ExitCodes.BadArguments, $"NOT EXPORTED ({e.Message})");
        }
        catch (OperationCanceledException)
        {
            return End(ExitCodes.Failed, $"STOPPED ({(o.OutFile != null ? "no file was written" : "the output is not complete")})");
        }
        catch (Exception e)
        {
            log.Error("The export failed", e);
            var unexpected = e is IOException or UnauthorizedAccessException ? "" : $". Details are in {log.FilePath}";
            return End(ExitCodes.Failed, $"FAILED ({(o.OutFile != null ? "no file was written" : "the output is not complete")}: {e.Message}{unexpected})");
        }
        finally { Console.CancelKeyPress -= onStop; }
    }

    /// <summary>The Data folder that --out is checked against before the load order opens, or null when only Mod Organizer's
    /// settings can tell.</summary>
    internal static string? DataDirBeforeOpening(CliOptions o) => o.DataDir ?? (o.Mo2 == null ? DataFolder.Default : null);

    static int Export(CliOptions o, Logger log, string settingsFile, TextWriter output, TextWriter error, Func<int, string, int> end, CancellationToken cancel)
    {
        var (query, format) = (o.Query!, o.Json ? ExportFormat.Json : o.Csv ? ExportFormat.Csv : ExportFormat.Text);
        var files = new List<(string, string)> { (settingsFile, "the settings file"), (o.PluginsTxt ?? LoadOrderInput.GamePluginsTxt(), "the load order's Plugins.txt") };
        if (log.FilePath != null) files.Add((log.FilePath, "the log file"));
        string? Refusal(string? dataDir) => o.OutFile == null ? null : RecordExport.Problem(o.OutFile, "--out", format, dataDir, files);

        // before the load order opens, which can take a minute
        if ((RecordExport.QueryProblem(query) ?? Refusal(DataDirBeforeOpening(o))) is { } wrong) return end(ExitCodes.BadArguments, $"NOT EXPORTED ({wrong})");
        var clock = Stopwatch.StartNew();
        error.WriteLine("Opening the plugins...");
        using var session = ContentSession.Open(MainWindow.InputFrom(o), cancel: cancel);
        foreach (var problem in session.Problems)
        {
            error.WriteLine($"note: {problem}");
            log.Warning(problem);
        }
        var opened = $"{Count(session.Plugins.Count, "plugin")} ({SafeText.OneLine(session.Source)})";
        var said = $"Opened {opened} in {clock.Elapsed.TotalSeconds:F0} s.";
        error.WriteLine(said);
        log.Info(said);
        // again, because Mod Organizer's settings name the profile's files and the Data folder
        files.AddRange(session.ProfileFiles);
        if (Refusal(session.DataDir) is { } refused) return end(ExitCodes.BadArguments, $"NOT EXPORTED ({refused})");

        var rows = RecordExport.Find(session, query, out var bad, cancel);
        if (rows == null) return end(ExitCodes.BadArguments, $"NOT EXPORTED ({bad})");
        if (rows.Count == 0) return end(ExitCodes.NothingFound, $"NOTHING EXPORTED (no record matches {query} in {opened})");

        ExportResult done;
        if (o.OutFile != null) done = RecordExport.ToFile(session, rows, format, query, o.OutFile, cancel);
        else
        {
            done = RecordExport.Write(session, rows, format, query, output, cancel);
            output.Flush();
        }
        foreach (var problem in done.Problems)
        {
            error.WriteLine(SafeText.OneLine($"problem: {problem}"));
            log.Warning(problem);
        }
        var where = $"{(o.OutFile != null ? $" to {o.OutFile}" : "")} in {clock.Elapsed.TotalSeconds:F0} s";
        return done.Problems.Count == 0
            ? end(ExitCodes.Ok, $"EXPORTED {Count(done.Records, "record")}{where}")
            : end(ExitCodes.Incomplete, $"INCOMPLETE (exported {done.Records:N0} of {Count(rows.Count, "record")}{where}; {Count(done.Problems.Count, "problem")} listed above)");
    }

    static string Count(int n, string what) => string.Create(CultureInfo.InvariantCulture, $"{n:N0} {what}{(n == 1 ? "" : "s")}");
}

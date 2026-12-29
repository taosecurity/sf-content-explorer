using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using SfModCheck;

namespace ContentExplorer.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var parsed = CommandLine.Parse(args);

        // A windowed program; it borrows the terminal that started it when there is something to print.
        if (parsed.UsesTerminal) NativeConsole.AttachIfNeeded(always: parsed.Options?.Command == Command.Export);

        if (!parsed.Ok)
        {
            Console.Error.WriteLine(SafeText.OneLine($"{ProductInfo.Command}: {parsed.Error}"));
            Console.Error.WriteLine($"Run '{ProductInfo.Command} --help' to see the options.");
            return ExitCodes.BadArguments;
        }

        var o = parsed.Options!;
        var paths = AppPaths.ForCurrentOs();
        switch (o.Command)
        {
            case Command.Help:
                Console.WriteLine(CommandLine.HelpText);
                return ExitCodes.Ok;
            case Command.Version:
                Console.WriteLine($"{ProductInfo.Command} {ProductInfo.Version}");
                return ExitCodes.Ok;
            case Command.Paths:
                Console.WriteLine(SafeText.OneLine($"Settings file: {paths.SettingsFile}"));
                Console.WriteLine(SafeText.OneLine(o.LogFile is { } file ? $"Log file:      {file}" : $"Log folder:    {paths.LogDir} (each start of the window and each export writes its own log)"));
                Console.WriteLine(SafeText.OneLine($"Cache folder:  {paths.CacheDir} (it can be deleted at any time)"));
                return ExitCodes.Ok;
        }

        using var log = o.LogFile != null ? new Logger(o.LogFile, o.Verbose, Console.Error) : Logger.ForRun(paths.LogDir, DateTime.Now, o.Verbose, Console.Error);
        log.Info($"{ProductInfo.Name} {ProductInfo.Version} starting ({RuntimeInformation.OSDescription}, " +
                 $"{RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}). " +
                 $"Arguments: {(args.Length == 0 ? "none" : string.Join(' ', args))}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error($"Unexpected error: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => { log.Error("Unexpected background error", e.Exception); e.SetObserved(); };

        var terminal = Console.Error; // for the app's own lines, which it logs itself
        Console.SetError(CleanAndLogged(terminal, log));

        if (o.Command == Command.Export)
        {
            // Text for a file or another program is UTF-8; the terminal gets what it can show.
            var output = Console.IsOutputRedirected ? new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) : Console.Out;
            // Mutagen prints an error of its scene reader to the standard output, which is only for the records.
            Console.SetOut(new SafeConsoleWriter(Console.Error, divert: log.Warning));
            return ExportCommand.Run(o, log, paths.SettingsFile, output, terminal);
        }
        Console.SetOut(CleanAndLogged(Console.Out, log));

        var store = new SettingsStore(paths, log);
        AppSession.Current = Started(o, log, store, AppContext.BaseDirectory);
        try
        {
            int code = (UseWayland(log) ? BuildAvaloniaApp().UseWaylandWithFallback().With(new WaylandPlatformOptions { AppId = ProductInfo.Command })
                                        : BuildAvaloniaApp())
                .StartWithClassicDesktopLifetime(args);
            log.Info($"Exiting with code {code}.");
            return code;
        }
        catch (Exception ex) when (MissingLibrary.Explain(ex) is string missing)
        {
            log.Error(missing);
            if (!log.Verbose) terminal.WriteLine(missing); // --verbose already showed it
            return ExitCodes.StartFailed;
        }
        catch (Exception ex)
        {
            log.Error($"{ProductInfo.Name} stopped with an unexpected error", ex);
            if (!log.Verbose) terminal.WriteLine(SafeText.OneLine($"{ProductInfo.Name} stopped with an unexpected error: {ex.Message}. Details are in {log.FilePath}."));
            return ExitCodes.Failed;
        }
    }

    /// <summary>The window's session, with every path full. Then the program's own folder becomes the current one. A click on
    /// a link starts xdg-open on Linux by its name alone, and .NET looks for it in the current folder before the PATH. That
    /// folder can be a download somebody else packed.</summary>
    internal static AppSession Started(CliOptions o, Logger log, SettingsStore store, string programFolder)
    {
        var session = new AppSession(o, log, store, store.Load());
        Directory.SetCurrentDirectory(programFolder);
        return session;
    }

    private static bool UseWayland(Logger log)
    {
        if (!OperatingSystem.IsLinux()) return false;
        var choice = DisplayChoice.Decide(Environment.GetEnvironmentVariable, DisplayChoice.IsWslNow());
        log.Info($"Display: {choice.Reason}");
        return choice.Wayland;
    }

    /// <summary>What sf-mod-check and the libraries print goes to the terminal and the log. sf-mod-check prints names from
    /// files as they are, and only its own Program.cs, which isn't here, cleans them.</summary>
    internal static TextWriter CleanAndLogged(TextWriter terminal, Logger log) => new LoggedConsole(new SafeConsoleWriter(terminal), log.Warning);

    // Also used by the Avalonia previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}

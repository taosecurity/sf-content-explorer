using System.Globalization;
using System.Text;
using ContentExplorer.Core.Cli;
using SfModCheck;

namespace ContentExplorer.Core.Logging;

public enum LogLevel { Debug, Info, Warning, Error }

/// <summary>
/// A small thread-safe logger. Everything goes to the log file, and nothing is taken out of it later. With --verbose it is
/// echoed to stderr too. Each message is one line: control characters from a file or plugin name show as codes.
/// </summary>
public sealed class Logger : IDisposable
{
    private readonly object _lock = new();
    private readonly TextWriter? _console;
    private StreamWriter? _file;

    public string? FilePath { get; }
    public bool Verbose { get; }

    /// <summary>A logger that discards everything.</summary>
    public static Logger Null { get; } = new(null, verbose: false, console: null);

    public Logger(string? filePath, bool verbose, TextWriter? console)
    {
        FilePath = filePath == null ? null : Path.GetFullPath(filePath);
        Verbose = verbose;
        _console = verbose ? console : null;
        if (filePath != null) OpenFile(filePath, console);
    }

    /// <summary>The log of one run: a new file in the folder, named for the time the run started. A second run in the same
    /// second gets a number after it.</summary>
    public static Logger ForRun(string folder, DateTime start, bool verbose, TextWriter? console)
    {
        var name = Path.Combine(folder, $"{ProductInfo.Command}-{start.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture)}");
        var file = name + ".log";
        try
        {
            Directory.CreateDirectory(folder);
            for (int n = 2; ; n++)
                try
                {
                    new FileStream(file, FileMode.CreateNew).Dispose();
                    break;
                }
                catch (IOException) when (File.Exists(file)) { file = string.Create(CultureInfo.InvariantCulture, $"{name}-{n}.log"); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // opening it below says what is wrong
        return new(file, verbose, console);
    }

    public void Debug(string message) => Write(LogLevel.Debug, message);
    public void Info(string message) => Write(LogLevel.Info, message);
    public void Warning(string message) => Write(LogLevel.Warning, message);
    public void Error(string message) => Write(LogLevel.Error, message);

    public void Error(string message, Exception ex)
    {
        Write(LogLevel.Error, $"{message} ({ex.GetType().Name}: {ex.Message})");
        foreach (string line in ex.ToString().Split('\n'))
            Write(LogLevel.Debug, line.TrimEnd('\r'));
    }

    private void Write(LogLevel level, string message)
    {
        string line = $"{DateTime.Now.ToString(LogFormat.Time, CultureInfo.InvariantCulture)} {LogFormat.Labels[(int)level]} {SafeText.OneLine(message)}";
        lock (_lock)
        {
            try { _file?.WriteLine(line); }
            catch (IOException) { /* a full disk must not stop the program; --verbose still shows the line */ }
            _console?.WriteLine(line);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    private void OpenFile(string path, TextWriter? console)
    {
        try
        {
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var stream = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _file = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Said even without --verbose: a log was wanted and there is none.
            console?.WriteLine(SafeText.OneLine($"{ProductInfo.Command}: can't write the log file {path} ({ex.Message}). Pick another with --log <file.log>."));
        }
    }
}

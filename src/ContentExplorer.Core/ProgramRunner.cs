using System.ComponentModel;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>How an outside program ended.</summary>
/// <param name="LastLines">the end of what it printed, safe to show; without Output, when that was asked for and lineToo wasn't</param>
/// <param name="Output">all of its standard output as it was printed, not safe to show; null unless it was asked for</param>
/// <param name="Cut">Output is only the start, because there was more than the limit</param>
public sealed record ProgramResult(int ExitCode, IReadOnlyList<string> LastLines, string? Output = null, bool Cut = false);

/// <summary>Runs an outside program the user named in Settings. The arguments go to it one by one, never through a
/// shell, so nothing in a file or folder name can become a command.</summary>
public static class ProgramRunner
{
    /// <summary>How many of the last lines a result keeps.</summary>
    public const int Kept = 200;

    /// <summary>Why this can't be run, or null when it may be.</summary>
    public static string? Problem(string program)
    {
        var shown = SafeText.OneLine(program);
        if (!Path.IsPathFullyQualified(program)) return $"\"{shown}\" isn't the full path of a program.";
        // Windows hands a script (.bat, .cmd) to its shell
        if (OperatingSystem.IsWindows() && !Path.GetExtension(program).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return $"{shown} isn't a program (.exe).";
        if (!File.Exists(program)) return $"{shown} doesn't exist.";
        return OperatingSystem.IsWindows() && HasWindow(program) ? $"{shown} opens a window of its own, so it can't be run from here. Only a command-line program can." : null;
    }

    // Such a program never answers, and stopping it would lose what the user does in its window.
    static bool HasWindow(string program)
    {
        try
        {
            using var file = new PEReader(File.OpenRead(program));
            return file.PEHeaders.PEHeader?.Subsystem == Subsystem.WindowsGui;
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException) { return false; } // starting it says what is wrong
    }

    /// <summary>Runs the program in its own folder and waits for it. When cancel is asked for, it is stopped with every
    /// program it started, and OperationCanceledException is thrown. Throws SessionException when it can't start.</summary>
    /// <param name="line">told each line it prints, safe to show, from another thread. Its tabs stay, so that a table can be copied</param>
    /// <param name="keepOutput">standard output goes to Output only, for a program that prints a report there</param>
    /// <param name="temp">the temp folder it gets in place of the user's, so that nothing stays behind when it is stopped</param>
    /// <param name="maxOutput">the most characters that Output takes; the rest is dropped, and the program runs on</param>
    /// <param name="lineToo">with keepOutput: line gets standard output too, all of it, and every blank line</param>
    public static ProgramResult Run(string program, IEnumerable<string> args, Action<string>? line = null, CancellationToken cancel = default,
        bool keepOutput = false, string? temp = null, int maxOutput = int.MaxValue, bool lineToo = false)
    {
        cancel.ThrowIfCancellationRequested();
        if (Problem(program) is { } bad) throw new SessionException(bad);
        var last = new Queue<string>();
        var output = keepOutput ? new StringBuilder() : null;
        var cut = false;
        void Keep(string? text)
        {
            if (text == null || cut) return;
            if (cut = output!.Length + text.Length >= maxOutput) text = text[..(maxOutput - output.Length)];
            output.Append(text).Append(cut ? "" : "\n");
        }
        void Take(object from, DataReceivedEventArgs e)
        {
            if (Decoded(e.Data) is not { } data || !lineToo && string.IsNullOrWhiteSpace(data)) return;
            var text = SafeText.OneLine(data);
            lock (last)
            {
                if (last.Count == Kept) last.Dequeue();
                last.Enqueue(text);
            }
            line?.Invoke(string.Join('\t', data.Split('\t').Select(SafeText.OneLine)));
        }
        using var process = new Process
        {
            StartInfo = new(program, args)
            {
                WorkingDirectory = Path.GetDirectoryName(program), UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Latin1, StandardErrorEncoding = Encoding.Latin1, // the bytes as they are, for Decoded
            },
        };
        if (temp != null)
            foreach (var name in (string[])["TEMP", "TMP", "TMPDIR"]) process.StartInfo.Environment[name] = temp;
        if (output != null) process.OutputDataReceived += (_, e) => Keep(Decoded(e.Data));
        if (output == null || lineToo) process.OutputDataReceived += Take;
        process.ErrorDataReceived += Take;
        try { process.Start(); }
        catch (Win32Exception e) { throw new SessionException($"{SafeText.OneLine(program)} can't be started ({SafeText.OneLine(e.Message)}).", e); }
        process.StandardInput.Close(); // a question it asks gets no answer, so it can't wait for one
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using (cancel.Register(() => Stop(process))) process.WaitForExit();
        cancel.ThrowIfCancellationRequested();
        lock (last) return new(process.ExitCode, [.. last], output?.ToString(), cut);
    }

    // what Windows gives a program that has no console window; null when that is UTF-8
    static readonly Encoding? Old = OperatingSystem.IsWindows() ? CodePagesEncodingProvider.Instance.GetEncoding((int)GetOEMCP()) : null;

    /// <summary>A line as the program meant it. Many tools write UTF-8, and others in the old code page of Windows, without
    /// saying which: a line that isn't UTF-8 is read in the code page.</summary>
    /// <param name="line">its bytes, one in each character</param>
    static string? Decoded(string? line)
    {
        if (line == null) return null;
        var bytes = Encoding.Latin1.GetBytes(line);
        return (Old == null || Utf8.IsValid(bytes) ? Encoding.UTF8 : Old).GetString(bytes);
    }

    [DllImport("kernel32.dll")] static extern uint GetOEMCP();

    static void Stop(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { } // it ended meanwhile
    }
}

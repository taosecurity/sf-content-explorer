using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

// Takes the options of Spriggit's serialize and deserialize that the app uses. An export is the plugin's bytes in one
// file. SPRIGGIT_STANDIN picks what goes wrong, and SPRIGGIT_STANDIN_NOTES names a file for what it was started with.
var how = Environment.GetEnvironmentVariable("SPRIGGIT_STANDIN") ?? "";
var notes = Environment.GetEnvironmentVariable("SPRIGGIT_STANDIN_NOTES");
if (args is ["sleep"])
{
    Thread.Sleep(TimeSpan.FromMinutes(1));
    return 0;
}
if (args is ["ctrl-c", var pid]) // presses Ctrl+C in the console of another program
{
    FreeConsole();
    return AttachConsole(int.Parse(pid)) && SetConsoleCtrlHandler(0, true) && GenerateConsoleCtrlEvent(0, 0) ? 0 : 1;
}
string Option(string name) => args[Array.IndexOf(args, name) + 1];
Console.WriteLine($"stand-in: {args[0]}");
if (Console.In.ReadLine() != null) return 9; // nobody types here
if (notes != null) File.WriteAllLines(notes, [Environment.CurrentDirectory, .. args]);
var (input, output) = (Option("-i"), Option("-o"));
if (how is "fail" or "wait" && args[0] == "serialize") // both stop half way
{
    Directory.CreateDirectory(Path.Combine(output, "Half"));
    File.WriteAllText(Path.Combine(output, "Half", "half.yaml"), "half");
    File.WriteAllText(Path.Combine(output, "half.yaml"), "half");
}
switch (how)
{
    case "fail":
        Console.Error.WriteLine("made-up reason \u001b[31m");
        return 3;
    case "nothing":
        return 0;
    case "wait":
        using (var child = Process.Start(Environment.ProcessPath!, ["sleep"]))
        {
            File.WriteAllText(notes + ".tmp", $"{Environment.ProcessId} {child.Id}");
            File.Move(notes + ".tmp", notes + ".pids");
            child.WaitForExit();
        }
        return 0;
}
if (args[0] == "serialize")
{
    File.Copy(input, Path.Combine(output, "all.bin"));
    File.WriteAllText(Path.Combine(output, "spriggit-meta.json"), JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["PackageName"] = Option("-p"), ["Version"] = Option("-v"), ["Release"] = Option("-g"), ["ModKey"] = Path.GetFileName(input),
    }));
}
else File.Copy(Path.Combine(input, "all.bin"), output);
return 0;

[DllImport("kernel32.dll")] static extern bool FreeConsole();
[DllImport("kernel32.dll")] static extern bool AttachConsole(int process);
[DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(nint handler, bool ignore);
[DllImport("kernel32.dll")] static extern bool GenerateConsoleCtrlEvent(int what, int group);

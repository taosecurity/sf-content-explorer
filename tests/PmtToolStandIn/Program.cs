using System.Diagnostics;
using System.Text;
using System.Text.Json;

// A made-up tool with a PMT command list. PMT_STANDIN picks another answer to "commands --json". Any other command line
// is printed back, one argument on each line, and --log writes the same to a file. PMT_STANDIN_RUN picks what goes wrong then.
// PMT_STANDIN_PRINT is a file to print in place of the arguments. PMT_STANDIN_MADE is a folder: its files are copied into the
// folder after --out, or its only file to the file after --out.
// PMT_STANDIN can also be the full path of a list to print. Each start adds a line to the file that PMT_STANDIN_STARTS names.
const string List = """
    {
      "format": "pmt-command-list", "formatVersion": 1, "tool": "made-up-tool", "toolVersion": "4.5.6",
      "commands": [
        {
          "name": "gem polish", "summary": "Polish a made-up gem. Größe \u2714",
          "arguments": [ { "name": "gem", "accepts": ["file"], "required": true, "help": "The gem." } ],
          "options": [
            { "name": "--shine", "accepts": ["integer"], "minimum": 1, "maximum": 9, "default": "3", "help": "How much." },
            { "name": "--log", "accepts": ["file"], "output": true, "help": "Write a log." }
          ],
          "writes": "nothing", "returns": [ { "kind": "text", "where": "stdout" } ],
          "exitCodes": [ { "code": 0, "result": "ok", "meaning": "It shines." } ]
        }
      ]
    }
    """;
using var to = Console.OpenStandardOutput();
void Print(string text) => to.Write(Encoding.UTF8.GetBytes(text + "\n"));

if (Environment.GetEnvironmentVariable("PMT_STANDIN_STARTS") is { Length: > 0 } starts) File.AppendAllLines(starts, [string.Join(' ', args)]);
var how = Environment.GetEnvironmentVariable("PMT_STANDIN");
if (args is ["commands", "--json"])
    switch (how)
    {
        case "old":
            Console.Error.WriteLine("unknown command: commands");
            return 2;
        case "much": // still the right list, after more spaces than anyone reads
            for (var i = 0; i < 5; i++) Print(new(' ', 1_000_000));
            break;
        case "wait":
            Thread.Sleep(TimeSpan.FromMinutes(1));
            break;
    }
if (args is ["sleep"])
{
    Thread.Sleep(TimeSpan.FromMinutes(1));
    return 0;
}
if (args is ["commands", "--json"]) Print(Path.IsPathFullyQualified(how ?? "") ? File.ReadAllText(how!) : List);
else if (Environment.GetEnvironmentVariable("PMT_STANDIN_PRINT") is { Length: > 0 } print) Print(File.ReadAllText(print));
else foreach (var arg in args) Print(JsonSerializer.Serialize(arg));
if (Array.IndexOf(args, "--log") is >= 0 and var at) File.WriteAllLines(args[at + 1], args);
if (Environment.GetEnvironmentVariable("PMT_STANDIN_MADE") is { Length: > 0 } made && Array.IndexOf(args, "--out") is >= 0 and var o)
    foreach (var file in Directory.GetFiles(made)) File.Copy(file, Directory.Exists(args[o + 1]) ? Path.Combine(args[o + 1], Path.GetFileName(file)) : args[o + 1]);
switch (Environment.GetEnvironmentVariable("PMT_STANDIN_RUN"))
{
    case "code":
        Console.Error.WriteLine("made-up reason \u001b[31m");
        return 7;
    case "console": // through the console's own encoding, as a program does that never thinks of it
        Console.WriteLine("wrote C:\\Größe\\réd.esm");
        Console.Error.WriteLine("can't read Müll.esm");
        break;
    case "flood": // 21 million characters, and then the end
        for (var i = 0; i < 2_100; i++) Print($"{i} ".PadRight(9_999, 'x'));
        Print("RESULT: the end");
        break;
    case "wait": // says who is running, and never ends by itself
        using (var child = Process.Start(Environment.ProcessPath!, ["sleep"]))
        {
            Print($"running {Environment.ProcessId} {child.Id}");
            child.WaitForExit();
        }
        break;
}
return 0;

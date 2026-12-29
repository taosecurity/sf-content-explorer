using SfModCheck;

// Cleans as sf-mod-check does. SFMODCHECK_STANDIN picks what goes wrong or an earlier version, and SFMODCHECK_STANDIN_NOTES names a file for
// its temp folder and what it was started with.
var how = Environment.GetEnvironmentVariable("SFMODCHECK_STANDIN") ?? "";
if (args is ["--version"] && how != "old")
{
    Console.WriteLine($"sf-mod-check {(how == "0.38.0" ? how : "0.38.1")} by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check");
    Console.WriteLine("Reads plugins with Mutagen (https://github.com/Mutagen-Modding/Mutagen), by Noggog and the Mutagen contributors.");
    return 0;
}
var notes = Environment.GetEnvironmentVariable("SFMODCHECK_STANDIN_NOTES");
if (notes != null) File.WriteAllLines(notes, [Path.GetTempPath(), .. args]);
if (how == "old" || args is not ["clean", ..])
{
    Console.Error.WriteLine("unknown command \u001b[31m clean");
    Console.WriteLine("RESULT: made-up \u001b[31m refusal");
    return 2;
}
if (how == "wait")
{
    File.WriteAllText(Path.Combine(Path.GetTempPath(), "half.esm"), "half");
    var to = Directory.CreateDirectory(args[Array.IndexOf(args, "--out") + 1]).FullName;
    File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(to, "sub")).FullName, "half.esm"), "half");
    File.WriteAllText(notes + ".waiting", "");
    Thread.Sleep(TimeSpan.FromMinutes(1));
    return 0;
}
LearnedCache.Root = Path.GetTempPath();
var output = new StringWriter();
if (how == "lost") args = args[..Array.IndexOf(args, "--masters-dir")]; // so it can't find the masters
var code = CleanCommand.Run(args[1..], "0.0.0", "stand-in", output, Console.Error);
Console.Write(how switch
{
    "miscount" => output.ToString().Replace("\"undeleted\": 1", "\"undeleted\": 7"),
    "unproven" => output.ToString().Replace("\"passed\": true", "\"passed\": false"),
    _ => output.ToString(),
});
if (how == "say") Console.Error.WriteLine("stand-in: finished"); // the copy is closed by now
return code;

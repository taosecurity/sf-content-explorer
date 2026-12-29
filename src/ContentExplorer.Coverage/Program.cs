using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;
using SfModCheck;
using ModFile = ContentExplorer.Core.ModFile;

namespace ContentExplorer.Coverage;

/// <summary>Opens a load order, walks its plugins, and writes one JSON file per plugin. A plugin whose file is there
/// already is skipped, so a stopped run goes on where it was when the same command runs again.</summary>
static class Program
{
    const string Usage = """
        Usage: ContentExplorer.Coverage --out DIR [--data DIR] (--plugins-txt FILE | --plugin FILE ...) [options]
               ContentExplorer.Coverage --out DIR [--data DIR] [--masters-dir DIR ...] --mod PATH [--triage]
                                        [--plugins-txt FILE] [--export NAME ...]
               ContentExplorer.Coverage --out DIR [--data DIR] (--plugins-txt FILE | --plugin FILE ...) --game
                                        [--export NAME ...]
          --out DIR          where the reports go: PLUGIN.json for each plugin, and open.json (timings, record counts)
          --data DIR         the game's Data folder (default: Steam's usual folder)
          --plugins-txt FILE a load order; --plugin FILE opens only that plugin and its masters (can repeat)
          --masters-dir DIR  another folder with masters of the --plugin files (can repeat)
          --only NAME        walk only this plugin of the load order (can repeat)
          --open-only        open and index the load order, and stop
          --tree ID:PLUGIN   write this record's tree to ID-PLUGIN.tree.json and walk nothing (can repeat); ID is the
                             six hex digits of its FormKey, as in 01295A:Starfield.esm
          --mod PATH         open a mod (a .zip, .7z or .rar, a mod's folder, or a plugin with its archives) and write
                             mod.json: its files with the records that name each, its archives, and its records' file
                             names with the files they lead to: in the mod, in the game's files, missing, or not
                             checked. With --plugins-txt FILE, also whether the game uses each file in that load
                             order, or which copy wins
          --triage           with --mod: also run sf-mod-check's triage on it, and write its findings with the file each
                             is about. This reads the game's Starfield.esm
          --game             list the files of the game's own plugins and archives and write game.json: what loads each
                             archive, its number of files, and their sizes. With --tree ID:PLUGIN (can repeat), also the
                             files that each plugin's copy of the record names
          --export NAME      with --mod or --game: copy this file of it into DIR\exported, which must be empty (can
                             repeat). NAME is its path as mod.json has it, with "ARCHIVE:" before it for a file in an
                             archive; it goes into a folder with the archive's name. With --mod, * means every file.
                             The game's own files are refused
        Exit code: 0 every record was read, 1 something needs a look (see the RESULT line), 2 nothing was walked.
        """;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static int Main(string[] args) => Run(args, Console.Out);

    internal static int Run(string[] args, TextWriter log)
    {
        string? outDir = null, data = null, pluginsTxt = null, mod = null;
        List<string> plugins = [], masters = [], only = [], treesOf = [], exports = [];
        bool openOnly = false, game = false, triage = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--open-only") { openOnly = true; continue; }
            if (args[i] == "--game") { game = true; continue; }
            if (args[i] == "--triage") { triage = true; continue; }
            if (args[i] is not ("--out" or "--data" or "--plugins-txt" or "--plugin" or "--masters-dir" or "--only" or "--tree" or "--mod" or "--export")) return Stop(log, $"unknown option {args[i]}\n{Usage}");
            if (i + 1 == args.Length) return Stop(log, $"{args[i]} needs a value\n{Usage}");
            var value = args[++i];
            switch (args[i - 1])
            {
                case "--out": outDir = value; break;
                case "--data": data = value; break;
                case "--plugins-txt": pluginsTxt = value; break;
                case "--plugin": plugins.Add(value); break;
                case "--masters-dir": masters.Add(value); break;
                case "--only": only.Add(value); break;
                case "--tree": treesOf.Add(value); break;
                case "--mod": mod = value; break;
                case "--export": exports.Add(value); break;
            }
        }
        if (mod != null && (openOnly || game || plugins.Count + only.Count + treesOf.Count > 0)) return Stop(log, "--mod goes only with --out, --data, --masters-dir, --plugins-txt, --triage and --export");
        if (triage && mod == null) return Stop(log, "--triage goes only with --mod");
        if (exports.Count > 0 && mod == null && !game) return Stop(log, "--export goes only with --mod or --game");
        if (outDir == null || mod == null && (pluginsTxt == null) == (plugins.Count == 0)) return Stop(log, $"give --out, and either --plugins-txt or --plugin\n{Usage}");

        var keys = new List<FormKey>();
        foreach (var text in treesOf)
            if (FormKey.TryFactory(text, out var key)) keys.Add(key);
            else return Stop(log, $"--tree {SafeText.OneLine(text)}: not a FormKey such as 01295A:Starfield.esm");
        if (keys.Count > 0 && (openOnly || only.Count > 0)) return Stop(log, "--tree doesn't go with --open-only or --only");
        if (game && (openOnly || only.Count > 0)) return Stop(log, "--game doesn't go with --open-only or --only");

        try
        {
            Directory.CreateDirectory(outDir);
            if (mod != null) return Mod(mod, new() { DataDir = data, MastersDirs = masters }, triage, pluginsTxt, exports, outDir, log);
            var clock = Stopwatch.StartNew();
            using var session = Open(new() { DataDir = data, PluginsTxt = pluginsTxt, Plugins = plugins, MastersDirs = masters }, outDir, log);
            foreach (var name in only)
                if (!session.Plugins.Contains(name, StringComparer.OrdinalIgnoreCase)) return Stop(log, $"--only {name}: the load order has no such plugin");
            foreach (var problem in session.Problems) log.WriteLine($"Problem: {problem}");
            if (openOnly)
            {
                log.WriteLine($"RESULT: OPENED ({session.Plugins.Count} plugins, {session.Index.Count:N0} records, {session.Problems.Count} problems)");
                return session.Problems.Count == 0 ? 0 : 1;
            }

            if (game) return Game(session, keys, exports, outDir, log);
            if (keys.Count > 0) return Trees(session, keys, outDir, log);

            int walked = 0, kept = 0, records = 0, trees = 0, failures = 0;
            var order = session.Plugins.ToList();
            var files = order.Select((_, p) => new FileInfo(session.PathOf(p))).Select(f => new FileStamp(f.Length, f.LastWriteTimeUtc)).ToList();
            for (int p = 0; p < order.Count; p++)
            {
                if (only.Count > 0 && !only.Contains(order[p], StringComparer.OrdinalIgnoreCase)) continue;
                var file = Path.Combine(outDir, order[p] + ".json");
                var report = Saved(file);
                if (report != null && report.LoadOrder.SequenceEqual(order) && report.Files.SequenceEqual(files))
                {
                    kept++;
                    log.WriteLine($"{order[p]}: done before, kept ({file})");
                }
                else
                {
                    walked++;
                    report = new PluginWalk(session, p, log).Run();
                    (report.Size, report.Modified, report.LoadOrder, report.Files) = (files[p].Size, files[p].Modified, order, files);
                    Save(file, report);
                    log.WriteLine($"{order[p]}: {report.Records:N0} records, {report.Trees:N0} trees, {report.Seconds:N1} s, peak {report.PeakWorkingSetMB:N0} MB");
                }
                records += report.Records;
                trees += report.Trees;
                foreach (var failure in report.Failures())
                {
                    failures++;
                    log.WriteLine($"  LOOK: {order[p]}: {failure}");
                }
            }
            failures += session.Problems.Count;
            log.WriteLine($"RESULT: {(failures == 0 ? "PASS" : "LOOK")} ({walked} plugins walked, {kept} kept, {records:N0} records, {trees:N0} trees, {failures} lines to look at, {clock.Elapsed.TotalSeconds:N1} s)");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception e) when (e is SessionException or IOException or UnauthorizedAccessException)
        {
            return Stop(log, e);
        }
    }

    internal static int Stop(TextWriter log, Exception e)
    {
        NoteLeftBehind(log, ModContents.LeftBehindBy(e));
        return Stop(log, SafeText.OneLine(e.Message));
    }

    static void NoteLeftBehind(TextWriter log, string? folder)
    {
        if (folder != null) log.WriteLine($"Note: {folder} can't be deleted, because another program holds a file in it. Delete it by hand.");
    }

    /// <summary>Writes each record's tree, with the facts sf-mod-check's find gives beside its own.</summary>
    static int Trees(ContentSession session, List<FormKey> keys, string outDir, TextWriter log)
    {
        int written = 0, cut = 0;
        foreach (var key in keys)
        {
            // the name in the file name is a plugin of the load order, or nothing is written
            if (session.Index.Find(key) is not { } entry) { log.WriteLine($"  LOOK: {SafeText.OneLine(key.ToString())}: the load order has no such record"); continue; }
            var unread = new List<string>();
            var tree = session.Tree(key, unread, out var notShown);
            foreach (var line in unread) log.WriteLine($"  LOOK: {line}");
            if (tree == null || unread.Count > 0) continue;
            var file = Path.Combine(outDir, $"{key.IDString()}-{key.ModKey.FileName}.tree.json");
            Save(file, new
            {
                FormKey = key.ToString(), entry.Type, Winner = session.Plugins[entry.Winner.Plugin],
                Plugins = entry.Copies.Select(c => session.Plugins[c.Plugin]), Tree = tree, TreeNotShown = notShown,
            });
            written++;
            if (notShown > 0)
            {
                cut++;
                log.WriteLine($"  LOOK: {key}: the tree leaves out {notShown} values (it stops at {FindTree.MaxNodes})");
            }
            log.WriteLine($"{key}: {file}");
        }
        bool pass = written == keys.Count && cut == 0 && session.Problems.Count == 0;
        log.WriteLine($"RESULT: {(pass ? "PASS" : "LOOK")} ({written} of {keys.Count} trees written, {session.Problems.Count} problems)");
        return pass ? 0 : 1;
    }

    /// <summary>Writes a mod's files and links, each direction as ModContents gives it.</summary>
    static int Mod(string path, SessionInput where, bool triage, string? pluginsTxt, List<string> exports, string outDir, TextWriter log)
    {
        var clock = Stopwatch.StartNew();
        var phases = new Phases(clock);
        using var mod = ModContents.Open(path, where, phases);
        var seconds = clock.Elapsed.TotalSeconds;
        if (Chosen(mod, exports, out var noFile) is not { } chosen) return Stop(log, noFile!);
        if (chosen.Count > 0 && mod.FolderProblem(ExportFolder(outDir)) is { } used) return Stop(log, used); // before the slow parts
        var places = mod.WhereAre(mod.Links, phases);
        var found = triage ? mod.Triage(phases) : null;
        NoteLeftBehind(log, found?.LeftBehind);
        ModWinners? winners = null;
        if (pluginsTxt != null)
        {
            using var order = ContentSession.Open(new() { DataDir = where.DataDir, PluginsTxt = pluginsTxt }, phases);
            foreach (var problem in order.Problems) log.WriteLine($"Load order problem: {problem}");
            winners = mod.Winners(mod.Files, order, null, phases);
        }
        var exported = Export(mod, chosen, outDir, phases, log);
        var (workingSet, own) = Memory.Peak();
        object Record(ModLink l) => new { FormKey = l.Record.FormKey.ToString(), l.Copy.Type, l.Copy.EditorId, Plugin = mod.Session!.Plugins[l.Copy.Plugin], l.Kind };
        var file = Path.Combine(outDir, "mod.json");
        Save(file, new
        {
            Seconds = Math.Round(seconds, 2),
            SecondsBefore = phases.Starts.ToDictionary(s => s.Key, s => Math.Round(s.Value, 2)),
            PeakWorkingSetMB = workingSet, PeakPrivateMB = own,
            Source = mod.Source.ToString(),
            Plugins = mod.Session?.Plugins ?? [],
            mod.Problems,
            Files = mod.Files.Select((f, i) => new
            {
                f.Path, f.Archive, f.Size, f.Compressed, NamedBy = mod.NamedBy(f)!.Select(Record), NamedByText = mod.NamedByText(f),
                Win = winners?.Files[i] is { } win ? new { State = win.State.ToString(), win.Text, win.Winner } : null,
            }),
            WinnerNotes = winners?.Notes,
            mod.Archives,
            Links = mod.Links.Zip(places, (l, place) => new { Record = Record(l), l.Path, Files = l.Files.Select(f => new { f.Path, f.Archive }), State = place.State.ToString(), place.Text }),
            Findings = found?.Findings.Select(f => new { f.Look, f.Section, f.File, f.Text, On = f.On == null ? null : new { f.On.Path, f.On.Archive } }),
            found?.Incomplete,
            Exported = exported?.Select(Shown),
        });
        foreach (var line in found?.Incomplete ?? []) log.WriteLine($"Incomplete: {line}");
        foreach (var problem in mod.Problems) log.WriteLine($"Problem: {problem}");
        foreach (var note in winners?.Notes ?? []) log.WriteLine($"Note: {note}");
        log.WriteLine($"{file}: {string.Join(", ", phases.Starts.Select(s => $"{s.Key.ToLowerInvariant()} from {s.Value:N1} s"))}, peak {workingSet:N0} MB");
        mod.Dispose();
        NoteLeftBehind(log, mod.LeftBehind);
        var pass = mod.Problems.Count == 0 && found is not { Incomplete.Count: > 0 } && exported?.Any(e => e.Why != null) != true;
        log.WriteLine($"RESULT: {(pass ? "PASS" : "LOOK")} ({mod.Files.Count:N0} files, {mod.Files.Count(f => !mod.NamedBy(f)!.Any()):N0} that no record names, "
                      + $"{mod.Links.Count:N0} file names in records, {mod.Links.Count(l => l.Files.Count == 0):N0} not in the mod, {places.Count(p => p.State == FileState.Missing):N0} missing, {places.Count(p => p.State == FileState.NotChecked):N0} not checked, {mod.Problems.Count} problems, "
                      + (found == null ? "" : $"triage: {found.Findings.Count(f => f.Look)} to look at, {found.Findings.Count(f => !f.Look)} notes, {found.Incomplete.Count} parts incomplete, ")
                      + (winners == null ? "" : $"in the load order: {string.Join(", ", winners.Files.CountBy(w => w.State).OrderBy(w => w.Key).Select(w => $"{w.Value:N0} {w.Key}"))}, ") + Counts(exported) + $"{seconds:N1} s)");
        return pass ? 0 : 1;
    }

    /// <summary>The files --export names, or null with the name that is none.</summary>
    static List<ModFile>? Chosen(ModContents mod, List<string> names, out string? why)
    {
        why = null;
        if (names.Count == 0) return [];
        if (mod.Joined && names.Contains("*")) return [.. mod.Files];
        var files = new Dictionary<string, ModFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in mod.Files) files.TryAdd(NameOf(f), f);
        why = names.Find(n => !files.ContainsKey(n)) is { } none ? $"--export {SafeText.OneLine(none)}: there is no such file" : null;
        return why != null ? null : names.Select(n => files[n]).ToList();
    }

    static string NameOf(ModFile f) => f.Archive == null ? f.Path : $"{f.Archive}:{f.Path}";
    static object Shown(FileExport e) => new { File = NameOf(e.File), e.To, e.Why };
    static string Counts(IReadOnlyList<FileExport>? exported) => exported == null ? "" : $"{exported.Count(e => e.Why == null):N0} files exported, {exported.Count(e => e.Why != null):N0} not, ";

    static string ExportFolder(string outDir) => Directory.CreateDirectory(Path.Combine(outDir, "exported")).FullName;

    /// <summary>Copies the files into DIR\exported. Null when none was asked for.</summary>
    static IReadOnlyList<FileExport>? Export(ModContents mod, List<ModFile> chosen, string outDir, IProgress<IndexProgress>? progress, TextWriter log)
    {
        if (chosen.Count == 0) return null;
        var exported = mod.Export(chosen, ExportFolder(outDir), progress);
        foreach (var e in exported.Where(e => e.Why != null)) log.WriteLine($"Not exported: {NameOf(e.File)}: {e.Why}");
        return exported;
    }

    /// <summary>Lists the game's files, and writes one line per archive: the whole list has over a million names.</summary>
    static int Game(ContentSession session, List<FormKey> keys, List<string> exports, string outDir, TextWriter log)
    {
        foreach (var key in keys)
            if (session.Index.Find(key) == null) return Stop(log, $"--tree {SafeText.OneLine(key.ToString())}: the load order has no such record");
        long Heap() => GC.GetTotalMemory(forceFullCollection: true) >> 20;
        var before = Heap();
        var clock = Stopwatch.StartNew();
        using var game = ModContents.OpenGame(session);
        var seconds = clock.Elapsed.TotalSeconds;
        var added = Heap() - before;
        if (Chosen(game, exports, out var noFile) is not { } chosen) return Stop(log, noFile!);
        var exported = Export(game, chosen, outDir, null, log);
        var held = game.Files.Where(f => f.Archive != null).ToLookup(f => f.Archive);
        var links = keys.Select(k => session.Index.Find(k)!.Value).SelectMany(e => e.Copies.Select(c => (Entry: e, Copy: c, Links: game.LinksOf(e, c, out var why), Why: why))).ToList();
        var file = Path.Combine(outDir, "game.json");
        Save(file, new
        {
            Seconds = Math.Round(seconds, 2), HeapMB = added, PeakWorkingSetMB = Memory.Peak().Item1,
            game.Problems,
            Plugins = game.Files.Where(f => f.Archive == null && ArchiveInput.IsPluginName(f.Path)).Select(f => new { f.Path, f.Size }),
            Archives = game.Archives.Select(a => new
            {
                a.Path, a.LoadedBy, Files = held[a.Path].Count(), Compressed = held[a.Path].Count(f => f.Compressed == true),
                Size = held[a.Path].Sum(f => f.Size ?? 0), First = held[a.Path].FirstOrDefault()?.Path,
            }),
            Records = links.Select(l => new
            {
                FormKey = l.Entry.FormKey.ToString(), Plugin = session.Plugins[l.Copy.Plugin], l.Copy.EditorId, l.Why,
                Links = l.Links.Zip(game.WhereAre(l.Links), (n, place) => new { n.Kind, n.Path, Files = n.Files.Select(f => new { f.Path, f.Archive }), State = place.State.ToString(), place.Text }),
            }),
            Exported = exported?.Select(Shown),
        });
        var problems = game.Problems.Concat(links.Where(l => l.Why != null).Select(l => $"{l.Entry.FormKey} in {session.Plugins[l.Copy.Plugin]} can't be read ({l.Why})")).ToList();
        foreach (var problem in problems) log.WriteLine($"Problem: {problem}");
        var count = session.Problems.Count + problems.Count;
        log.WriteLine($"{file}: the list takes {added:N0} MB");
        var pass = count == 0 && exported?.Any(e => e.Why != null) != true;
        log.WriteLine($"RESULT: {(pass ? "PASS" : "LOOK")} ({game.Files.Count:N0} files, {game.Archives.Count} archives, {game.Archives.Count(a => a.LoadedBy == null)} that nothing here loads, "
                      + $"{links.Sum(l => l.Links.Count)} file names in {keys.Count} records, {count} problems, {Counts(exported)}{seconds:N1} s)");
        return pass ? 0 : 1;
    }

    static int Stop(TextWriter log, string why)
    {
        log.WriteLine($"RESULT: STOPPED ({why})");
        return 2;
    }

    /// <summary>Opens the load order and writes open.json: how long each part took, and each plugin's records by type.</summary>
    static ContentSession Open(SessionInput input, string outDir, TextWriter log)
    {
        var clock = Stopwatch.StartNew();
        var phases = new Phases(clock);
        var session = ContentSession.Open(input, phases);
        var total = clock.Elapsed.TotalSeconds;
        var (workingSet, own) = Memory.Peak();
        Save(Path.Combine(outDir, "open.json"), new
        {
            Seconds = Math.Round(total, 2),
            SecondsBefore = phases.Starts.ToDictionary(s => s.Key, s => Math.Round(s.Value, 2)),
            PeakWorkingSetMB = workingSet, PeakPrivateMB = own,
            Records = session.Index.Count,
            session.Problems,
            Plugins = Enumerable.Range(0, session.Plugins.Count).Select(p => new
            {
                Plugin = session.Plugins[p],
                Records = session.Index.CountIn(p),
                Types = session.Index.In(p).GroupBy(r => r.Copy.Type).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            }),
        });
        log.WriteLine($"Opened {session.Plugins.Count} plugins with {session.Index.Count:N0} records in {total:N1} s "
                      + $"({string.Join(", ", phases.Starts.Select(s => $"{s.Key.ToLowerInvariant()} from {s.Value:N1} s"))}), peak {workingSet:N0} MB");
        return session;
    }

    /// <summary>When each phase of opening began, in seconds.</summary>
    sealed class Phases(Stopwatch clock) : IProgress<IndexProgress>
    {
        public readonly Dictionary<string, double> Starts = [];
        public void Report(IndexProgress value) => Starts.TryAdd(value.Phase, clock.Elapsed.TotalSeconds);
    }

    static PluginReport? Saved(string file)
    {
        if (!File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize<PluginReport>(File.ReadAllText(file), Json) is { Format: PluginReport.CurrentFormat } report ? report : null; }
        catch (JsonException) { return null; }   // not one of ours, or older: made again
    }

    /// <summary>Writes the whole file or none of it, so a stopped run leaves no half report.</summary>
    static void Save(string file, object what)
    {
        var part = file + ".part";
        File.WriteAllText(part, JsonSerializer.Serialize(what, Json));
        File.Move(part, file, overwrite: true);
    }
}

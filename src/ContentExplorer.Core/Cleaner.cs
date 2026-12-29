using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>What cleaning does with a record, in a word for the record list and in a sentence.</summary>
public sealed record CleanMark(string Word, string Text)
{
    public static readonly CleanMark
        Itm = new("ITM", "Identical to its master's version (an ITM): cleaning removes this copy."),
        DeletedItm = new("ITM, deleted", "Deleted, and the same in the master or already disabled there: cleaning removes this copy."),
        Undeleted = new("undelete", "A deleted reference: cleaning brings it back as a disabled one."),
        StillDeleted = new("deleted", "Deleted, and cleaning leaves it as it is.");
}

/// <summary>What cleaning a plugin would do.</summary>
/// <param name="Marks">by the record's row in the index</param>
/// <param name="Notes">what else there is to know, one line each, safe to show</param>
public sealed record CleanPreview(IReadOnlyDictionary<int, CleanMark> Marks, IReadOnlyList<string> Notes)
{
    public IReadOnlySet<int> Rows { get; } = Marks.Keys.ToHashSet();
    /// <summary>How many records are removed.</summary>
    public int Removed { get; init; } = Marks.Values.Count(m => m == CleanMark.Itm || m == CleanMark.DeletedItm);
    public int Undeleted { get; init; } = Marks.Values.Count(m => m == CleanMark.Undeleted);
    /// <summary>Cleaning would change nothing.</summary>
    public required bool AlreadyClean { get; init; }
}

/// <summary>A cleaned copy that was written to a folder of the user's.</summary>
/// <param name="Found">what cleaning did, as the preview has it; its notes include the proofs</param>
/// <param name="Copy">the cleaned plugin, or null when the plugin was clean already</param>
/// <param name="Report">the program's report for people (HTML), or null when it couldn't be written</param>
/// <param name="Proofs">the names of the program's proofs, which all passed</param>
/// <param name="Shown">the copy is open beside the plugin</param>
public sealed record CleanResult(CleanPreview Found, string? Copy, string? Report, IReadOnlyList<string> Proofs, bool Shown);

/// <summary>Cleaning with the user's own sf-mod-check (its clean command), from 0.38.1 on: an earlier clean can remove a
/// real change, so it isn't run. That program does the writing and proves what it wrote; this app only reads the
/// result.</summary>
public static class Cleaner
{
    internal const string Name = "sf-mod-check";
    static readonly Version Oldest = new(0, 38, 1);

    /// <summary>What cleaning a plugin of the load order would do. The report lists only a few records of each kind, so
    /// the program cleans into a temp folder, and the copy is compared with the plugin. Throws SessionException when the
    /// plugin can't be cleaned.</summary>
    /// <param name="line">told each line of the program's messages, from another thread</param>
    public static CleanPreview Preview(string program, ContentSession session, int plugin, Action<string>? line = null, CancellationToken cancel = default)
    {
        return InTemp(line, temp =>
        {
            var made = Path.Combine(temp, "cleaned");
            return Compared(session, plugin, made, Run(program, session, plugin, made, temp, line, cancel), cancel);
        });
    }

    /// <summary>Cleans a plugin of the load order into a folder OutputFolder.Problem allows, and opens the copy beside the
    /// plugin (ContentSession.OpenCleaned). The plugin itself is only read. Throws SessionException when it can't be
    /// cleaned; after that or a stop, OutputFolder.Left says whether the folder holds something. Once the program has
    /// finished the copy, a stop comes too late and the result is given.</summary>
    /// <param name="line">told each line of the program's messages, from another thread</param>
    public static CleanResult Clean(string program, ContentSession session, int plugin, string folder, Action<string>? line = null, CancellationToken cancel = default)
    {
        if (OutputFolder.Problem(session, folder) is { } bad) throw new SessionException(bad); // it may have changed since it was picked
        return InTemp(line, temp =>
        {
            var to = Path.GetFullPath(folder);
            var report = Run(program, session, plugin, to, temp, line, cancel);
            CleanPreview found;
            try { found = Compared(session, plugin, to, report, CancellationToken.None); }
            // another program (a virus scanner) holds one of the two; the copy passed every proof
            catch (Exception e) when (!report.AlreadyClean && e is IOException and not FileNotFoundException or UnauthorizedAccessException)
            {
                found = new(new Dictionary<int, CleanMark>(), [$"The cleaned copy is good, but its records can't be marked in the list, because it or the original can't be read here ({RecordReader.Reason(e)}).", .. report.Notes])
                {
                    AlreadyClean = false, Removed = report.Removed, Undeleted = report.Undeleted,
                };
            }
            var copy = report.AlreadyClean ? null : Path.Combine(to, session.Plugins[plugin]);
            var notes = found.Notes.ToList();
            if (report.FileProblem != null) notes.Add(report.FileProblem);
            notes.AddRange(report.Proofs.Select(p => $"Proof {p.Name}: passed. {p.Reason}"));
            var shown = false;
            if (copy != null)
                try
                {
                    session.OpenCleaned(plugin, copy, CancellationToken.None);
                    shown = true;
                }
                catch (Exception e) when (Fatal.Recoverable(e)) // also when the load order was closed meanwhile
                {
                    notes.Insert(0, $"The cleaned copy is good, but it can't be shown beside the original ({RecordReader.Reason(e)}).");
                }
            return new CleanResult(found with { Notes = notes }, copy, report.File, report.Proofs.Select(p => p.Name).ToList(), shown);
        });
    }

    static T InTemp<T>(Action<string>? line, Func<string, T> work)
    {
        var temp = TempFolder.Create();
        try { return work(temp); }
        finally
        {
            if (TempFolder.Delete(temp) is { } left) line?.Invoke(TempFolder.LeftText(left));
        }
    }

    /// <param name="made">the folder the program wrote the copy into</param>
    static CleanPreview Compared(ContentSession session, int plugin, string made, Report report, CancellationToken cancel)
    {
        var original = Records(session, plugin, session.PathOf(plugin));
        cancel.ThrowIfCancellationRequested();
        var cleaned = report.AlreadyClean ? original : Records(session, plugin, Path.Combine(made, session.Plugins[plugin]));
        cancel.ThrowIfCancellationRequested();
        return Compare(session, plugin, original, cleaned, report);
    }

    /// <param name="Removed">how many records the program says it removed</param>
    /// <param name="Undeleted">how many deleted references it says it brought back</param>
    /// <param name="Proofs">the program's proofs of the copy, which all passed</param>
    /// <param name="File">the HTML report, or null with FileProblem</param>
    sealed record Report(bool AlreadyClean, int Removed, int Undeleted, IReadOnlyList<string> Notes,
                         IReadOnlyList<(string Name, string Reason)> Proofs, string? File, string? FileProblem);

    static Report Run(string program, ContentSession session, int plugin, string to, string temp, Action<string>? line, CancellationToken cancel)
    {
        List<string> args = ["clean", session.PathOf(plugin), "--out", to, "--json", "--data", session.DataDir];
        foreach (var dir in MasterDirs(session, plugin)) args.AddRange(["--masters-dir", dir]);
        // before anything is written; what gives no version is another program, and the report below says so
        var about = ProgramRunner.Run(program, ["--version"], null, cancel, temp: temp).LastLines;
        // its first line is "sf-mod-check 0.38.1 by ..."
        if (about.FirstOrDefault()?.Split(' ') is [Name, var number, ..] && Version.TryParse(number, out var version) && version < Oldest)
            throw new SessionException($"{Name} {version} isn't used for cleaning, because it can remove a real change. Get {Oldest} or later and pick it in Settings, Outside programs.");
        var ended = ProgramRunner.Run(program, args, line, cancel, keepOutput: true, temp: temp);
        try
        {
            using var json = JsonDocument.Parse(ended.Output!);
            var root = json.RootElement;
            if (root.GetProperty("tool").GetString() == Name && root.GetProperty("command").GetString() == "clean")
                return Read(root.GetProperty("plugins")[0], root.GetProperty("reports"), session.Plugins[plugin]);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException) { }
        string[] details = [.. ended.LastLines, .. ended.Output!.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).Take(20).Select(l => SafeText.OneLine(l))];
        // it can refuse before it has a report, and then only this line has the reason; bad arguments mean an older version
        const string refusal = "RESULT: CANNOT CLEAN (";
        if (details.LastOrDefault() is { } end && end.StartsWith(refusal, StringComparison.Ordinal) && !end.StartsWith(refusal + "bad arguments", StringComparison.Ordinal))
            throw new SessionException($"{Name} can't clean {SafeText.OneLine(session.Plugins[plugin])}: {end[refusal.Length..^1]}") { Details = details };
        throw new SessionException($"{Name} didn't clean {SafeText.OneLine(session.Plugins[plugin])} (exit code {ended.ExitCode}). What it printed is listed below. " +
                                   $"Check in Settings that the program is {Name} {Oldest} or later.")
        {
            Details = details,
        };
    }

    static Report Read(JsonElement plugin, JsonElement reports, string name)
    {
        static string? Text(JsonElement from, string what) => from.GetProperty(what).GetString() is { Length: > 0 } text ? SafeText.OneLine(text) : null;
        static int Number(JsonElement from, string part, string what) =>
            from.GetProperty(part) is { ValueKind: JsonValueKind.Object } found ? found.GetProperty(what).GetInt32() : 0;

        var (result, reason) = (Text(plugin, "result"), Text(plugin, "reason"));
        if (result is not ("cleaned" or "already clean"))
            throw new SessionException($"{Name} can't clean {SafeText.OneLine(name)}: {reason ?? result}. {Text(plugin, "fix")}".TrimEnd());
        var notes = new List<string>();
        if (plugin.GetProperty("mastersDropped") is { ValueKind: JsonValueKind.Array } dropped && dropped.GetArrayLength() > 0)
            notes.Add($"Master(s) no longer needed, which cleaning drops: {string.Join(", ", dropped.EnumerateArray().Select(m => SafeText.OneLine(m.GetString())))}");
        if (plugin.GetProperty("itm") is { ValueKind: JsonValueKind.Object } itm)
        {
            if (itm.GetProperty("moreRemain").GetBoolean()) notes.Add("One run doesn't remove every ITM: clean the cleaned copy again for the rest.");
            if (itm.GetProperty("unreadable").GetArrayLength() is > 0 and var unread) notes.Add($"{unread} record(s) can't be read by {Name}, so cleaning leaves them as they are.");
        }
        if (reason != null) notes.Add($"{Name}: {reason}");
        var (removed, undeleted) = (Number(plugin, "itm", "removed"), Number(plugin, "udr", "undeleted"));
        // else the header only follows the records
        if (result == "cleaned" && removed + undeleted == 0 && plugin.GetProperty("header") is { ValueKind: JsonValueKind.Object } header)
        {
            string? Change(string what, string before, string after) =>
                header.GetProperty(before).ToString() is var was && header.GetProperty(after).ToString() is var now && was != now ? $"{what} ({was} becomes {now})" : null;
            var changes = new[] { Change("its record count", "hedrBefore", "hedrAfter"), Change("the number for its next new record", "nextIdBefore", "nextIdAfter") }.OfType<string>().ToList();
            if (changes.Count > 0) notes.Add($"Cleaning sets the plugin's header right: {string.Join(", ", changes)}.");
        }
        var proofs = plugin.GetProperty("proofs") is { ValueKind: JsonValueKind.Array } all
            ? all.EnumerateArray().Select(p => (Name: Text(p, "name") ?? "", Passed: p.GetProperty("passed").GetBoolean(), Reason: Text(p, "reason") ?? "")).ToList() : [];
        // it writes no copy then, so this is another program's report
        if (result == "cleaned" && (proofs.Count == 0 || proofs.Exists(p => !p.Passed))) throw new FormatException();
        return new(result == "already clean", removed, undeleted, notes,
            proofs.Select(p => (p.Name, p.Reason)).ToList(), reports.GetProperty("html").GetString(), Text(reports, "problem"));
    }

    /// <summary>The folders the plugin, its masters and their masters are in: with Mod Organizer 2, each can be in its own.
    /// The program takes a master from the first folder that has one of its name, so they are in the load order's own
    /// order. Throws SessionException when it would still take another file than the open one, or one of them has changed.</summary>
    static List<string> MasterDirs(ContentSession session, int plugin)
    {
        var places = session.Plugins.Select((name, at) => (name, at)).ToDictionary(p => p.name, p => p.at, StringComparer.OrdinalIgnoreCase);
        var needed = new List<int> { plugin };
        for (int i = 0; i < needed.Count; i++) // the list grows while it is walked
            foreach (var master in session.MastersOf(needed[i]))
                if (places.TryGetValue(master, out var at) && !needed.Contains(at)) needed.Add(at);
        // the program reads the files as they are now, and the marks and the grid go by the records that were read at opening
        if (needed.FindIndex(session.FileChanged) is >= 0 and var changed)
            throw new SessionException($"The file of {SafeText.OneLine(session.Plugins[needed[changed]])} has changed since it was opened here. Open the load order again, then clean.");
        var searched = session.SearchedDirs.ToList();
        int Turn(string dir) => searched.FindIndex(d => d.Equals(dir, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at ? at : searched.Count;
        var dirs = needed.Select(p => Path.GetDirectoryName(session.PathOf(p))!).Distinct().OrderBy(Turn).ToList();
        foreach (var master in needed.Skip(1))
        {
            var open = session.PathOf(master);
            if (dirs.Select(d => Path.Combine(d, session.Plugins[master])).First(File.Exists) is var taken && !taken.Equals(open, StringComparison.OrdinalIgnoreCase))
                throw new SessionException($"{Name} would clean {SafeText.OneLine(session.Plugins[plugin])} against {SafeText.OneLine(taken)}, but {SafeText.OneLine(open)} is the one that is open. " +
                                           "Open the plugin on its own, or move the copy that isn't used.");
        }
        return dirs;
    }

    static SfModCheck.RecordIndex Records(ContentSession session, int plugin, string file)
    {
        var paths = session.Plugins.Select((name, at) => (name, at)).ToDictionary(p => p.name, p => session.PathOf(p.at), StringComparer.OrdinalIgnoreCase);
        return SfModCheck.RecordIndex.Build(file, master => paths.TryGetValue(master, out var path) ? RawHeader.Read(path) : null, out var why)
               ?? throw new SessionException($"{SafeText.OneLine(session.Plugins[plugin])} can't be compared with its cleaned copy: {SafeText.OneLine(why)}");
    }

    static CleanPreview Compare(ContentSession session, int plugin, SfModCheck.RecordIndex before, SfModCheck.RecordIndex after, Report report)
    {
        var marks = new Dictionary<int, CleanMark>();
        foreach (var (key, was) in before.Records)
        {
            var deleted = (was.Flags & Flags.Deleted) != 0;
            var mark = !after.Records.TryGetValue(key, out var now) ? deleted ? CleanMark.DeletedItm : CleanMark.Itm
                : !deleted ? null
                : (now.Flags & Flags.Deleted) != 0 ? CleanMark.StillDeleted : CleanMark.Undeleted;
            if (mark != null && ModKey.TryFromNameAndExtension(key.Own ? session.Plugins[plugin] : key.File, out var file)
                && session.Index.Find(new FormKey(file, key.Local)) is { } entry) marks[entry.Row] = mark;
        }
        var preview = new CleanPreview(marks, report.Notes) { AlreadyClean = report.AlreadyClean };
        return preview.Removed == report.Removed && preview.Undeleted == report.Undeleted ? preview : preview with
        {
            Notes = [$"Not every record could be marked: {Name} removes {report.Removed} and brings back {report.Undeleted}, and the list marks {preview.Removed} and {preview.Undeleted}.", .. report.Notes],
        };
    }
}

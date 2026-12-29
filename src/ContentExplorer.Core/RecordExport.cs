using System.Buffers;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

public enum ExportFormat
{
    /// <summary>The layout of <c>sf-mod-check find --full</c>.</summary>
    Text,
    /// <summary>Each entry of matches is what <c>sf-mod-check find --full --json</c> gives for the record, with every
    /// entry of the record's own lists and no long text cut in its fields and entries.</summary>
    Json,
    /// <summary>One line per record: FormID (as 0x0001E234), EditorID, name, type, winning plugin.</summary>
    Csv,
}

/// <summary>What an export wrote.</summary>
/// <param name="Records">how many records are in it</param>
/// <param name="Problems">what isn't in it, one line each: a copy that couldn't be read, a record left out, and values of a
/// record that can't be read or are cut</param>
public sealed record ExportResult(int Records, IReadOnlyList<string> Problems);

public sealed partial class ContentSession
{
    /// <summary>The game's Data folder, where nothing is ever written.</summary>
    public string DataDir => input.DataDir;

    /// <summary>What <c>find --full</c> collects about a record, or null with the reasons in problems. Safe to run beside
    /// Search and View.</summary>
    /// <param name="json">for find's JSON, which stops at TopicInfos.MaxJson lines of dialogue</param>
    internal FindCommand.Match? ExportRecord(RecordEntry entry, List<string> problems, bool json = false)
    {
        lock (reading)
        {
            ThrowIfClosed();
            var why = new List<string>();
            try
            {
                var match = trees.Match(entry, why, onlyPlugins.Count == 0 ? null : string.Join(", ", onlyPlugins));
                if (match == null && why.Count == 0) why.Add($"{SafeText.OneLine(entry.Type)} {entry.FormKey}: its winning copy can't be read");
                if (match != null) why.AddRange(NotInFull(match, json).Concat(ComponentsMissing(entry, "in the export")).Concat(LinesNotInFull(entry, match)).Select(what => $"{SafeText.OneLine(entry.Type)} {entry.FormKey}: {what}"));
                problems.AddRange(why);
                return match;
            }
            catch (Exception e) when (Fatal.Recoverable(e))
            {
                problems.Add($"{SafeText.OneLine(entry.Type)} {entry.FormKey} can't be exported ({RecordReader.Reason(e)})");
                return null;
            }
        }
    }

    /// <summary>What find's code left out of a record or cut, going by the texts it puts there.</summary>
    static IEnumerable<string> NotInFull(FindCommand.Match match, bool json)
    {
        int unreadable = 0, cut = 0, deep = 0, bytes = 0;
        void Look(string? text, int longest)
        {
            if (text == null) return;
            if (text.StartsWith("(unreadable: ", StringComparison.Ordinal)) unreadable++;
            else if (text.StartsWith("(deeper than ", StringComparison.Ordinal)) deep++;
            else if (text.Length > longest) cut++;
        }
        void Walk(List<TreeNode> nodes)
        {
            foreach (var node in nodes)
            {
                Look(node.Text, node.Text is ['"', ..] ? TriageDetail.MaxValue + 2 : int.MaxValue); // a text has quotes
                if (node.Text is ['(', .., ' ', '.', '.', '.'] && node.Text.Contains(" bytes) ", StringComparison.Ordinal)) bytes++;
                if (node.Children != null) Walk(node.Children);
            }
        }
        Walk(match.Tree!);
        foreach (var response in match.Lines?.Records.SelectMany(l => l.Responses) ?? []) Look(response.Text, TriageDetail.MaxValue);
        string Say(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
        string Of(int count, string what, string one, string many) => string.Create(CultureInfo.InvariantCulture, $"{count:N0} of its {what} {(count == 1 ? one : many)}");
        if (match.TreeNotShown > 0) yield return Of(match.TreeNotShown, "values", "is", "are") + Say($" left out, because an export has at most {FindTree.MaxNodes:N0} of a record");
        if (unreadable > 0) yield return Say($"{unreadable:N0} of its values can't be read");
        if (deep > 0) yield return Of(deep, "values", "is", "are") + Say($" left out, because {(deep == 1 ? "it is" : "they are")} more than {FindTree.MaxDepth} levels deep");
        if (cut > 0) yield return Of(cut, "texts", "is", "are") + Say($" cut, because an export has at most {TriageDetail.MaxValue:N0} characters of a text");
        if (bytes > 0) yield return Of(bytes, "values", "is", "are") + Say($" cut, because an export has at most {FindTree.MaxBytesShown} bytes of a value that is only bytes");
        if (RecordTrees.TextsMissing(match.Copies) is > 0 and var missing) yield return Of(missing, "texts", "is", "are") + " missing from its plugin's Strings files";
        if (json && match.Lines?.Total > TopicInfos.MaxJson)
            yield return Of(match.Lines.Total - TopicInfos.MaxJson, "lines", "is", "are") + Say($" left out, because a JSON export has at most {TopicInfos.MaxJson:N0} of a topic");
    }

    /// <summary>What find's code leaves out of a topic's lines without a word. It takes them from every copy of the topic
    /// that can be read, also from those under a whole copy, so each copy is held against the lines its file has.</summary>
    IEnumerable<string> LinesNotInFull(RecordEntry entry, FindCommand.Match match)
    {
        if (match.Lines == null) yield break;
        var shown = match.Lines.Records.Select(l => (l.FormKey, l.LinesFrom ?? l.Winner)).ToHashSet();
        for (int i = 0; i < entry.Copies.Count; i++)
        {
            var plugin = loadOrder.Plugins[entry.Copies[i].Plugin];
            int read = 0, missing = 0;
            try
            {
                foreach (var line in (match.Copies.Find(c => c.Plugin == plugin).Rec as IDialogTopicGetter)?.Responses ?? [])
                {
                    read++;
                    if (shown.Contains((line.FormKey, plugin.FileName))) missing += line.Responses.Count(r => RecordTrees.TextMissing(() => r.ResponseText));
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { } // the rest isn't read
            var unread = Index.LinesUnder(entry.Row, i) - read;
            var name = SafeText.OneLine(plugin.FileName);
            if (unread > 0) yield return string.Create(CultureInfo.InvariantCulture, $"{unread:N0} of its lines in {name} can't be read");
            if (missing > 0) yield return string.Create(CultureInfo.InvariantCulture, $"{missing:N0} of the texts of its lines are missing from the Strings files of {name}");
        }
    }
}

/// <summary>Writes records of an open load order as text, JSON or CSV: one, a selection, or what a filter matched. The
/// records come from sf-mod-check's own code (the snapshot), so an export and <c>find --full</c> say the same.</summary>
public static class RecordExport
{
    static readonly MethodInfo FindJson = typeof(FindCommand).GetMethod("Json", BindingFlags.NonPublic | BindingFlags.Static)!;

    // find's text stops at 2,000 lines of a record and 200 lines of dialogue, for a terminal. An export has them all.
    static RecordExport() => (FindTree.MaxLines, TopicInfos.MaxListed) = (int.MaxValue, int.MaxValue);

    /// <summary>What is wrong with a query, or null: what can be told before a load order is open.</summary>
    public static string? QueryProblem(string query) => FormKey.TryFactory(query, out _) ? null : RecordFilter.Problem(query);

    /// <summary>The index rows a query means: a FormKey (01295A:Starfield.esm) or a filter, as in the window. Null, with
    /// what is wrong, for a filter that can't be used.</summary>
    public static IReadOnlyList<int>? Find(ContentSession session, string query, out string? error, CancellationToken cancel = default)
    {
        error = null;
        // Mutagen takes the word null for a FormKey
        if (FormKey.TryFactory(query, out var key) && !key.IsNull) return session.Index.Find(key) is { } entry ? [entry.Row] : [];
        var found = RecordFilter.Run(session.Index, query, cancel: cancel);
        error = found.Error;
        return error != null ? null : found.Rows ?? Enumerable.Range(0, session.Index.Count).ToList();
    }

    /// <summary>Why an export must not go to this file, or null when it may. It refuses plugins and other mod files
    /// (OutGuard), the Data folder, and the run's other files.</summary>
    /// <param name="option">what the user gave the name with, for the message ("--out")</param>
    /// <param name="dataDir">the Data folder in use, or null when it isn't known yet: it isn't checked then</param>
    /// <param name="others">the run's other files, with what each is ("the log file")</param>
    /// <param name="modFolder">the open mod's own folder, where nothing is written either</param>
    public static string? Problem(string file, string option, ExportFormat format, string? dataDir, IEnumerable<(string Path, string What)> others, string? modFolder = null)
    {
        var (what, example) = format switch
        {
            ExportFormat.Json => ("a JSON file", "records.json"),
            ExportFormat.Csv => ("a CSV file", "records.csv"),
            _ => ("a text file", "records.txt"),
        };
        if (OutGuard.Problem(file, option, what, example) is { } bad) return bad.Message;
        foreach (var (path, whatItIs) in others)
            if (OutGuard.Same(file, option, path, whatItIs, example) is { } same) return same.Message;

        var shown = $"{option} {SafeText.OneLine(file)}";
        var real = DiffCommand.RealPath(file)!; // OutGuard refused a path that has none
        if (OutputFolder.Refused(shown, real, dataDir, modFolder, ": give a file in another folder.") is { } refused) return refused;
        if (!Directory.Exists(Path.GetDirectoryName(real)))
            return $"{shown} is in a folder that doesn't exist. Make the folder first, or give another file.";
        try
        {
            // a spreadsheet keeps its file locked: said now, not after minutes of reading
            if (File.Exists(real)) using (new FileStream(real, FileMode.Open, FileAccess.Write, FileShare.None)) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"{shown} can't be written ({SafeText.OneLine(e.Message)}). Close the program that has it open, or give another file.";
        }
        return null;
    }

    /// <summary>Writes the records (index rows) to a file that Problem allows. The file is replaced only when the export
    /// is complete: after a stop or an error it is as it was.</summary>
    public static ExportResult ToFile(ContentSession session, IReadOnlyList<int> rows, ExportFormat format, string query, string file, CancellationToken cancel = default, IProgress<int>? progress = null)
    {
        var full = DiffCommand.RealPath(file) ?? Path.GetFullPath(file);
        var part = $"{full}.{Path.GetRandomFileName()}";
        try
        {
            ExportResult result;
            // Excel takes a CSV file for UTF-8 only when it starts with a byte order mark
            using (var to = new StreamWriter(new FileStream(part, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(format == ExportFormat.Csv)))
                result = Write(session, rows, format, query, to, cancel, progress);
            File.Move(part, full, overwrite: true);
            return result;
        }
        finally { File.Delete(part); } // gone already when all went well
    }

    /// <summary>Writes the records (index rows), one at a time. Throws OperationCanceledException when cancel is asked for
    /// or the session is closed.</summary>
    /// <param name="query">what the user asked for, as the heading shows it</param>
    /// <param name="progress">told how many records are done, every 100 of them</param>
    public static ExportResult Write(ContentSession session, IReadOnlyList<int> rows, ExportFormat format, string query, TextWriter to, CancellationToken cancel = default, IProgress<int>? progress = null)
    {
        var entries = rows.Select((row, done) =>
        {
            cancel.ThrowIfCancellationRequested();
            if (done % 100 == 0) progress?.Report(done);
            return session.Index[row];
        });
        return format switch
        {
            ExportFormat.Csv => WriteCsv(session, entries, to),
            ExportFormat.Json => WriteJson(session, entries, query, to),
            _ => WriteText(session, entries, query, to),
        };
    }

    static ExportResult WriteJson(ContentSession session, IEnumerable<RecordEntry> entries, string query, TextWriter to)
    {
        int records = 0;
        var problems = new List<string>();
        var buffer = new ArrayBufferWriter<byte>();
        using var json = new Utf8JsonWriter(buffer, new() { Indented = true });
        void Send()
        {
            json.Flush();
            to.Write(Encoding.UTF8.GetString(buffer.WrittenSpan));
            buffer.Clear();
        }
        json.WriteStartObject();
        json.WriteString("tool", $"{ProductInfo.Command} export");
        json.WriteString("version", ProductInfo.Version);
        json.WriteString("query", query);
        json.WriteStartObject("loadOrder");
        json.WriteString("source", session.Source);
        json.WriteNumber("plugins", session.Plugins.Count);
        json.WriteEndObject();
        json.WriteStartArray("matches");
        foreach (var entry in entries)
        {
            if (session.ExportRecord(entry, problems, json: true) is not { } match) continue;
            Entry(match).WriteTo(json);
            records++;
            Send();
        }
        json.WriteEndArray();
        json.WriteString("result", problems.Count == 0 ? "complete" : "incomplete");
        if (problems.Count > 0)
        {
            json.WriteStartArray("problems");
            foreach (var p in problems) json.WriteStringValue(p);
            json.WriteEndArray();
        }
        json.WriteEndObject();
        Send();
        to.WriteLine();
        return new(records, problems);
    }

    /// <summary>The record's entry in the matches of <c>find --full --json</c>, made by find's own code. Not its cutShort,
    /// which names an option of find's: NotInFull says what is cut.</summary>
    static JsonNode Entry(FindCommand.Match match)
    {
        JsonNode? entry = null;
        Action<JsonObject> take = root => entry = root["matches"]![0];
        FindJson.Invoke(null, BindingFlags.DoNotWrapExceptions, null, ["", null, null, "", 0, new List<FindCommand.Match> { match }, "", null, take, null], null);
        entry!.AsObject().Remove("cutShort");
        return entry;
    }

    static ExportResult WriteText(ContentSession session, IEnumerable<RecordEntry> entries, string query, TextWriter to)
    {
        int records = 0;
        var problems = new List<string>();
        to.WriteLine(SafeText.OneLine($"{ProductInfo.Command} {ProductInfo.Version} export: {query} in {session.Plugins.Count} plugins ({session.Source})"));
        foreach (var entry in entries)
        {
            if (session.ExportRecord(entry, problems) is not { } match) continue;
            foreach (var line in Lines(match)) to.WriteLine(SafeText.OneLine(line)); // find's code has the file names in links as they are
            records++;
        }
        if (problems.Count > 0)
        {
            to.WriteLine();
            to.WriteLine("problems:");
            foreach (var p in problems) to.WriteLine(SafeText.OneLine($"  {p}"));
        }
        return new(records, problems);
    }

    /// <summary>The lines FindCommand.Print writes for the record: that one writes only to the terminal, and it has
    /// plugin names as they are.</summary>
    static IEnumerable<string> Lines(FindCommand.Match m)
    {
        static string Shown(string plugin) => SafeText.OneLine(LoadOrderSetup.Display(plugin));
        var (winner, rec) = m.Winner;
        var editorId = FindCommand.GameEditorId(m.Copies);
        yield return "";
        yield return $"{(string.IsNullOrEmpty(editorId) ? "(no EditorID)" : SafeText.OneLine(editorId))} [{SafeText.OneLine(m.Key.ToString())}] {m.Type}"
                     + (FindCommand.GameName(m.Copies) is { } name ? $" \"{name}\"" : "");
        yield return $"  defined in: {Shown(m.Key.ModKey.FileName)}";
        yield return $"  winner: {Shown(winner.FileName)}";
        var others = m.Copies.SkipLast(1).Select(c => c.Plugin.FileName).Where(f => !f.Equals(m.Key.ModKey.FileName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count > 0) yield return $"  also in: {SafeText.OneLine(string.Join(", ", others))}";
        if (FieldCompare.IsPartial(rec))
            yield return $"  partial form: the winning copy in {Shown(winner.FileName)} is a partial form (flag 0x4000) that holds only " +
                         "the fields it changes; the game keeps the earlier copy's value for the rest" +
                         (m.FieldsFrom.Count > 0 ? $", so the export shows those from {SafeText.OneLine(string.Join(", ", m.FieldsFrom))}"
                          : m.Copies.Count < 2 ? ", and no earlier copy of them is loaded"
                          : m.Copies[^2].Rec.GetType() == rec.GetType() ? ", and no earlier copy holds a field it leaves out"
                          : $", and the copy before it, in {SafeText.OneLine(m.Copies[^2].Plugin.FileName)}, is another record type, so the export shows only the winning copy's own values");
        foreach (var part in m.InPart)
            yield return $"  held in part: {part.Field}: the partial form in {SafeText.OneLine(m.Copies[part.At].Plugin.FileName)} leaves out {part.Text}, which " +
                         $"{SafeText.OneLine(m.Copies[part.From].Plugin.FileName)}'s copy has; the export shows the partial form's part";
        foreach (var (copy, value) in m.Unused)
            yield return $"  not used by the game: {value.Holds}, a script property value of the partial form in {SafeText.OneLine(m.Copies[copy].Plugin.FileName)}; " +
                         $"{value.Instead}{(value.Used == null ? "" : ", and the export shows that")}";
        foreach (var (component, plugins) in m.NotRead)
            yield return $"  not read: the component {SafeText.OneLine(component)} in {string.Join(", ", plugins.Select(Shown))}, which Mutagen doesn't know";
        if (m.Tree!.Count > 0 || m.TreeNotShown > 0)
        {
            yield return "  tree:";
            foreach (var line in FindTree.Lines(m.Tree, 0, "    ")) yield return line;
            // find's own line about this names find's options
            if (m.TreeNotShown > 0)
                yield return string.Create(CultureInfo.InvariantCulture, $"    ... and {m.TreeNotShown:N0} more values not shown: an export has at most {FindTree.MaxNodes:N0} of a record");
        }
        if (m.Lines != null)
            foreach (var line in TopicInfos.Lines(m.Lines)) yield return line;
    }

    static ExportResult WriteCsv(ContentSession session, IEnumerable<RecordEntry> entries, TextWriter to)
    {
        int records = 0;
        var problems = new List<string>();
        to.WriteLine("FormID,EditorID,Name,Type,Plugin");
        foreach (var entry in entries)
        {
            to.WriteLine(string.Join(',', new[]
            {
                // 0x, because a spreadsheet takes 00012345 and 0001E234 for numbers and changes them
                entry.FormId is { } id ? "0x" + id : RecordList.IdOf(entry), entry.EditorId, entry.Name, entry.Type, session.Index.PluginName(entry.Winner.Plugin),
            }.Select(Cell)));
            if (entry.NameUnread) problems.Add($"{SafeText.OneLine(entry.Type)} {entry.FormKey}: its name can't be read, or is missing from its plugin's Strings files");
            records++;
        }
        return new(records, problems);
    }

    /// <summary>A CSV cell. A spreadsheet runs a cell that starts with =, +, - or @ as a formula, so that one gets an
    /// apostrophe in front.</summary>
    static string Cell(string? text)
    {
        text = SafeText.OneLine(text) ?? "";
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@') text = "'" + text;
        return text.AsSpan().IndexOfAny(',', '"') < 0 ? text : $"\"{text.Replace("\"", "\"\"")}\"";
    }
}

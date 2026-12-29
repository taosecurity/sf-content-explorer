using System.Diagnostics;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>A record the search found, safe to print.</summary>
/// <param name="Row">the record's row in the index</param>
/// <param name="FormId">the game's FormID, or the FormKey when the load order gives none</param>
/// <param name="Found">the record type, then the first field that holds the text, with its value</param>
public sealed record SearchHit(int Row, string FormId, string? EditorId, string? Name, string Found);

/// <summary>What the search did since the report before this one.</summary>
/// <param name="Done">how many records have been searched so far</param>
/// <param name="Total">how many records the load order has</param>
/// <param name="Hits">the records found since the last report</param>
/// <param name="NotSearched">one line per record that didn't match and couldn't be searched in full, with the reason</param>
public sealed record SearchBatch(int Done, int Total, IReadOnlyList<SearchHit> Hits, IReadOnlyList<string> NotSearched);

// Search inside field values: every record as the game uses it (the same tree as ContentSession.View shows, so a linked
// record is found by the EditorID the view shows), plus its EditorID and name. Byte fields aren't searched.
public sealed partial class ContentSession
{
    const int FoundLength = 200, BeforeMatch = 60;
    const long ReportMilliseconds = 250;

    static readonly Regex ByteField = new(@"^\(\d+ bytes\) ", RegexOptions.CultureInvariant);

    // up to the plugin's ending: a plugin's name can hold brackets
    static readonly Regex Link = new(@"\[([0-9A-F]{6}:.+?\.(?i:es[mpl]))\]", RegexOptions.CultureInvariant);

    // a search holds this while it reads a record, so that Dispose can't close the files under it
    readonly Lock reading = new();
    bool disposed;

    // in the lock, before anything is read
    void ThrowIfClosed()
    {
        if (disposed) throw new OperationCanceledException("The load order was closed.");
    }

    /// <summary>A report goes out after this many records at the latest.</summary>
    internal int RecordsPerReport { get; set; } = 1000;

    /// <summary>Looks for the text, in any letter case, in every record, on the calling thread; report gets the finds as
    /// they come, and the last call has Done equal to Total. Throws OperationCanceledException when cancel is asked for
    /// or the session is closed. Safe to run beside Tree and Raw.</summary>
    public void Search(string text, Action<SearchBatch> report, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var hits = new List<SearchHit>();
        var missed = new List<string>();
        int done = 0, waiting = 0, total = Index.Count;
        var clock = Stopwatch.StartNew();
        void Send()
        {
            report(new(done, total, hits, missed));
            (hits, missed, waiting) = ([], [], 0);
            clock.Restart();
        }
        Send(); // the total, before the first record
        for (int plugin = 0; plugin < loadOrder.Plugins.Count; plugin++)
        {
            // file order, which the record reader is fast in; only the copy that wins, so each record once
            foreach (var (entry, copy) in Index.In(plugin))
            {
                var winner = entry.Winner;
                if (copy.Plugin != winner.Plugin || copy.Offset != winner.Offset) continue;
                cancel.ThrowIfCancellationRequested();
                lock (reading)
                {
                    ThrowIfClosed();
                    var (hit, why) = SearchRecord(entry, text);
                    if (hit != null) hits.Add(hit);
                    else if (why != null) missed.Add(why);
                }
                done++;
                if (++waiting >= RecordsPerReport || clock.ElapsedMilliseconds >= ReportMilliseconds) Send();
            }
        }
        Send();
    }

    (SearchHit? Hit, string? NotSearched) SearchRecord(RecordEntry entry, string text)
    {
        var formId = RecordList.IdOf(entry);
        var (editorId, name, type) = (entry.EditorId, entry.Name, SafeText.OneLine(entry.Type));
        SearchHit Hit(string found) => new(entry.Row, formId, SafeText.OneLine(editorId), SafeText.OneLine(name), $"{type}  {found}");
        string Missed(IEnumerable<string> why) =>
            SafeText.OneLine($"{formId} {type} {editorId}: {string.Join("; ", why)}");

        if (Match("EditorID", editorId, text) is { } byEditorId) return (Hit(byEditorId), null);
        if (Match("Name", name, text) is { } byName) return (Hit(byName), null);
        try
        {
            var why = new List<string>();
            if (trees.ByField(entry, entry.Winner.Plugin, why) is not { } tree)
                return (null, Missed(why.Count > 0 ? why : ["its winning copy can't be read"]));
            var limits = new HashSet<string>();
            if (Find(tree.Nodes, "", text, limits) is { } found) return (Hit(found), null);
            if (tree.Cut.Count > 0) limits.Add($"{tree.Cut.Values.Sum()} values past the size limit weren't searched");
            why.AddRange(limits);
            why.AddRange(ComponentsMissing(entry, "searched"));
            return (null, why.Count > 0 ? Missed(why) : null);
        }
        catch (Exception e) when (Fatal.Recoverable(e))
        {
            return (null, Missed([RecordReader.Reason(e)]));
        }
    }

    /// <summary>The first value in a tree that holds the text, with its path, or null. limits gets what couldn't be
    /// looked at.</summary>
    string? Find(List<TreeNode> nodes, string under, string text, HashSet<string> limits)
    {
        foreach (var node in nodes)
        {
            var path = under.Length == 0 ? node.Name : node.Name.StartsWith('[') ? under + node.Name : $"{under}.{node.Name}";
            if (node.Children != null) // a list's own text only counts its entries
            {
                if (Find(node.Children, path, text, limits) is { } below) return below;
                continue;
            }
            if (node.Text is not { } value || value == "(empty)" || ByteField.IsMatch(value)) continue;
            if (value.StartsWith("(unreadable: ", StringComparison.Ordinal)) limits.Add($"{path} can't be read");
            else if (value.StartsWith("(deeper than ", StringComparison.Ordinal)) limits.Add("values nested too deep weren't searched");
            else
            {
                if (value is ['"', ..] && value.LastIndexOf('"') is > 0 and var end)
                {
                    // after the closing quote of a long text, the tree says how much it cut (CutShort.Quoted)
                    if (end < value.Length - 1) limits.Add($"only the first {TriageDetail.MaxValue} characters of {path} were searched");
                    value = value[1..end];
                }
                if (Match(path, value, text) is { } found) return found;
            }
        }
        return null;
    }

    /// <summary>"path: value" when the value holds the text, cut to the part around it when the value is long.</summary>
    static string? Match(string path, string? value, string text)
    {
        if (value?.IndexOf(text, StringComparison.OrdinalIgnoreCase) is not (>= 0 and var at)) return null;
        if (value.Length > FoundLength)
        {
            var from = Math.Max(0, at - BeforeMatch);
            var length = Math.Min(value.Length - from, FoundLength);
            value = (from > 0 ? "..." : "") + value.Substring(from, length) + (from + length < value.Length ? "..." : "");
        }
        return SafeText.OneLine($"{path}: {value}");
    }
}

using System.IO.Enumeration;
using System.Text.RegularExpressions;
using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>Which records the switches keep, by whether a plugin other than a record's own holds a copy of it.</summary>
public enum RecordKind
{
    All,
    /// <summary>With plugins named or selected: the records those plugins add. Without: the records no other plugin
    /// overrides.</summary>
    New,
    /// <summary>The records that another plugin overrides: with plugins named or selected, one of those holds the
    /// override.</summary>
    Overrides,
}

/// <summary>The switches beside the filter box.</summary>
public sealed record FilterSwitches
{
    public RecordKind Kind { get; init; }
    /// <summary>Only records these plugins (places in the load order) hold. Null: the switch is off.</summary>
    public IReadOnlyCollection<int>? SelectedPlugins { get; init; }
    /// <summary>Only these index rows. Null: the switch is off.</summary>
    public IReadOnlySet<int>? OnlyRows { get; init; }
}

/// <summary>What a filter found. Rows are ascending index rows, as RecordList.Of takes them; null means nothing was
/// filtered out by an empty filter. A bad filter has Error and no rows.</summary>
public readonly record struct FilterResult(IReadOnlyList<int>? Rows, string? Error);

/// <summary>
/// The record filter. Terms are separated by spaces, and a record must pass all of them; letter case doesn't matter.
/// <list type="bullet">
/// <item>A plain word is part of the EditorID, the name or the FormID. With a colon in it, it can also be a FormKey
/// (0002B5:Starfield.esm).</item>
/// <item>With * or ?, the whole EditorID must fit (Bej*), or the whole FormID when the term is only hex digits and
/// wildcards with at least one of 0 to 9 (0002B5*).</item>
/// <item>/regex/ searches the EditorID.</item>
/// <item>edid:, name: and id: look at that field only, with the same three forms.</item>
/// <item>type:QUST and plugin:Foo.esm take the whole value; several of one of them mean any of them.</item>
/// <item>Quotes keep spaces together: name:"laser rifle".</item>
/// </list>
/// </summary>
public static class RecordFilter
{
    /// <summary>How long one regex match may take.</summary>
    static readonly TimeSpan RegexLimit = TimeSpan.FromMilliseconds(250);
    /// <summary>How many rows one thread takes at a time, and reads before it looks at cancel again.</summary>
    const int Batch = 4096;
    /// <summary>The syntax, as the window shows it to the user.</summary>
    public const string Syntax =
        "Terms are separated by spaces, and a record must pass all of them. Letter case doesn't matter.\n" +
        "word: part of the EditorID, name or FormID\n" +
        "Bej*: the whole EditorID must fit (* and ?)\n" +
        "0002B5*: the whole FormID must fit (hex, with at least one digit 0 to 9)\n" +
        "0002B5:Starfield.esm: the record with this FormKey\n" +
        "/regex/: searches the EditorID\n" +
        "edid:  name:  id:  look at that field only\n" +
        "type:QUST  plugin:Foo.esm  (several of one kind mean any of them)\n" +
        "name:\"laser rifle\": quotes keep spaces together";
    const string Fields = "edid:, name:, id:, type: or plugin:";

    enum Field { Any, EditorId, Name, FormId, Type, Plugin }

    /// <param name="Whole">a plain value must be all of the text, not a part of it</param>
    sealed record Term(Field Field, string Text, Regex? Regex, bool Whole)
    {
        public bool Fits(string? value)
        {
            if (value is null) return false;
            if (Regex != null) return Regex.IsMatch(value);
            if (HasWildcard(Text)) return FileSystemName.MatchesSimpleExpression(Text, value, ignoreCase: true);
            return Whole ? value.Equals(Text, StringComparison.OrdinalIgnoreCase) : value.Contains(Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    sealed class BadFilter(string message) : Exception(message);

    static readonly System.Buffers.SearchValues<char> HexOrWildcard = System.Buffers.SearchValues.Create("0123456789ABCDEFabcdef*?");

    static bool HasWildcard(string text) => text.AsSpan().IndexOfAny('*', '?') >= 0;

    /// <summary>Runs a filter over every record of an index. Throws OperationCanceledException when cancel is asked
    /// for.</summary>
    public static FilterResult Run(RecordIndex index, string text, FilterSwitches? switches = null, CancellationToken cancel = default)
    {
        switches ??= new();
        try
        {
            var terms = Parse(text);
            if (terms.Count == 0 && switches.Kind == RecordKind.All && switches.SelectedPlugins == null && switches.OnlyRows == null) return default;
            return new(Match(index, terms, switches, cancel), null);
        }
        catch (BadFilter e) { return new(null, e.Message); }
        catch (RegexMatchTimeoutException e)
        {
            return new(null, $"/{SafeText.OneLine(e.Pattern)}/ takes too long to match. Use a simpler expression.");
        }
    }

    /// <summary>What is wrong with a filter's text, or null: what can be told before a load order is open.</summary>
    public static string? Problem(string text)
    {
        try { Parse(text); return null; }
        catch (BadFilter e) { return e.Message; }
    }

    static List<int> Match(RecordIndex index, List<Term> terms, FilterSwitches switches, CancellationToken cancel)
    {
        var types = terms.Where(t => t.Field == Field.Type).ToList();
        var values = terms.Where(t => t.Field is not (Field.Type or Field.Plugin)).ToList();
        var plugins = Plugins(index, terms, switches);
        // a load order can have ten million rows, and on one thread they took up to 6 seconds
        var found = new List<int>[(index.Count + Batch - 1) / Batch];
        RegexMatchTimeoutException? tooSlow = null;
        // one processor stays free for the window
        var threads = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
        Parallel.For(0, found.Length, threads, (batch, loop) =>
        {
            var rows = found[batch] = [];
            try
            {
                for (int row = batch * Batch, end = Math.Min(row + Batch, index.Count); row < end; row++)
                {
                    if (switches.OnlyRows?.Contains(row) == false) continue;
                    if (types.Count > 0 && !Any(types, index.TypeOf(row))) continue;
                    if (!Held(index, row, plugins, switches.Kind)) continue;
                    if (Fits(index[row], values)) rows.Add(row);
                }
            }
            catch (RegexMatchTimeoutException e)
            {
                tooSlow = e;
                loop.Stop();
            }
        });
        if (tooSlow != null) throw tooSlow;
        return found.SelectMany(rows => rows).ToList();
    }

    static bool Any(List<Term> terms, string value)
    {
        foreach (var t in terms)
            if (t.Fits(value)) return true;
        return false;
    }

    /// <summary>The plugins that plugin: terms and the selection leave, or null when neither is used.</summary>
    static HashSet<int>? Plugins(RecordIndex index, List<Term> terms, FilterSwitches switches)
    {
        var named = terms.Where(t => t.Field == Field.Plugin).ToList();
        HashSet<int>? set = null;
        if (named.Count > 0)
        {
            set = [];
            foreach (var term in named)
            {
                var found = Enumerable.Range(0, index.PluginCount).Where(p => term.Fits(index.PluginName(p))).ToList();
                if (found.Count == 0)
                    throw new BadFilter($"no open plugin is named {SafeText.OneLine(term.Text)}. Give the file name with its ending, as the plugin list shows it.");
                set.UnionWith(found);
            }
        }
        if (switches.SelectedPlugins is { } selected)
        {
            if (set == null) set = [.. selected];
            else set.IntersectWith(selected);
        }
        return set;
    }

    /// <summary>Whether the plugins asked for hold the record, in the way the switch asks.</summary>
    static bool Held(RecordIndex index, int row, HashSet<int>? plugins, RecordKind kind)
    {
        if (plugins == null && kind == RecordKind.All) return true;
        var own = index.OwnPlugin(row);
        bool ownHere = false, otherHere = false;
        for (int i = 0, n = index.CopyCount(row); i < n; i++)
        {
            var plugin = index.CopyAt(row, i).Plugin;
            if (plugins != null && !plugins.Contains(plugin)) continue;
            if (plugin == own) ownHere = true;
            else otherHere = true;
        }
        return kind switch
        {
            RecordKind.New => plugins == null ? !otherHere : ownHere,
            RecordKind.Overrides => otherHere,
            _ => ownHere || otherHere,
        };
    }

    static bool Fits(RecordEntry entry, List<Term> terms)
    {
        if (terms.Count == 0) return true;
        string? editorId = null, name = null, formId = null;
        bool haveEditorId = false, haveName = false;
        string? EditorId() { if (!haveEditorId) (editorId, haveEditorId) = (entry.EditorId, true); return editorId; }
        string? Name() { if (!haveName) (name, haveName) = (entry.Name, true); return name; }
        // as the list shows it
        string FormId() => formId ??= entry.FormId ?? entry.FormKey.ToString();
        // the record view shows FormKeys. Only a term with a colon can be one: a plugin's name alone would fit all its records
        bool IsKey(Term t) => t.Regex == null && t.Text.Contains(':') && t.Fits(entry.FormKey.ToString());

        foreach (var t in terms)
        {
            var fits = t.Field switch
            {
                Field.EditorId => t.Fits(EditorId()),
                Field.Name => t.Fits(Name()),
                Field.FormId => t.Fits(FormId()) || IsKey(t),
                _ => t.Fits(EditorId()) || t.Fits(Name()) || t.Fits(FormId()) || IsKey(t),
            };
            if (!fits) return false;
        }
        return true;
    }

    static List<Term> Parse(string text)
    {
        var terms = new List<Term>();
        int at = 0;
        while (true)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            if (at >= text.Length) return terms;
            terms.Add(Next(text, ref at));
        }
    }

    static Term Next(string text, ref int at)
    {
        var field = Field.Any;
        int letters = at;
        while (letters < text.Length && char.IsAsciiLetter(text[letters])) letters++;
        // six hex digits that happen to be letters are the start of a FormKey, as in ABCDEF:Starfield.esm; no field is that long
        if (letters > at && letters < text.Length && text[letters] == ':' && !(letters - at == 6 && text[at..letters].All(char.IsAsciiHexDigit)))
        {
            var prefix = text[at..letters];
            field = prefix.ToLowerInvariant() switch
            {
                "edid" => Field.EditorId,
                "name" => Field.Name,
                "id" => Field.FormId,
                "type" => Field.Type,
                "plugin" => Field.Plugin,
                _ => throw new BadFilter($"there is no {SafeText.OneLine(prefix)}: field. Use {Fields}."),
            };
            at = letters + 1;
        }

        if (at < text.Length && text[at] == '/') return RegexTerm(field, text, ref at);

        string value;
        if (at < text.Length && text[at] == '"')
        {
            var end = text.IndexOf('"', at + 1);
            if (end < 0) throw new BadFilter($"the quote in {SafeText.OneLine(text[at..])} isn't closed. Add a \" at its end.");
            value = text[(at + 1)..end];
            at = end + 1;
        }
        else
        {
            var start = at;
            while (at < text.Length && !char.IsWhiteSpace(text[at])) at++;
            value = text[start..at];
        }
        // a CSV export writes 0x0026D968, and the list shows 0026D968; a shorter one can be a size in a name, as in 0x8
        if (field is Field.Any or Field.FormId && value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && value.Length is >= 8 and <= 10
            && value.AsSpan(2).IndexOfAnyExcept(HexOrWildcard) < 0) (field, value) = (Field.FormId, value[2..]);
        if (value.Length == 0)
            throw new BadFilter($"{(field == Field.Any ? "an empty pair of quotes" : $"{Label(field)}:")} needs a value after it.");

        if (field == Field.Any && HasWildcard(value))
            field = value.Any(char.IsAsciiDigit) && value.All(c => char.IsAsciiHexDigit(c) || c is '*' or '?') ? Field.FormId : Field.EditorId;
        if (field == Field.Type && !HasWildcard(value) && value.Length != 4)
            throw new BadFilter($"type:{SafeText.OneLine(value)} isn't a record type. Types have four characters, as in type:QUST.");
        return new(field, value, null, field is Field.Type or Field.Plugin);
    }

    /// <summary>A /regex/ ends at the first slash that a space or the end follows.</summary>
    static Term RegexTerm(Field field, string text, ref int at)
    {
        int end = at + 1;
        while (end < text.Length && !(text[end] == '/' && (end + 1 == text.Length || char.IsWhiteSpace(text[end + 1])))) end++;
        if (end >= text.Length)
            throw new BadFilter($"the regular expression {SafeText.OneLine(text[at..])} isn't closed. Add a / at its end.");
        var pattern = text[(at + 1)..end];
        at = end + 1;
        if (pattern.Length == 0) throw new BadFilter("// is an empty regular expression. Put something between the slashes.");
        try
        {
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexLimit);
            return new(field == Field.Any ? Field.EditorId : field, pattern, regex, false);
        }
        catch (ArgumentException e)
        {
            throw new BadFilter($"/{SafeText.OneLine(pattern)}/ isn't a regular expression: {SafeText.OneLine(e.Message)}");
        }
    }

    static string Label(Field field) => field switch { Field.EditorId => "edid", Field.FormId => "id", _ => field.ToString().ToLowerInvariant() };
}

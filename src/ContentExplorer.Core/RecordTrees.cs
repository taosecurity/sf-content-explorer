using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Records.Mapping;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>What a field's node was made from. Kept: a partial copy leaves the field out, so the value is an earlier
/// copy's.</summary>
readonly record struct FieldValue(object? Value, bool Kept)
{
    /// <summary>Stands for a value Mutagen fails on.</summary>
    public static readonly object Unreadable = new();
}

/// <summary>Record trees of an open load order, built by sf-mod-check's own code (the snapshot), so they are the same as
/// <c>sf-mod-check find --full --json</c> prints, but for the fields IsField leaves out and, in ByField, what it says there.</summary>
sealed class RecordTrees(ContentSession session)
{
    // private in the snapshot, whose files are never edited; the export tests fail when a new snapshot changes one
    static readonly Func<IMajorRecordGetter, Func<PropertyInfo, object?>, Func<IFormLinkGetter, string>, CutShort, (List<(string, string)>, Dictionary<string, (List<string>, int)>)>
        FieldsOf = typeof(FindCommand).GetMethod("FieldsOf", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<IMajorRecordGetter, Func<PropertyInfo, object?>, Func<IFormLinkGetter, string>, CutShort, (List<(string, string)>, Dictionary<string, (List<string>, int)>)>>();

    public JsonObject? Json(FormKey key, List<string> unread, out int notShown)
    {
        notShown = 0;
        if (session.Index.Find(key) is not { } entry || Nodes(entry, entry.Winner.Plugin, unread) is not { } tree) return null;
        notShown = tree.NotShown;
        return FindTree.Json(tree.Nodes);
    }

    /// <summary>The record's tree as if the load order ended with this plugin, which holds a copy of it. NotShown counts
    /// the nodes past FindTree's cap.</summary>
    public (List<TreeNode> Nodes, int NotShown)? Nodes(RecordEntry entry, int plugin, List<string> unread)
    {
        var copies = session.ReadCopies(entry, unread, plugin);
        // an earlier copy must not pass for this plugin's
        if (copies.Count == 0 || copies[^1].Plugin.Index != plugin) return null;
        var tree = Build(copies, null, false, null);
        MarkHeldInPart(copies, tree.Nodes);
        return tree;
    }

    /// <summary>The fields that a partial copy holds only part of, such as a model's light layer without its mesh. Mutagen
    /// gives the rest as empty or 0, so the tree gets a text there that says which copy has it (as FindCommand.Run does).</summary>
    static List<FieldCompare.PartOnly> MarkHeldInPart(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, List<TreeNode> tree)
    {
        var found = new List<FieldCompare.PartOnly>();
        var recs = copies.Select(c => c.Rec).ToList();
        var lastWhole = recs.FindLastIndex(r => !FieldCompare.IsPartial(r));
        foreach (var field in FieldCompare.Fields(recs[^1].GetType()))
            try { if (FieldCompare.HeldInPart(recs, field, lastWhole) is { } part) found.Add(part); }
            catch (Exception e) when (Fatal.Recoverable(e)) { } // the tree says what can't be read
        string Name(int copy) => SafeText.OneLine(copies[copy].Plugin.FileName);
        foreach (var part in found)
            foreach (var path in part.LeftOut)
                FindTree.MarkLeftOut(tree, path, $"(left out by the partial form in {Name(part.At)}; {Name(part.From)}'s copy has it)");
        return found;
    }

    /// <summary>What <c>find --full</c> collects about the record (FindCommand.FillFields), or null when its winning copy
    /// can't be read.</summary>
    /// <param name="onlyPlugins">the chosen plugins when only those and their masters are open, else null</param>
    public FindCommand.Match? Match(RecordEntry entry, List<string> unread, string? onlyPlugins)
    {
        var copies = session.ReadCopies(entry, unread);
        if (copies.Count == 0 || copies[^1].Plugin.Index != entry.Winner.Plugin) return null;
        // every entry and no long text cut in fields and entries: the user can't lift find's limits here. What is inside a value stays a count
        var match = new FindCommand.Match { Key = entry.FormKey, Copies = copies, FieldCut = new(all: true) };
        match.NotRead = session.ComponentsNotRead(entry.FormKey, copies.Select(c => c.Plugin.FileName));
        var from = new HashSet<int>();
        (match.Fields, match.Entries) = FieldsOf(match.Winner.Rec, p => FindCommand.GameValue(copies, p, from), FindLinkText, match.FieldCut);
        match.Fields.RemoveAll(f => NotFields(match.Winner.Rec.GetType()).Contains(f.Name));
        foreach (var name in NotFields(match.Winner.Rec.GetType())) match.Entries.Remove(name);
        match.FieldsFrom = from.Where(i => i != copies.Count - 1).Order().Select(i => copies[i].Plugin.FileName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        (match.Tree, match.TreeNotShown) = Build(copies, null, false, null);
        match.InPart = MarkHeldInPart(copies, match.Tree);
        match.Unused = Unused(copies);
        if (match.Winner.Rec is IDialogTopicGetter) match.Lines = TopicInfos.Collect(copies, FindLinkText, onlyPlugins);
        return match;
    }

    /// <summary>The script values that a partial copy of a quest sets and the game doesn't use, as find lists them. They are in
    /// no tree.</summary>
    public static List<(int Copy, UnusedValue Value)> Unused(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies) =>
        PartialQuest.Of(copies, PartialQuest.Say)?.InTheWinner().ToList() ?? [];

    /// <summary>A translated plugin's file names this text by its number, but the text isn't in the plugin's Strings files, or
    /// they can't be read. Mutagen gives null for it, and find's code leaves it out.</summary>
    internal static bool TextMissing(Func<ITranslatedStringGetter?> get)
    {
        try { return get() is { String: null } and IOptionalStringsKeyGetter { StringsKey: not null }; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return true; }
    }

    /// <summary>How many texts of the record, as the game uses it, are missing in this way. The lines of a topic are records
    /// of their own.</summary>
    internal static int TextsMissing(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        return FieldCompare.Fields(copies[^1].Rec.GetType()).Sum(p => In(() => FindCommand.GameValue(copies, p, null), 0));

        static int In(Func<object?> get, int depth)
        {
            object? value;
            try { value = get(); }
            catch (Exception e) when (Fatal.Recoverable(e)) { return 0; } // the tree says so
            if (value is ITranslatedStringGetter text) return TextMissing(() => text) ? 1 : 0;
            if (depth >= FindTree.MaxDepth || value is null or string or IFormLinkGetter or IMajorRecordGetter or IEnumerable<byte>) return 0;
            var type = value.GetType();
            if (value is IEnumerable list)
            {
                try { return list.Cast<object?>().Where(o => o is { } and not ValueType).Sum(o => In(() => o, depth + 1)); }
                catch (Exception e) when (Fatal.Recoverable(e)) { return 0; }
            }
            return type.IsValueType || type.Namespace?.StartsWith("Mutagen", StringComparison.Ordinal) != true ? 0
                : FieldCompare.NestedProperties(type).Sum(p => In(() => p.GetValue(value), depth + 1));
        }
    }

    /// <summary>Mutagen 0.55.0 reads this one past the end of the climate's 5-byte TNAM field: Starfield has no such value.</summary>
    const string NoSuchField = "PhaseLength";

    /// <summary>Whether a record that Mutagen reads as this class has this field. Mutagen's reading classes have a few public members that no getter
    /// interface has, because the record's definition has no such field (0.55.0): a weather's CloudTextures, 29 empty
    /// texts, and a quest's QuestSubGroupTriggerSpecs, how Mutagen finds its topics and scenes. An object mod's DataName,
    /// MaxRank and LevelTierScaledOffset aren't in its interface either, but the file has them, and Misread.Own reads
    /// them right.</summary>
    /// <param name="name">Mutagen's name, which the tree may show as another one (Misread.NameOf)</param>
    internal static bool IsField(Type record, string name) =>
        !(name == NoSuchField && record.IsAssignableTo(typeof(IClimateGetter)))
        && (record.GetInterfaces().Any(i => i.GetProperty(name) != null)
            || name is "DataName" or "MaxRank" or "LevelTierScaledOffset" && record.IsAssignableTo(typeof(IAObjectModificationGetter)));

    static readonly ConcurrentDictionary<Type, HashSet<string>> notFields = new();

    /// <summary>What IsField leaves out of such a record, by the names that the tree shows.</summary>
    static HashSet<string> NotFields(Type record) => notFields.GetOrAdd(record, static type =>
        FieldCompare.Fields(type).Where(p => !IsField(type, p.Name)).Select(p => Misread.NameOf(p)).ToHashSet());

    /// <summary>As Nodes, for the window and the search: when the record is past FindTree's cap, each top-level field
    /// gets the cap to itself, so that one long list doesn't hide the fields after it. Cut holds the nodes that are
    /// still short, with how many values each leaves out. A default that Mutagen gives for a field a partial copy leaves
    /// out doesn't hide the value of the copy that holds the field. Links get their
    /// EditorIDs from the index, whatever type of record the field may hold.</summary>
    /// <param name="madeUp">gets the nodes that show a default, because no copy the game uses holds the field</param>
    /// <param name="values">gets what each top-level field's node was made from, by the name that the node shows</param>
    /// <param name="instead">the cleaned copy that takes the place of the plugin's own, or null</param>
    public (List<TreeNode> Nodes, Dictionary<TreeNode, int> Cut)? ByField(RecordEntry entry, int plugin, List<string> unread,
        HashSet<TreeNode>? madeUp = null, Dictionary<string, FieldValue>? values = null, RecordCopy? instead = null)
    {
        var copies = session.ReadCopies(entry, unread, plugin, instead);
        if (copies.Count == 0 || copies[^1].Plugin.Index != plugin) return null;
        var (nodes, notShown) = Build(copies, null, true, madeUp, values);
        var cut = new Dictionary<TreeNode, int>();
        if (notShown == 0) return (nodes, cut);
        nodes = [];
        foreach (var field in FieldCompare.Fields(copies[^1].Rec.GetType()))
        {
            var (own, left) = Build(copies, field.Name, true, madeUp, values);
            nodes.AddRange(own);
            if (left > 0 && own.Count > 0) cut[own[^1]] = left;
        }
        return (nodes, cut);
    }

    // only: the one top-level field to build (FindTree leaves out a field whose value is null), or null for all
    // stored: for the window and the search (ByField)
    (List<TreeNode> Nodes, int NotShown) Build(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, string? only, bool stored, HashSet<TreeNode>? madeUp,
        Dictionary<string, FieldValue>? into = null)
    {
        // the copies the game uses: from the last whole one on
        var used = copies.Skip(Math.Max(0, copies.FindLastIndex(c => !FieldCompare.IsPartial(c.Rec))))
            .Select(c => c.Rec).Where(r => r.GetType() == copies[^1].Rec.GetType()).ToList();
        var values = new Dictionary<string, (PropertyInfo Field, object? Value)>();
        var tree = FindTree.Build(copies[^1].Rec, link => stored ? LinkText(link.FormKey) : FindLinkText(link), Value);
        if (madeUp != null)
            foreach (var node in tree.Nodes)
            {
                if (!values.TryGetValue(node.Name, out var from)) continue;
                if (used.All(r => StoredFields.Holds(r, from.Field) == false)) StoredFields.AddAll(node, madeUp);
                else StoredFields.AddMissing(node, from.Value, madeUp);
            }
        tree.Nodes.RemoveAll(n => NotFields(copies[^1].Rec.GetType()).Contains(n.Name));
        return tree;

        object? Value(PropertyInfo field)
        {
            if (only != null && field.Name != only) return null;
            var name = Misread.NameOf(field);
            values[name] = (field, null); // stays when reading it fails
            if (into != null) into[name] = new(FieldValue.Unreadable, false);
            var from = new HashSet<int>();
            var value = FindCommand.GameValue(copies, field, from);
            var source = copies[from.Max()].Rec; // a partial quest's scripts come from it, their values from an earlier copy
            if (stored && used.Count > 1 && StoredFields.Holds(source, field) == false
                && used.FindLast(r => StoredFields.Holds(r, field) == true) is { } holder)
                value = FieldCompare.Get(field, source = holder);
            values[name] = (field, value);
            // a partial copy without a value leaves the field out, also when no earlier copy has one
            if (into != null) into[name] = new(value, !ReferenceEquals(source, copies[^1].Rec) || (value == null && FieldCompare.IsPartial(copies[^1].Rec)));
            return value;
        }
    }

    /// <summary>The text of FindCommand.LinkText, without the link cache that needs: on a full load order the cache takes
    /// minutes and gigabytes. A link to any record type stays a FormKey, and the newest copy of a type that the link may
    /// point to gives the EditorID.</summary>
    internal string FindLinkText(IFormLinkGetter link)
    {
        var key = link.FormKey;
        if (typeof(IStarfieldMajorRecordGetter).IsAssignableTo(link.Type) || session.Index.Find(key) is not { } entry) return $"[{key}]";
        var types = LinkTypes(link.Type);
        for (int i = session.Index.CopyCount(entry.Row) - 1; i >= 0; i--)
        {
            var copy = session.Index.CopyAt(entry.Row, i);
            if (types?.Contains(copy.Type) == false) continue;
            return string.IsNullOrEmpty(copy.EditorId) ? $"[{key}]" : $"{SafeText.OneLine(copy.EditorId)} [{key}]";
        }
        return $"[{key}]";
    }

    static readonly ConcurrentDictionary<Type, HashSet<string>?> linkTypes = new();

    /// <summary>The record types that a link of this Mutagen type can be resolved to, or null for any. As
    /// Checker.AllowedSigs, which gives null for a group of types with object mods or game settings in it: each of those
    /// two is a family of Mutagen types with no record type of its own.</summary>
    internal static HashSet<string>? LinkTypes(Type link) => linkTypes.GetOrAdd(link, static link =>
    {
        static HashSet<string>? Of(Type t) => Checker.SigsOf(t)
            ?? (t == typeof(IAObjectModificationGetter) ? ["OMOD"] : t == typeof(IGameSettingGetter) ? ["GMST"] : null);
        if (!LinkInterfaceMapping.Instance.InterfaceToObjectTypes(GameCategory.Starfield).TryGetValue(link, out var group)) return Of(link);
        var each = group.Registrations.Select(r => Of(r.GetterType)).ToList();
        return each.Contains(null) ? null : each.SelectMany(s => s!).ToHashSet();
    });

    string LinkText(FormKey key) =>
        session.Index.Find(key)?.EditorId is { Length: > 0 } editorId ? $"{SafeText.OneLine(editorId)} [{key}]" : $"[{key}]";
}

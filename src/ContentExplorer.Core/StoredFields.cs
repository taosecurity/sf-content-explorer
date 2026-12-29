using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using SfModCheck;
using SfModCheck.Conflict;

namespace ContentExplorer.Core;

/// <summary>Tells a value that is in the plugin file from the default Mutagen gives for a field the file leaves out.
/// Mutagen has no public answer, so this asks the private members its own getters test first (0.55.0): for a property
/// Value these are _Value_IsSet, _ValueLocation, or the _Value or _ValueOverlay object it was read into. StoredFieldsTests goes through every
/// record class, so a Mutagen version that names them otherwise fails there.</summary>
static class StoredFields
{
    const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    static readonly ConcurrentDictionary<(Type, string), Func<object, bool>?> Known = [];

    /// <summary>Whether the file holds the field behind this property, or null when Mutagen has no member that says.</summary>
    public static bool? Holds(object owner, PropertyInfo field) =>
        Known.GetOrAdd((owner.GetType(), field.Name), static key => Test(key.Item1, key.Item2))?.Invoke(owner);

    static Func<object, bool>? Test(Type type, string name)
    {
        for (var t = type; t != null && t != typeof(object); t = t.BaseType) // private members show only on their own class
        {
            if (t.GetProperty($"_{name}_IsSet", Own) is { } isSet) return o => (bool)isSet.GetValue(o)!;
            // a male and female pair: it can have a _ValueLocation too, which Mutagen never sets
            if (t.GetField($"_{name}Overlay", Own) is { } pair) return o => pair.GetValue(o) != null;
            if (t.GetField($"_{name}Location", Own) is { } at && Nullable.GetUnderlyingType(at.FieldType) != null) return o => at.GetValue(o) != null;
            // a place inside a subrecord: asking for it fails when the subrecord isn't there
            if (t.GetProperty($"_{name}Location", Own) is { } inside) return o => Answers(inside, o);
            if (t.GetField($"_{name}", Own) is { FieldType.IsValueType: false } read) return o => read.GetValue(o) != null;
        }
        return null;
    }

    static bool Answers(PropertyInfo place, object owner)
    {
        try { place.GetValue(owner, BindingFlags.DoNotWrapExceptions, null, null, null); }
        catch (InvalidOperationException) { return false; }
        return true;
    }

    /// <summary>Adds the node and all below it.</summary>
    public static void AddAll(TreeNode node, HashSet<TreeNode> to)
    {
        to.Add(node);
        foreach (var child in node.Children ?? []) AddAll(child, to);
    }

    /// <summary>Adds the nodes below this one whose fields the file leaves out. value is what the node was made from.</summary>
    public static void AddMissing(TreeNode node, object? value, HashSet<TreeNode> to)
    {
        if (value == null || node.Children is not { Count: > 0 } children) return;
        if (value is IEnumerable list)
        {
            if (children.All(c => c.Children == null)) return;
            foreach (var (child, item) in children.Zip(list.Cast<object?>())) AddMissing(child, item, to);
            return;
        }
        var fields = FieldCompare.NestedProperties(value.GetType());
        foreach (var child in children)
        {
            if (fields.FirstOrDefault(p => p.Name == child.Name) is not { } field) continue;
            if (Holds(value, field) == false) AddAll(child, to);
            else if (child.Children != null) AddMissing(child, field.GetValue(value), to);
        }
    }
}

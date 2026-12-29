using Mutagen.Bethesda.Plugins;

namespace ContentExplorer.Core;

/// <summary>What is open and selected in the window, as a tool's command can take it. Null where there is nothing.</summary>
public sealed record OpenNow
{
    /// <summary>The path of the selected plugin, or of the one that was opened with its masters.</summary>
    public string? Plugin { get; init; }
    /// <summary>When no load order is open: the path of the one plugin that was opened with its masters, whatever is
    /// selected, and of the selected one when more were opened.</summary>
    public string? Alone { get; init; }
    /// <summary>The open mod's download or folder, when no plugin is selected.</summary>
    public string? Mod { get; init; }
    /// <summary>The open load order's Plugins.txt. With Mo2, only that says where its plugins are.</summary>
    public string? PluginsTxt { get; init; }
    public (string Folder, string Profile)? Mo2 { get; init; }
    public string? DataDir { get; init; }
    /// <summary>The record on show, and its type.</summary>
    public FormKey? Record { get; init; }
    public string? RecordType { get; init; }

    /// <param name="selected">the one plugin that is selected in the list</param>
    /// <param name="record">the record on show</param>
    public static OpenNow From(ContentSession? session, int? selected, ModContents? mod, FormKey? record, string? dataDir)
    {
        string? PathOf(int? plugin) => plugin is { } at ? session?.PathOf(at) : null;
        return new()
        {
            Plugin = PathOf(selected ?? session?.ChosenPlugin),
            Alone = session is { IsWhole: false } ? PathOf(session.ChosenPlugin ?? selected) : null,
            Mod = selected == null && mod is { Source: ModSource.Download or ModSource.Folder } ? mod.InputPath : null,
            PluginsTxt = session?.WholePluginsTxt,
            Mo2 = session?.WholeMo2,
            DataDir = dataDir,
            Record = record,
            RecordType = record is { } key ? session?.Index.Find(key)?.Type : null,
        };
    }

    /// <summary>The values a command's form starts with, by the names of its arguments and options. Each open thing goes
    /// into one place, and into an option only where the option says what to read. An option that writes, or one that
    /// makes the answer smaller, is left to the user.</summary>
    public IReadOnlyDictionary<string, string> Start(ToolCommand command)
    {
        var filled = new Dictionary<string, string>();
        var options = command.Options.Where(o => !o.Output && o.BelongsTo == null).ToList();

        var read = Put(command.Arguments, v => Takes(v, Mod) ?? Takes(v, Plugin));
        var picks = options.Where(o => command.OneOf.Any(g => g.Contains(o.Name)));
        Put(command.Arguments.Concat(picks), v => v.Accepts.Contains(ToolValueType.Record)
            && (v.RecordTypes.Count == 0 || v.RecordTypes.Contains(RecordType)) ? Record?.ToString() : null);
        Put(command.Arguments.Concat(options).Where(v => v.Required), v => v.Accepts.Contains(ToolValueType.RecordType) ? RecordType : null);
        if (Mo2 is var (folder, profile))
        {
            if (Put(options, v => v.Accepts.Contains(ToolValueType.Mo2Folder) ? folder : null) is { } mo2)
                Put(options, v => v.Name == "--profile" && v.Accepts.Contains(ToolValueType.Text) && v.Needs.Contains(mo2) ? profile : null);
        }
        else Put(options, v => v.Accepts.Contains(ToolValueType.LoadOrder) ? PluginsTxt : null);
        // a plugin with its masters is what to read in place of a load order, unless the command has it already. An option
        // that takes no plugin comes last: its folder or archive is only added to the game's load order.
        if (read == null) Put(options.OrderBy(o => !o.Accepts.Contains(ToolValueType.Plugin)), v => Takes(v, Mod) ?? Takes(v, Alone));
        Put(command.Arguments.Concat(options), v => v.Accepts.Contains(ToolValueType.DataFolder) ? DataDir : null);
        return filled;

        // fills the first place that is free and has a value for it, and gives its name
        string? Put(IEnumerable<ToolValue> places, Func<ToolValue, string?> value)
        {
            foreach (var place in places.Where(Free))
                if (value(place) is { } text)
                {
                    filled[place.Name] = text;
                    return place.Name;
                }
            return null;
        }

        bool Free(ToolValue v) => !filled.ContainsKey(v.Name)
            && (v.Needs.Count == 0 || v.Needs.Any(filled.ContainsKey))
            && !v.Excludes.Any(filled.ContainsKey) && !command.Arguments.Concat(command.Options).Any(o => filled.ContainsKey(o.Name) && o.Excludes.Contains(v.Name))
            && !command.OneOf.Any(g => g.Contains(v.Name) && g.Any(filled.ContainsKey));
    }

    /// <summary>The plugin or mod, when this place takes what it is.</summary>
    static string? Takes(ToolValue place, string? path)
    {
        if (path == null) return null;
        if (Directory.Exists(path)) return place.Accepts.Contains(ToolValueType.Folder) ? path : null;
        var ending = Path.GetExtension(path).ToLowerInvariant();
        var type = ending is ".esm" or ".esp" or ".esl" ? ToolValueType.Plugin : ToolValueType.Archive;
        return place.Accepts.Contains(type) && (place.Extensions.Count == 0 || place.Extensions.Contains(ending)) ? path : null;
    }
}

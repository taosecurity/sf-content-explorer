using System.Text.Json.Serialization;

namespace ContentExplorer.Core.Settings;

/// <summary>A filter the user kept: the box's text and the all / new / overrides switch.</summary>
public sealed record SavedFilter
{
    public string Text { get; init; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<RecordKind>))]
    public RecordKind Kind { get; init; }
}

/// <summary>The font of one pane: an installed font's name (empty: the pane's default) and a size in
/// device-independent pixels.</summary>
public sealed record PaneFont
{
    public const double MinSize = 6, MaxSize = 48;

    public string Family { get; set; } = "";
    public double Size { get; set; } = 12.5;
}

/// <summary>The user's Spriggit command-line program (empty: not set), and what an export writes.</summary>
public sealed record SpriggitSettings
{
    public string Program { get; set; } = "";
    /// <summary>JSON files in place of YAML.</summary>
    public bool Json { get; set; }
    /// <summary>The version of Spriggit's package.</summary>
    public string Version { get; set; } = Spriggit.UsualVersion;
}

/// <summary>What is remembered between runs, stored as JSON (see <see cref="SettingsStore"/>).</summary>
public sealed class AppSettings
{
    public const double MinRowSpacing = 0, MaxRowSpacing = 24;

    public bool DarkMode { get; set; } = true;

    /// <summary>Whether the Common Tasks and Why? columns show. They start closed while they have no content.</summary>
    public bool ShowTasks { get; set; }
    public bool ShowWhy { get; set; }

    /// <summary>How wide the two columns are, in device-independent pixels. A hidden one keeps its width.</summary>
    public double TasksWidth { get; set; } = 220;
    public double WhyWidth { get; set; } = 220;
    public const double MinSideWidth = 120, MaxSideWidth = 600;

    /// <summary>Main window size in device-independent pixels (0: the default), and whether it was maximized.</summary>
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>The fonts of the plugin and record lists, the record tab and the raw tab.</summary>
    public PaneFont ListFont { get; set; } = new();
    public PaneFont RecordFont { get; set; } = new();
    public PaneFont RawFont { get; set; } = new() { Size = 12 }; // so 16 bytes fit the default window

    /// <summary>The space between two rows, in every list.</summary>
    public double RowSpacing { get; set; } = 2; // rows of 19 with Segoe UI at 12.5

    /// <summary>The record list's columns: FormID in pixels (more when it needs more, see MainWindow.FitIds), then how
    /// EditorID and name share the rest.</summary>
    public double[] ListColumns { get; set; } = [84, 1, 1];

    /// <summary>The record tab's column of field names, in pixels.</summary>
    public double FieldNameWidth { get; set; } = 300;

    /// <summary>The raw tab's columns but the last, in pixels.</summary>
    public double[] RawColumns { get; set; } = [80, 70, 120, 110];

    /// <summary>The Referenced by tab's columns: FormID in pixels, then how the others share the rest.</summary>
    public double[] ReferenceColumns { get; set; } = [84, 1, 1, 1, 1];

    /// <summary>The left pane's share of the window, and the plugin list's share of the left pane (0 to 1).</summary>
    public double LeftPaneShare { get; set; } = 0.34;
    public double PluginListShare { get; set; } = 0.22;

    public List<SavedFilter> SavedFilters { get; set; } = [];

    /// <summary>The outside programs the app may run: only what the user put here is ever started.</summary>
    public SpriggitSettings Spriggit { get; set; } = new();
    /// <summary>The user's sf-mod-check program (empty: not set).</summary>
    public string SfModCheckProgram { get; set; } = "";
    /// <summary>The other tools of the Tools menu, each by its full path.</summary>
    public List<string> OtherTools { get; set; } = [];

    /// <summary>Every tool of the Tools menu, sf-mod-check first.</summary>
    public IReadOnlyList<string> AllTools() => [.. OtherTools.Prepend(SfModCheckProgram).Where(t => t.Length > 0).Distinct(ToolFinder.PathComparer)];

    /// <summary>Adds a tool that the user picked. The first sf-mod-check also becomes the one that cleaning uses.</summary>
    /// <returns>false when it was there already</returns>
    public bool AddTool(string program)
    {
        if (AllTools().Contains(program, ToolFinder.PathComparer)) return false;
        if (SfModCheckProgram.Length == 0 && Path.GetFileNameWithoutExtension(program).Equals(Cleaner.Name, StringComparison.OrdinalIgnoreCase)) SfModCheckProgram = program;
        else OtherTools.Add(program);
        return true;
    }

    /// <summary>Whether a text can name one font. Avalonia reads the other characters as lists and addresses.</summary>
    public static bool IsFontName(string? name) => !string.IsNullOrWhiteSpace(name) && name.IndexOfAny([',', '#', ':', '/', '\\']) < 0;

    /// <summary>Puts the fonts, the spacing and the widths of columns and panes back to the defaults.</summary>
    public void ResetLook()
    {
        var usual = new AppSettings();
        (ListFont, RecordFont, RawFont, RowSpacing) = (usual.ListFont, usual.RecordFont, usual.RawFont, usual.RowSpacing);
        (ListColumns, FieldNameWidth, RawColumns) = (usual.ListColumns, usual.FieldNameWidth, usual.RawColumns);
        ReferenceColumns = usual.ReferenceColumns;
        (LeftPaneShare, PluginListShare) = (usual.LeftPaneShare, usual.PluginListShare);
        (TasksWidth, WhyWidth) = (usual.TasksWidth, usual.WhyWidth);
    }

    /// <summary>Puts out-of-range values back in range and describes each change, for the log. The file can be edited by
    /// hand, so this runs after every load.</summary>
    public List<string> Normalize()
    {
        var fixes = new List<string>();
        var usual = new AppSettings();

        double Number(string name, double value, double least, double most, double instead)
        {
            if (value >= least && value <= most) return value;
            fixes.Add(FormattableString.Invariant($"{name} {value} is out of range ({least} to {most}); using the default."));
            return instead;
        }

        PaneFont Font(string name, PaneFont? font, PaneFont instead)
        {
            if (font == null) { fixes.Add($"{name} is null; using the default."); return instead; }
            if (font.Family != "" && !IsFontName(font.Family)) { fixes.Add($"{name}: '{font.Family}' isn't a font's name; using the default."); font.Family = ""; }
            font.Size = Number($"{name} size", font.Size, PaneFont.MinSize, PaneFont.MaxSize, instead.Size);
            return font;
        }

        double[] Widths(string name, double[]? widths, double[] instead)
        {
            if (widths?.Length == instead.Length && widths.All(w => w is > 0 and <= 20000)) return widths;
            fixes.Add($"{name} doesn't hold {instead.Length} widths from above 0 to 20000; using the default.");
            return instead;
        }

        WindowWidth = Number(nameof(WindowWidth), WindowWidth, 0, 20000, 0);
        WindowHeight = Number(nameof(WindowHeight), WindowHeight, 0, 20000, 0);
        ListFont = Font(nameof(ListFont), ListFont, usual.ListFont);
        RecordFont = Font(nameof(RecordFont), RecordFont, usual.RecordFont);
        RawFont = Font(nameof(RawFont), RawFont, usual.RawFont);
        RowSpacing = Number(nameof(RowSpacing), RowSpacing, MinRowSpacing, MaxRowSpacing, usual.RowSpacing);
        ListColumns = Widths(nameof(ListColumns), ListColumns, usual.ListColumns);
        FieldNameWidth = Number(nameof(FieldNameWidth), FieldNameWidth, 1, 20000, usual.FieldNameWidth);
        RawColumns = Widths(nameof(RawColumns), RawColumns, usual.RawColumns);
        ReferenceColumns = Widths(nameof(ReferenceColumns), ReferenceColumns, usual.ReferenceColumns);
        LeftPaneShare = Number(nameof(LeftPaneShare), LeftPaneShare, 0.01, 0.99, usual.LeftPaneShare);
        PluginListShare = Number(nameof(PluginListShare), PluginListShare, 0.01, 0.99, usual.PluginListShare);
        TasksWidth = Number(nameof(TasksWidth), TasksWidth, MinSideWidth, MaxSideWidth, usual.TasksWidth);
        WhyWidth = Number(nameof(WhyWidth), WhyWidth, MinSideWidth, MaxSideWidth, usual.WhyWidth);
        if (Spriggit?.Program is null) { fixes.Add("Spriggit is null or has no Program; using the defaults."); Spriggit = usual.Spriggit; }
        if (!Core.Spriggit.IsVersion(Spriggit.Version))
        {
            fixes.Add($"Spriggit: '{Spriggit.Version}' isn't a package version; using {usual.Spriggit.Version}.");
            Spriggit.Version = usual.Spriggit.Version;
        }
        if (SfModCheckProgram is null) { fixes.Add("SfModCheckProgram is null; using none."); SfModCheckProgram = ""; }
        if (OtherTools is null) { fixes.Add("OtherTools is null; using an empty list."); OtherTools = []; }
        if (OtherTools.RemoveAll(string.IsNullOrWhiteSpace) is > 0 and var empty) fixes.Add($"{empty} tool(s) without a path were left out.");
        if (SavedFilters is null) { fixes.Add("SavedFilters is null; using an empty list."); SavedFilters = []; }
        if (SavedFilters.RemoveAll(f => f?.Text is null || !Enum.IsDefined(f.Kind)) is > 0 and var bad)
            fixes.Add($"{bad} saved filter(s) without a text or with an unknown switch were left out.");
        return fixes;
    }
}

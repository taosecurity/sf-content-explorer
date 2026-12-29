using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using ContentExplorer.Core.Settings;
using SfModCheck;

namespace ContentExplorer.App;

// Theme, fonts, row spacing, and the widths of columns and panes. Settings holds them; a drag is read back when the
// window closes.
internal sealed partial class MainWindow
{
    private readonly ColumnSet _listColumns = new();
    private readonly ColumnSet _referenceColumns = new();

    /// <summary>The open "Fonts and spacing" window, or null.</summary>
    internal LookWindow? LookOpen { get; private set; }

    private void SetUpLook()
    {
        // the areas; SideColumn gives itself its own
        foreach (var (part, tint) in new (Control, string)[] { (OpenHeading, "Pink"), (LeftSide, "Green"), (RightSide, "Purple"), (TasksButton, "Blue"), (WhyButton, "Blue") })
            Tints.Give(part, tint);
        ColumnGrid.SetColumns(LeftPane, _listColumns);
        ColumnGrid.SetColumns(ReferencePane, _referenceColumns);
        DarkTheme.IsChecked = _session.Settings.DarkMode;
        DarkTheme.PropertyChanged += (_, e) =>
        {
            if (e.Property != MenuItem.IsCheckedProperty) return;
            _session.Settings.DarkMode = DarkTheme.IsChecked;
            ShowTheme();
            SaveSettings();
        };
        FontsAndSpacing.Click += (_, _) => OpenLook();
        LegendPlace.Children.Add(StateLook.Legend());
        SizeChanged += (_, _) => ShareStatusBar();
        foreach (var pane in new Control[] { LeftPane, ReferencePane }) pane.SizeChanged += (_, e) => { if (e.WidthChanged) FitIds(); };
        Narrow(FilterLine, 520);
        Narrow(RightTabs, 860);
        ShowTheme();
        ShowWidths();
        ShowFonts();
    }

    private void OpenLook()
    {
        if (LookOpen is { } open)
        {
            open.Activate();
            return;
        }
        var look = LookOpen = new LookWindow(_session.Settings, RequestedThemeVariant);
        look.Changed += ShowFonts;
        look.Reset += () =>
        {
            _session.Settings.ResetLook();
            ShowFonts();
            ShowWidths();
        };
        look.Closed += (_, _) =>
        {
            LookOpen = null;
            SaveSettings();
        };
        look.Show(this);
    }

    private void ShowTheme()
    {
        RequestedThemeVariant = _session.Settings.DarkMode ? ThemeVariant.Dark : ThemeVariant.Light;
        foreach (var small in OwnedWindows) small.RequestedThemeVariant = RequestedThemeVariant;
    }

    private void ShowFonts()
    {
        var s = _session.Settings;
        Resources["RowPadding"] = new Thickness(8, s.RowSpacing / 2);
        foreach (var part in new Control[] { PluginList, ListHeading, Records, SearchResults, NotSearched, ReferenceHeading, References, ModFiles, FileFacts, NamingRecords, NamedFiles }) SetFont(part, s.ListFont);
        SetFont(Fields, s.RecordFont);
        foreach (var part in RawView.TextParts) SetFont(part, s.RawFont, RawPane.Mono);
        FitIds();
    }

    // A font that isn't installed shows as the pane's own default.
    private static void SetFont(Control part, PaneFont font, string? usual = null)
    {
        var family = font.Family.Length == 0 ? usual : usual == null ? font.Family : $"{font.Family}, {usual}";
        if (family == null) part.ClearValue(TextElement.FontFamilyProperty);
        else TextElement.SetFontFamily(part, new FontFamily(family));
        TextElement.SetFontSize(part, font.Size);
    }

    private void ShowWidths()
    {
        var s = _session.Settings;
        _listColumns.Set([new(s.ListColumns[0]), new(s.ListColumns[1], GridUnitType.Star), new(s.ListColumns[2], GridUnitType.Star)]);
        Fields.NameWidth = s.FieldNameWidth;
        RawView.Columns.Set([.. s.RawColumns.Select(w => new GridLength(w)), GridLength.Star]);
        _referenceColumns.Set(s.ReferenceColumns.Select((w, i) => new GridLength(w, i == 0 ? GridUnitType.Pixel : GridUnitType.Star)));
        _fitted = [null, null];
        FitIds();
        ShowSideWidths();
        Share(Panes.ColumnDefinitions[0], Panes.ColumnDefinitions[2], ColumnDefinition.WidthProperty, s.LeftPaneShare);
        Share(LeftPane.RowDefinitions[0], LeftPane.RowDefinitions[2], RowDefinition.HeightProperty, s.PluginListShare);
    }

    /// <summary>The widest a FormID column gets by itself.</summary>
    internal const double WidestId = 280;

    private double?[] _fitted = [null, null]; // the width that FitIds gave each FormID column, while it isn't the one in the settings

    /// <summary>Makes the FormID columns as wide as their longest line. With a mod or chosen plugins open, the lines are
    /// FormKeys such as 0008DD:du_retrograde.esm. A load order's FormIDs get the width from the settings again. A width
    /// that the user dragged stays.</summary>
    private void FitIds()
    {
        var s = _session.Settings;
        var longest = OpenSession?.Index.PluginsWithoutFormIds.Select(p => TextWidth.Of(Records, $"DDDDDD:{SafeText.OneLine(p)}")).DefaultIfEmpty().Max() ?? 0;
        foreach (var (i, pane, columns, usual) in new (int, Control, ColumnSet, double)[] { (0, LeftPane, _listColumns, s.ListColumns[0]), (1, ReferencePane, _referenceColumns, s.ReferenceColumns[0]) })
        {
            // 12 is the space to the next column; in a narrow pane the other columns need room too
            var needed = Math.Min(longest + 12, pane.Bounds.Width > 0 ? Math.Min(WidestId, pane.Bounds.Width * 0.4) : WidestId);
            var now = columns.Widths[0].Value;
            if (now != (_fitted[i] ?? usual)) continue; // dragged
            _fitted[i] = needed > usual ? needed : null;
            columns.Set(columns.Widths.Skip(1).Prepend(new(_fitted[i] ?? usual)));
        }
    }

    // What FitIds gave a column holds for what is open, not for the next start.
    private double[] ToKeep(ColumnSet columns, int which, double usual) =>
        [_fitted[which] == columns.Widths[0].Value ? usual : columns.Widths[0].Value, .. columns.Widths.Skip(1).Select(w => w.Value)];

    /// <summary>Shares the bar at the bottom: the problems and their button come first, then the start of where the load
    /// order comes from. The legend is there only when there is room for all of it: the tooltips have its words too.</summary>
    private void ShareStatusBar()
    {
        var problems = ProblemBar.IsVisible;
        Status.MaxWidth = problems ? Math.Max(Bounds.Width * 0.35, 100) : double.PositiveInfinity;
        LegendPlace.IsVisible = RightTabs.SelectedItem == RecordTab && Fields.Comparing && Bounds.Width >= (problems ? 1500 : 1150);
    }

    /// <summary>Gives a line of controls a second line while it is narrower than this (the narrow styles in the window's file).</summary>
    private static void Narrow(Control line, double from) => line.SizeChanged += (_, e) => line.Classes.Set("narrow", e.NewSize.Width < from);

    private void KeepWidths()
    {
        var s = _session.Settings;
        KeepSideWidths();
        s.ListColumns = ToKeep(_listColumns, 0, s.ListColumns[0]);
        s.FieldNameWidth = Fields.NameWidth;
        s.RawColumns = [.. RawView.Columns.Widths.SkipLast(1).Select(w => w.Value)];
        s.ReferenceColumns = ToKeep(_referenceColumns, 1, s.ReferenceColumns[0]);
        s.LeftPaneShare = ShareOf(Panes.ColumnDefinitions[0].Width, Panes.ColumnDefinitions[2].Width);
        s.PluginListShare = ShareOf(LeftPane.RowDefinitions[0].Height, LeftPane.RowDefinitions[2].Height);
    }

    // Two panes with a splitter between them keep a share of the room, not a size, so both fit any window.
    private static void Share(AvaloniaObject first, AvaloniaObject second, AvaloniaProperty<GridLength> size, double share)
    {
        first.SetValue(size, new GridLength(share, GridUnitType.Star));
        second.SetValue(size, new GridLength(1 - share, GridUnitType.Star));
    }

    private static double ShareOf(GridLength first, GridLength second) => first.Value / (first.Value + second.Value);
}

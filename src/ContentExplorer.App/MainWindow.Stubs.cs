using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.App;

// The Common Tasks and Why? columns. They have no content yet and say so. Both start closed, and the settings keep the
// choice and the width of each.
internal sealed partial class MainWindow
{
    /// <summary>What the panes between the side columns keep of a narrow window: their own two smallest widths and the edge.</summary>
    private const double PanesNeed = 303;

    private void SetUpStubs()
    {
        var s = _session.Settings;
        var tasks = SetUpColumn(TasksColumn, TasksEdge, TasksButton, ShowTasks, s.ShowTasks, on => s.ShowTasks = on);
        var why = SetUpColumn(WhyColumn, WhyEdge, WhyButton, ShowWhy, s.ShowWhy, on => s.ShowWhy = on);
        ShowSideWidths();
        SizeChanged += (_, _) => LimitSides();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            Action? action = (e.KeyModifiers, e.Key) switch
            {
                (KeyModifiers.None, Key.F1) => ShowHelp, (KeyModifiers.None, Key.F7) => tasks, (KeyModifiers.None, Key.F8) => why,
                (KeyModifiers.Control, Key.Q) => Leave, _ => null,
            };
            if (action == null) return;
            action();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>One column with its button and its menu line, which always agree. Gives what turns it over.</summary>
    private Action SetUpColumn(SideColumn column, GridSplitter edge, ToggleButton button, MenuItem entry, bool shown, Action<bool> keep)
    {
        column.IsVisible = shown;
        button.IsChecked = entry.IsChecked = shown;
        button.IsCheckedChanged += (_, _) =>
        {
            var on = button.IsChecked == true;
            if (entry.IsChecked != on) entry.IsChecked = on;
            if (column.IsVisible == on) return;
            KeepSideWidths(); // a hidden column has no width to read
            column.IsVisible = on;
            ShowSideWidths();
            keep(on);
            _session.Log.Debug($"{column.Heading} is {(on ? "shown" : "hidden")}.");
            SaveSettings();
        };
        entry.PropertyChanged += (_, e) => { if (e.Property == MenuItem.IsCheckedProperty) button.IsChecked = entry.IsChecked; };
        edge.DragCompleted += (_, _) => _session.Log.Debug(Invariant($"{column.Heading} is {column.Bounds.Width:0} wide now."));
        return () => button.IsChecked = button.IsChecked != true;
    }

    private void ShowSideWidths()
    {
        var s = _session.Settings;
        foreach (var (column, edge, place, width) in new[] { (TasksColumn, TasksEdge, Sides.ColumnDefinitions[0], s.TasksWidth), (WhyColumn, WhyEdge, Sides.ColumnDefinitions[2], s.WhyWidth) })
        {
            edge.IsVisible = column.IsVisible;
            place.MinWidth = column.IsVisible ? AppSettings.MinSideWidth : 0;
            place.Width = new(column.IsVisible ? width : 0);
        }
        LimitSides();
    }

    private void KeepSideWidths()
    {
        if (TasksColumn.IsVisible) _session.Settings.TasksWidth = Sides.ColumnDefinitions[0].Width.Value;
        if (WhyColumn.IsVisible) _session.Settings.WhyWidth = Sides.ColumnDefinitions[2].Width.Value;
    }

    /// <summary>In a narrow window the columns shrink, so that the panes between them keep some room. The width that the
    /// user gave a column stays its own, and comes back with the room.</summary>
    private void LimitSides()
    {
        var shown = (TasksColumn.IsVisible ? 1 : 0) + (WhyColumn.IsVisible ? 1 : 0);
        var most = Math.Clamp((ClientSize.Width - PanesNeed) / Math.Max(shown, 1), AppSettings.MinSideWidth, AppSettings.MaxSideWidth);
        foreach (var place in new[] { Sides.ColumnDefinitions[0], Sides.ColumnDefinitions[2] }) place.MaxWidth = most;
    }
}

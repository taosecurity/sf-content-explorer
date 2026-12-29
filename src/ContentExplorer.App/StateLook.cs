using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using ContentExplorer.Core;

namespace ContentExplorer.App;

/// <summary>How a cell shows that a copy differs from the one it is compared with: a mark, a thin edge before it, and
/// words in the tooltip and the legend. What is the same as in the other copy is quiet, so that a difference stands
/// out without a color.</summary>
internal static class StateLook
{
    /// <summary>The states that show, in the legend's order: the mark, the tooltip's words and the legend's.</summary>
    internal static readonly IReadOnlyList<(CellState State, string Mark, string Words, string Short)> Marks =
    [
        (CellState.Changed, "≠", "changed", "changed"),
        (CellState.Added, "+", "added", "added"),
        (CellState.Missing, "−", "missing", "missing"),
        (CellState.Reordered, "↕", "same entries in another order", "other order"),
        (CellState.NotCompared, "?", "not compared", "not compared"),
        (CellState.Kept, "←", "left out of a partial form, so the earlier value stays", "kept from the earlier copy"),
    ];

    /// <summary>The cell with its mark. Cells without a mark keep its room, so that the values line up.</summary>
    /// <param name="with">the plugin whose copy it is compared with, if any</param>
    public static Border Around(Control cell, CellState state, string? with)
    {
        var (_, mark, words, _) = Marks.FirstOrDefault(m => m.State == state);
        var differs = mark != null && state != CellState.Kept;
        var sign = new TextBlock { Text = mark, Width = 15 };
        if (differs) sign.FontWeight = FontWeight.Bold;
        else sign.Classes.Add("quiet");
        DockPanel.SetDock(sign, Dock.Left);
        // the edge reaches into the space around the line, so that differences below each other make one bar
        var edge = new Border { Width = 3, Margin = new(0, -1, 4, -1), HorizontalAlignment = HorizontalAlignment.Left };
        if (differs) edge[!Border.BackgroundProperty] = new DynamicResourceExtension("Quiet");
        DockPanel.SetDock(edge, Dock.Left);
        var border = new Border { Margin = new(0, 0, 8, 0), Child = new DockPanel { Children = { edge, sign, cell } } };
        if (with != null && !differs) border.Classes.Add("same");
        if (words == null) return border;
        var tip = with == null ? words : $"{words} (compared with {with})";
        ToolTip.SetTip(border, ToolTip.GetTip(cell) is string text ? $"{tip}\n{text}" : tip);
        cell.ClearValue(ToolTip.TipProperty); // the border's has both
        return border;
    }

    public static StackPanel Legend()
    {
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        foreach (var (_, mark, words, few) in Marks)
        {
            var entry = new TextBlock { Classes = { "quiet" }, Text = $"{mark} {few}", Background = Brushes.Transparent };
            ToolTip.SetTip(entry, words);
            legend.Children.Add(entry);
        }
        return legend;
    }
}

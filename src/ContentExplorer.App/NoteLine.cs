using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace ContentExplorer.App;

/// <summary>Notes about what a pane shows, on one line, so that they take little room from it. The tooltip has all of
/// them, and so has a click on More, which is there only when the line doesn't show everything.</summary>
internal sealed class NoteLine : DockPanel
{
    private readonly Mark _mark = new() { IsVisible = false };
    private readonly TextBlock _line = new() { Classes = { "quiet" }, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _all = new() { Classes = { "quiet" }, TextWrapping = TextWrapping.Wrap };
    private readonly ScrollViewer _scroll = new() { MaxHeight = 200, IsVisible = false };
    private string _text = "";

    /// <summary>Shows all of the notes, or one line again.</summary>
    internal Button More { get; } = new() { Classes = { "problem" }, Padding = new(10, 0), Margin = new(8, 0, 0, 0), IsVisible = false };

    public NoteLine()
    {
        IsVisible = false;
        _scroll.Content = _all;
        SetDock(_mark, Dock.Left);
        SetDock(More, Dock.Right);
        More.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        Children.AddRange([_mark, More, new Panel { Children = { _line, _scroll } }]);
        More.Click += (_, _) => Open(!_scroll.IsVisible);
        SizeChanged += (_, _) => ShowMore();
    }

    /// <summary>The notes, one to a line. The line is hidden when there are none.</summary>
    public string Text
    {
        get => _text;
        set
        {
            _text = value ?? "";
            _all.Text = _text;
            _line.Text = _text.Split('\n')[0];
            ToolTip.SetTip(this, _text.Length > 0 ? _text : null);
            IsVisible = _text.Length > 0;
            Open(false);
        }
    }

    /// <summary>Whether the notes say that something is missing or needs a look.</summary>
    public bool Attention { get => _mark.IsVisible; set => _mark.IsVisible = value; }

    private int Lines => _text.Count(c => c == '\n') + 1;

    private void Open(bool all)
    {
        (_scroll.IsVisible, _line.IsVisible) = (all, !all);
        More.Content = all ? "Less" : "More";
        ShowMore();
    }

    private void ShowMore() => More.IsVisible = _scroll.IsVisible || Lines > 1 || TextWidth.Of(_line, _line.Text) > Bounds.Width - (_mark.IsVisible ? 20 : 0);
}

internal static class TextWidth
{
    /// <summary>How wide a text is in this control's font.</summary>
    public static double Of(Control like, string? text)
    {
        var (family, size) = (like.GetValue(TextBlock.FontFamilyProperty), like.GetValue(TextBlock.FontSizeProperty));
        using var layout = new TextLayout(text ?? "", new Typeface(family), size, null);
        return Math.Ceiling(layout.WidthIncludingTrailingWhitespace);
    }
}

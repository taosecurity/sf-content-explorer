using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace ContentExplorer.App;

/// <summary>A column at a side of the window that has no content yet: its title, and that it is coming.</summary>
internal sealed class SideColumn : Border
{
    internal const string Soon = "Coming soon!";

    private readonly TextBlock _heading = new() { Classes = { "head" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };

    public SideColumn()
    {
        Tints.Give(this, "Blue");
        this[!BackgroundProperty] = new DynamicResourceExtension("Panel");
        this[!BorderBrushProperty] = new DynamicResourceExtension("Edge");
        var title = new Border { Classes = { "bar" }, Child = _heading };
        DockPanel.SetDock(title, Dock.Top);
        Child = new DockPanel { Children = { title, new TextBlock { Classes = { "quiet" }, Text = Soon, Margin = new(8, 4), TextTrimming = TextTrimming.CharacterEllipsis } } };
    }

    public string? Heading { get => _heading.Text; set => _heading.Text = value; }
}

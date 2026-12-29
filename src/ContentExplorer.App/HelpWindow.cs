using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;

namespace ContentExplorer.App;

/// <summary>Help, which has no content yet. Escape closes it.</summary>
internal sealed class HelpWindow : Window
{
    public HelpWindow(ThemeVariant? theme)
    {
        Title = "Help";
        RequestedThemeVariant = theme;
        (Width, Height, CanResize, ShowInTaskbar) = (320, 120, false, false);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Content = new StackPanel
        {
            Margin = new(16), Spacing = 8,
            Children = { new TextBlock { Text = "Help", FontWeight = FontWeight.SemiBold }, new TextBlock { Classes = { "quiet" }, Text = SideColumn.Soon } },
        };
    }
}

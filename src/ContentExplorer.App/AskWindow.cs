using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace ContentExplorer.App;

/// <summary>Asks before something is done. ShowDialog gives true only when the user picks the button that does it.
/// Enter and Escape are Cancel.</summary>
internal sealed class AskWindow : Window
{
    internal Button Yes { get; }
    internal Button No { get; } = new() { Content = "Cancel", IsDefault = true };
    /// <summary>A second way to go on, or null.</summary>
    internal Button? Other { get; }
    /// <summary>The user picked Other. ShowDialog gives false then.</summary>
    internal bool OtherPicked { get; private set; }

    public AskWindow(string title, string text, string yes, ThemeVariant? theme, string? other = null)
    {
        Title = title;
        RequestedThemeVariant = theme;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Yes = new() { Classes = { "accent" }, Content = yes };
        Yes.Click += (_, _) => Close(true);
        No.Click += (_, _) => Close(false);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(false); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { Yes, No } };
        if (other != null)
        {
            Other = new() { Content = other };
            Other.Click += (_, _) =>
            {
                OtherPicked = true;
                Close(false);
            };
            buttons.Children.Insert(0, Other);
        }
        Content = new StackPanel
        {
            Margin = new(16), Spacing = 16, MaxWidth = 560,
            Children =
            {
                new ScrollViewer { MaxHeight = 400, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } },
                buttons,
            },
        };
    }
}

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using ContentExplorer.App;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>The Common Tasks and Why? columns and Help, which say that they are coming, and nothing else.</summary>
public sealed class StubTests
{
    private static List<string?> Words(Control part) => part.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

    [AvaloniaTheory]
    [InlineData("TasksColumn", "TasksButton", "ShowTasks", Key.F7, "Common Tasks")]
    [InlineData("WhyColumn", "WhyButton", "ShowWhy", Key.F8, "Why?")]
    public void A_column_starts_closed_and_its_button_key_and_menu_line_agree(string column, string button, string entry, Key key, string title)
    {
        using var order = new SessionTests.Order();
        using (var s = new OpenWindow(order))
        {
            void Is(bool open) => Assert.Equal((open, open, open), (s.Find<Control>(column).IsVisible, s.Find<ToggleButton>(button).IsChecked == true, s.Find<MenuItem>(entry).IsChecked));
            Is(false);
            s.Press(key);
            Is(true);
            Assert.Equal([title, "Coming soon!"], Words(s.Find<Control>(column)));
            s.Press(key);
            Is(false);
            s.Find<MenuItem>(entry).IsChecked = true; // what a click on it does
            Is(true);
            s.Find<ToggleButton>(button).IsChecked = false;
            Is(false);
            s.Find<ToggleButton>(button).IsChecked = true;
            Is(true);
        }
        // the choice comes back, also closed again
        using (var again = new OpenWindow(order))
        {
            Assert.True(again.Find<Control>(column).IsVisible);
            Assert.True(again.Find<ToggleButton>(button).IsChecked);
            Assert.True(again.Find<MenuItem>(entry).IsChecked);
            again.Press(key);
        }
        using var third = new OpenWindow(order);
        Assert.False(third.Find<Control>(column).IsVisible);
    }

    [AvaloniaFact]
    public void The_columns_are_at_the_two_sides()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        s.Press(Key.F7);
        s.Press(Key.F8);
        double Left(string name) => s.Find<Control>(name).Bounds.Left;
        Assert.Equal(0, Left("TasksColumn"));
        Assert.True(Left("Panes") >= s.Find<Control>("TasksColumn").Bounds.Right);
        Assert.True(Left("WhyColumn") >= s.Find<Control>("Panes").Bounds.Right);
    }

    /// <summary>The user, 2026-12-28: "Can you make the Tasks and Why colums resizable?"</summary>
    [AvaloniaFact]
    public void A_column_keeps_the_width_it_was_dragged_to()
    {
        using var order = new SessionTests.Order();
        static (double, double) Widths(OpenWindow s) => (s.Find<Control>("TasksColumn").Bounds.Width, s.Find<Control>("WhyColumn").Bounds.Width);
        static void Drag(OpenWindow s, string edge, double x) => LookTests.Drag(s.W, s.Find<GridSplitter>(edge), x, 0);
        using (var s = new OpenWindow(order, 1600, 800))
        {
            Assert.False(s.Find<Control>("TasksEdge").IsVisible);
            s.Press(Key.F7);
            s.Press(Key.F8);
            Assert.Equal((220, 220), Widths(s));
            Drag(s, "TasksEdge", 60);
            Drag(s, "WhyEdge", -80);
            Assert.Equal((280, 300), Widths(s));
            Assert.Equal((280, 1300), (s.Find<Control>("Panes").Bounds.Left, s.Find<Control>("Panes").Bounds.Right));

            // hidden, a column takes no room; shown again, it is as wide as before
            s.Press(Key.F7);
            Assert.Equal((0, 1300), (s.Find<Control>("Panes").Bounds.Left, s.Find<Control>("Panes").Bounds.Right));
            s.Press(Key.F7);
            s.Find<ToggleButton>("WhyButton").IsChecked = false;
            s.Find<MenuItem>("ShowWhy").IsChecked = true;
            s.Draw();
            Assert.Equal((280, 300), Widths(s));
            s.Press(Key.F8); // hidden at the end
        }
        using (var again = new OpenWindow(order, 1600, 800))
        {
            again.Press(Key.F8);
            Assert.Equal((280, 300), Widths(again));
            Drag(again, "TasksEdge", -500);
            Drag(again, "WhyEdge", -900);
            Assert.Equal((AppSettings.MinSideWidth, AppSettings.MaxSideWidth), Widths(again));

            again.Find<MenuItem>("FontsAndSpacing").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            again.W.LookOpen!.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            again.Draw();
            Assert.Equal((220, 220), Widths(again));
        }
    }

    [AvaloniaFact]
    public void In_a_narrow_window_the_columns_shrink_and_come_back()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order, 1600, 800);
        s.Press(Key.F7);
        s.Press(Key.F8);
        LookTests.Drag(s.W, s.Find<GridSplitter>("TasksEdge"), 180, 0);
        double Width(string name) => s.Find<Control>(name).Bounds.Width;
        Assert.Equal(400, Width("TasksColumn"));
        s.W.Width = 700;
        s.Draw();
        Assert.True(Width("Panes") >= 300, $"{Width("Panes")}");
        Assert.True(s.Find<Control>("WhyColumn").Bounds.Right <= 700.5);
        s.W.Width = 1600;
        s.Draw();
        Assert.Equal((400, 220), (Width("TasksColumn"), Width("WhyColumn")));
    }

    [AvaloniaFact]
    public void Help_is_the_last_menu_and_F1_opens_one_small_window()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        var help = s.Find<MenuItem>("HelpMenu");
        Assert.Same(help, ((Menu)help.Parent!).Items[^1]);

        s.Press(Key.F1);
        var window = s.W.HelpOpen!;
        Assert.Equal("Help", window.Title);
        Assert.Equal(["Help", "Coming soon!"], Words(window));
        s.Press(Key.F1);
        Assert.Same(window, Assert.Single(s.W.OwnedWindows));
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        Assert.Null(s.W.HelpOpen);

        s.Find<MenuItem>("OpenHelp").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.NotNull(s.W.HelpOpen);
    }
}

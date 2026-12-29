using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;

namespace ContentExplorer.Tests;

/// <summary>Settings that can't be written: the window says so, because the next start has the old ones.</summary>
public sealed class NotSavedTests
{
    /// <summary>A folder where the temporary file goes: nothing can be written, on Windows or Linux.</summary>
    private static string Block(OpenWindow s) => Directory.CreateDirectory(s.SettingsFile + ".tmp").FullName;

    [AvaloniaTheory]
    [InlineData("theme")]
    [InlineData("fonts")]
    [InlineData("column")]
    public void The_window_says_so_when_something_was_changed(string what)
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        void Change()
        {
            switch (what)
            {
                case "theme": s.Find<MenuItem>("DarkTheme").IsChecked = !s.Find<MenuItem>("DarkTheme").IsChecked; break;
                case "column": s.Press(Avalonia.Input.Key.F7); break;
                default:
                    s.Find<MenuItem>("FontsAndSpacing").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    s.W.LookOpen!.Close();
                    break;
            }
            s.Draw();
        }
        Change();
        Assert.False(s.Find<Control>("Messages").IsVisible);
        var blocked = Block(s);
        Change();
        Assert.True(s.Find<Control>("Messages").IsEffectivelyVisible);
        var said = s.Find<TextBlock>("MessageText").Text;
        Assert.StartsWith("The settings can't be saved", said);
        Assert.Contains(s.SettingsFile, said);
        Directory.Delete(blocked);
    }

    [AvaloniaFact]
    public void Closing_asks_first_and_then_closes()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        var asked = new List<string>();
        var answer = false;
        s.W.Asker = (text, yes) =>
        {
            asked.Add($"{yes}: {text}");
            return Task.FromResult(answer);
        };
        var blocked = Block(s);
        s.W.Close();
        s.Draw();
        Assert.True(s.W.IsVisible);
        Assert.StartsWith("Close anyway: The settings can't be saved", Assert.Single(asked));
        Assert.Contains(s.SettingsFile, asked[0]);

        answer = true;
        s.W.Close();
        s.Draw();
        Assert.False(s.W.IsVisible);
        Assert.Equal(2, asked.Count);
        Directory.Delete(blocked);
    }

    [AvaloniaFact]
    public void A_file_that_can_be_written_closes_without_a_question()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        s.W.Asker = (_, _) => throw new InvalidOperationException("asked");
        s.W.Close();
        Assert.False(s.W.IsVisible);
        Assert.True(File.Exists(s.SettingsFile));
    }
}

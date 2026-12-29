using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;

[assembly: AvaloniaTestApplication(typeof(ContentExplorer.Tests.HeadlessApp))]

namespace ContentExplorer.Tests;

/// <summary>The app's own styles in headless Avalonia, with real Skia rendering.</summary>
public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class WindowTests : Sandbox
{
    private MainWindow Window()
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        return new MainWindow(new AppSession(new CliOptions(), Logger.Null, store, store.Load()));
    }

    [AvaloniaFact]
    public void Every_window_has_the_icon_and_the_colors_of_the_theme()
    {
        foreach (var window in new Avalonia.Controls.Window[] { Window(), new HelpWindow(ThemeVariant.Dark), new TextWindow("About", "Text", ThemeVariant.Dark, _ => { }), new LookWindow(new(), ThemeVariant.Dark), new AskWindow("Ask", "Really?", "Yes", ThemeVariant.Dark) })
        {
            window.Show();
            Assert.NotNull(window.Icon);
            Assert.Equal(Color.Parse("#1B1F27"), Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_main_button_is_blue_only_while_it_can_be_clicked()
    {
        var button = new Avalonia.Controls.Button { Classes = { "accent" }, Content = "Run" };
        var w = new Avalonia.Controls.Window { Content = button, RequestedThemeVariant = ThemeVariant.Dark };
        w.Show();
        (Color, Color) Look()
        {
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            var face = button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First();
            return (((ISolidColorBrush)face.Background!).Color, ((ISolidColorBrush)face.Foreground!).Color);
        }
        Assert.Equal((Color.Parse("#3A5F80"), Colors.White), Look());
        button.IsEnabled = false;
        var (back, text) = Look();
        Assert.NotEqual(Color.Parse("#3A5F80"), back);
        Assert.NotEqual(Colors.White, text);
        w.Close();
    }

    [AvaloniaFact]
    public void An_empty_window_opens_with_the_product_name()
    {
        var w = Window();
        w.Show();
        Assert.True(w.IsVisible);
        Assert.Equal(ProductInfo.Name, w.Title);
        Assert.Equal(ThemeVariant.Dark, w.ActualThemeVariant);
        w.Close();
    }

    [AvaloniaFact]
    public void Size_and_theme_come_back_after_a_restart()
    {
        var first = Window();
        first.Show();
        first.Width = 900;
        first.Height = 650;
        Dispatcher.UIThread.RunJobs();
        first.Close();
        string file = Path.Combine(Dir, "cfg", "settings.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"DarkMode\": true", "\"DarkMode\": false"));

        var second = Window();
        second.Show();
        Assert.Equal((900d, 650d), (second.Width, second.Height));
        Assert.Equal(ThemeVariant.Light, second.ActualThemeVariant); // a saved choice is kept
        second.Close();
    }
}

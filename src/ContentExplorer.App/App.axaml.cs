using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace ContentExplorer.App;

internal sealed partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Tints.Give(Resources, "Base");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var session = AppSession.Current;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(session);
            // Which windowing backend won, so a Linux log shows whether the fallback was used.
            session.Log.Info($"Display: the window uses {window.PlatformImpl?.GetType().FullName ?? "an unknown backend"}.");
            desktop.MainWindow = window;
            // The open runs in the background once the window shows, so the window is there while it works.
            window.Opened += async (_, _) => await window.OpenAsync(MainWindow.InputFrom(session.Options));
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        }
        base.OnFrameworkInitializationCompleted();
    }
}

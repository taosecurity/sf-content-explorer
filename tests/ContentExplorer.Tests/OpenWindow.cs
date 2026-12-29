using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda.Plugins;

namespace ContentExplorer.Tests;

/// <summary>The main window on a made-up load order. It closes at the end of the test.</summary>
internal sealed class OpenWindow : IDisposable
{
    private readonly SessionTests.Order _order;

    public MainWindow W { get; }
    public string SettingsFile => Path.Combine(_order.Dir, "cfg", "settings.json");

    public OpenWindow(SessionTests.Order order, double width = 1200, double height = 800)
    {
        _order = order;
        var store = new SettingsStore(new AppPaths(Path.Combine(order.Dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        W = new(new AppSession(new CliOptions { DataDir = order.Data }, Logger.Null, store, store.Load())) { Width = width, Height = height };
        W.Show();
        Draw();
    }

    public void Dispose() => W.Close();

    public T Find<T>(string name) where T : Control => ControlExtensions.FindControl<T>(W, name)!;
    public RecordGrid Fields => Find<RecordGrid>("Fields");
    public RawPane Raw => Find<RawPane>("RawView");
    public TabControl Tabs => Find<TabControl>("RightTabs");

    public void Draw(Window? window = null)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            (window ?? W).UpdateLayout();
        }
    }

    public void Click(string name)
    {
        Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw();
    }

    public void Press(Key key, KeyModifiers with = KeyModifiers.None)
    {
        W.KeyPress(key, (RawInputModifiers)with, PhysicalKey.None, null);
        Draw();
    }

    public async Task Open(FormKey? record = null, params string[] plugins)
    {
        await W.OpenAsync(plugins.Length > 0 ? new() { DataDir = _order.Data, Plugins = [.. plugins.Select(_order.PluginFile)] } : new() { DataDir = _order.Data, PluginsTxt = _order.PluginsTxt });
        await W.Filtering;
        Draw();
        if (record is { } key) await Go(key);
    }

    public async Task Go(FormKey key)
    {
        W.Go(key);
        await W.Viewing;
        Draw();
        await W.Rawing;
        Draw();
    }

    public async Task ShowTab(string name)
    {
        Tabs.SelectedItem = Find<TabItem>(name);
        Draw();
        await W.Rawing;
        Draw();
    }
}

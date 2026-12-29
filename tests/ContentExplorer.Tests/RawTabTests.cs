using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ContentExplorer.App;
using ContentExplorer.Core;
using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>The window's raw tab, on made-up plugins (SessionTests.Order).</summary>
public sealed class RawTabTests
{
    private static MainWindow Window(string dir)
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(dir, "cfg"), Path.DirectorySeparatorChar), Logger.Null);
        var window = new MainWindow(new AppSession(new CliOptions(), Logger.Null, store, store.Load()));
        window.Show();
        return window;
    }

    private sealed class CloseAtEnd(MainWindow w) : IDisposable { public void Dispose() => w.Close(); }

    private static T Find<T>(MainWindow w, string name) where T : Control => ControlExtensions.FindControl<T>(w, name)!;
    private static RawPane Raw(MainWindow w) => Find<RawPane>(w, "RawView");
    private static TabControl Tabs(MainWindow w) => Find<TabControl>(w, "RightTabs");
    private static bool OnRaw(MainWindow w) => Tabs(w).SelectedItem == Find<TabItem>(w, "RawTab");

    private static async Task Settle(MainWindow w)
    {
        await w.Viewing;
        Dispatcher.UIThread.RunJobs();
        await w.Rawing;
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    private static async Task Open(MainWindow w, SessionTests.Order order)
    {
        await w.OpenAsync(new() { DataDir = order.Data, PluginsTxt = order.PluginsTxt });
        await w.Filtering;
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
    }

    [AvaloniaFact]
    public async Task The_tab_shows_the_record_of_the_view_and_any_copy_of_it()
    {
        using var order = new SessionTests.Order();
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);

        w.Go(order.Misc);
        await Settle(w);
        Assert.Null(Raw(w).Lines); // not read until the tab is opened

        Tabs(w).SelectedItem = Find<TabItem>(w, "RawTab");
        await Settle(w);
        Assert.Equal(["SePatch.esm (wins)", "SeBase.esm"], Raw(w).Copies.ItemsSource!.Cast<string>());
        Assert.Contains("A partial copy", Raw(w).Status);
        Assert.DoesNotContain(Raw(w).Lines!, l => l.Signature == "FULL");
        var shown = Raw(w).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("OBND", shown);
        Assert.Contains("decoded", shown);

        Raw(w).Copies.SelectedIndex = 1;
        await Settle(w);
        Assert.Contains(Raw(w).Lines!, l => l.Signature == "FULL");
        Assert.DoesNotContain("A partial copy", Raw(w).Status);
        Assert.True(OnRaw(w)); // picking in the tab's lists doesn't leave it

        // another record starts from its winning copy
        w.Go(order.Setting);
        await Settle(w);
        Assert.Equal(["SeBase.esm"], Raw(w).Copies.ItemsSource!.Cast<string>());
        Assert.Contains("GMST", Raw(w).Status);

        // a slow read that a newer one overtakes changes nothing
        using var release = new ManualResetEventSlim();
        var viewer = w.RawViewer;
        w.RawViewer = (session, key, copy, cancel) =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return viewer(session, key, copy, CancellationToken.None);
        };
        w.Go(order.Quest);
        var late = w.Rawing;
        w.RawViewer = viewer;
        w.Go(order.Setting);
        await Settle(w);
        release.Set();
        await late;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("GMST", Raw(w).Status);

        // another open empties the tab
        await Open(w, order);
        Assert.Null(Raw(w).Lines);
        Assert.False(Raw(w).Copies.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_record_Mutagen_cannot_read_opens_on_the_tab_with_the_reason()
    {
        using var order = new SessionTests.Order();
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Append(("BFCB", [])));
        var w = Window(order.Dir);
        using var closed = new CloseAtEnd(w);
        await Open(w, order);

        w.Go(order.Light);
        await Settle(w);
        Assert.True(OnRaw(w));
        Assert.Contains("Not read in full: Mutagen can't read this record (", Raw(w).Status);
        Assert.Contains(Raw(w).Lines!, l => l.Signature == "BFCB" && l.Mark == "not decoded");

        // the next record that can be read goes back to the record tab
        w.Go(order.Misc);
        await Settle(w);
        Assert.False(OnRaw(w));
        w.Close();
    }
}

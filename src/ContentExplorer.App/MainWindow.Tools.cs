using Avalonia.Controls;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.App;

// The tools of the Tools menu, each in a window of its own. They work with no load order open.
internal sealed partial class MainWindow
{
    private readonly List<MenuItem> _toolEntries = [];

    /// <summary>The open tool windows, by the tool's path.</summary>
    internal Dictionary<string, ToolWindow> ToolsOpen { get; } = [];

    private void SetUpTools()
    {
        AddTool.Click += (_, _) => OpenPrograms();
        ShowTools();
    }

    /// <summary>Puts one entry for each tool in Settings into the menu.</summary>
    private void ShowTools()
    {
        foreach (var entry in _toolEntries) ToolsMenu.Items.Remove(entry);
        _toolEntries.Clear();
        var tools = _session.Settings.AllTools();
        static string Name(string tool) => Path.GetFileNameWithoutExtension(tool);
        foreach (var tool in tools)
        {
            var alone = tools.Count(t => Name(t).Equals(Name(tool), StringComparison.OrdinalIgnoreCase)) == 1;
            var shown = SafeText.OneLine(alone ? Name(tool) : $"{Name(tool)} ({Path.GetDirectoryName(tool)})");
            var entry = new MenuItem { Header = shown.Replace("_", "__") + "..." }; // one _ marks a key in a menu
            ToolTip.SetTip(entry, SafeText.OneLine(tool));
            entry.Click += (_, _) => OpenTool(tool);
            _toolEntries.Add(entry);
            ToolsMenu.Items.Insert(ToolsMenu.Items.IndexOf(AddTool), entry);
        }
    }

    private void OpenTool(string tool)
    {
        if (ToolsOpen.TryGetValue(tool, out var open))
        {
            open.Activate();
            return;
        }
        var window = ToolsOpen[tool] = new ToolWindow(tool, RequestedThemeVariant, _session.Log, WhatIsOpen, () => OpenSession, () => OpenMod, GoIfOpen, OpenBesideAsync);
        window.Closed += (_, _) => ToolsOpen.Remove(tool);
        window.Show(this);
    }

    /// <summary>Shows a record that a tool listed. False when the open load order doesn't have it.</summary>
    private bool GoIfOpen(FormKey key)
    {
        if (OpenSession?.Index.Find(key) == null) return false;
        Go(key);
        return true;
    }

    /// <summary>Shows a new copy of an open plugin in the record view, beside the plugin's own. Gives what to tell the user.</summary>
    private async Task<string> OpenBesideAsync(string original, string file)
    {
        if (OpenSession is not { } session) return $"{SafeText.OneLine(original)} isn't open now. Open it first.";
        try { await Task.Run(() => session.OpenBeside(original, file)); }
        catch (SessionException e)
        {
            _session.Log.Warning(e.Message);
            return e.Message;
        }
        catch (OperationCanceledException) { return "It wasn't opened, because the load order was closed."; }
        if (OpenSession == session && _at >= 0) Load(_history[_at]);
        return "It is open beside the original: pick one of the plugin's records in the main window to see both."
            + (OperatingSystem.IsWindows() ? " You can copy the file now, and move it after you open something else or close the main window." : "");
    }

    private OpenNow WhatIsOpen() => OpenNow.From(OpenSession, PluginList.Selection.SelectedIndexes is [var one] ? one : null, OpenMod,
        _at >= 0 ? _history[_at] : null, KnownDataDir);
}

using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using ContentExplorer.Core;
using ContentExplorer.Core.Logging;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.App;

/// <summary>One tool of the Tools menu: its commands on the left, the picked one's form on the right, and the command line
/// the form makes at the bottom. Two more tabs hold a box for typed arguments and the last run. It asks the tool for its
/// command list when it opens, which is after a click on the tool's entry in the menu, and starts nothing else by itself.</summary>
internal sealed partial class ToolWindow : Window
{
    private readonly string _program, _name;
    private readonly Func<OpenNow> _open;
    private readonly Func<ContentSession?> _session;
    private readonly Func<ModContents?> _mod;
    private readonly Func<FormKey, bool> _go;
    private readonly Func<string, string, Task<string>> _beside;
    private readonly Logger _log;
    private readonly CancellationTokenSource _closing = new();
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Margin = new(16, 12) };
    private readonly DockPanel _body = new() { IsVisible = false };
    private readonly StackPanel _heading = new() { Spacing = 4 };
    private readonly ScrollViewer _form = new() { Margin = new(0, 12) };

    internal TabControl Tabs { get; } = new();
    internal TabItem CommandsTab { get; } = new() { Header = "Commands" };
    internal TabItem TypedTab { get; } = new() { Header = "Run with arguments" };
    internal TabItem ResultTab { get; } = new() { Header = "Last run" };
    internal ListBox Commands { get; } = new() { Width = 320 };
    /// <summary>The picked command's form, or null.</summary>
    internal ToolForm? Form { get; private set; }
    /// <summary>The command line to copy, or what is missing or wrong.</summary>
    internal SelectableTextBlock Line { get; } = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    internal Button Copy { get; } = new() { Content = "Copy" };
    internal Button StartOver { get; } = new() { Content = "Start over" };
    internal string? Message => _message.IsVisible ? _message.Text : null;

    /// <summary>The question for the tool's list; it ends when the window shows the answer.</summary>
    internal Task Asking { get; }

    /// <summary>Asks for a path for this value, a folder or a file; null when the user cancels. A test puts its own here.</summary>
    internal Func<ToolValue, bool, Task<string?>> Picker { get; set; }

    /// <summary>Puts a text on the clipboard. A test puts its own here.</summary>
    internal Func<string, Task> Copier { get; set; }
    /// <summary>The newest copy to the clipboard.</summary>
    internal Task Copying { get; private set; } = Task.CompletedTask;

    /// <param name="open">what is open in the main window now</param>
    /// <param name="session">the open load order now, or null</param>
    /// <param name="mod">the open mod now, or null</param>
    /// <param name="go">shows a record in the main window; false when what is open there doesn't have it</param>
    /// <param name="beside">shows a new copy of an open plugin beside it: the plugin, the copy, and what to tell the user</param>
    public ToolWindow(string program, ThemeVariant? theme, Logger log, Func<OpenNow> open, Func<ContentSession?> session,
        Func<ModContents?> mod, Func<FormKey, bool> go, Func<string, string, Task<string>> beside)
    {
        (_program, _open, _session, _mod, _go, _beside, _log) = (program, open, session, mod, go, beside, log);
        (Picker, Asker, Browser) = (PickPath, Ask, file => Launcher.LaunchFileInfoAsync(new(file)));
        Copier = text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
        var name = _name = SafeText.OneLine(Path.GetFileNameWithoutExtension(program));
        Title = name;
        RequestedThemeVariant = theme;
        (Width, Height, MinWidth, MinHeight) = (1000, 700, 600, 300);
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Commands.ItemTemplate = new FuncDataTemplate<ToolCommand>((command, _) => command == null ? null : Entry(command, name));
        Commands.SelectionChanged += (_, _) => ShowForm();
        StartOver.Click += (_, _) => ShowForm();
        ToolTip.SetTip(StartOver, "Empties the form and fills in what is open now");
        Copy.Click += (_, _) => Copying = CopyAsync(Copy, "Copy", Line.Text ?? "");
        KeyDown += (_, e) => { if (e.Key == Key.Escape && _running == null) Close(); }; // a run is stopped by its own button
        Run.Click += (_, _) => Running = RunFormAsync();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(12, 0, 0, 0), Children = { Run, Copy, StartOver } };
        DockPanel.SetDock(buttons, Dock.Right);
        var bottom = new DockPanel { Children = { buttons, new ScrollViewer { MaxHeight = 120, Content = Line } } };
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(_heading, Dock.Top);
        DockPanel.SetDock(Commands, Dock.Left);
        _body.Children.AddRange([Commands, new DockPanel { Margin = new(16, 12), Children = { _heading, bottom, _form } }]);
        DockPanel.SetDock(_message, Dock.Top);
        (CommandsTab.Content, TypedTab.Content, ResultTab.Content) = (_body, TypedPage(), ResultPage());
        Tabs.ItemsSource = new[] { CommandsTab, TypedTab, ResultTab };
        Content = new DockPanel { Children = { _message, Tabs } };

        Closed += (_, _) =>
        {
            _closing.Cancel(); // stops the tool if it is still answering or running
            try { _work.Wait(TimeSpan.FromSeconds(10)); } // so that it is gone before the program ends
            catch (AggregateException) { } // the run's own catch says how it ended
        };
        _message.Text = $"Asking {name} for its commands...";
        Asking = AskAsync(name, log);
    }

    private async Task AskAsync(string name, Logger log)
    {
        var token = _closing.Token;
        CommandList list;
        log.Info($"Asking {_program} for its command list.");
        try { list = await Task.Run(() => CommandList.Ask(_program, token), token); }
        catch (OperationCanceledException) { return; } // the window is closed
        catch (SessionException e)
        {
            log.Warning($"{name} can't be asked: {e.Message}");
            _message.Text = $"{e.Message} Check its path in Settings, Outside programs.";
            ShowNoCommands();
            return;
        }
        if (token.IsCancellationRequested) return;
        foreach (var left in list.LeftOut) log.Warning(left);
        if (list.State != ListState.Read)
        {
            log.Warning($"{name}: {list.Why}");
            _message.Text = list.Why + (list.State == ListState.Newer ? $" See if there is a newer version of {ProductInfo.Name}." : " See if there is a newer version of the tool.");
            ShowNoCommands();
            return;
        }
        log.Info($"{list.Tool} {list.ToolVersion} has {list.Commands.Count} command(s).");
        Title = $"{list.Tool} {list.ToolVersion}";
        _message.IsVisible = list.LeftOut.Count > 0;
        _message.Text = $"{list.LeftOut.Count} of the tool's commands can't be shown here. The log says why: {log.FilePath}";
        _body.IsVisible = true;
        Commands.ItemsSource = list.Commands;
        Commands.SelectedIndex = 0;
    }

    /// <summary>Without a list, only typed arguments are left.</summary>
    private void ShowNoCommands()
    {
        CommandsTab.IsVisible = false;
        if (Tabs.SelectedItem == CommandsTab) Tabs.SelectedItem = TypedTab;
    }

    /// <summary>What a command writes, in a few words, or null for nothing.</summary>
    internal static string? Mark(ToolCommand command) => command.Writes switch
    {
        ToolWrites.Nothing => null,
        ToolWrites.File => "writes a file",
        ToolWrites.Folder => "writes a folder",
        _ => "may write files",
    };

    private static string NameOf(ToolCommand command, string tool) => command.Name.Length > 0 ? command.Name : tool;

    private static StackPanel Entry(ToolCommand command, string tool)
    {
        var top = new DockPanel();
        if (Mark(command) is { } mark)
        {
            var writes = new TextBlock { Text = mark, FontStyle = FontStyle.Italic, Margin = new(8, 0, 0, 0) };
            DockPanel.SetDock(writes, Dock.Right);
            top.Children.Add(writes);
        }
        top.Children.Add(new TextBlock { Text = NameOf(command, tool), FontWeight = FontWeight.SemiBold });
        return new() { Children = { top, ToolField.Small(command.Summary) } };
    }

    /// <summary>A new form for the picked command, filled from what is open now.</summary>
    private void ShowForm()
    {
        if (Commands.SelectedItem is not ToolCommand command) return;
        Form = new(command, _open().Start(command), (of, folder) => Picker(of, folder), Update);
        _heading.Children.Clear();
        _heading.Children.Add(new TextBlock { Text = NameOf(command, _name) + (Mark(command) is { } mark ? $" ({mark})" : ""), FontSize = 14, FontWeight = FontWeight.SemiBold });
        _heading.Children.Add(new TextBlock { Text = command.Help ?? command.Summary, TextWrapping = TextWrapping.Wrap });
        _form.Content = Form;
        _form.Offset = default;
        Update();
    }

    /// <summary>Shows the command line that the form makes now, or the first thing that is missing or wrong.</summary>
    private void Update()
    {
        if (Form is not { } form || Commands.SelectedItem is not ToolCommand command) return;
        var problem = Problem(command, form.Read(), out var args);
        Run.IsEnabled = problem == null && _running == null; // a line that can't be copied can still be run
        string? line = null;
        if (problem == null && (line = CommandLineOf.Copied(_program, args!, out var why)) == null) problem = $"This can't be copied as one line: {why}.";
        Line.Text = line ?? problem;
        Copy.IsEnabled = line != null;
    }

    /// <summary>Why the command can't run with this, or null with its arguments.</summary>
    private string? Problem(ToolCommand command, IReadOnlyList<Given> given, out IReadOnlyList<string>? args)
    {
        args = CommandLineOf.Args(command, given, out var problem);
        return problem ?? ToolOutput.Problem(command, given, _session(), _mod());
    }

    /// <summary>Copies a text, and says on the button when that fails: another program can hold the clipboard.</summary>
    private async Task CopyAsync(Button button, string label, string text)
    {
        try
        {
            await Copier(text);
            button.Content = label;
        }
        catch (Exception e)
        {
            _log.Error("Copying to the clipboard failed", e);
            button.Content = "Not copied. Try again";
        }
    }

    private async Task<string?> PickPath(ToolValue of, bool folder)
    {
        var title = $"Pick {of.Name}";
        if (folder) return (await StorageProvider.OpenFolderPickerAsync(new() { Title = title })) is [var picked, ..] ? picked.TryGetLocalPath() : null;
        var kinds = of.Extensions.Count == 0 ? null : new[] { new FilePickerFileType("Files it takes") { Patterns = of.Extensions.Select(e => "*" + e).ToList() } };
        if (of.Output) return (await StorageProvider.SaveFilePickerAsync(new() { Title = title, FileTypeChoices = kinds }))?.TryGetLocalPath();
        return (await StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = kinds })) is [var file, ..] ? file.TryGetLocalPath() : null;
    }
}

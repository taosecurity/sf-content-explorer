using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ContentExplorer.Core;
using ContentExplorer.Core.Settings;
using SfModCheck;

namespace ContentExplorer.App;

/// <summary>The outside programs the app may run. Each change goes into the settings at once; what can't be used is said
/// under it.</summary>
internal sealed class ProgramsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SpriggitSettings _spriggit;
    private readonly CancellationTokenSource _closing = new();
    private readonly TextBlock _wrong = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };

    internal TextBox Program { get; } = new() { PlaceholderText = "The full path of Spriggit.CLI" };
    internal Button Browse { get; } = new() { Content = "Browse..." };
    internal ComboBox Format { get; } = new() { ItemsSource = new[] { "YAML", "JSON" } };
    internal TextBox Version { get; } = new() { Width = 220 };
    internal TextBox SfModCheck { get; } = new() { PlaceholderText = "The full path of sf-mod-check" };
    internal Button BrowseSfModCheck { get; } = new() { Content = "Browse..." };
    internal ListBox Tools { get; } = new() { MaxHeight = 130, SelectionMode = SelectionMode.Multiple };
    internal Button Add { get; } = new() { Content = "Add..." };
    internal Button Remove { get; } = new() { Content = "Remove", IsEnabled = false };
    internal Button Find { get; } = new() { Content = "Find tools..." };
    /// <summary>What "Find tools..." found, a check box for each.</summary>
    internal StackPanel Found { get; } = new();
    internal Button AddFound { get; } = new() { Content = "Add the ticked ones", IsVisible = false };
    internal TextBlock FoundText { get; } = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    /// <summary>The newest search for tools; it ends when the window shows what it found.</summary>
    internal Task Finding { get; private set; } = Task.CompletedTask;
    /// <summary>A tool came into the settings, or left them.</summary>
    internal event Action? ToolsChanged;
    internal string? Wrong => _wrong.IsVisible ? _wrong.Text : null;

    /// <param name="pick">asks for the file of the program with this name; null when the user cancels</param>
    /// <param name="pickFolder">asks for a folder, with this title; null when the user cancels</param>
    public ProgramsWindow(AppSettings settings, ThemeVariant? theme, Func<string, Task<string?>> pick, Func<string, Task<string?>> pickFolder)
    {
        (_settings, _spriggit) = (settings, settings.Spriggit);
        Title = "Outside programs";
        RequestedThemeVariant = theme;
        SizeToContent = SizeToContent.Height;
        Width = 640;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        (Program.Text, Format.SelectedIndex, Version.Text) = (_spriggit.Program, _spriggit.Json ? 1 : 0, _spriggit.Version);
        SfModCheck.Text = settings.SfModCheckProgram;
        Path(Program, Browse, "Spriggit.CLI", file => _spriggit.Program = file);
        Path(SfModCheck, BrowseSfModCheck, "sf-mod-check", file =>
        {
            settings.SfModCheckProgram = file;
            ToolsChanged?.Invoke();
        });
        void Path(TextBox box, Button browse, string name, Action<string> set)
        {
            box.PropertyChanged += (_, e) => // TextChanged comes later, maybe after the window is closed
            {
                if (e.Property != TextBox.TextProperty) return;
                set((box.Text ?? "").Trim().Trim('"')); // Explorer copies a path with quotes
                ShowWrong();
            };
            browse.Click += async (_, _) => { if (await pick(name) is { } file && !_closing.IsCancellationRequested) box.Text = file; };
            DockPanel.SetDock(browse, Dock.Right);
            browse.Margin = new(8, 0, 0, 0);
        }
        Format.SelectionChanged += (_, _) => _spriggit.Json = Format.SelectedIndex == 1;
        Version.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            if (Spriggit.IsVersion(VersionTyped)) _spriggit.Version = VersionTyped;
            ShowWrong();
        };

        ShowTools();
        Tools.SelectionChanged += (_, _) => Remove.IsEnabled = Tools.SelectedItems is { Count: > 0 };
        Add.Click += async (_, _) => { if (await pick("a tool") is { } file && !_closing.IsCancellationRequested) AddTools([file]); };
        Remove.Click += (_, _) =>
        {
            foreach (var at in Tools.Selection.SelectedIndexes.OrderDescending().ToList()) settings.OtherTools.RemoveAt(at);
            ShowTools();
            ShowWrong();
            ToolsChanged?.Invoke();
        };
        Find.Click += (_, _) => Finding = FindAsync(pickFolder);
        AddFound.Click += (_, _) =>
        {
            AddTools(Ticks.Where(t => t.IsChecked == true).Select(t => (string)t.Tag!).ToList());
            (Found.IsVisible, FoundText.IsVisible, AddFound.IsVisible) = (false, false, false);
        };
        Closed += (_, _) => _closing.Cancel();

        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var parts = new StackPanel
        {
            Margin = new(16), Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Spriggit", FontWeight = FontWeight.SemiBold },
                Text("Turns a plugin into a folder of text files, and back. Get SpriggitCLI.zip from github.com/Mutagen-Modding/Spriggit, " +
                     "unpack it and pick Spriggit.CLI here. It needs the .NET SDK, and it downloads its own packages when it first needs them."),
                new DockPanel { Children = { Browse, Program } },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { Text("Export as"), Format, Text("with package version"), Version },
                },
                new TextBlock { Text = "sf-mod-check", FontWeight = FontWeight.SemiBold },
                Text("Shows what cleaning a plugin would change, and writes a cleaned copy to a folder you pick. Get it from github.com/taosecurity/sf-mod-check, " +
                     "unpack it and pick sf-mod-check here. " +
                     "Use version 0.38.1 or later for cleaning: an earlier one can remove a real change."),
                new DockPanel { Children = { BrowseSfModCheck, SfModCheck } },
                new TextBlock { Text = "Other tools", FontWeight = FontWeight.SemiBold },
                Text("Each tool here is in the Tools menu, as sf-mod-check is. " +
                     (OperatingSystem.IsWindows() ? "It must be a command-line program (.exe): a script, or a program with a window of its own, can't be added. " : "") +
                     "Adding or finding a tool doesn't start it."),
                Tools,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Add, Find, Remove } },
                FoundText,
                new ScrollViewer { MaxHeight = 160, Content = Found },
                AddFound,
                _wrong,
                close,
            },
        };
        Content = new ScrollViewer { Content = parts }; // for a low screen
        ShowWrong();
    }

    private IEnumerable<CheckBox> Ticks => Found.Children.OfType<CheckBox>();

    private void ShowTools() => Tools.ItemsSource = _settings.OtherTools.Select(t => SafeText.OneLine(t)).ToList();

    /// <summary>Adds what the user picked. A file that can't be run is refused with the reason.</summary>
    private void AddTools(IReadOnlyList<string> files)
    {
        var refused = new List<string>();
        foreach (var file in files)
            if (ProgramRunner.Problem(file) is { } bad) refused.Add($"Not added: {bad}");
            else if (!_settings.AddTool(file)) refused.Add($"{SafeText.OneLine(file)} is in the list already.");
        SfModCheck.Text = _settings.SfModCheckProgram; // the first sf-mod-check goes there
        ShowTools();
        ShowWrong(refused);
        ToolsChanged?.Invoke();
    }

    /// <summary>Looks for the known tools in a folder and on the PATH, and lists what isn't in the settings yet.</summary>
    private async Task FindAsync(Func<string, Task<string?>> pickFolder)
    {
        if (await pickFolder("Pick a folder to look for tools in") is not { } folder || _closing.IsCancellationRequested) return;
        var token = _closing.Token;
        Find.IsEnabled = AddFound.IsVisible = Found.IsVisible = false;
        FoundText.IsVisible = true;
        FoundText.Text = $"Looking in {SafeText.OneLine(folder)} and on the PATH...";
        try
        {
            var found = await Task.Run(() => ToolFinder.InFolder(folder, token).Concat(ToolFinder.OnPath()).ToList(), token);
            var known = new AppSettings { OtherTools = [.. _settings.AllTools()] };
            var fresh = found.Where(known.AddTool).ToList(); // each path once
            Found.Children.Clear();
            Found.Children.AddRange(fresh.Select(f => new CheckBox { Tag = f, Content = new TextBlock { Text = SafeText.OneLine(f), TextWrapping = TextWrapping.Wrap } }));
            FoundText.Text = fresh.Count > 0 ? "Tick the tools to add:"
                : found.Count > 0 ? "Every tool found there is in Settings already."
                : $"No tool was found. It looks for these names, up to {ToolFinder.Depth} folders deep: {string.Join(", ", ToolFinder.Names)}. Add any other with \"Add...\".";
            Found.IsVisible = AddFound.IsVisible = fresh.Count > 0;
        }
        catch (OperationCanceledException) { } // the window is closed
        catch (SessionException e) { FoundText.Text = e.Message; }
        finally { Find.IsEnabled = true; }
    }

    private string VersionTyped => (Version.Text ?? "").Trim();

    private void ShowWrong(IEnumerable<string>? refused = null)
    {
        var wrong = string.Join(" ", _settings.AllTools().Prepend(_spriggit.Program).Where(p => p.Length > 0).Select(ProgramRunner.Problem).OfType<string>().Concat(refused ?? []));
        if (!Spriggit.IsVersion(VersionTyped)) wrong = $"{wrong} The package version is a number such as {Spriggit.UsualVersion}; {_spriggit.Version} stays in use.".Trim();
        _wrong.Text = wrong;
        _wrong.IsVisible = wrong.Length > 0;
    }
}

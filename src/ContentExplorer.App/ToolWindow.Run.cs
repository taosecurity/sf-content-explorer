using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using ContentExplorer.Core;
using ContentExplorer.Core.Logging;
using SfModCheck;
using Style = Avalonia.Styling.Style;

namespace ContentExplorer.App;

/// <summary>What the user says to a run that may write files.</summary>
internal enum ToolAnswer { Cancel, Run, Preview }

// Running the tool: the question before it, its output while it runs, and what it gives back.
internal sealed partial class ToolWindow
{
    private const int Newest = 2_000, LongestLine = 1_000;

    private readonly Queue<string> _lines = new(); // the newest ones; the tool's lines come from two threads
    private int _dropped;
    private bool _newLines;
    private CancellationTokenSource? _running;
    private Task _work = Task.CompletedTask; // the run itself, which closing the window waits for

    private readonly TextBlock _outputNote = new() { Margin = new(0, 4), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _recordsNote = new() { TextWrapping = TextWrapping.Wrap };

    internal Button Run { get; } = new() { Classes = { "accent" }, Content = "Run" };
    /// <summary>The arguments the user types, and how they are split.</summary>
    internal TextBox Typed { get; } = new() { PlaceholderText = "check \"C:\\My mods\\MyMod.esm\"" };
    internal SelectableTextBlock TypedShown { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal Button RunTyped { get; } = new() { Classes = { "accent" }, Content = "Run with these arguments..." };
    /// <summary>What runs, or how the last run ended.</summary>
    internal SelectableTextBlock State { get; } = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Text = "Nothing has run yet." };
    internal Button Stop { get; } = new() { Content = "Cancel", IsVisible = false };
    /// <summary>The reports and new plugins of the last run, each with what can be done with it.</summary>
    internal StackPanel Made { get; } = new() { Spacing = 8 };
    internal ListBox Records { get; } = new() { MaxHeight = 200, IsVisible = false };
    internal ListBox Output { get; } = new();
    internal Button CopyOutput { get; } = new() { Content = "Copy these lines" };
    internal string? RecordsNote => _recordsNote.Text;
    internal string? OutputNote => _outputNote.Text;

    /// <summary>The newest run, with its question; it ends when the window shows how it ended.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;
    /// <summary>The newest click on something the run made.</summary>
    internal Task Opening { get; private set; } = Task.CompletedTask;

    /// <summary>Asks before a run: the text, and whether a preview is offered. A test puts its own here.</summary>
    internal Func<string, bool, Task<ToolAnswer>> Asker { get; set; }
    /// <summary>Opens a report outside this app. A test puts its own here.</summary>
    internal Func<string, Task<bool>> Browser { get; set; }

    private async Task<ToolAnswer> Ask(string text, bool preview)
    {
        var ask = new AskWindow(Title!, text, "Run", RequestedThemeVariant, preview ? "Preview first" : null);
        return await ask.ShowDialog<bool>(this) ? ToolAnswer.Run : ask.OtherPicked ? ToolAnswer.Preview : ToolAnswer.Cancel;
    }

    private DockPanel TypedPage()
    {
        Typed.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) ShowTyped(); };
        RunTyped.Click += (_, _) => Running = RunTypedAsync();
        var page = new StackPanel
        {
            Margin = new(16, 12), Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "Type what you would type after the tool's name. A space starts the next argument, so put double quotes around a value with spaces. " +
                           "Write each path as a full path, because the tool runs in its own folder. This app can't tell whether such a run writes files, or check where, so it asks each time.",
                },
                Typed, TypedShown, RunTyped,
            },
        };
        ShowTyped();
        return new() { Children = { new ScrollViewer { Content = page } } };
    }

    private DockPanel ResultPage()
    {
        // no wrapping: with lines of one height, the list knows where its end is
        ScrollViewer.SetHorizontalScrollBarVisibility(Output, ScrollBarVisibility.Auto);
        Output.ItemTemplate = new FuncDataTemplate<string>((line, _) => new TextBlock { Text = line, FontFamily = new("Consolas, DejaVu Sans Mono, monospace") });
        Output.Styles.Add(new Style(s => s.OfType<ListBoxItem>()) { Setters = { new Setter(PaddingProperty, new Avalonia.Thickness(4, 0)), new Setter(MinHeightProperty, 0d) } });
        Records.ItemTemplate = new FuncDataTemplate<ToolRecord>((record, _) => new TextBlock { Text = record?.Text });
        Records.Tapped += (_, e) => GoTo((e.Source as Avalonia.StyledElement)?.DataContext as ToolRecord);
        Records.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            GoTo(Records.SelectedItem as ToolRecord);
            e.Handled = true;
        };
        Stop.Click += (_, _) =>
        {
            State.Text = "Stopping...";
            _running?.Cancel();
        };
        CopyOutput.Click += (_, _) => Copying = CopyAsync(CopyOutput, "Copy these lines", string.Join(Environment.NewLine, Output.ItemsSource?.Cast<string>() ?? []));

        DockPanel.SetDock(Stop, Dock.Right);
        DockPanel.SetDock(CopyOutput, Dock.Right);
        var top = new StackPanel { Spacing = 8, Margin = new(0, 0, 0, 8), Children = { new DockPanel { Children = { Stop, State } }, Made, _recordsNote, Records } };
        var bottom = new DockPanel { Margin = new(0, 8, 0, 0), Children = { CopyOutput, _outputNote } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        return new() { Margin = new(16, 12), Children = { top, bottom, Output } };
    }

    /// <summary>Shows how the typed text is split, or what is wrong with it.</summary>
    private void ShowTyped()
    {
        var args = ToolRun.Split(Typed.Text ?? "", out var problem);
        TypedShown.Text = problem ?? Numbered(args!);
        RunTyped.IsEnabled = args != null && _running == null;
    }

    private static string Numbered(IReadOnlyList<string> args) => args.Count == 0 ? "No arguments."
        : string.Join("\n", args.Select((a, i) => string.Create(CultureInfo.InvariantCulture, $"Argument {i + 1}: {(a.Length == 0 ? "(empty)" : SafeText.OneLine(a))}")));

    private async Task RunTypedAsync()
    {
        if (_running != null || ToolRun.Split(Typed.Text ?? "", out _) is not { } args) return;
        var answer = await Asker($"{_name} will run with what you typed:\n{Numbered(args)}\n\nThis app can't tell whether this run writes files, and it can't check where. " +
                                 "Make sure that it doesn't write into the game's Data folder or over a file you need.", false);
        if (answer != ToolAnswer.Run || _closing.IsCancellationRequested) return;
        await RunAsync(_name, (line, token) => ToolRun.RunTyped(_program, args, _log, line, token), null, []);
    }

    private async Task RunFormAsync()
    {
        if (_running != null || Form is not { } form || Commands.SelectedItem is not ToolCommand command) return;
        var given = form.Read();
        if (Problem(command, given, out var args) != null) // a folder has changed since the line was made
        {
            Update();
            return;
        }
        if (ToolOutput.Writes(command, given))
        {
            var preview = command.Preview is var (option, _) && given.All(g => g.Of.Name != option) ? command.Options.FirstOrDefault(o => o.Name == option && o.IsSwitch) : null;
            var answer = await Asker(Question(command, given, args!, preview), preview != null);
            if (answer == ToolAnswer.Cancel || _closing.IsCancellationRequested) return;
            if (answer == ToolAnswer.Preview) given = [.. given, new(preview!, [])];
        }
        var (session, mod) = (_session(), _mod());
        await RunAsync($"{_name} {command.Name}".TrimEnd(), (line, token) => ToolRun.Run(_program, command, given, session, mod, _log, line, token), command, given);
    }

    /// <summary>The text of the question before a run that writes: what runs, and where it writes.</summary>
    private string Question(ToolCommand command, IReadOnlyList<Given> given, IReadOnlyList<string> args, ToolValue? preview)
    {
        var line = CommandLineOf.Copied(_program, args, out _) ?? string.Join(' ', args.Prepend(_program).Select(a => $"\"{SafeText.OneLine(a)}\""));
        var text = new List<string> { $"{_name} will run this command, which can write files:\n{line}" };
        text.AddRange(ToolOutput.Places(given).Select(p => $"It writes here ({p.Option.Name}):\n{SafeText.OneLine(CommandLineOf.FullPath(p.Place))}"));
        if (command.Writes != ToolWrites.Nothing && command.WritesTo == null) text.Add("The tool's list doesn't say where this command writes, so this app can't check the place.");
        if (preview != null)
            text.Add($"\"Preview first\" adds {preview.Name}, which only shows what the command would do. " + (command.Preview!.Value.Writes == ToolWrites.Nothing && ToolOutput.Places(given).All(p => p.Option.Name == command.WritesTo)
                ? "It writes nothing."
                : "It can still write a report or a log to the same place, and then the run itself needs a new place."));
        return string.Join("\n\n", text);
    }

    /// <summary>Runs the tool in the background and shows how it goes and how it ended.</summary>
    /// <param name="command">the command of the list, or null for typed arguments</param>
    private async Task RunAsync(string what, Func<Action<string>, CancellationToken, ToolRunResult> run, ToolCommand? command, IReadOnlyList<Given> given)
    {
        using var cancel = _running = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        lock (_lines)
        {
            _lines.Clear();
            (_dropped, _newLines) = (0, true);
        }
        ShowLines();
        ShowResults(null, null);
        State.Text = $"Running {what}...";
        Tabs.SelectedItem = ResultTab;
        AllowRuns();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => ShowLines()); // it starts by itself; not each line, because they can come very fast
        var said = "";
        ToolResults? results = null;
        try
        {
            var token = cancel.Token;
            var work = Task.Run(() =>
            {
                var ended = run(Take, token);
                return (ended, command == null ? null : ToolResults.Of(command, given, ended));
            }, token);
            _work = work;
            (var end, results) = await work;
            said = string.Create(CultureInfo.InvariantCulture, $"{what} ended with exit code {end.Exit.Code} ({end.Exit.Result}). {end.Exit.Meaning}");
            if (command?.Preview is var (option, _) && given.Any(g => g.Of.Name == option)) said += $" This was only a preview ({option}).";
            if (end.CutNote != null) said += $" {end.CutNote}";
            if (end.Exit.Result == "failed" && ToolRun.Left(given) is { } left) said += $" {left}";
            if (end.Exit.Result == "incomplete" && results is { Plugins.Count: > 0 })
                said += $" What it wrote is incomplete: {string.Join(", ", results.Plugins.Select(SafeText.OneLine))}. The lines below say what was left out.";
        }
        catch (OperationCanceledException) { said = $"{what} was stopped. {ToolRun.Left(given)}".TrimEnd(); }
        catch (SessionException e)
        {
            _log.Warning($"{what} wasn't started: {e.Message}");
            said = $"{what} wasn't started. {e.Message}";
        }
        catch (Exception e)
        {
            _log.Error($"Running {what} failed", e);
            said = SafeText.OneLine($"Running {what} failed: {e.Message} The details are in {_log.FilePath}.");
        }
        finally
        {
            timer.Stop();
            _running = null;
        }
        State.Text = said;
        ShowResults(results, command == null ? null : ToolResults.Original(command, given)); // they take room from the lines
        lock (_lines) _newLines = true;
        ShowLines();
        AllowRuns();
    }

    /// <summary>Keeps a line of the running tool, from any thread.</summary>
    private void Take(string line)
    {
        if (line.Length > LongestLine) line = string.Create(CultureInfo.InvariantCulture, $"{line[..LongestLine]}... (cut, {line.Length:N0} characters)");
        lock (_lines)
        {
            _lines.Enqueue(line);
            _newLines = true;
            if (_lines.Count <= Newest) return;
            _lines.Dequeue();
            _dropped++;
        }
    }

    private void ShowLines()
    {
        string[] lines;
        lock (_lines)
        {
            if (!_newLines) return;
            _newLines = false;
            lines = [.. _lines];
            _outputNote.Text = _dropped == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $"Only the newest {Newest:N0} lines are here. {_dropped:N0} came before them.");
        }
        Output.ItemsSource = lines;
        CopyOutput.IsEnabled = lines.Length > 0;
        if (lines.Length == 0) return;
        Output.UpdateLayout(); // so that it scrolls in its new size
        Output.ScrollIntoView(lines.Length - 1);
    }

    /// <summary>One run at a time in this window. The form is looked at again, because a run fills its output place.</summary>
    private void AllowRuns()
    {
        Stop.IsVisible = _running != null;
        Update();
        ShowTyped();
    }

    private void ShowResults(ToolResults? results, string? original)
    {
        Made.Children.Clear();
        foreach (var report in results?.Reports ?? []) AddMade(report, "Open the report in your browser", async () =>
            await Browser(report) ? null : $"{SafeText.OneLine(report)} can't be opened.");
        foreach (var plugin in results?.Plugins ?? [])
            // under another name its records can't be matched with the original's
            if (original != null && Path.GetFileName(plugin).Equals(Path.GetFileName(original), StringComparison.OrdinalIgnoreCase))
                AddMade(plugin, "Open it beside the original", () => _beside(original, plugin)!);
            else AddMade(plugin, null, null);
        Records.ItemsSource = results?.Records;
        Records.IsVisible = results?.Records is { Count: > 0 };
        var count = results?.Records is { } records ? string.Create(CultureInfo.InvariantCulture, $"{records.Count:N0} record(s).{(records.Count > 0 ? " Click one to see it in the main window." : "")}") : null;
        ShowRecordsNote(string.Join(" ", new[] { count, results?.Note }.OfType<string>()));
    }

    private void ShowRecordsNote(string text)
    {
        _recordsNote.Text = text;
        _recordsNote.IsVisible = text.Length > 0;
    }

    /// <summary>A line for a file that the run made, with a button that does something with it and says how that went.</summary>
    private void AddMade(string file, string? button, Func<Task<string?>>? click)
    {
        var said = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Text = SafeText.OneLine(file) };
        var line = new DockPanel();
        if (button != null)
        {
            var open = new Button { Content = button, Margin = new(0, 0, 8, 0) };
            open.Click += (_, _) => Opening = OpenAsync();
            DockPanel.SetDock(open, Dock.Left);
            line.Children.Add(open);

            async Task OpenAsync()
            {
                open.IsEnabled = false;
                if (await click!() is { } text) said.Text = $"{SafeText.OneLine(file)}\n{text}";
                open.IsEnabled = true;
            }
        }
        line.Children.Add(said);
        Made.Children.Add(line);
    }

    /// <summary>Shows a listed record in the main window, if it is open there.</summary>
    internal void GoTo(ToolRecord? record)
    {
        if (record == null) return;
        ShowRecordsNote(_go(record.Key) ? $"{record.Key} is in the main window." : $"{record.Key} isn't in what is open in the main window.");
    }
}

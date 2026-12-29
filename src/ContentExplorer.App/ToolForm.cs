using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ContentExplorer.Core;

namespace ContentExplorer.App;

/// <summary>The form for one command of a tool, made from the tool's own list: what the command needs first, the rest
/// under "More options". Every text from the list is shown as plain text.</summary>
internal sealed class ToolForm : StackPanel
{
    /// <summary>One field for each argument and option, in the order they are shown.</summary>
    internal IReadOnlyList<ToolField> Fields { get; }
    /// <summary>The rest of the options, or null when there is none.</summary>
    internal Expander? More { get; }

    /// <param name="start">the values to start with, by name</param>
    /// <param name="browse">asks for the path of this value, a folder or a file; null when the user cancels</param>
    /// <param name="changed">told each change the user makes</param>
    public ToolForm(ToolCommand command, IReadOnlyDictionary<string, string> start, Func<ToolValue, bool, Task<string?>> browse, Action changed)
    {
        (Spacing, Margin) = (14, new(0, 0, 16, 0)); // the scroll bar is beside it
        var values = command.Arguments.Concat(command.Options.Where(o => o.BelongsTo == null)).ToList();
        bool First(ToolValue v) => v.Required || command.Arguments.Contains(v) || command.OneOf.Any(g => g.Contains(v.Name))
            || v.Name == command.WritesTo && command.Writes != ToolWrites.Nothing;
        ToolField Field(ToolValue v) => new(command, v, start.GetValueOrDefault(v.Name), browse, changed);
        var first = values.Where(First).OrderByDescending(v => v.Required).Select(Field).ToList();
        var rest = values.Where(v => !First(v)).Select(Field).ToList();
        Fields = [.. first, .. rest];
        foreach (var group in command.OneOf) Children.Add(ToolField.Small($"Give exactly one of these: {string.Join(", ", group)}."));
        Children.AddRange(first);
        if (rest.Count == 0) return;
        var filled = rest.Count(f => start.ContainsKey(f.Of.Name));
        var options = new StackPanel { Spacing = 14 };
        options.Children.AddRange(rest);
        More = new()
        {
            Header = "More options" + (filled == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $" ({filled} filled in from what is open)")),
            Content = options, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Children.Add(More);
    }

    public IReadOnlyList<Given> Read() => Fields.SelectMany(f => f.Read()).ToList();
}

/// <summary>One argument or option: its name, its help, and a place for its value, or several when it can be repeated.</summary>
internal sealed class ToolField : StackPanel
{
    private readonly StackPanel _uses = new() { Spacing = 8 };

    internal ToolValue Of { get; }
    internal IEnumerable<ToolUse> Uses => _uses.Children.OfType<ToolUse>();
    /// <summary>Adds a place for one more value.</summary>
    internal Button? Another { get; }

    public ToolField(ToolCommand command, ToolValue of, string? start, Func<ToolValue, bool, Task<string?>> browse, Action changed)
    {
        Of = of;
        Spacing = 4;
        ToolUse Use(string? value) => new(command, of, value, browse, changed);
        if (!of.IsSwitch)
        {
            var label = of.Name + (of.ValueName is { } what ? $" ({what})" : "") + (of.Required ? ", needed" : "");
            Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        }
        _uses.Children.Add(Use(start));
        Children.Add(_uses);
        if (About(of) is { Length: > 0 } about) Children.Add(Small(about));
        if (!of.Repeatable) return;
        Another = new() { Content = "Add another" };
        Another.Click += (_, _) => _uses.Children.Add(Use(null)); // it is empty, so nothing changes yet
        Children.Add(Another);
    }

    internal static TextBlock Small(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8 };

    /// <summary>The help, and what else the list says about the value.</summary>
    private static string About(ToolValue of)
    {
        var said = new List<string> { of.Help };
        if (of.RecordTypes.Count > 0) said.Add($"It takes these record types: {string.Join(", ", of.RecordTypes)}.");
        if (of.Extensions.Count > 0) said.Add($"It takes these files: {string.Join(", ", of.Extensions)}.");
        if (of.Separator != null) said.Add($"For several values, put {of.Separator} between them.");
        if (of.Minimum is { } least) said.Add($"The least is {CommandLineOf.Plain(least)}.");
        if (of.Maximum is { } most) said.Add($"The most is {CommandLineOf.Plain(most)}.");
        if (of.Default is { } usual) said.Add($"Without it, the tool uses {usual}.");
        said.AddRange(of.Choices.Where(c => c.Help != null).Select(c => $"{c.Value}: {c.Help}"));
        return string.Join(" ", said.Where(s => s.Length > 0));
    }

    public IEnumerable<Given> Read() => Uses.Select(u => u.Read()).OfType<Given>();
}

/// <summary>One use of an argument or option: a check box, a list or a box (one for each part of a group), and the
/// options that belong to this use.</summary>
internal sealed class ToolUse : StackPanel
{
    private readonly ToolValue _of;
    private readonly List<(ToolValue Of, TextBox Box)> _boxes = [];

    internal CheckBox? Switch { get; }
    internal ComboBox? Choice { get; }
    internal IReadOnlyList<TextBox> Boxes => _boxes.Select(b => b.Box).ToList();
    internal IReadOnlyList<ToolField> With { get; }

    public ToolUse(ToolCommand command, ToolValue of, string? start, Func<ToolValue, bool, Task<string?>> browse, Action changed)
    {
        _of = of;
        Spacing = 4;
        if (of.IsSwitch)
        {
            Switch = new() { Content = of.Name, FontWeight = FontWeight.SemiBold };
            Children.Add(Switch);
        }
        else if (of.Accepts is [ToolValueType.Choice])
        {
            Choice = new() { ItemsSource = of.Choices.Select(c => c.Value).Prepend("(not given)").ToList(), SelectedIndex = 0 };
            Choice.SelectionChanged += (_, _) => changed();
            Children.Add(Choice);
        }
        else
            foreach (var part in of.IsGroup ? of.Parts : [of])
            {
                if (of.IsGroup) Children.Add(ToolField.Small($"{part.Name}: {part.Help}"));
                Children.Add(Box(part, of.IsGroup ? null : start, browse, changed));
            }
        With = command.Options.Where(o => o.BelongsTo == of.Name && !command.Arguments.Contains(of)).Select(o => new ToolField(command, o, null, browse, changed)).ToList();
        if (With.Count == 0 && Switch == null) return;
        var with = new StackPanel { Spacing = 8, Margin = new(24, 0, 0, 0), IsVisible = With.Count > 0, IsEnabled = Switch == null };
        with.Children.AddRange(With);
        Children.Add(with);
        if (Switch != null) Switch.IsCheckedChanged += (_, _) =>
        {
            with.IsEnabled = Switch.IsChecked == true;
            changed();
        };
    }

    private Control Box(ToolValue of, string? start, Func<ToolValue, bool, Task<string?>> browse, Action changed)
    {
        var box = new TextBox { Text = start };
        box.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) changed(); }; // TextChanged comes later
        _boxes.Add((of, box));
        var line = new DockPanel();
        void Browse(string text, bool folder)
        {
            var button = new Button { Content = text, Margin = new(8, 0, 0, 0) };
            button.Click += async (_, _) => { if (await browse(of, folder) is { } path) box.Text = path; };
            DockPanel.SetDock(button, Dock.Right);
            line.Children.Add(button);
        }
        if (of.Accepts.Any(ToolOutput.IsFolder)) Browse("Folder...", true);
        if (of.Accepts.Any(IsFile)) Browse("File...", false);
        line.Children.Add(box);
        return line;
    }

    private static bool IsFile(ToolValueType type) => type is ToolValueType.Plugin or ToolValueType.Archive or ToolValueType.File or ToolValueType.LoadOrder;

    /// <summary>What was filled in, or null for nothing.</summary>
    public Given? Read()
    {
        if (Switch is { IsChecked: not true }) return null;
        var with = With.SelectMany(f => f.Read()).ToList();
        if (Switch != null) return new(_of, [], with);
        var values = Choice is { } choice ? [choice.SelectedIndex > 0 ? _of.Choices[choice.SelectedIndex - 1].Value : ""] : _boxes.Select(b => Typed(b.Of, b.Box.Text ?? "")).ToList();
        // with a part or a belonging option filled in, Core says which value is missing
        return values.All(v => v.Length == 0) && with.Count == 0 ? null : new(_of, values, with);
    }

    // Explorer copies a path with quotes; a text for the game may start or end with a space
    private static string Typed(ToolValue of, string text) =>
        of.Accepts.All(t => t == ToolValueType.Text) ? text : of.Accepts.Any(CommandLineOf.IsPath) ? text.Trim().Trim('"') : text.Trim();
}

using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ContentExplorer.Core;
using SfModCheck;

namespace ContentExplorer.App;

/// <summary>The raw tab: a picker for which plugin's copy, what that copy is, and its subrecords in hex. Only the lines
/// on screen are made.</summary>
internal sealed class RawPane : DockPanel
{
    /// <summary>The fonts tried when none is picked, in this order: hex lines up only in a font of one width.</summary>
    internal const string Mono = "Cascadia Mono, Consolas, DejaVu Sans Mono, monospace";

    private readonly ComboBox _copies = new() { MinWidth = 220, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top, IsVisible = false };
    private readonly NoteLine _status = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _nothingText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _nothing = new() { Margin = new(8, 2), ItemSpacing = 8, LineSpacing = 4, IsVisible = false };
    private readonly ColumnHeading _heading = new();
    private readonly ListBox _list = new() { Classes = { "dense" } };
    private bool _showing;
    private RawLines? _all;
    private string _find = "";

    /// <summary>Another copy was picked: its place in the names given to Show.</summary>
    public event Action<int>? CopyPicked;

    /// <summary>The lines were made again.</summary>
    public event Action? Shown;
    /// <summary>The user asked for the subrecords that Find hides.</summary>
    public event Action? ClearFind;

    /// <summary>Leaves the subrecords that hold this text (RawLines.Holding). Empty: every one.</summary>
    public string Find
    {
        get => _find;
        set
        {
            if (_find == value) return;
            _find = value;
            ShowLines();
        }
    }

    /// <summary>How many subrecords hold the text of Find, or null when nothing is looked for or shown.</summary>
    public int? Found => Lines?.Found;

    internal ComboBox Copies => _copies;
    internal string? Status => _status.Text;
    internal RawLines? Lines => _list.ItemsSource as RawLines;

    /// <summary>The widths of the columns.</summary>
    internal ColumnSet Columns { get; } = new();

    /// <summary>The parts in the pane's own font.</summary>
    internal IReadOnlyList<Control> TextParts => [_heading, _list];

    public RawPane()
    {
        ColumnGrid.SetColumns(this, Columns);
        _heading.ShowTitles("Subrecord", "Offset", "Size", "Decoded", "Bytes");
        SetDock(_copies, Dock.Left);
        var top = new DockPanel { Margin = new(8, 2), Children = { _copies, _status } };
        var clear = new Button { Name = "ClearRawFind", Content = "Clear the find box" };
        clear.Click += (_, _) => ClearFind?.Invoke();
        _nothing.Children.AddRange([_nothingText, clear]);
        var titles = new Border { Classes = { "titles" }, Child = _heading };
        foreach (var part in new Control[] { top, _nothing, titles }) SetDock(part, Dock.Top);
        Children.AddRange([top, _nothing, titles, _list]);
        _list.ItemTemplate = new FuncDataTemplate<RawLine>((line, _) => line == null ? null : Line(line));
        _copies.SelectionChanged += (_, _) =>
        {
            if (!_showing && _copies.SelectedIndex >= 0) CopyPicked?.Invoke(_copies.SelectedIndex);
        };
    }

    /// <summary>Shows a status with no lines; the picker stays as it is.</summary>
    public void Wait(string status)
    {
        _all = null;
        ShowLines();
        (_status.Text, _status.Attention) = (status, false);
    }

    private void ShowLines()
    {
        _list.ItemsSource = _find.Length == 0 ? _all : _all?.Holding(_find);
        _nothing.IsVisible = Found == 0;
        _nothingText.Text = $"No subrecord of this copy holds \"{SafeText.OneLine(_find)}\".";
        Shown?.Invoke();
    }

    public void Clear(string status)
    {
        _showing = true;
        _copies.ItemsSource = null;
        _copies.IsVisible = false;
        _showing = false;
        Wait(status);
    }

    /// <param name="attention">the status says that something couldn't be read</param>
    public void Show(IReadOnlyList<string> copies, int picked, RawLines lines, string status, bool attention)
    {
        _showing = true;
        _copies.ItemsSource = copies;
        _copies.SelectedIndex = picked;
        _copies.IsVisible = true;
        _showing = false;
        _all = lines;
        ShowLines();
        (_status.Text, _status.Attention) = (status, attention);
    }

    private static ColumnGrid Line(RawLine line)
    {
        var grid = new ColumnGrid();
        void Put(int column, string text, int span = 1)
        {
            var block = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
            if (!line.IsHeading || column == 1) block.Classes.Add("quiet"); // so the subrecords stand out from their bytes
            Grid.SetColumn(block, column);
            Grid.SetColumnSpan(block, span);
            grid.Children.Add(block);
        }
        Put(1, line.Offset);
        if (line.IsHeading)
        {
            Put(0, line.Signature);
            Put(2, line.Size);
            Put(3, line.NotDecoded ? $"? {line.Mark}" : line.Mark);
            Put(4, line.Text);
        }
        else Put(2, line.Text, 3);
        return grid;
    }
}

using System.Globalization;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.App;

/// <summary>One line of the grid: a field, how deep it sits, and whether what is under it shows.</summary>
/// <param name="All">what is under it shows in full, although the find box holds text: this heading or one above it has it</param>
internal sealed record GridRow(FieldRow Field, int Depth, bool Open, bool All = false);

/// <summary>A record's fields as a tree: the field names, then one column per value. Only the lines on screen are made.
/// A tap on a line, Enter or the Right and Left arrows open and close it, as in the record list. With every copy of a
/// record side by side, each cell has a mark for how it differs (StateLook), and a bar under the lines moves through the
/// columns that don't fit. The field names stay. The window has the switch and the find box that leave lines out.</summary>
internal sealed class RecordGrid : DockPanel
{
    private const int Indent = 14;
    /// <summary>A field with more than this under it starts closed.</summary>
    internal const int OpenUpTo = 20;
    /// <summary>A copy's column is at least this wide, so three fit the default window.</summary>
    internal const double NarrowestCopy = 140;

    private readonly ColumnHeading _heading = new();
    private readonly ColumnSet _widths = new(GridLength.Auto);
    private readonly ListBox _list = new() { Classes = { "dense" } };
    private readonly TextBlock _hiddenText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _showAll = new() { Name = "ShowAllFields", Content = "Show all fields" };
    private readonly Button _clearFind = new() { Name = "ClearFind", Content = "Clear the find box" };
    private readonly WrapPanel _hiddenBar = new() { Margin = new(8, 2), ItemSpacing = 8, LineSpacing = 4, IsVisible = false };
    private readonly ScrollBar _across = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false, SmallChange = 1 };
    private readonly TextBlock _acrossText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0) };
    private readonly DockPanel _acrossBar = new() { IsVisible = false };
    private AvaloniaList<GridRow> _rows = [];
    private IReadOnlyList<FieldRow> _fields = [];
    private IReadOnlyList<CompareColumn> _compared = [];
    private int _columns;
    private bool _onlyDifferences;
    private string _find = "";
    private readonly Dictionary<FieldRow, bool> _holds = new(ReferenceEqualityComparer.Instance); // while finding: whether a field or one under it has the text

    /// <summary>A link was followed.</summary>
    public event Action<FormKey>? Follow;
    /// <summary>The lines were made again.</summary>
    public event Action? Shown;
    /// <summary>The user asked for the fields that OnlyDifferences hides.</summary>
    public event Action? ShowAll;
    /// <summary>The user asked for the fields that Find hides.</summary>
    public event Action? ClearFind;

    /// <summary>Whether the columns are the copies of one record.</summary>
    public bool Comparing => _compared.Count > 1;

    /// <summary>What the switch for OnlyDifferences says.</summary>
    public string DifferText { get; private set; } = "";

    /// <summary>Leaves out the fields that are the same in every copy.</summary>
    public bool OnlyDifferences
    {
        get => _onlyDifferences;
        set
        {
            if (_onlyDifferences == value) return;
            _onlyDifferences = value;
            ShowRows();
        }
    }

    /// <summary>Leaves the fields whose name, or whose value in any copy, holds this text (letter case doesn't matter), with
    /// the headings above them. A heading that holds it keeps what is under it. Empty: every field.</summary>
    public string Find
    {
        get => _find;
        set
        {
            if (_find == value) return;
            _find = value;
            ShowRows();
        }
    }

    /// <summary>How many fields hold the text of Find, or null when nothing is looked for.</summary>
    public int? Found { get; private set; }

    /// <summary>The width of the column with the field names.</summary>
    public double NameWidth
    {
        get => _widths.Widths[0].Value;
        set => _widths.Set(_widths.Widths.Skip(1).Prepend(new(value)));
    }

    public RecordGrid()
    {
        ColumnGrid.SetColumns(this, _widths);
        SetDock(_acrossText, Dock.Left);
        _acrossBar.Children.AddRange([_acrossText, _across]);
        _showAll.Click += (_, _) => ShowAll?.Invoke();
        _clearFind.Click += (_, _) => ClearFind?.Invoke();
        _hiddenBar.Children.AddRange([_hiddenText, _showAll, _clearFind]);
        SetDock(_hiddenBar, Dock.Top);
        var titles = new Border { Classes = { "titles" }, Child = _heading };
        SetDock(titles, Dock.Top);
        SetDock(_acrossBar, Dock.Bottom);
        Children.AddRange([_hiddenBar, titles, _acrossBar, _list]);
        _across.ValueChanged += (_, _) => FitColumns();
        _list.SizeChanged += (_, _) => FitColumns();
        _widths.Changed += FitColumns;
        _list.ItemTemplate = new FuncDataTemplate<GridRow>((row, _) => row == null ? null : Line(row));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _list.Tapped += (_, e) =>
        {
            if (e.Source is StyledElement { DataContext: GridRow row }) SetOpen(row, !row.Open);
        };
        _list.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel); // before the list takes the arrows
    }

    /// <summary>The lines showing now, top to bottom.</summary>
    internal IReadOnlyList<GridRow> Rows => _rows;

    /// <param name="compared">one for each column when they are the copies of a record, else empty</param>
    public void Show(IReadOnlyList<string> columns, IReadOnlyList<FieldRow> fields, IReadOnlyList<CompareColumn> compared)
    {
        (_columns, _fields, _compared) = (columns.Count, fields, compared);
        DifferText = Invariant($"Only differences ({fields.Count(f => f.Differs):N0} of {fields.Count:N0} fields)");
        _across.Value = 0;
        _widths.Resize(_columns + 1);
        FitColumns();
        _heading.ShowTitles(_columns == 0 ? [] : [new("Field"), .. columns.Select((c, i) => i < compared.Count ? TitleOf(compared[i]) : new ColumnTitle(c))]);
        ShowRows();
    }

    public void Clear() => Show([], [], []);

    private ColumnTitle TitleOf(CompareColumn column)
    {
        var text = string.Join(", ", new[] { column.Plugin, column.Winner ? "wins" : null, column.Partial ? "partial form" : null,
            column.Removed ? "record removed, so the copy before it counts" : null, column.Read ? null : "can't be read" }.OfType<string>());
        return new(text, column.ComparedWith is { } with ? $"{text}\nCompared with {_compared[with].Plugin}" : text,
            !column.Read ? MarkKind.Error : column.Winner && Comparing ? MarkKind.Wins : null);
    }

    private void ShowRows()
    {
        var was = (_list.SelectedItem as GridRow)?.Field;
        var rows = new List<GridRow>();
        _holds.Clear();
        var shown = Allowed(_fields, inEntry: false).ToList();
        Found = _find.Length == 0 ? null : shown.Sum(CountHolding);
        foreach (var field in shown) Add(rows, field, 0, _find.Length == 0);
        ShowHidden(_fields.Count - shown.Count);
        _list.ItemsSource = _rows = new(rows);
        // the line that was picked stays in view, so what was found can be seen between its neighbors
        if (was != null && rows.FindIndex(r => ReferenceEquals(r.Field, was)) is >= 0 and var at)
        {
            _list.SelectedIndex = at;
            _list.ScrollIntoView(at);
        }
        Shown?.Invoke();
    }

    // The switch stays on and the text stays in the box from record to record, so a short list has to say that it is one.
    // How many hold the text is in the box; when none does, it is said here.
    private void ShowHidden(int same)
    {
        var lines = new List<string>();
        var elsewhere = 0;
        if (Found == 0 && _fields.Count > 0)
        {
            _holds.Clear();
            if (OnlyDifferencesOn) elsewhere = _fields.Sum(f => CountHolding(f, everything: true));
            _holds.Clear();
            lines.Add($"No field {(elsewhere > 0 ? "that differs " : "")}holds \"{SafeText.OneLine(_find)}\"{(elsewhere == 1 ? ", but another one does" : elsewhere > 1 ? Invariant($", but {elsewhere:N0} others do") : "")}.");
        }
        if (same > 0 && (Found != 0 || elsewhere > 0)) lines.Add(same == 1 ? "1 field without a difference is hidden." : Invariant($"{same:N0} fields without a difference are hidden."));
        _hiddenText.Text = string.Join(" ", lines);
        _hiddenBar.IsVisible = lines.Count > 0;
        _showAll.IsVisible = same > 0 && (Found != 0 || elsewhere > 0);
        _clearFind.IsVisible = Found == 0;
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private bool OnlyDifferencesOn => Comparing && _onlyDifferences;

    // With the switch on, only what differs. A list's entry keeps its own values, because they say which entry it is.
    private IEnumerable<FieldRow> Allowed(IReadOnlyList<FieldRow> fields, bool inEntry) =>
        OnlyDifferencesOn ? fields.Where(f => f.Differs || (inEntry && f.Children.Count == 0)) : fields;

    // A field whose own value differs, but nothing under it (a list in another order), shows all that is under it.
    private IEnumerable<FieldRow> AllowedUnder(FieldRow field) =>
        OnlyDifferencesOn && field.Children.Any(c => c.Differs) ? Allowed(field.Children, field.Name.StartsWith('[')) : field.Children;

    private bool HoldsItself(FieldRow field) => Has(field.Name) || field.Cells.Any(c => c.Count > 0 && Has(TextOf(c)));

    private bool Has(string text) => text.Contains(_find, StringComparison.OrdinalIgnoreCase);

    private static string TextOf(IReadOnlyList<TextPart> cell) => cell.Count == 1 ? cell[0].Text : string.Concat(cell.Select(p => p.Text));

    /// <summary>How many of a field and those under it hold the text, and notes for each whether it or one under it does.</summary>
    private int CountHolding(FieldRow field) => CountHolding(field, everything: false);

    private int CountHolding(FieldRow field, bool everything)
    {
        var count = HoldsItself(field) ? 1 : 0;
        foreach (var child in everything ? field.Children : AllowedUnder(field)) count += CountHolding(child, everything);
        _holds[field] = count > 0;
        return count;
    }

    private bool Holds(FieldRow field) => _holds.GetValueOrDefault(field);

    // What shows under a line. With all, that is everything the switch lets through.
    private List<FieldRow> Under(FieldRow field, bool all) => [.. all ? AllowedUnder(field) : AllowedUnder(field).Where(Holds)];

    // A field and, when it starts open, what is under it. A heading with a found field under it is open, however long it is.
    private void Add(List<GridRow> rows, FieldRow field, int depth, bool all)
    {
        if (!all && !Holds(field)) return;
        all = all || HoldsItself(field);
        var under = Under(field, all);
        var open = under.Count is > 0 and <= OpenUpTo || (_find.Length > 0 && under.Any(Holds));
        rows.Add(new(field, depth, open, all));
        if (open) foreach (var child in under) Add(rows, child, depth + 1, all);
    }

    /// <summary>Shows as many copies as fit, from the one the bar stands at.</summary>
    private void FitColumns()
    {
        var fit = _columns;
        if (Comparing && _list.Bounds.Width > 0)
            fit = Math.Clamp((int)((_list.Bounds.Width - 16 - NameWidth) / NarrowestCopy), 1, _columns); // 16: the lines' padding
        _across.Maximum = _columns - fit;
        _across.ViewportSize = _across.LargeChange = fit;
        var first = (int)Math.Round(_across.Value);
        _acrossBar.IsVisible = fit < _columns;
        _acrossText.Text = string.Create(CultureInfo.InvariantCulture, $"Copies {first + 1} to {first + fit} of {_columns}");
        _widths.ShowOnly(first + 1, first + fit);
    }

    internal void SetOpen(GridRow row, bool open)
    {
        var at = _rows.IndexOf(row);
        if (at < 0 || row.Open == open || row.Field.Children.Count == 0) return;
        if (open)
        {
            var under = new List<GridRow>();
            foreach (var child in Under(row.Field, row.All)) Add(under, child, row.Depth + 1, row.All);
            _rows.InsertRange(at + 1, under);
        }
        else
        {
            var end = at + 1;
            while (end < _rows.Count && _rows[end].Depth > row.Depth) end++;
            _rows.RemoveRange(at + 1, end - at - 1);
        }
        _rows[at] = row with { Open = open };
        _list.SelectedIndex = at;
        _list.ScrollIntoView(at);
        _list.ContainerFromIndex(at)?.Focus(); // so the keyboard goes on from this line
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        // Enter on a link follows it, and Alt with an arrow is Back or Forward
        if (e.Source is Button || e.KeyModifiers != KeyModifiers.None || _list.SelectedItem is not GridRow row) return;
        bool? open = e.Key switch { Key.Enter => !row.Open, Key.Right => true, Key.Left => false, _ => null };
        if (open is not { } to || row.Field.Children.Count == 0) return;
        SetOpen(row, to);
        e.Handled = true;
    }

    private ColumnGrid Line(GridRow row)
    {
        var line = new ColumnGrid { Background = Brushes.Transparent };
        var mark = row.Field.Children.Count == 0 ? "   " : row.Open ? "▾ " : "▸ ";
        line.Children.Add(Words(mark + row.Field.Name, new() { Margin = new(row.Depth * Indent, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis }));
        for (int i = 0; i < row.Field.Cells.Count && i < _columns; i++)
        {
            var cell = Cell(row.Field.Cells[i]);
            if (row.Field.Cells[i].Any(p => p.NotInFile)) cell.Opacity = 0.6;
            if (Comparing && _compared[i] is { } copy)
                cell = StateLook.Around(cell, row.Field.States[i], copy.ComparedWith is { } with ? _compared[with].Plugin : null);
            Grid.SetColumn(cell, i + 1);
            line.Children.Add(cell);
        }
        return line;
    }

    private Control Cell(IReadOnlyList<TextPart> parts)
    {
        if (parts.All(p => p.Link == null))
        {
            var text = string.Concat(parts.Select(p => p.Text));
            var block = Words(text, new() { TextTrimming = TextTrimming.CharacterEllipsis });
            if (text.Length > 0) ToolTip.SetTip(block, text);
            return block;
        }
        // one line, like every other: the last piece that has room ends in an ellipsis, and the tooltip has all of it
        var panel = new DockPanel { LastChildFill = false, Background = Brushes.Transparent };
        ToolTip.SetTip(panel, TextOf(parts));
        foreach (var part in parts)
        {
            if (part.Link is not { } key)
            {
                panel.Children.Add(Words(part.Text, new() { TextTrimming = TextTrimming.CharacterEllipsis }));
                continue;
            }
            var link = new Button
            {
                Content = Words(part.Text, new() { TextDecorations = TextDecorations.Underline, TextTrimming = TextTrimming.CharacterEllipsis }),
                Padding = new(0),
                MinHeight = 0,
                Background = Brushes.Transparent,
                BorderThickness = new(0),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            link.Click += (_, _) => Follow?.Invoke(key);
            link.Tapped += (_, e) => e.Handled = true; // a link doesn't also open or close its line
            panel.Children.Add(link);
        }
        return panel;
    }

    /// <summary>Puts a text in a block, with a thick blue line under each place that holds the text of Find.</summary>
    private TextBlock Words(string text, TextBlock block)
    {
        if (_find.Length == 0 || !Has(text))
        {
            block.Text = text;
            return block;
        }
        var from = 0;
        while (text.IndexOf(_find, from, StringComparison.OrdinalIgnoreCase) is >= 0 and var at)
        {
            if (at > from) block.Inlines!.Add(new Run(text[from..at]));
            var line = new TextDecoration { Location = TextDecorationLocation.Underline, StrokeThickness = 2, StrokeThicknessUnit = TextDecorationUnit.Pixel };
            line[!TextDecoration.StrokeProperty] = this.GetResourceObservable("Blue").ToBinding();
            block.Inlines!.Add(new Run(text[at..(at + _find.Length)]) { TextDecorations = [line] });
            from = at + _find.Length;
        }
        if (from < text.Length) block.Inlines!.Add(new Run(text[from..]));
        return block;
    }
}

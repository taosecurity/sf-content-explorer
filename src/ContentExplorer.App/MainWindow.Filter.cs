using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ContentExplorer.Core;
using ContentExplorer.Core.Settings;
using SfModCheck;
using RecordIndex = ContentExplorer.Core.RecordIndex;

namespace ContentExplorer.App;

// The filter box, its switches and the saved filters. The filtering itself is Core's (RecordFilter).
internal sealed partial class MainWindow
{
    private CancellationTokenSource? _filtering;
    private RecordList? _allRecords;   // the unfiltered list, kept so its open headings stay open
    private bool _settingFilter;       // several controls change at once: run once, after the last

    /// <summary>RecordFilter.Run; a test puts its own here to hold a run at a known point.</summary>
    internal Func<RecordIndex, string, FilterSwitches, CancellationToken, FilterResult> Filterer { get; set; }
        = (index, text, switches, cancel) => RecordFilter.Run(index, text, switches, cancel);

    /// <summary>The newest filter run; it ends when the list shows its result, or a newer run has taken over.</summary>
    internal Task Filtering { get; private set; } = Task.CompletedTask;

    private void SetUpFilter()
    {
        ToolTip.SetTip(FilterBox, RecordFilter.Syntax);
        Clearable(FilterBox, FilterClear, "filter");
        FilterBox.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) FilterEdited(); };
        KindBox.SelectionChanged += (_, _) => FilterEdited();
        SelectedOnly.IsCheckedChanged += (_, _) => Filter();
        CleanOnly.IsCheckedChanged += (_, _) => Filter();
        PluginList.SelectionChanged += (_, _) => { if (SelectedOnly.IsChecked == true) Filter(); };
        SavedBox.SelectionChanged += (_, _) => UseSaved();
        SavedBox.Tapped += (_, e) => { if ((e.Source as StyledElement)?.DataContext is string) SavedButton.Flyout!.Hide(); };
        SaveFilter.Click += (_, _) => SaveCurrent();
        RemoveFilter.Click += (_, _) => RemoveSaved();
        ShowSaved(-1);
    }

    /// <summary>Gives a box a button that empties it, which is there only while the box holds something. Esc empties the box
    /// that the cursor is in, and no other one.</summary>
    private void Clearable(TextBox box, Button clear, string name)
    {
        box.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) clear.IsVisible = !string.IsNullOrEmpty(box.Text); };
        clear.Click += (_, _) => Clear();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Clear();
            e.Handled = true; // the window would empty the find box
        };
        void Clear()
        {
            box.Focus(); // the button goes away, and what comes next is mostly typing
            if (string.IsNullOrEmpty(box.Text)) return;
            box.Text = "";
            _session.Log.Debug($"The {name} box was cleared.");
        }
    }

    private void ShowAllRecords(ContentSession content)
    {
        _allRecords = RecordList.Of(content.Index, mark: MarkOf);
        _listedText = "";
        ShowRecords(_allRecords);
        _settingFilter = true;
        SelectedOnly.IsChecked = false; // the plugins that were selected are gone, and none selected lists nothing
        _settingFilter = false;
        Filter(); // what is in the box holds for the new load order too
    }

    /// <summary>Lists one plugin's records, with nothing left of an earlier filter.</summary>
    private void ShowRecordsOf(int plugin)
    {
        _settingFilter = true;
        SavedBox.SelectedIndex = -1;
        FilterBox.Text = "";
        KindBox.SelectedIndex = 0;
        CleanOnly.IsChecked = false;
        PluginList.SelectedIndex = plugin;
        SelectedOnly.IsChecked = true;
        _settingFilter = false;
        PluginList.ScrollIntoView(plugin);
        ShowRecordsPane.IsChecked = true;
        RightTabs.SelectedItem = RecordTab;
        Filter();
    }

    private void FilterEdited()
    {
        if (_settingFilter) return;
        // the saved filter isn't what the box holds now, so it can be picked again
        if (SavedBox.SelectedIndex is >= 0 and var at && _session.Settings.SavedFilters[at] != Edited()) SavedBox.SelectedIndex = -1;
        Filter();
    }

    /// <summary>What the box and the switch hold, as a filter to save.</summary>
    private SavedFilter Edited() => new() { Text = FilterBox.Text ?? "", Kind = (RecordKind)Math.Max(KindBox.SelectedIndex, 0) };

    private void Filter()
    {
        if (_settingFilter || OpenSession is not { } session) return;
        CloseSearch(); // the filter works on the record list, so that is what has to show
        _filtering?.Cancel(); // its own run disposes it
        var cancel = _filtering = new CancellationTokenSource();
        Filtering = FilterAsync(session.Index, cancel);
    }

    private async Task FilterAsync(RecordIndex index, CancellationTokenSource cancel)
    {
        var text = FilterBox.Text ?? "";
        var selected = SelectedOnly.IsChecked == true ? PluginList.Selection.SelectedIndexes.ToArray() : null;
        var marked = CleanOnly.IsChecked == true ? _preview?.Rows : null;
        var switches = new FilterSwitches { Kind = (RecordKind)Math.Max(KindBox.SelectedIndex, 0), SelectedPlugins = selected, OnlyRows = marked };
        var filterer = Filterer;
        var token = cancel.Token;
        try
        {
            if (text.Length > 0 || switches.Kind != RecordKind.All || selected != null || marked != null) FilterCount.Text = "Filtering...";
            var (list, error) = await Task.Run(() =>
            {
                var result = filterer(index, text, switches, token);
                if (result.Rows is not { } rows) return ((RecordList?)null, result.Error);
                token.ThrowIfCancellationRequested();
                var found = RecordList.Of(index, rows, MarkOf);
                found.OpenAll();
                return (found, null);
            }, token);
            if (_filtering != cancel) return; // a newer run has the list now

            FilterCount.Text = error != null || list == null ? null : Invariant($"{list.Records:N0} found");
            if (error != null) ShowFilterStatus(error); // the list stays as the last good filter left it
            else if (list == null)
            {
                if (Records.ItemsSource != _allRecords) ShowRecords(_allRecords!);
                _listedText = "";
                ShowFilterStatus(null);
            }
            else
            {
                ShowRecords(list);
                var limits = new[]
                {
                    switches.Kind switch { RecordKind.New => "new only", RecordKind.Overrides => "overrides only", _ => null },
                    selected != null ? "selected plugins only" : null, marked != null ? "only what cleaning marks" : null,
                }.OfType<string>().ToList();
                _listedText = limits.Count == 0 ? text : $"{(text.Length > 0 ? text : "all records")} ({string.Join(", ", limits)})";
                ShowFilterStatus(selected is { Length: 0 } ? "No plugin is selected: click one in the list above." : null);
            }
        }
        catch (OperationCanceledException) { } // a newer run, or the window closed
        catch (Exception e)
        {
            _session.Log.Error("Filtering failed", e);
            FilterCount.Text = null;
            if (_filtering == cancel)
                ShowFilterStatus(Failed("Filtering", e));
        }
        finally
        {
            if (_filtering == cancel) _filtering = null;
            cancel.Dispose();
        }
    }

    private void ShowFilterStatus(string? text)
    {
        FilterStatus.Text = text;
        FilterStatus.IsVisible = text != null;
    }

    /// <summary>Fills the box of saved filters and shows one as picked, without running it.</summary>
    private void ShowSaved(int chosen)
    {
        _settingFilter = true;
        SavedBox.ItemsSource = _session.Settings.SavedFilters.Select(f => SafeText.OneLine(f.Kind switch
        {
            RecordKind.New => $"{f.Text}  (new only)",
            RecordKind.Overrides => $"{f.Text}  (overrides only)",
            _ => f.Text,
        })).ToList();
        SavedBox.SelectedIndex = chosen;
        NoSaved.IsVisible = SavedBox.ItemCount == 0;
        _settingFilter = false;
        RemoveFilter.IsEnabled = chosen >= 0;
    }

    private void UseSaved()
    {
        var at = SavedBox.SelectedIndex;
        RemoveFilter.IsEnabled = at >= 0;
        if (at < 0 || _settingFilter) return;
        var saved = _session.Settings.SavedFilters[at];
        _settingFilter = true;
        FilterBox.Text = saved.Text;
        KindBox.SelectedIndex = (int)saved.Kind;
        _settingFilter = false;
        Filter();
    }

    private void SaveCurrent()
    {
        var filter = Edited();
        if (filter.Text.Length == 0 && filter.Kind == RecordKind.All) return; // nothing to keep
        ChangeSaved(filter, saved => { if (!saved.Contains(filter)) saved.Add(filter); });
    }

    private void RemoveSaved()
    {
        if (SavedBox.SelectedIndex is not (>= 0 and var at)) return;
        var filter = _session.Settings.SavedFilters[at];
        ChangeSaved(filter, saved => saved.Remove(filter));
    }

    // Shows the filter as picked when the list holds it afterwards, and says so when the file couldn't be written.
    private void ChangeSaved(SavedFilter filter, Action<List<SavedFilter>> change)
    {
        var written = _session.Store.SaveFilters(_session.Settings, change);
        ShowSaved(_session.Settings.SavedFilters.IndexOf(filter));
        SavedStatus.IsVisible = !written; // beside the buttons, which are still open
        SavedStatus.Text = written ? null : SafeText.OneLine(
            $"The saved filters weren't changed: can't write {_session.Store.FilePath}. Check that the folder can be written to, then try again.");
    }
}

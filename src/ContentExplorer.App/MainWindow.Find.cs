using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ContentExplorer.App;

// The find box for the open record. It works in the Record and Raw tabs. Its text stays when another record opens, so
// that one field can be looked at in record after record; the box is marked while it holds text.
internal sealed partial class MainWindow
{
    public const double FindWidth = 330;

    private bool FindShows => RightTabs.SelectedItem == RecordTab || RightTabs.SelectedItem == RawTab;

    private void SetUpFind()
    {
        FindBox.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            Fields.Find = RawView.Find = FindBox.Text ?? "";
            ShowFound();
        };
        FindClear.Click += (_, _) => ClearFind();
        OnlyDifferences.IsCheckedChanged += (_, _) => Fields.OnlyDifferences = OnlyDifferences.IsChecked == true;
        Fields.Shown += ShowFound;
        Fields.ShowAll += () => OnlyDifferences.IsChecked = false;
        Fields.ClearFind += ClearFind;
        RawView.Shown += ShowFound;
        RawView.ClearFind += ClearFind;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.F || e.KeyModifiers != KeyModifiers.Control) return;
            if (!FindShows) RightTabs.SelectedItem = RecordTab;
            UpdateLayout(); // a tool line that was hidden can't take the focus
            FindBox.Focus();
            FindBox.SelectAll();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || !FindShows || string.IsNullOrEmpty(FindBox.Text)) return;
            ClearFind();
            e.Handled = true;
        };
        ShowFound();
    }

    private void ClearFind() => FindBox.Text = "";

    /// <summary>Puts the count in the box, and shows the tools that the open tab has a use for.</summary>
    private void ShowFound()
    {
        var finding = !string.IsNullOrEmpty(FindBox.Text);
        var raw = RightTabs.SelectedItem == RawTab;
        RecordTools.IsVisible = FindShows;
        OnlyDifferences.IsVisible = !raw && Fields.Comparing;
        OnlyDifferences.Content = Fields.DifferText;
        ShareStatusBar();
        FindBox.Classes.Set("active", finding);
        FindClear.IsVisible = finding;
        int? found = raw ? RawView.Found : Fields.Found;
        FindCount.Text = !finding ? "Ctrl+F" : found is { } n ? Invariant($"{n:N0} found") : "";
    }
}

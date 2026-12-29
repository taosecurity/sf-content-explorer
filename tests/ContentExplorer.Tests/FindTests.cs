using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ContentExplorer.App;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;

namespace ContentExplorer.Tests;

/// <summary>The find box of the open record, in the Record and Raw tabs.</summary>
public sealed class FindTests
{
    private static TextBox Box(OpenWindow s) => s.Find<TextBox>("FindBox");
    private static string? Count(OpenWindow s) => s.Find<TextBlock>("FindCount").Text;
    private static string[] Names(OpenWindow s) => s.Fields.Rows.Select(r => r.Field.Name).ToArray();
    private static CheckBox Differences(OpenWindow s) => s.Find<CheckBox>("OnlyDifferences");

    private static void Type(OpenWindow s, string text)
    {
        Box(s).Text = text;
        s.Draw();
    }

    /// <summary>What the bar over the rows says, or null when it isn't there.</summary>
    private static string? Said(OpenWindow s, Control? pane = null) => (pane ?? s.Fields).GetVisualDescendants().OfType<WrapPanel>().FirstOrDefault(p => p.IsEffectivelyVisible) is { } bar
        ? string.Join("|", bar.Children.Where(c => c.IsVisible).Select(c => c is TextBlock t ? t.Text : (string?)((Button)c).Content)) : null;

    private static TextPart[] Cell(string text) => [new(text)];

    /// <summary>A record with a long list, which starts closed, shown as two copies.</summary>
    private static void ShowMadeUp(OpenWindow s)
    {
        FieldRow Row(string name, string first, string second, bool differs, params FieldRow[] under) => new(name, [Cell(first), Cell(second)], under) { States = [CellState.None, differs && under.Length == 0 ? CellState.Changed : CellState.Same] };
        s.Fields.Show(["A.esm", "B.esm"],
        [
            Row("Name", "Wrench", "Hammer", true),
            Row("Weight", "1.5", "1.5", false),
            Row("Aliases", "(25 entries)", "(25 entries)", true, [.. Enumerable.Range(0, RecordGrid.OpenUpTo + 5).Select(i =>
                Row($"[{i}]", "", "", i == 7, Row("ID", $"{i}", $"{i}", false), Row("Target", i == 3 ? "Old Hammer" : "Ship", i == 7 ? "Hammerhead" : i == 3 ? "Old Hammer" : "Ship", i == 7)))]),
            Row("Keywords", "(1 entry)", "(1 entry)", false, Row("[0]", "Se_Tool", "Se_Tool", false)),
        ],
        [new("A.esm", false, false, true, null), new("B.esm", true, false, true, 0)]);
        s.Draw();
    }

    [AvaloniaFact]
    public void Fields_stay_whose_name_or_any_copys_value_holds_the_text()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        ShowMadeUp(s);
        Assert.Equal(["Name", "Weight", "Aliases", "Keywords", "[0]"], Names(s)); // the long list is closed
        Assert.Equal("Ctrl+F", Count(s));

        // in the second copy only, in another letter case, and under the closed heading, which opens as far as needed
        Type(s, "hAMMER");
        Assert.Equal(["Name", "Aliases", "[3]", "Target", "[7]", "Target"], Names(s));
        Assert.Equal("3 found", Count(s));
        Assert.Null(Said(s));
        Assert.Contains("active", Box(s).Classes);

        // the letters that were found have a line under them
        var marked = s.Fields.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Inlines is { Count: > 0 })
            .Select(t => string.Concat(t.Inlines!.OfType<Run>().Select(r => r.TextDecorations != null ? $"<{r.Text}>" : r.Text))).ToList();
        Assert.Equal(["<Hammer>", "Old <Hammer>", "Old <Hammer>", "<Hammer>head"], marked);

        // a heading that holds the text keeps all that is under it
        Type(s, "keyw");
        Assert.Equal(["Keywords", "[0]"], Names(s));
        Assert.Equal("1 found", Count(s));
        Type(s, "alias");
        Assert.Equal(["Aliases"], Names(s)); // closed, as a list this long always starts
        s.Fields.SetOpen(s.Fields.Rows[0], true);
        Assert.Equal(1 + 3 * (RecordGrid.OpenUpTo + 5), Names(s).Length);

        Type(s, "");
        Assert.Equal(["Name", "Weight", "Aliases", "Keywords", "[0]"], Names(s));
    }

    [AvaloniaFact]
    public void Nothing_found_is_said_with_a_way_out()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        ShowMadeUp(s);
        Type(s, "no such thing");
        Assert.Empty(s.Fields.Rows);
        Assert.Equal("0 found", Count(s));
        Assert.Equal("No field holds \"no such thing\".|Clear the find box", Said(s));
        s.Fields.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ClearFind").RaiseEvent(new(Button.ClickEvent));
        s.Draw();
        Assert.Equal("", Box(s).Text);
        Assert.Equal(5, s.Fields.Rows.Count);
        Assert.Null(Said(s));
    }

    [AvaloniaFact]
    public void It_works_together_with_only_differences()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        ShowMadeUp(s);
        Differences(s).IsChecked = true;
        s.Draw();
        Type(s, "hammer");
        Assert.Equal(["Name", "Aliases", "[7]", "Target"], Names(s));
        Assert.Equal("2 found", Count(s));
        Assert.Equal("2 fields without a difference are hidden.|Show all fields", Said(s));

        // found only in what the switch hides: that is said, and one click shows it
        Type(s, "weight");
        Assert.Empty(s.Fields.Rows);
        Assert.Equal("0 found", Count(s));
        Assert.Equal("No field that differs holds \"weight\", but another one does. 2 fields without a difference are hidden.|Show all fields|Clear the find box", Said(s));
        s.Fields.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ShowAllFields").RaiseEvent(new(Button.ClickEvent));
        s.Draw();
        Assert.False(Differences(s).IsChecked);
        Assert.Equal(["Weight"], Names(s));
        Assert.Equal("1 found", Count(s));
    }

    [AvaloniaFact]
    public async Task The_text_stays_for_the_next_record_and_Escape_clears_it()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        await s.Open(order.Misc);
        var all = Names(s);
        s.Press(Key.F, KeyModifiers.Control);
        Assert.True(Box(s).IsFocused);
        Type(s, "se_keyword");
        Assert.Equal(["Keywords", "[0]"], Names(s));

        await s.Go(order.Setting);
        Assert.Equal("se_keyword", Box(s).Text);
        Assert.Contains("active", Box(s).Classes);
        Assert.StartsWith("No field holds \"se_keyword\".", Said(s));
        await s.Go(order.Misc);
        Assert.Equal(["Keywords", "[0]"], Names(s));

        s.Press(Key.Escape);
        Assert.Equal("", Box(s).Text);
        Assert.DoesNotContain("active", Box(s).Classes);
        Assert.Equal(all, Names(s));

        Type(s, "se_keyword");
        s.Click("FindClear");
        Assert.Equal(all, Names(s));
        Assert.False(s.Find<Button>("FindClear").IsVisible);

        // from a tab that has no use for it, Ctrl+F goes to the record
        await s.ShowTab("LinksTab");
        Assert.False(Box(s).IsEffectivelyVisible);
        s.Press(Key.F, KeyModifiers.Control);
        Assert.Same(s.Find<TabItem>("RecordTab"), s.Tabs.SelectedItem);
        Assert.True(Box(s).IsFocused);
    }

    [AvaloniaFact]
    public async Task It_finds_in_the_Raw_tab()
    {
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        await s.Open(order.Quest);
        Type(s, "se_quest");
        await s.ShowTab("RawTab");
        Assert.False(Differences(s).IsEffectivelyVisible);
        Assert.Equal("1 found", Count(s));
        Assert.Equal("EDID", Assert.Single(s.Raw.Lines!, l => l.IsHeading).Signature);

        Type(s, "nothing has this");
        Assert.Empty(s.Raw.Lines!);
        Assert.Equal("No subrecord of this copy holds \"nothing has this\".|Clear the find box", Said(s, s.Raw));
        s.Raw.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ClearRawFind").RaiseEvent(new(Button.ClickEvent));
        s.Draw();
        Assert.True(s.Raw.Lines!.Count > 2);
        Assert.Null(Said(s, s.Raw));
    }
}

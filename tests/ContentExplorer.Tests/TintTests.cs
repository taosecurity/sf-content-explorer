using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ContentExplorer.App;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.Tests;

/// <summary>The colors by area, dark and light: every text has at least 4.5 to 1 on what it stands on, and every mark 3 to 1.</summary>
public sealed class TintTests
{
    private const double Text = 4.5, Sign = 3;

    private static Color Shared(string name, ThemeVariant theme)
    {
        Assert.True(Application.Current!.TryGetResource(name, theme, out var found), name);
        return found is Color color ? color : ((ISolidColorBrush)found!).Color;
    }

    private static Color Over(Color top, double opacity, Color under)
    {
        var a = top.A / 255.0 * opacity;
        byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a));
        return Color.FromRgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    /// <summary>What is painted behind a part, from the window up.</summary>
    private static Color Behind(Visual part)
    {
        var back = Colors.Black;
        foreach (var under in part.GetVisualAncestors().Reverse().Append(part))
        {
            var brush = under switch { Border b => b.Background, Panel p => p.Background, ContentPresenter c => c.Background, Window w => w.Background, TextBlock t => t.Background, _ => null };
            if (brush is ISolidColorBrush solid) back = Over(solid.Color, solid.Opacity, back);
        }
        return back;
    }

    /// <summary>Each text that shows in a window with its contrast. What is switched off may be dim.</summary>
    private static List<(string Text, bool IsMark, Color Fore, Color Back, double Contrast)> Texts(Window w)
    {
        var all = new List<(string, bool, Color, Color, double)>();
        foreach (var part in w.GetVisualDescendants().Where(v => v.IsEffectivelyVisible && v is Control { IsEffectivelyEnabled: true }))
        {
            var (text, brushes) = part switch
            {
                TextBlock t => (t.Inlines is { Count: > 0 } runs ? runs.Text : t.Text, (t.Inlines?.Select(r => r.Foreground) ?? []).Prepend(t.Foreground)),
                TextPresenter p => (p.Text, [p.Foreground]),
                _ => (null, Enumerable.Empty<IBrush?>()),
            };
            if (string.IsNullOrWhiteSpace(text)) continue;
            var back = Behind(part);
            var opacity = part.GetSelfAndVisualAncestors().Aggregate(1.0, (o, v) => o * v.Opacity);
            foreach (var brush in brushes.OfType<ISolidColorBrush>().Distinct())
            {
                var fore = Over(brush.Color, brush.Opacity * opacity, back);
                all.Add((text, part is Mark, fore, back, CompareGridTests.Contrast(fore, back)));
            }
        }
        return all;
    }

    private static void Readable(Window w, string where, int atLeast)
    {
        var texts = Texts(w);
        Assert.True(texts.Count >= atLeast, $"{where}: only {texts.Count} texts were found");
        var dim = texts.Where(t => t.Contrast < (t.IsMark ? Sign : Text)).ToList();
        Assert.True(dim.Count == 0, $"{where}: " + string.Join("\n", dim.Select(t => $"'{t.Text}' {t.Fore} on {t.Back}: {t.Contrast:0.00}")));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_text_in_the_windows_can_be_read(bool dark)
    {
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        using var made = new FileExportTests.Setup(("readme.txt", [1]));
        using var order = new SessionTests.Order();
        order.Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SePatch.esm", "SeGone.esm"); // the last one is a problem
        using var s = new OpenWindow(order, 1920, 1040);
        s.Find<MenuItem>("DarkTheme").IsChecked = dark;
        await s.Open(order.Misc);
        s.Find<TextBox>("FilterBox").Text = "type:MISC";
        s.Find<TextBox>("FindBox").Text = "e";
        await s.W.Filtering;
        s.Find<ListBox>("Records").SelectedIndex = 1;
        s.Find<ListBox>("PluginList").SelectedIndex = 0;
        await s.W.Viewing;
        s.Click("ShowProblems");
        Readable(s.W, "the record", 60);
        Assert.Contains(Texts(s.W), t => t.IsMark);
        s.Press(Avalonia.Input.Key.F7);
        s.Press(Avalonia.Input.Key.F8);
        foreach (var tab in new[] { "RawTab", "FileTab", "LinksTab", "ReferencesTab" })
        {
            await s.ShowTab(tab);
            Readable(s.W, tab, 40);
        }
        await s.W.OpenModAsync(made.Folder);
        s.Draw();
        Readable(s.W, "a mod", 15);

        foreach (var window in new Window[] { new HelpWindow(theme), new LookWindow(new(), theme), new AskWindow("Ask", "Really?", "Yes", theme, "Other"),
            new TextWindow("About", MainWindow.About("settings.json", "logs"), theme, _ => { }), new TextWindow("Credits", MainWindow.Credits, theme, _ => { }),
            new ProgramsWindow(new AppSettings(), theme, _ => Task.FromResult<string?>(null), _ => Task.FromResult<string?>(null)) })
        {
            window.Show();
            s.Draw(window);
            Readable(window, window.Title!, 2);
            window.Close();
        }
    }

    /// <summary>What the pictures of one moment don't show: a row under the pointer or selected, a button under the pointer, every tint.</summary>
    [AvaloniaFact]
    public void Every_tint_has_enough_contrast_in_both_themes()
    {
        var bad = new List<string>();
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            Color Is(string name) => Shared(name, theme);
            void Check(string what, Color fore, Color back, double least)
            {
                if (CompareGridTests.Contrast(fore, back) is var c && c < least) bad.Add($"{theme} {what}: {fore} on {back} is {c:0.00}");
            }
            var window = Is("SystemRegionColor");
            var rows = new[] { window, Is("Zebra"), Is("Over"), Is("Selected"), Is("Side") };
            foreach (var row in rows)
            {
                Check("plain on a row", Is("Plain"), row, Text);
                Check("quiet on a row", Is("Quiet"), row, Text);
                foreach (var mark in new[] { "Amber", "Blue", "Rose" }) Check(mark, Is(mark), row, Sign);
            }
            Check("a link", Is("Link"), window, Text);
            Check("More and Show", Is("OnAmber"), Is("Amber"), Text);
            Check("a main button", Colors.White, Color.Parse("#3A5F80"), Text);
            foreach (var (name, both) in Tints.All)
            {
                var t = theme == ThemeVariant.Dark ? both.Dark : both.Light;
                foreach (var back in new[] { t.Button, t.On, t.Box, t.Strip, t.Panel }) Check($"plain in {name}", Is("Plain"), Color.Parse(back), Text);
                foreach (var back in new[] { t.Box, t.Strip, t.Panel }) Check($"quiet in {name}", Is("Quiet"), Color.Parse(back), Text);
                Check($"a heading in {name}", Is("Head"), Color.Parse(t.Strip), Text);
                Check($"the open tab's line in {name}", Color.Parse(t.Bright), Color.Parse(t.Strip), Sign);
                foreach (var mark in new[] { "Amber", "Blue", "Rose" }) Check($"{mark} in {name}", Is(mark), Color.Parse(t.Strip), Sign);
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    /// <summary>The user's own value (2026-12-28), after the lighter gray looked too light.</summary>
    [AvaloniaFact]
    public async Task Quiet_text_in_the_light_window_is_exactly_454545()
    {
        var gray = Color.Parse("#454545");
        foreach (var name in new[] { "Quiet", "TabItemHeaderForegroundUnselected", "SystemBaseMediumColor" }) Assert.Equal(gray, Shared(name, ThemeVariant.Light));
        using var order = new SessionTests.Order();
        using var s = new OpenWindow(order);
        s.Find<MenuItem>("DarkTheme").IsChecked = false;
        await s.Open(order.Misc);
        var quiet = s.W.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("quiet") && t.IsEffectivelyVisible).ToList();
        Assert.True(quiet.Count > 10);
        Assert.All(quiet, t => Assert.Equal(gray, ((ISolidColorBrush)t.Foreground!).Color));
        Assert.DoesNotContain("5C5C5C", File.ReadAllText(Path.Combine(Repo.Root, "src", "ContentExplorer.App", "App.axaml")), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Palette K, the user's choice: which part of the window has which color.</summary>
    [AvaloniaFact]
    public async Task Each_area_has_its_color_and_no_row_has_one()
    {
        using var order = new SessionTests.Order();
        order.Activate("SeBase.esm", "SeMedium.esm", "SeLight.esm", "SePatch.esm", "SeGone.esm");
        using var s = new OpenWindow(order, 1600, 860);
        await s.Open(order.Misc);
        s.Press(Avalonia.Input.Key.F7);
        s.Press(Avalonia.Input.Key.F8);
        s.Click("ShowProblems");
        Color Face(string name) => ((ISolidColorBrush)s.Find<Control>(name).GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter").Background!).Color;
        void Is(string expected, Color actual) => Assert.Equal(Color.Parse(expected), actual);
        Is("#2F2936", Behind(s.Find<TextBlock>("OpenName")));       // My load order: pink
        Is("#212E33", Behind(s.Find<ColumnHeading>("ListHeading"))); // the record list: green
        Is("#243D36", Face("SearchButton"));
        Is("#282A3D", Behind(s.Find<TextBlock>("RecordTitle")));    // the open record: purple
        Is("#22304A", Behind(s.Find<SideColumn>("TasksColumn").GetVisualDescendants().OfType<TextBlock>().First())); // both side columns: the same blue
        Is("#22304A", Behind(s.Find<SideColumn>("WhyColumn").GetVisualDescendants().OfType<TextBlock>().First()));
        Is("#365A7E", Face("TasksButton"));
        Is("#365A7E", Face("WhyButton"));
        foreach (var name in new[] { "ShowProblems", "CloseMessage" }) Is("#C08020", Face(name)); // the amber of the mark
        s.Find<NoteLine>("RecordStatus").Text = "One\nTwo";
        s.Draw();
        var more = s.Find<NoteLine>("RecordStatus").More;
        Assert.True(more.IsEffectivelyVisible);
        Is("#C08020", Behind(more.GetVisualDescendants().OfType<TextBlock>().First()));

        var plain = new[] { "#1B1F27", "#1F242D", "#26344A" }.Select(Color.Parse).ToHashSet(); // the window, every second row, the selected row
        foreach (var list in new[] { "PluginList", "Records" })
            Assert.All(s.Find<ListBox>(list).GetRealizedContainers(), row => Assert.Contains(Behind(row.GetVisualDescendants().OfType<TextBlock>().First()), plain));

        // a message that isn't about a problem closes with an ordinary button
        await s.W.OpenAsync(new() { DataDir = order.Data, PluginsTxt = Path.Combine(order.Dir, "none.txt") });
        s.Draw();
        Assert.True(s.Find<Control>("CloseMessage").IsEffectivelyVisible);
        Is("#45372F", Face("CloseMessage"));
    }
}

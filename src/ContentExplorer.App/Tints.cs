using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace ContentExplorer.App;

/// <summary>The colors of one part of the window: its buttons, its boxes and the strips above its lists.</summary>
/// <param name="Button">a button, and Line the edge of it and of a box</param>
/// <param name="Box">the inside of a text box or check box</param>
/// <param name="Strip">what a heading or a line of controls stands on</param>
/// <param name="On">a button that is switched on or under the pointer, and Bright its edge and the line under the open tab</param>
/// <param name="Panel">the empty part of a side column</param>
internal sealed record Tint(string Button, string Line, string Box, string Strip, string On, string Bright, string Panel);

/// <summary>Colors by area, so that the eye finds a part of the window by its color. Never a row, and
/// never the only sign of anything. App.axaml has the colors that every part shares.</summary>
internal static class Tints
{
    /// <summary>Each tint for the dark and for the light window. Base is for dialogs and what belongs to no area.</summary>
    internal static readonly IReadOnlyDictionary<string, (Tint Dark, Tint Light)> All = new Dictionary<string, (Tint, Tint)>
    {
        ["Base"] = (new("#45372F", "#79614F", "#1D2A3B", "#252C3A", "#5A463A", "#957861", "#1B1F27"),
                    new("#F0E5DB", "#A58A74", "#FFFFFF", "#E6EBF3", "#E3D0C0", "#86674D", "#F7F9FC")),
        ["Green"] = (new("#243D36", "#4C7A68", "#1B2B2C", "#212E33", "#35574C", "#6FA08D", "#192224"),
                     new("#D3E8DF", "#5E9480", "#F5FBF8", "#E1EFE9", "#B8D9CB", "#3C7862", "#EEF6F2")),
        ["Purple"] = (new("#372F4A", "#73628F", "#262438", "#282A3D", "#4A3F63", "#9C86C4", "#1E1E2C"),
                      new("#E1D9F0", "#8B78B0", "#FAF8FE", "#EBE6F5", "#CFC2E8", "#6A4FA0", "#F4F1FA")),
        ["Pink"] = (new("#4C313D", "#9C687C", "#2C2530", "#2F2936", "#6A4454", "#C78CA2", "#221E28"),
                    new("#F2DAE3", "#B07A90", "#FEF8FA", "#F6E6EC", "#E8C5D2", "#9A4F6C", "#FBF2F5")),
        ["Blue"] = (new("#27405A", "#4C719A", "#1D2A3B", "#22304A", "#365A7E", "#6FA3D6", "#1A2230"),
                    new("#D2E2F3", "#5F8BB8", "#F6FAFE", "#DFE9F6", "#B3CFEC", "#2F6DA8", "#EFF4FB")),
    };

    /// <summary>Gives a part of the window its tint. The theme's own controls in it follow, because they look these names up.</summary>
    internal static void Give(Control part, string tint) => Give(part.Resources, tint);

    internal static void Give(IResourceDictionary resources, string tint)
    {
        var (dark, light) = All[tint];
        var both = new ResourceDictionary();
        both.ThemeDictionaries[ThemeVariant.Dark] = Brushes(dark);
        both.ThemeDictionaries[ThemeVariant.Light] = Brushes(light);
        resources.MergedDictionaries.Add(both);
    }

    private static ResourceDictionary Brushes(Tint t)
    {
        var brushes = new ResourceDictionary();
        void Set(string color, params string[] names)
        {
            foreach (var name in names) brushes[name] = new SolidColorBrush(Color.Parse(color));
        }
        Set(t.Strip, "Strip");
        Set(t.Panel, "Panel");
        Set(t.Line, "Edge", "ButtonBorderBrush", "ToggleButtonBorderBrush", "ComboBoxBorderBrush", "TextControlBorderBrush");
        Set(t.Bright, "Bright", "TabItemHeaderSelectedPipeFill", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ToggleButtonBorderBrushPointerOver", "ToggleButtonBorderBrushPressed",
            "ToggleButtonBorderBrushChecked", "ToggleButtonBorderBrushCheckedPointerOver", "ToggleButtonBorderBrushCheckedPressed",
            "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused");
        Set(t.Box, "Box", "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        Set(t.Button, "ButtonBackground", "ToggleButtonBackground", "ComboBoxBackground");
        Set(t.On, "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ToggleButtonBackgroundPointerOver", "ToggleButtonBackgroundPressed",
            "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed",
            "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed");
        return brushes;
    }
}

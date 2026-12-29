using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace ContentExplorer.App;

internal enum MarkKind
{
    /// <summary>Something is missing, or needs a look.</summary>
    Attention,
    Error,
    /// <summary>The copy the game uses.</summary>
    Wins,
}

/// <summary>A colored mark before words that say the same, so that nobody has to tell colors apart.</summary>
internal sealed class Mark : TextBlock
{
    protected override Type StyleKeyOverride => typeof(TextBlock);

    public Mark() : this(MarkKind.Attention) { }

    public Mark(MarkKind kind)
    {
        Margin = new(0, 0, 6, 0);
        Set(kind);
    }

    public void Set(MarkKind kind)
    {
        (Text, var brush, var name) = kind switch
        {
            MarkKind.Error => ("\u2715", "Rose", "Error"),
            MarkKind.Wins => ("\u25C6", "Blue", "Wins"),
            _ => ("\u25B2", "Amber", "Attention"),
        };
        this[!ForegroundProperty] = new DynamicResourceExtension(brush);
        AutomationProperties.SetName(this, name);
    }
}

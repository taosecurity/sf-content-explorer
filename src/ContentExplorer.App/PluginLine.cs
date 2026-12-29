namespace ContentExplorer.App;

/// <summary>A line of the plugin list, safe to print.</summary>
/// <param name="Count">how many records the plugin has</param>
internal sealed record PluginLine(string Name, string Count)
{
    // what a screen reader says of the line
    public override string ToString() => $"{Name}, {Count} records";
}

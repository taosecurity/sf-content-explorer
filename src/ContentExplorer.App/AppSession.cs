using ContentExplorer.Core.Cli;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Settings;

namespace ContentExplorer.App;

/// <summary>What one run of the window shares: the command line, the log and the settings.</summary>
internal sealed record AppSession(CliOptions Options, Logger Log, SettingsStore Store, AppSettings Settings)
{
    /// <summary>With full paths, because an outside program runs in a folder of its own.</summary>
    public CliOptions Options { get; init; } = Options.WithFullPaths();

    /// <summary>Set by Program before Avalonia builds the application.</summary>
    public static AppSession Current { get; set; } = null!;
}

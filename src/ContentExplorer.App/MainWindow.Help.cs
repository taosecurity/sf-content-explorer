using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ContentExplorer.Core;
using ContentExplorer.Core.Platform;
using SfModCheck;

namespace ContentExplorer.App;

// The Help menu. Help itself has no content yet and says so.
internal sealed partial class MainWindow
{
    internal const string SourcePage = "https://github.com/taosecurity/sf-content-explorer";

    /// <summary>The open Help window, or null.</summary>
    internal HelpWindow? HelpOpen { get; private set; }
    /// <summary>The open About or Credits window, or null.</summary>
    internal TextWindow? TextOpen { get; private set; }

    /// <summary>Opens a web page in the browser, or a file or folder in the program the system has for it. False when it has
    /// none. A test puts its own here.</summary>
    internal Func<string, Task<bool>> Launch { get; set; }

    /// <summary>The page that Read Me opens. A test puts its own here.</summary>
    internal string ReadMe { get; set; } = AppPaths.ReadMe(Path.GetDirectoryName(Environment.ProcessPath) ?? "", OperatingSystem.IsWindows(),
        Environment.GetEnvironmentVariable);

    private string SettingsFolder => Path.GetDirectoryName(_session.Store.FilePath)!;

    private Task<bool> LaunchIt(string what) =>
        what.StartsWith("https://", StringComparison.Ordinal) ? Launcher.LaunchUriAsync(new(what))
        : Directory.Exists(what) ? Launcher.LaunchDirectoryInfoAsync(new(what))
        : Launcher.LaunchFileInfoAsync(new(what));

    private void SetUpHelp()
    {
        OpenHelp.Click += (_, _) => ShowHelp();
        OpenReadMe.Click += async (_, _) => await OpenOutside(ReadMe,
            "README.html isn't in the program's folder. It is in the download, so unpack the whole download into one folder.");
        OpenLogFile.Click += async (_, _) => await OpenOutside(_session.Log.FilePath);
        OpenSettingsFolder.Click += async (_, _) => await OpenOutside(SettingsFolder);
        OpenCredits.Click += (_, _) => ShowText("Credits", Credits);
        OpenAbout.Click += (_, _) => ShowText($"About {ProductInfo.Name}", About(_session.Store.FilePath, _session.Store.LogDir));
    }

    /// <summary>Opens a page, file or folder outside the app, only after a click. Says so when that can't be done.</summary>
    /// <param name="missing">what to say when the file isn't there</param>
    private async Task OpenOutside(string? what, string? missing = null)
    {
        var opened = false;
        var isMissing = missing != null && !File.Exists(what);
        try
        {
            if (what == SettingsFolder) Directory.CreateDirectory(what); // with --log, a first run makes it only when it saves
            opened = what != null && !isMissing && await Launch(what);
        }
        catch (Exception e) { _session.Log.Error($"Opening {what} failed", e); }
        _session.Log.Info(opened ? $"Opened {what} outside the app." : $"Couldn't open {what ?? "the log file, because this run has none"}.");
        if (!opened && !_closed) ShowMessage(what == null ? "This run has no log file."
            : isMissing ? missing!
            : SafeText.OneLine($"The system couldn't open {what}. Open it yourself."), []);
    }

    private void ShowHelp()
    {
        if (HelpOpen is { } open)
        {
            open.Activate();
            return;
        }
        var help = HelpOpen = new HelpWindow(RequestedThemeVariant);
        help.Closed += (_, _) => HelpOpen = null;
        help.Show(this);
    }

    private void ShowText(string title, string text)
    {
        TextOpen?.Close();
        var window = TextOpen = new TextWindow(title, text, RequestedThemeVariant, async link => await OpenOutside(link));
        window.Closed += (_, _) => { if (TextOpen == window) TextOpen = null; };
        window.Show(this);
        _session.Log.Debug($"Shown: {title}");
    }

    // An empty line parts the paragraphs, and an
    // address in a line of its own is a link.
    internal static string About(string settings, string logs) => $"""
        {ProductInfo.Name} {ProductInfo.Version}

        See what is inside Starfield plugins and mods. It only reads, and it never changes a plugin, a mod, or the game.

        Developed by Richard Bejtlich. Programmed by Claude Opus 5.6 and Claude Sonnet 5.6.

        Copyright (C) 2026 Richard Bejtlich. GPL-3.0 license, with no warranty.
        {SourcePage}

        Watch Richard Presents Starfield Essentials at YouTube:
        https://www.youtube.com/@RichardBejtlich

        Settings:
        {settings}

        Logs, one for each run:
        {logs}
        """;

    internal const string Credits = """
        Thank you to Bethesda Game Studios for making Starfield.

        Thank you to Noggog and the Mutagen project for Mutagen, the library that reads Starfield's plugins.
        https://github.com/Mutagen-Modding/Mutagen

        Thank you to the Avalonia project for the toolkit that draws this window on Windows and Linux.
        https://avaloniaui.net

        Thank you to Adam Hathcock and the SharpCompress project for the library that opens mod downloads.

        Thank you to Anthropic for Claude, which programmed this tool.

        This program could not exist without Richard's Public Modding Tools. They check, build, and test Starfield mods, and anyone can use them.
        https://taosecurity.github.io/#tools

        Thank you to the authors of every other library in this program. The NOTICE file in the download names them all and gives their licenses.

        This is an unofficial tool. Bethesda didn't make or approve it.
        """;
}

using SfModCheck;

namespace ContentExplorer.Core;

/// <summary>Looks for the PMT tools by their names. It starts none of them and changes no setting: the user picks what to
/// add from what it found.</summary>
public static class ToolFinder
{
    /// <summary>The names looked for. Any other tool can be added by its path.</summary>
    public static IReadOnlyList<string> Names { get; } =
        ["sf-mod-check", "sf-mod-build", "sf-cut-check", "sf-save-health", "sf-save-reader", "sf-load-order", "sf-patch-day", "sf-test-plan", "sf-pex-tools", "papyrus-log-check", "sf-papyrus-ref"];

    /// <summary>How many folders deep it looks below the picked one.</summary>
    public const int Depth = 3;

    // only what ProgramRunner.Problem lets run
    static readonly string Ending = OperatingSystem.IsWindows() ? ".exe" : "";
    static readonly HashSet<string> Files = Names.Select(n => n + Ending).ToHashSet(PathComparer);

    internal static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The full paths of the tools in this folder and the folders in it, in order. Links to other folders aren't
    /// followed. Throws SessionException when the folder can't be read.</summary>
    public static IReadOnlyList<string> InFolder(string folder, CancellationToken cancel = default)
    {
        var how = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = Depth, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var found = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(folder), "*", how))
            {
                cancel.ThrowIfCancellationRequested();
                if (Files.Contains(Path.GetFileName(file))) found.Add(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new SessionException($"The folder {SafeText.OneLine(folder)} can't be searched ({SafeText.OneLine(e.Message)}). Pick another.", e);
        }
        return [.. found.Order(PathComparer)];
    }

    /// <summary>The full paths of the tools in the folders of the PATH, in its order. A folder that isn't a full path is
    /// left out, because it would mean another place each time.</summary>
    /// <param name="path">for tests, in place of the PATH</param>
    public static IReadOnlyList<string> OnPath(string? path = null) =>
        [.. (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => folder.Trim('"')).Where(Path.IsPathFullyQualified)
            .SelectMany(folder => Names.Select(name => Path.GetFullPath(Path.Combine(folder, name + Ending))))
            .Where(File.Exists).Distinct(PathComparer)];
}

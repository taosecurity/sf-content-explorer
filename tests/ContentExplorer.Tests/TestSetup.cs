using System.Runtime.CompilerServices;
using SfModCheck;

// sf-mod-check's code keeps static lookup tables, so tests run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ContentExplorer.Tests;

/// <summary>A test's own temp folder. sf-mod-check's caches point into it, never at the user's own.</summary>
public class Sandbox : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("sce-test-").FullName;
    public string Caches => Path.Combine(Dir, "caches");

    public Sandbox() => LearnedCache.Root = Caches;

    public virtual void Dispose() => Directory.Delete(Dir, true);
}

static class Repo
{
    /// <summary>The repo's folder, from this file's own path.</summary>
    public static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", ".."));

    static string ThisFile([CallerFilePath] string path = "") => path;
}

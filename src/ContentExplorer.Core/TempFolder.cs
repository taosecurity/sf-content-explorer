namespace ContentExplorer.Core;

/// <summary>The app's temp folders.</summary>
static class TempFolder
{
    public static string Create() => Directory.CreateTempSubdirectory("content-explorer-").FullName;

    /// <summary>What to tell the user about a folder that Delete returned.</summary>
    public static string LeftText(string temp) => $"The temp folder {temp} couldn't be deleted. You can delete it.";

    /// <summary>Deletes the folder. Returns it when it can't be deleted, because another program holds a file in it.</summary>
    public static string? Delete(string temp)
    {
        for (bool again = false; ; again = true)
        {
            try { Directory.Delete(temp, true); return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (again) return temp;
                // Mutagen can leave an archive with a localized plugin's text open until its reader is collected
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;

namespace ContentExplorer.Core.Settings;

/// <summary>Source-generated JSON (works with trimming and single-file builds).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>Loads and saves <see cref="AppSettings"/>. A bad file never stops the program: it is logged, copied aside,
/// and the defaults are used.</summary>
public sealed class SettingsStore(AppPaths paths, Logger log)
{
    public string FilePath => paths.SettingsFile;
    /// <summary>The cache folder that goes with these settings (AppPaths.CacheDir).</summary>
    public string CacheDir => paths.CacheDir;
    /// <summary>The folder of the logs that goes with these settings (AppPaths.LogDir).</summary>
    public string LogDir => paths.LogDir;

    public AppSettings Load()
    {
        string file = paths.SettingsFile;
        var settings = new AppSettings();
        if (File.Exists(file)) settings = ReadFile(file) ?? settings;
        else log.Info($"No settings file at {file}; starting with defaults.");
        foreach (string fix in settings.Normalize())
            log.Warning($"Settings ({file}): {fix}");
        return settings;
    }

    /// <summary>Saves everything but the saved filters and the outside programs: those stay as the file has them, because
    /// another window may have changed them since this one read them (see <see cref="SaveFilters"/> and
    /// <see cref="SavePrograms"/>).</summary>
    public bool Save(AppSettings settings) => Write(settings, filters: false, programs: false);

    /// <summary>Changes the saved filters, starting from the ones in the file, and saves. When that fails (false), the
    /// change is undone, so the list never shows what the file doesn't have.</summary>
    public bool SaveFilters(AppSettings settings, Action<List<SavedFilter>> change)
    {
        var before = InFile()?.SavedFilters ?? settings.SavedFilters;
        settings.SavedFilters = [.. before];
        change(settings.SavedFilters);
        if (Write(settings, filters: true, programs: false)) return true;
        settings.SavedFilters = before;
        return false;
    }

    /// <summary>Saves the outside programs too, after the user changed them. Call ReadPrograms before the change.</summary>
    public bool SavePrograms(AppSettings settings) => Write(settings, filters: false, programs: true);

    /// <summary>Puts the outside programs that the file has into these settings.</summary>
    public void ReadPrograms(AppSettings settings)
    {
        if (InFile() is { } file) (settings.Spriggit, settings.SfModCheckProgram, settings.OtherTools) = (file.Spriggit, file.SfModCheckProgram, file.OtherTools);
    }

    // Null when there is no file or it can't be read (Load logs why); what is in memory holds then.
    private AppSettings? InFile()
    {
        try
        {
            var settings = JsonSerializer.Deserialize(File.ReadAllText(paths.SettingsFile), SettingsJsonContext.Default.AppSettings);
            settings?.Normalize();
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // What isn't to be saved is written as the file has it. The settings keep what their window shows.
    private bool Write(AppSettings settings, bool filters, bool programs)
    {
        var shown = (settings.SavedFilters, settings.Spriggit, settings.SfModCheckProgram, settings.OtherTools);
        if (!filters) settings.SavedFilters = InFile()?.SavedFilters ?? settings.SavedFilters;
        if (!programs) ReadPrograms(settings);
        try { return Write(settings); }
        finally { (settings.SavedFilters, settings.Spriggit, settings.SfModCheckProgram, settings.OtherTools) = shown; }
    }

    // Writes a temporary file and renames it, so a crash can't leave half a file.
    private bool Write(AppSettings settings)
    {
        string file = paths.SettingsFile;
        try
        {
            Directory.CreateDirectory(paths.ConfigDir);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings));
            File.Move(file + ".tmp", file, overwrite: true);
            log.Debug($"Settings saved to {file}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error($"Can't save the settings to {file}. Check that the folder can be written to", ex);
            return false;
        }
    }

    private AppSettings? ReadFile(string file)
    {
        try
        {
            var settings = JsonSerializer.Deserialize(File.ReadAllText(file), SettingsJsonContext.Default.AppSettings)
                           ?? throw new JsonException("The file holds 'null'.");
            log.Debug($"Settings read from {file}.");
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error($"Can't read the settings file {file}; using the defaults this time", ex);
        }
        catch (JsonException ex)
        {
            string bad = file + ".bad";
            try
            {
                File.Copy(file, bad, overwrite: true);
                log.Warning($"Settings file {file} is damaged ({ex.Message}). Using the defaults; the old file was copied to {bad}.");
            }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
            {
                log.Warning($"Settings file {file} is damaged ({ex.Message}). Using the defaults; it couldn't be copied to {bad} ({copy.Message}).");
            }
        }
        return null;
    }
}

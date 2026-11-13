using System.Text.Json;

namespace Hivewright.Core;

/// <summary>User settings persisted as JSON in the portable data folder.</summary>
public sealed class AppSettings
{
    /// <summary>Unlocks protected-key editing, offline hive files and Expert scan categories.</summary>
    public bool AdvancedMode { get; set; }

    /// <summary>Attempt a System Restore point before every clean and tweak batch.</summary>
    public bool CreateRestorePoint { get; set; } = true;

    /// <summary>Scan category ids the user has switched off.</summary>
    public HashSet<string> DisabledCategories { get; set; } = new() { "com" };

    /// <summary>Findings the user chose to ignore permanently (Finding.Key).</summary>
    public HashSet<string> IgnoreList { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Registry Editor bookmarks (display paths).</summary>
    public List<string> Bookmarks { get; set; } = new();

    /// <summary>Number of backup sessions to keep; older ones are pruned.</summary>
    public int BackupRetention { get; set; } = 50;

    // ---- persistence ------------------------------------------------------------------
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static AppSettings Current { get; private set; } = Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), Json) ?? new();
        }
        catch (Exception ex) { Log.Error("Settings load failed; using defaults", ex); }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            // Same durable pattern as backups: full write to a temp file, then atomic replace.
            var tmp = AppPaths.SettingsFile + ".tmp";
            DurableFile.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(this, Json));
            File.Move(tmp, AppPaths.SettingsFile, true);
        }
        catch (Exception ex) { Log.Error("Settings save failed", ex); }
    }
}

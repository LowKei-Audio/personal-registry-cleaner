namespace Hivewright.Core;

/// <summary>
/// Portable storage. Everything Hivewright writes (settings, logs, backups) lives in a
/// "HivewrightData" folder next to the EXE, so the app can run from a USB stick.
/// Falls back to %LOCALAPPDATA%\Hivewright only if the EXE folder is read-only.
/// </summary>
public static class AppPaths
{
    public static string DataDir { get; }
    public static string BackupsDir => Path.Combine(DataDir, "Backups");
    public static string LogsDir => Path.Combine(DataDir, "Logs");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static bool IsPortable { get; }

    static AppPaths()
    {
        var portable = Path.Combine(AppContext.BaseDirectory, "HivewrightData");
        if (CanWrite(portable)) { DataDir = portable; IsPortable = true; }
        else
        {
            DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hivewright");
            Directory.CreateDirectory(DataDir);
        }
        Directory.CreateDirectory(BackupsDir);
        Directory.CreateDirectory(LogsDir);
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}

/// <summary>Minimal append-only daily log for troubleshooting.</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string msg) => Write("INFO", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex is null ? msg : $"{msg} :: {ex}");

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(Path.Combine(AppPaths.LogsDir, $"{DateTime.Now:yyyy-MM-dd}.log"),
                    $"{DateTime.Now:HH:mm:ss} [{level}] {msg}{Environment.NewLine}");
        }
        catch { /* logging must never break the app */ }
    }
}

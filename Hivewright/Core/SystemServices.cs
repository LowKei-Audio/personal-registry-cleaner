using System.Diagnostics;
using Microsoft.Win32;

namespace Hivewright.Core;

/// <summary>
/// System Restore integration. Windows allows only one app-created restore point per 24 hours
/// by default and System Protection may be off, so the result is reported honestly; Hivewright's
/// own backups are always the primary safety net.
/// </summary>
public static class RestorePointService
{
    public sealed record Result(bool Created, string Message);

    public static async Task<Result> CreateAsync(string description)
    {
        if (!UserContext.IsAdmin) return new(false, "Skipped: a restore point needs administrator rights.");
        // Count points before and after, so a silently throttled request is not reported as success.
        var script =
            "$ErrorActionPreference='Stop';" +
            "$b=@(Get-ComputerRestorePoint -ErrorAction SilentlyContinue).Count;" +
            $"try{{Checkpoint-Computer -Description '{description.Replace("'", "''")}' -RestorePointType MODIFY_SETTINGS -WarningVariable w -WarningAction SilentlyContinue}}catch{{Write-Output ('ERR:'+$_.Exception.Message);exit}};" +
            "$a=@(Get-ComputerRestorePoint -ErrorAction SilentlyContinue).Count;" +
            "if($a -gt $b){'OK'}elseif($w){'WARN:'+$w[0]}else{'NONE'}";
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));
            var line = output.Trim().Split('\n').LastOrDefault()?.Trim() ?? "";
            return line switch
            {
                "OK" => new(true, "Restore point created."),
                _ when line.StartsWith("WARN:") => new(false, "Windows skipped the restore point (one was already created in the last 24 hours). Hivewright backups still protect this change."),
                _ when line.StartsWith("ERR:") => new(false, $"Restore point not created: {line[4..].Trim()} Hivewright backups still protect this change."),
                _ => new(false, "Restore point not created (System Protection may be off). Hivewright backups still protect this change."),
            };
        }
        catch (Exception ex)
        {
            Log.Error("Restore point failed", ex);
            return new(false, "Restore point could not be created. Hivewright backups still protect this change.");
        }
    }
}

/// <summary>
/// Loads registry hive FILES (SYSTEM, SOFTWARE, SAM, NTUSER.DAT …) from another drive or an
/// unbootable Windows install under HKLM\HW_&lt;name&gt; so they can be browsed and repaired.
/// </summary>
public static class OfflineHiveService
{
    public const string Prefix = "HW_";
    private static readonly List<string> Loaded = new();
    public static IReadOnlyList<string> LoadedKeys => Loaded;

    public static RegLocation Load(string file, string name)
    {
        RegistryService.EnsurePrivileges();
        var clean = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (clean.Length == 0) clean = "Hive";
        var keyName = Prefix + clean;
        int n = 2;
        while (RegistryService.Exists(new RegLocation(RegRoot.HKLM, keyName))) keyName = $"{Prefix}{clean}{n++}";

        var rc = Native.RegLoadKeyW(Native.HKEY_LOCAL_MACHINE, keyName, file);
        if (rc != Native.ERROR_SUCCESS)
        {
            // Tell apart "this file is bad" from "Windows on this PC refuses hive loads at all":
            // if Windows' own reg.exe cannot load the same file either, say so plainly.
            if (WindowsCanLoad(file)) Native.Check(rc, $"Loading hive file {file}");
            throw new InvalidOperationException(
                "Windows on this PC refused to load the hive file, and its own \"reg load\" command refuses it too. " +
                "This is a Windows restriction on this PC, not a problem with the file or with Hivewright. " +
                $"(Windows error {rc}: {new System.ComponentModel.Win32Exception(rc).Message})");
        }
        Loaded.Add(keyName);
        Log.Info($"Loaded offline hive {file} at HKLM\\{keyName}");
        return new RegLocation(RegRoot.HKLM, keyName);
    }

    /// <summary>Asks Windows' own reg.exe to load (and immediately unload) the file. True if it can.</summary>
    public static bool WindowsCanLoad(string file)
    {
        const string probe = @"HKLM\HW_ProbeLoad";
        bool Run(string args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("reg.exe", args)
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return p.ExitCode == 0;
        }
        try
        {
            if (!Run($"load {probe} \"{file}\"")) return false;
            Run($"unload {probe}");
            return true;
        }
        catch (Exception ex) { Log.Error("reg.exe probe failed", ex); return true; } // unknown: report the real error
    }

    /// <summary>Unloads a hive. All open handles beneath it must be closed first.</summary>
    public static void Unload(string keyName)
    {
        RegistryService.EnsurePrivileges();
        GC.Collect(); GC.WaitForPendingFinalizers(); // release any lingering RegistryKey handles
        Native.Check(Native.RegUnLoadKeyW(Native.HKEY_LOCAL_MACHINE, keyName), $"Unloading HKLM\\{keyName}");
        Loaded.Remove(keyName);
        Log.Info($"Unloaded offline hive HKLM\\{keyName}");
    }

    public static void UnloadAll()
    {
        foreach (var k in Loaded.ToList())
            try { Unload(k); } catch (Exception ex) { Log.Error($"Unload of {k} failed at exit", ex); }
    }

    public static bool IsOfflineRoot(RegLocation loc) =>
        loc.Root == RegRoot.HKLM && !loc.SubKey.Contains('\\') && Loaded.Contains(loc.SubKey, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Shell actions offered after tweaks.</summary>
public static class ShellActions
{
    /// <summary>Restarts Explorer so taskbar/Explorer tweaks take effect without signing out.</summary>
    public static void RestartExplorer()
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
            try { p.Kill(); p.WaitForExit(5000); } catch { /* already gone */ }
        // Windows normally relaunches the shell automatically; start it if it did not.
        Thread.Sleep(1500);
        if (Process.GetProcessesByName("explorer").Length == 0)
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
    }

    /// <summary>Restarts the PC after a short delay. THIS RESTARTS THE MACHINE.</summary>
    public static void RestartComputer() =>
        Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 5 /c \"Hivewright: restarting to apply registry changes\"")
        { CreateNoWindow = true, UseShellExecute = false });

    public static void SignOut() =>
        Process.Start(new ProcessStartInfo("shutdown.exe", "/l") { CreateNoWindow = true, UseShellExecute = false });

    public static void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
}

/// <summary>Pending-reboot and hive-size facts for the Health Synopsis.</summary>
public static class SystemFacts
{
    public static List<string> PendingRebootReasons()
    {
        var reasons = new List<string>();
        if (RegistryService.Exists(new(RegRoot.HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")))
            reasons.Add("Windows component servicing");
        if (RegistryService.Exists(new(RegRoot.HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")))
            reasons.Add("Windows Update");
        var pfro = RegistryService.ReadRaw(new RegLocation(RegRoot.HKLM, @"SYSTEM\CurrentControlSet\Control\Session Manager"), "PendingFileRenameOperations");
        if (pfro is not null && pfro.AsMulti().Length > 0) reasons.Add("Pending file renames");
        return reasons;
    }

    public static List<(string Name, long Bytes)> HiveSizes()
    {
        var list = new List<(string, long)>();
        var cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "config");
        foreach (var n in new[] { "SOFTWARE", "SYSTEM", "DEFAULT", "SAM", "SECURITY" })
            Add(list, $"HKLM\\{n}", Path.Combine(cfg, n));
        Add(list, "Your user hive (NTUSER.DAT)", Path.Combine(UserContext.ProfileDir, "NTUSER.DAT"));
        Add(list, "Your classes hive (UsrClass.dat)", Path.Combine(UserContext.ProfileDir, @"AppData\Local\Microsoft\Windows\UsrClass.dat"));
        return list;
    }

    private static void Add(List<(string, long)> list, string name, string file)
    {
        try { var fi = new FileInfo(file); if (fi.Exists) list.Add((name, fi.Length)); } catch { /* locked metadata */ }
    }

    public static string FormatBytes(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };
}

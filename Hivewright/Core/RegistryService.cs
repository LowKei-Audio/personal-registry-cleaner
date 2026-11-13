using System.Security;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Hivewright.Core;

public enum KeyState { Missing, Readable, Denied }

/// <summary>
/// The single gateway to the live registry. Handles:
///  • logical → physical mapping (HKCU goes to the signed-in user's hive),
///  • 32/64-bit views,
///  • exact raw value IO, and
///  • "protected" access via SeBackup/SeRestore privileges, which lets an administrator
///    read and write keys owned by TrustedInstaller/SYSTEM WITHOUT changing their
///    owner or permissions (no ACL side effects to clean up afterwards).
/// </summary>
public static class RegistryService
{
    private static readonly Dictionary<(RegRoot, RegistryView), RegistryKey> Bases = new();
    private static bool _privilegesEnabled;

    public static RegistryKey BaseKey(RegRoot root, RegistryView view)
    {
        lock (Bases)
        {
            if (Bases.TryGetValue((root, view), out var k)) return k;
            var hive = root switch
            {
                RegRoot.HKCR => RegistryHive.ClassesRoot,
                RegRoot.HKCU when UserContext.IsRedirected => RegistryHive.Users,
                RegRoot.HKCU => RegistryHive.CurrentUser,
                RegRoot.HKLM => RegistryHive.LocalMachine,
                RegRoot.HKU => RegistryHive.Users,
                _ => RegistryHive.CurrentConfig,
            };
            return Bases[(root, view)] = RegistryKey.OpenBaseKey(hive, view);
        }
    }

    /// <summary>Maps a logical location to (base key, physical subkey path).</summary>
    public static (RegistryKey Base, string Path) Resolve(RegLocation loc)
    {
        var path = loc.SubKey;
        if (loc.Root == RegRoot.HKCU && UserContext.IsRedirected)
            path = path.Length == 0 ? UserContext.UserHivePath : $"{UserContext.UserHivePath}\\{path}";
        return (BaseKey(loc.Root, loc.View), path);
    }

    /// <summary>Path understood by reg.exe (HKCU expanded to HKU\SID when redirected).</summary>
    public static string RegExePath(RegLocation loc)
    {
        if (loc.Root == RegRoot.HKCU && UserContext.IsRedirected)
            return $"HKU\\{UserContext.UserHivePath}" + (loc.SubKey.Length > 0 ? "\\" + loc.SubKey : "");
        return loc.Root + (loc.SubKey.Length > 0 ? "\\" + loc.SubKey : "");
    }

    private static RegistryKey? OpenRaw(RegistryKey b, string path, bool writable) =>
        b.OpenSubKey(path, writable); // "" yields a new handle to the root, so callers may always dispose

    /// <summary>Opens for reading; returns null if missing or access is denied.</summary>
    public static RegistryKey? OpenRead(RegLocation loc)
    {
        try { var (b, p) = Resolve(loc); return OpenRaw(b, p, false); }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    public static KeyState Probe(RegLocation loc)
    {
        try
        {
            var (b, p) = Resolve(loc);
            using var k = OpenRaw(b, p, false);
            return k is null ? KeyState.Missing : KeyState.Readable;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException) { return KeyState.Denied; }
        catch (IOException) { return KeyState.Missing; }
    }

    public static bool Exists(RegLocation loc) => Probe(loc) != KeyState.Missing;

    /// <summary>
    /// Opens for writing. With <paramref name="privileged"/>, access-denied falls back to a
    /// backup/restore-semantics handle (administrators only).
    /// </summary>
    public static RegistryKey OpenWrite(RegLocation loc, bool create, bool privileged)
    {
        var (b, p) = Resolve(loc);
        try
        {
            var k = create ? b.CreateSubKey(p, true) : OpenRaw(b, p, true);
            return k ?? throw new KeyNotFoundException($"Key not found: {loc.Display}");
        }
        catch (Exception e) when (privileged && e is SecurityException or UnauthorizedAccessException)
        {
            Log.Info($"Access denied on {loc.Display}; using backup/restore privileges");
            return OpenPrivileged(loc, create);
        }
    }

    /// <summary>Opens any key (read + write) using SeBackup/SeRestore privileges.</summary>
    public static RegistryKey OpenPrivileged(RegLocation loc, bool create)
    {
        EnsurePrivileges();
        if (!create && Probe(loc) == KeyState.Missing) throw new KeyNotFoundException($"Key not found: {loc.Display}");

        // Backup-semantics opens ignore the WOW64 view flag, so 32-bit paths are mapped by hand.
        var (_, path) = Resolve(loc);
        var baseKey = BaseKey(loc.Root, RegistryView.Registry64);
        if (loc.View == RegistryView.Registry32) path = MapWow64(loc.Root, path);

        var rc = Native.RegCreateKeyExW(baseKey.Handle, path, 0, null, Native.REG_OPTION_BACKUP_RESTORE,
            Native.KEY_ALL_ACCESS, IntPtr.Zero, out SafeRegistryHandle h, out _);
        Native.Check(rc, $"Privileged open of {loc.Display}");
        return RegistryKey.FromHandle(h, RegistryView.Registry64);
    }

    /// <summary>
    /// Opens a child key with backup semantics (used while snapshotting/restoring protected trees).
    /// Callers pass names obtained by enumerating <paramref name="parent"/>, so the key exists;
    /// with <paramref name="create"/> it is created when absent (restore path).
    /// </summary>
    public static RegistryKey? OpenChildPrivileged(RegistryKey parent, string name, bool create = false)
    {
        EnsurePrivileges();
        if (!create && !SafeSubKeyNames(parent).Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
        var rc = Native.RegCreateKeyExW(parent.Handle, name, 0, null, Native.REG_OPTION_BACKUP_RESTORE,
            Native.KEY_ALL_ACCESS, IntPtr.Zero, out SafeRegistryHandle h, out _);
        return rc == 0 ? RegistryKey.FromHandle(h, RegistryView.Registry64) : null;
    }

    /// <summary>
    /// Deletes a key and its whole subtree. Tries the normal way first; if Windows denies access and
    /// <paramref name="privileged"/> is allowed, deletes bottom-up with backup/restore-semantics handles,
    /// which carry DELETE access regardless of the keys' permissions. (RegDeleteTree cannot do this: it
    /// reopens every subkey with normal access checks.)
    /// </summary>
    public static void DeleteTree(RegLocation loc, bool privileged)
    {
        var parent = loc.Parent ?? throw new InvalidOperationException("A root hive cannot be deleted.");
        try
        {
            using var p = OpenWrite(parent, create: false, privileged: false);
            Native.Check(Native.RegDeleteTreeW(p.Handle, loc.Name), $"Deleting {loc.Display}");
            if (Exists(loc)) p.DeleteSubKey(loc.Name, false);
            return;
        }
        catch (Exception e) when (privileged && UserContext.IsAdmin && IsAccessDenied(e))
        {
            Log.Info($"Normal delete of {loc.Display} denied; deleting with backup/restore privileges");
        }
        using var k = OpenPrivileged(loc, create: false);
        DeletePrivilegedHandle(k);
    }

    private static void DeletePrivilegedHandle(RegistryKey key)
    {
        foreach (var name in SafeSubKeyNames(key))
        {
            using var child = OpenChildPrivileged(key, name)
                              ?? throw new UnauthorizedAccessException($"Could not open subkey '{name}' for deletion.");
            DeletePrivilegedHandle(child);
        }
        var status = Native.NtDeleteKey(key.Handle);
        if (status != 0) throw new UnauthorizedAccessException($"Windows refused to delete the key (NTSTATUS 0x{status:X8}).");
    }

    /// <summary>Access-denied in any of the forms .NET and Win32 report it.</summary>
    public static bool IsAccessDenied(Exception e) =>
        e is UnauthorizedAccessException or SecurityException
        || e is System.ComponentModel.Win32Exception { NativeErrorCode: 5 };

    public static void EnsurePrivileges()
    {
        if (_privilegesEnabled) return;
        if (!UserContext.IsAdmin) throw new UnauthorizedAccessException("Protected keys require Hivewright to run as administrator.");
        var ok = Native.EnablePrivilege("SeBackupPrivilege") & Native.EnablePrivilege("SeRestorePrivilege");
        if (!ok) throw new UnauthorizedAccessException("Could not enable SeBackupPrivilege/SeRestorePrivilege.");
        _privilegesEnabled = true;
    }

    private static string MapWow64(RegRoot root, string path)
    {
        if (root == RegRoot.HKLM && path.StartsWith("SOFTWARE", StringComparison.OrdinalIgnoreCase)
            && !path.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase))
            return "SOFTWARE\\WOW6432Node" + path[8..];
        if (root == RegRoot.HKCR && !path.StartsWith("WOW6432Node", StringComparison.OrdinalIgnoreCase)
            && (path.StartsWith("CLSID", StringComparison.OrdinalIgnoreCase) || path.StartsWith("Interface", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("TypeLib", StringComparison.OrdinalIgnoreCase) || path.StartsWith("AppID", StringComparison.OrdinalIgnoreCase)))
            return "WOW6432Node\\" + path;
        return path;
    }

    // ---- raw values ------------------------------------------------------------------
    /// <summary>Reads a value byte-for-byte. Empty name = the (Default) value. Null if absent.</summary>
    public static RawValue? ReadRaw(RegistryKey key, string name)
    {
        int size = 0;
        var rc = Native.RegQueryValueExW(key.Handle, name, IntPtr.Zero, out var type, null, ref size);
        if (rc == Native.ERROR_FILE_NOT_FOUND) return null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var buf = new byte[size];
            rc = Native.RegQueryValueExW(key.Handle, name, IntPtr.Zero, out type, buf, ref size);
            if (rc == Native.ERROR_SUCCESS) return new RawValue(type, size == buf.Length ? buf : buf[..size]);
            if (rc != Native.ERROR_MORE_DATA) break;
        }
        return rc == Native.ERROR_FILE_NOT_FOUND ? null : throw new IOException($"Could not read value '{name}' (error {rc}).");
    }

    public static void WriteRaw(RegistryKey key, string name, RawValue value) =>
        Native.Check(Native.RegSetValueExW(key.Handle, name, 0, value.Type, value.Data, value.Data.Length), $"Writing value '{name}'");

    public static RawValue? ReadRaw(RegLocation loc, string name)
    {
        using var k = OpenRead(loc);
        return k is null ? null : ReadRaw(k, name);
    }

    /// <summary>Enumerates subkey names, returning an empty list on access denied.</summary>
    public static string[] SafeSubKeyNames(RegistryKey key)
    {
        try { return key.GetSubKeyNames(); } catch { return Array.Empty<string>(); }
    }

    public static string[] SafeValueNames(RegistryKey key)
    {
        try { return key.GetValueNames(); } catch { return Array.Empty<string>(); }
    }
}

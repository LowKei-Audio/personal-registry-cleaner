using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Hivewright.Core;

/// <summary>Win32 interop used by the registry, privilege, session and theming layers.</summary>
internal static class Native
{
    // ---- Registry ----------------------------------------------------------------------
    public const int REG_OPTION_NON_VOLATILE = 0x0;
    public const int REG_OPTION_BACKUP_RESTORE = 0x4;
    public const int KEY_ALL_ACCESS = 0xF003F;
    public const int KEY_READ = 0x20019;
    public const int ERROR_SUCCESS = 0;
    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_MORE_DATA = 234;
    public static readonly IntPtr HKEY_LOCAL_MACHINE = new(unchecked((int)0x80000002));
    public static readonly IntPtr HKEY_USERS = new(unchecked((int)0x80000003));

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegCreateKeyExW(SafeRegistryHandle hKey, string lpSubKey, int reserved, string? lpClass,
        int dwOptions, int samDesired, IntPtr lpSecurityAttributes, out SafeRegistryHandle phkResult, out int disposition);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegQueryValueExW(SafeRegistryHandle hKey, string? lpValueName, IntPtr reserved,
        out int lpType, byte[]? lpData, ref int lpcbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegSetValueExW(SafeRegistryHandle hKey, string? lpValueName, int reserved,
        int dwType, byte[] lpData, int cbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegRenameKey(SafeRegistryHandle hKey, string lpSubKeyName, string lpNewKeyName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegDeleteTreeW(SafeRegistryHandle hKey, string? lpSubKey);

    /// <summary>Deletes the key behind an open handle (needs DELETE access, which a backup-semantics handle has).</summary>
    [DllImport("ntdll.dll")]
    public static extern int NtDeleteKey(SafeRegistryHandle keyHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegLoadKeyW(IntPtr hKey, string lpSubKey, string lpFile);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegUnLoadKeyW(IntPtr hKey, string lpSubKey);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegSaveKeyExW(SafeRegistryHandle hKey, string lpFile, IntPtr lpSecurityAttributes, int flags);

    /// <summary>Throws a descriptive exception for a non-zero Win32 registry status.</summary>
    public static void Check(int status, string what)
    {
        if (status != ERROR_SUCCESS)
            throw new Win32Exception(status, $"{what} failed: {new Win32Exception(status).Message}");
    }

    // ---- Privileges --------------------------------------------------------------------
    private const int TOKEN_ADJUST_PRIVILEGES = 0x20;
    private const int TOKEN_QUERY = 0x8;
    private const int SE_PRIVILEGE_ENABLED = 0x2;
    private const int ERROR_NOT_ALL_ASSIGNED = 1300;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES { public int Count; public LUID Luid; public int Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state,
        int len, IntPtr prev, IntPtr retLen);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    /// <summary>Enables a privilege the token already holds (e.g. SeRestorePrivilege). Returns false if not held.</summary>
    public static bool EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token)) return false;
        try
        {
            if (!LookupPrivilegeValueW(null, name, out var luid)) return false;
            var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
            return Marshal.GetLastWin32Error() != ERROR_NOT_ALL_ASSIGNED;
        }
        finally { CloseHandle(token); }
    }

    // ---- Sessions (who is actually signed in at the console) ----------------------------
    public const int WTSUserName = 5;
    public const int WTSDomainName = 7;

    [DllImport("kernel32.dll")]
    public static extern bool ProcessIdToSessionId(int pid, out int sessionId);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    public static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    public static extern void WTSFreeMemory(IntPtr memory);

    // ---- DWM (dark title bar) ------------------------------------------------------------
    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}

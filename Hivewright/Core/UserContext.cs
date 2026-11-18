using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace Hivewright.Core;

/// <summary>
/// Resolves WHO the per-user registry belongs to.
///
/// When a standard user approves a UAC prompt with a different administrator's
/// credentials, the elevated process's HKEY_CURRENT_USER is the administrator's hive,
/// not the person at the keyboard. Every HKCU read/write in Hivewright is therefore
/// routed through <see cref="UserHivePath"/> (HKEY_USERS\&lt;SID&gt;) of the signed-in user.
/// </summary>
public static class UserContext
{
    public static SecurityIdentifier ProcessUser { get; }
    public static SecurityIdentifier InteractiveUser { get; }
    public static string InteractiveUserName { get; }
    public static bool IsAdmin { get; }

    /// <summary>True when HKCU of this process is NOT the signed-in user's hive.</summary>
    public static bool IsRedirected => ProcessUser != InteractiveUser;

    /// <summary>Path under HKEY_USERS of the signed-in user's hive.</summary>
    public static string UserHivePath => InteractiveUser.Value;

    /// <summary>The signed-in user's profile folder (for expanding %USERPROFILE% style paths).</summary>
    public static string ProfileDir { get; }

    static UserContext()
    {
        using var id = WindowsIdentity.GetCurrent();
        ProcessUser = id.User!;
        IsAdmin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        InteractiveUser = ProcessUser;
        InteractiveUserName = id.Name;

        try
        {
            if (Native.ProcessIdToSessionId(Environment.ProcessId, out var session))
            {
                var user = QuerySession(session, Native.WTSUserName);
                var domain = QuerySession(session, Native.WTSDomainName);
                if (!string.IsNullOrEmpty(user))
                {
                    var account = new NTAccount(string.IsNullOrEmpty(domain) ? user : $"{domain}\\{user}");
                    var sid = (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
                    // Only switch if that user's hive is actually loaded under HKEY_USERS.
                    using var hive = Registry.Users.OpenSubKey(sid.Value);
                    if (hive != null) { InteractiveUser = sid; InteractiveUserName = account.Value; }
                }
            }
        }
        catch (Exception ex) { Log.Error("Interactive user lookup failed; using process user", ex); }

        ProfileDir = ResolveProfileDir(InteractiveUser) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Log.Info($"Process user {ProcessUser}, interactive user {InteractiveUser} ({InteractiveUserName}), admin={IsAdmin}");
    }

    private static string? QuerySession(int session, int infoClass)
    {
        if (!Native.WTSQuerySessionInformationW(IntPtr.Zero, session, infoClass, out var buf, out _)) return null;
        try { return Marshal.PtrToStringUni(buf); }
        finally { Native.WTSFreeMemory(buf); }
    }

    private static string? ResolveProfileDir(SecurityIdentifier sid)
    {
        using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid.Value}");
        return k?.GetValue("ProfileImagePath") is string p ? Environment.ExpandEnvironmentVariables(p) : null;
    }

    /// <summary>
    /// Expands environment variables, substituting the signed-in user's profile folders
    /// so paths stored in their hive are checked against THEIR profile, not the admin's.
    /// </summary>
    public static string ExpandForUser(string text)
    {
        if (!text.Contains('%')) return text;
        if (IsRedirected)
        {
            text = ReplaceVar(text, "USERPROFILE", ProfileDir);
            text = ReplaceVar(text, "APPDATA", Path.Combine(ProfileDir, "AppData", "Roaming"));
            text = ReplaceVar(text, "LOCALAPPDATA", Path.Combine(ProfileDir, "AppData", "Local"));
            text = ReplaceVar(text, "TEMP", Path.Combine(ProfileDir, "AppData", "Local", "Temp"));
            text = ReplaceVar(text, "TMP", Path.Combine(ProfileDir, "AppData", "Local", "Temp"));
        }
        return Environment.ExpandEnvironmentVariables(text);
    }

    private static string ReplaceVar(string text, string name, string value) =>
        text.Replace($"%{name}%", value, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Windows build detection for gating tweaks.</summary>
public static class WinVersion
{
    public static int Build { get; } = Environment.OSVersion.Version.Build;
    public static bool IsWindows11 => Build >= 22000;
    public static string Display { get; } = Describe();

    /// <summary>Windows edition id, e.g. Core (Home), Professional, Enterprise, Education.</summary>
    public static string EditionId { get; } = ReadEditionId();

    /// <summary>0 = Home, 1 = Pro (and Pro for Workstations/Education), 2 = Enterprise or Education.</summary>
    public static int EditionTier { get; } = TierOf(EditionId);

    public static int TierOf(string editionId)
    {
        var e = editionId.ToLowerInvariant();
        if (e.StartsWith("enterprise") || e.StartsWith("iotenterprise") || e is "education" or "server"
            || e.StartsWith("serverstandard") || e.StartsWith("serverdatacenter")) return 2;
        if (e.StartsWith("professional") || e.StartsWith("pro")) return 1;
        return 0; // Core, CoreSingleLanguage, CoreCountrySpecific (Home) and anything unknown
    }

    private static string ReadEditionId()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return k?.GetValue("EditionID") as string ?? "";
    }

    private static string Describe()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var display = k?.GetValue("DisplayVersion") as string ?? "";
        var ubr = k?.GetValue("UBR") is int u ? $".{u}" : "";
        return $"Windows {(IsWindows11 ? "11" : "10")} {display} (build {Build}{ubr})".Replace("  ", " ");
    }
}

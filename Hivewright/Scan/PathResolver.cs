using Hivewright.Core;

namespace Hivewright.Scan;

/// <summary>
/// Turns registry data (command lines, file paths) into a file to check — and decides
/// whether it is genuinely missing.
///
/// Honesty rule: a path is only reported missing when we are CERTAIN. Anything ambiguous
/// (bare names, network shares, unplugged drives, script-host arguments) is skipped.
/// </summary>
public static class PathResolver
{
    private static readonly string[] Executable =
        { ".exe", ".dll", ".com", ".bat", ".cmd", ".vbs", ".js", ".ps1", ".scr", ".cpl", ".msc", ".lnk", ".ocx", ".sys", ".ax", ".drv", ".tlb" };

    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
        { "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "msiexec.exe", "explorer.exe", "conhost.exe", "schtasks.exe", "start" };

    private static readonly HashSet<string> DllHosts = new(StringComparer.OrdinalIgnoreCase) { "rundll32.exe", "rundll32", "regsvr32.exe", "regsvr32" };

    /// <summary>Extracts the target file from a command line. False = indeterminate (do not flag).</summary>
    public static bool TryGetTarget(string? command, out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(command)) return false;
        var cmd = UserContext.ExpandForUser(command.Trim());

        string first; string rest;
        if (cmd.StartsWith('"'))
        {
            var end = cmd.IndexOf('"', 1);
            if (end < 0) return false;
            first = cmd[1..end];
            rest = cmd[(end + 1)..].Trim();
        }
        else
        {
            (first, rest) = SplitUnquoted(cmd);
            if (first.Length == 0) return false;
        }

        var fileName = Path.GetFileName(first);
        if (Hosts.Contains(fileName)) return false;                      // arguments are opaque to us
        if (DllHosts.Contains(fileName))                                   // rundll32 x.dll,Entry → check x.dll
            return TryGetTarget(rest.Split(',')[0].Trim(), out path);

        path = first;
        return IsCheckable(path);
    }

    /// <summary>Handles unquoted paths with spaces by growing the candidate until it names a real file.</summary>
    private static (string first, string rest) SplitUnquoted(string cmd)
    {
        var parts = cmd.Split(' ');
        for (int i = 1; i <= parts.Length; i++)
        {
            var candidate = string.Join(' ', parts[..i]);
            if (File.Exists(candidate) || File.Exists(candidate + ".exe"))
                return (File.Exists(candidate) ? candidate : candidate + ".exe", string.Join(' ', parts[i..]));
            if (Executable.Any(e => candidate.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                return (candidate, string.Join(' ', parts[i..]));
        }
        // No token names a real file or carries a file extension: ambiguous, so report nothing.
        return ("", "");
    }

    /// <summary>Only fully-qualified local paths on drives that are present are checkable.</summary>
    public static bool IsCheckable(string path)
    {
        if (path.Length < 3 || path.StartsWith(@"\\") || path.Contains('%')) return false;
        if (!Path.IsPathFullyQualified(path)) return false;
        try
        {
            var root = Path.GetPathRoot(path);
            if (root is null || !Directory.Exists(root)) return false;        // drive not present (USB, unmapped)
            var drive = new DriveInfo(root);
            if (drive.DriveType is DriveType.Network or DriveType.Removable or DriveType.CDRom) return false;
        }
        catch { return false; }
        return true;
    }

    /// <summary>True when the file/folder exists, accounting for WOW64 System32 redirection.</summary>
    public static bool Exists(string path)
    {
        path = path.Trim().TrimEnd('\0');
        if (File.Exists(path) || Directory.Exists(path)) return true;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var (a, b) in new[] { ("System32", "SysWOW64"), ("SysWOW64", "System32"), ("Sysnative", "System32") })
        {
            var from = Path.Combine(win, a) + "\\";
            if (path.StartsWith(from, StringComparison.OrdinalIgnoreCase))
            {
                var alt = Path.Combine(win, b) + "\\" + path[from.Length..];
                if (File.Exists(alt) || Directory.Exists(alt)) return true;
            }
        }
        return false;
    }

    /// <summary>Convenience: command line resolves to a checkable path that does not exist.</summary>
    public static bool IsMissing(string? command, out string path) =>
        TryGetTarget(command, out path) && !Exists(path);

    /// <summary>Strips an icon index suffix like ",0" or ",-101".</summary>
    public static string StripIconIndex(string s)
    {
        var comma = s.LastIndexOf(',');
        return comma > 2 && int.TryParse(s[(comma + 1)..], out _) ? s[..comma] : s;
    }
}

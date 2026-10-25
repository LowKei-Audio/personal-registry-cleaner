using Microsoft.Win32;

namespace Hivewright.Core;

public enum RegRoot { HKCR, HKCU, HKLM, HKU, HKCC }

/// <summary>
/// A logical registry key address: root + subkey path + 32/64-bit view.
/// "Logical" because HKCU is resolved to the signed-in user's hive at access time.
/// </summary>
public sealed record RegLocation(RegRoot Root, string SubKey, RegistryView View = RegistryView.Registry64)
{
    public static string LongName(RegRoot r) => r switch
    {
        RegRoot.HKCR => "HKEY_CLASSES_ROOT",
        RegRoot.HKCU => "HKEY_CURRENT_USER",
        RegRoot.HKLM => "HKEY_LOCAL_MACHINE",
        RegRoot.HKU => "HKEY_USERS",
        _ => "HKEY_CURRENT_CONFIG",
    };

    /// <summary>Full path as regedit shows it, e.g. HKEY_LOCAL_MACHINE\SOFTWARE\Foo.</summary>
    public string Display => SubKey.Length == 0 ? LongName(Root) : $"{LongName(Root)}\\{SubKey}";

    /// <summary>Short form, e.g. HKLM\SOFTWARE\Foo (plus a 32-bit marker when relevant).</summary>
    public string Short => (SubKey.Length == 0 ? Root.ToString() : $"{Root}\\{SubKey}") + (View == RegistryView.Registry32 ? " (32-bit)" : "");

    public string Name => SubKey.Length == 0 ? LongName(Root) : SubKey[(SubKey.LastIndexOf('\\') + 1)..];

    public RegLocation Child(string name) => this with { SubKey = SubKey.Length == 0 ? name : $"{SubKey}\\{name}" };

    public RegLocation? Parent
    {
        get
        {
            if (SubKey.Length == 0) return null;
            var i = SubKey.LastIndexOf('\\');
            return this with { SubKey = i < 0 ? "" : SubKey[..i] };
        }
    }

    public RegLocation WithView(RegistryView v) => this with { View = v };

    public override string ToString() => Short;

    /// <summary>
    /// Parses user input such as "Computer\HKEY_LOCAL_MACHINE\SOFTWARE", "HKLM:\Software\X",
    /// "hkcu\software" or a path pasted with quotes.
    /// </summary>
    public static bool TryParse(string? text, RegistryView view, out RegLocation location)
    {
        location = new RegLocation(RegRoot.HKLM, "", view);
        if (string.IsNullOrWhiteSpace(text)) return false;

        var t = text.Trim().Trim('"').Replace('/', '\\');
        if (t.StartsWith("Computer\\", StringComparison.OrdinalIgnoreCase)) t = t[9..];
        if (t.StartsWith("Registry::", StringComparison.OrdinalIgnoreCase)) t = t[10..];
        t = t.Trim('\\');

        var cut = t.IndexOf('\\');
        var head = (cut < 0 ? t : t[..cut]).TrimEnd(':');
        var rest = cut < 0 ? "" : t[(cut + 1)..];
        while (rest.Contains("\\\\")) rest = rest.Replace("\\\\", "\\");
        rest = rest.Trim('\\');

        RegRoot? root = head.ToUpperInvariant() switch
        {
            "HKEY_CLASSES_ROOT" or "HKCR" => RegRoot.HKCR,
            "HKEY_CURRENT_USER" or "HKCU" => RegRoot.HKCU,
            "HKEY_LOCAL_MACHINE" or "HKLM" => RegRoot.HKLM,
            "HKEY_USERS" or "HKU" => RegRoot.HKU,
            "HKEY_CURRENT_CONFIG" or "HKCC" => RegRoot.HKCC,
            _ => null,
        };
        if (root is null) return false;
        location = new RegLocation(root.Value, rest, view);
        return true;
    }
}

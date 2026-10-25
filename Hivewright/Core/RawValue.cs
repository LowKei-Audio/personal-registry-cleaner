using System.Globalization;
using System.Text;

namespace Hivewright.Core;

/// <summary>
/// A registry value exactly as stored: Win32 type code + raw bytes.
/// Backups use this form so every type (including REG_RESOURCE_LIST and other
/// rarely-seen types) restores byte-for-byte.
/// </summary>
public sealed record RawValue(int Type, byte[] Data)
{
    public const int NONE = 0, SZ = 1, EXPAND_SZ = 2, BINARY = 3, DWORD = 4, DWORD_BE = 5,
        LINK = 6, MULTI_SZ = 7, RESOURCE_LIST = 8, FULL_RESOURCE_DESCRIPTOR = 9,
        RESOURCE_REQUIREMENTS_LIST = 10, QWORD = 11;

    public string TypeName => TypeNameOf(Type);

    public static string TypeNameOf(int type) => type switch
    {
        NONE => "REG_NONE",
        SZ => "REG_SZ",
        EXPAND_SZ => "REG_EXPAND_SZ",
        BINARY => "REG_BINARY",
        DWORD => "REG_DWORD",
        DWORD_BE => "REG_DWORD_BIG_ENDIAN",
        LINK => "REG_LINK",
        MULTI_SZ => "REG_MULTI_SZ",
        RESOURCE_LIST => "REG_RESOURCE_LIST",
        FULL_RESOURCE_DESCRIPTOR => "REG_FULL_RESOURCE_DESCRIPTOR",
        RESOURCE_REQUIREMENTS_LIST => "REG_RESOURCE_REQUIREMENTS_LIST",
        QWORD => "REG_QWORD",
        _ => $"Type 0x{type:X}",
    };

    public bool IsString => Type is SZ or EXPAND_SZ;
    public bool IsNumber => Type is DWORD or QWORD or DWORD_BE;

    // ---- decoding --------------------------------------------------------------------
    public string AsString()
    {
        var s = Encoding.Unicode.GetString(Data, 0, Data.Length - Data.Length % 2);
        var nul = s.IndexOf('\0');
        return nul >= 0 ? s[..nul] : s;
    }

    public string[] AsMulti()
    {
        var s = Encoding.Unicode.GetString(Data, 0, Data.Length - Data.Length % 2);
        return s.Split('\0').Where((p, i) => p.Length > 0).ToArray();
    }

    public ulong AsNumber() => Type switch
    {
        DWORD when Data.Length >= 4 => BitConverter.ToUInt32(Data, 0),
        DWORD_BE when Data.Length >= 4 => (uint)(Data[0] << 24 | Data[1] << 16 | Data[2] << 8 | Data[3]),
        QWORD when Data.Length >= 8 => BitConverter.ToUInt64(Data, 0),
        _ => 0,
    };

    /// <summary>Single-line human display, like regedit's Data column.</summary>
    public string Display()
    {
        switch (Type)
        {
            case SZ: case EXPAND_SZ: return AsString();
            case MULTI_SZ: return string.Join(" | ", AsMulti());
            case DWORD: case DWORD_BE: { var n = AsNumber(); return $"0x{n:x8} ({n})"; }
            case QWORD: { var n = AsNumber(); return $"0x{n:x16} ({n})"; }
            default:
                if (Data.Length == 0) return "(zero-length binary value)";
                var hex = ToHex(Data.Length > 64 ? Data[..64] : Data);
                return Data.Length > 64 ? hex + " …" : hex;
        }
    }

    public static string ToHex(byte[] bytes) => string.Join(" ", bytes.Select(b => b.ToString("x2")));

    // ---- encoding --------------------------------------------------------------------
    public static RawValue FromString(string s, int type = SZ) => new(type, Encoding.Unicode.GetBytes(s + "\0"));

    public static RawValue FromMulti(IEnumerable<string> lines) =>
        new(MULTI_SZ, Encoding.Unicode.GetBytes(string.Concat(lines.Where(l => l.Length > 0).Select(l => l + "\0")) + "\0"));

    public static RawValue FromDword(uint v) => new(DWORD, BitConverter.GetBytes(v));
    public static RawValue FromQword(ulong v) => new(QWORD, BitConverter.GetBytes(v));

    /// <summary>Parses "00 af 3c", "00,af,3c", "00af3c" (and hex: prefixes from .reg files).</summary>
    public static bool TryParseHex(string text, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var clean = new string(text.Replace("hex:", "", StringComparison.OrdinalIgnoreCase)
            .Where(Uri.IsHexDigit).ToArray());
        if (clean.Length % 2 != 0) return false;
        bytes = new byte[clean.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = byte.Parse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber);
        return true;
    }

    /// <summary>Parses decimal or 0x-prefixed hexadecimal numbers.</summary>
    public static bool TryParseNumber(string text, bool hex, out ulong value)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { text = text[2..]; hex = true; }
        return hex
            ? ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)
            : ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    public bool SameAs(RawValue? other) => other is not null && other.Type == Type && other.Data.AsSpan().SequenceEqual(Data);
}

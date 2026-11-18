using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hivewright.Core;
using Microsoft.Win32;

namespace Hivewright.Tweaks;

public enum RestartNeed { None, Explorer, SignOut, Restart }

/// <summary>One registry operation in a tweak definition.</summary>
public sealed class TweakOp
{
    [JsonPropertyName("root")] public string Root { get; set; } = "HKCU";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "dword";
    [JsonPropertyName("value")] public string? Value { get; set; }
    [JsonPropertyName("view")] public string? View { get; set; }
    [JsonPropertyName("delete")] public bool Delete { get; set; }
    [JsonPropertyName("deleteKey")] public bool DeleteKey { get; set; }
    [JsonPropertyName("deleteIfEmpty")] public bool DeleteIfEmpty { get; set; }

    public RegLocation Location => new(Enum.Parse<RegRoot>(Root, true), Path,
        View == "32" ? RegistryView.Registry32 : RegistryView.Registry64);
}

/// <summary>A user-entered value for a "value" tweak.</summary>
public sealed class TweakVariable
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "int";
    [JsonPropertyName("min")] public long Min { get; set; }
    [JsonPropertyName("max")] public long Max { get; set; } = long.MaxValue;
    [JsonPropertyName("default")] public string Default { get; set; } = "";
    [JsonPropertyName("unit")] public string? Unit { get; set; }
    [JsonPropertyName("hint")] public string? Hint { get; set; }
    /// <summary>The typed number is multiplied by this before it is written (e.g. minutes -> ms = 60000).</summary>
    [JsonPropertyName("scale")] public long Scale { get; set; } = 1;

    public bool IsInt => Type == "int";

    /// <summary>Text to write for the user's input (scaled for numbers).</summary>
    public string ToStored(string input) =>
        IsInt && Scale > 1 && long.TryParse(input.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? (n * Scale).ToString(CultureInfo.InvariantCulture) : input.Trim();

    /// <summary>Text to show for a stored number (unscaled; stays raw if it is not a whole multiple).</summary>
    public string FromStored(ulong stored) =>
        Scale > 1 && stored % (ulong)Scale == 0 ? (stored / (ulong)Scale).ToString(CultureInfo.InvariantCulture)
                                               : stored.ToString(CultureInfo.InvariantCulture);

    /// <summary>Returns an error message, or null when the input is valid.</summary>
    public string? Validate(string input)
    {
        if (IsInt)
        {
            if (!long.TryParse(input.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                return $"{Label} must be a whole number.";
            if (n < Min || n > Max) return $"{Label} must be between {Min} and {Max}{(Unit is null ? "" : " " + Unit)}.";
            return null;
        }
        return input.Length > Max ? $"{Label} can be at most {Max} characters." : null;
    }
}

/// <summary>A tweak as defined in tweaks.json.</summary>
public sealed class TweakDefinition
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("category")] public string Category { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "toggle";
    [JsonPropertyName("restart")] public string Restart { get; set; } = "none";
    [JsonPropertyName("minBuild")] public int MinBuild { get; set; }
    [JsonPropertyName("maxBuild")] public int MaxBuild { get; set; }
    [JsonPropertyName("skipBuilds")] public int[]? SkipBuilds { get; set; }
    /// <summary>"pro" or "enterprise": editions below it ignore this setting, so it is hidden there.</summary>
    [JsonPropertyName("minEdition")] public string? MinEdition { get; set; }
    /// <summary>low | medium | high. High-risk tweaks always ask before turning on.</summary>
    [JsonPropertyName("risk")] public string Risk { get; set; } = "low";
    /// <summary>Shown in the default "Common" view.</summary>
    [JsonPropertyName("common")] public bool Common { get; set; }
    /// <summary>When it helps and what to watch out for (shown under "Details").</summary>
    [JsonPropertyName("details")] public string? Details { get; set; }
    /// <summary>Where the tweak came from (e.g. "PDF #052"), for traceability.</summary>
    [JsonPropertyName("source")] public string? Source { get; set; }
    /// <summary>Optional warning shown, and confirmed, before turning a risky tweak ON.</summary>
    [JsonPropertyName("confirm")] public string? Confirm { get; set; }
    [JsonPropertyName("on")] public List<TweakOp> On { get; set; } = new();
    [JsonPropertyName("off")] public List<TweakOp> Off { get; set; } = new();
    [JsonPropertyName("variables")] public List<TweakVariable> Variables { get; set; } = new();
    [JsonPropertyName("apply")] public List<TweakOp> Apply { get; set; } = new();
    [JsonPropertyName("reset")] public List<TweakOp> Reset { get; set; } = new();

    public bool IsToggle => Kind == "toggle";

    public RestartNeed RestartNeed => Restart switch
    {
        "explorer" => RestartNeed.Explorer,
        "signout" => RestartNeed.SignOut,
        "restart" => RestartNeed.Restart,
        _ => RestartNeed.None,
    };

    public bool IsHighRisk => Risk == "high";

    /// <summary>The warning to confirm before turning this on, if any (high risk always has one).</summary>
    public string? ConfirmText => Confirm ?? (IsHighRisk
        ? $"\"{Name}\" is marked high risk: it can weaken security or stop some software or devices from working. Every change is backed up and can be undone from the Undo Center."
        : null);

    public bool IsSupported(int build) => IsSupported(build, WinVersion.EditionTier);

    public bool IsSupported(int build, int editionTier) =>
        build >= MinBuild && (MaxBuild == 0 || build <= MaxBuild)
        && !(SkipBuilds is { Length: 2 } s && build >= s[0] && build <= s[1])
        && editionTier >= MinEditionTier;

    public int MinEditionTier => MinEdition switch { "pro" => 1, "enterprise" => 2, _ => 0 };

    public string? EditionNote => MinEdition switch
    {
        "pro" => "Pro, Enterprise and Education only",
        "enterprise" => "Enterprise and Education only",
        _ => null,
    };

    public bool TouchesMachine => On.Concat(Off).Concat(Apply).Concat(Reset).Any(o => o.Root is "HKLM" or "HKU");
}

/// <summary>Loads the tweak catalog and reads/applies tweak state through backed-up ChangeSets.</summary>
public static class TweakEngine
{
    private sealed class Catalog
    {
        [JsonPropertyName("tweaks")] public List<TweakDefinition> Tweaks { get; set; } = new();
        [JsonPropertyName("categoryOrder")] public List<string> CategoryOrder { get; set; } = new();
    }

    private static Catalog? _catalog;

    private static Catalog Load()
    {
        if (_catalog is not null) return _catalog;
        using var s = typeof(TweakEngine).Assembly.GetManifestResourceStream("Hivewright.tweaks.json")
                      ?? throw new InvalidOperationException("Tweak catalog resource is missing.");
        return _catalog = JsonSerializer.Deserialize<Catalog>(s, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip })
                          ?? new Catalog();
    }

    public static IReadOnlyList<TweakDefinition> LoadCatalog() => Load().Tweaks;

    /// <summary>Display order of categories (unknown categories sort last, alphabetically).</summary>
    public static IReadOnlyList<string> CategoryOrder => Load().CategoryOrder;

    /// <summary>True when the current registry state matches every "on" operation.</summary>
    public static bool IsOn(TweakDefinition t) => t.On.Count > 0 && t.On.All(Matches);

    private static bool Matches(TweakOp op)
    {
        var loc = op.Location;
        if (op.DeleteKey) return !RegistryService.Exists(loc);
        var current = RegistryService.ReadRaw(loc, op.Name ?? "");
        if (op.Delete) return current is null;
        if (current is null) return false;
        var wanted = Encode(op, op.Value ?? "");
        if (wanted.IsNumber && current.IsNumber) return wanted.AsNumber() == current.AsNumber();
        if (wanted.IsString && current.IsString) return wanted.AsString() == current.AsString();
        return wanted.SameAs(current);
    }

    /// <summary>Current values for a value tweak's variables (or defaults when unset).</summary>
    public static Dictionary<string, string> CurrentValues(TweakDefinition t)
    {
        var result = t.Variables.ToDictionary(v => v.Id, v => v.Default);
        foreach (var op in t.Apply)
        {
            if (op.Value is null || !op.Value.StartsWith('{') || !op.Value.EndsWith('}')) continue;
            var id = op.Value[1..^1];
            var raw = RegistryService.ReadRaw(op.Location, op.Name ?? "");
            if (raw is null) continue;
            var variable = t.Variables.FirstOrDefault(v => v.Id == id);
            if (raw.IsNumber) result[id] = variable?.FromStored(raw.AsNumber()) ?? raw.AsNumber().ToString(CultureInfo.InvariantCulture);
            else if (raw.IsString)
            {
                // Some numeric settings are stored as strings (e.g. CachedLogonsCount); unscale those too.
                var str = raw.AsString();
                result[id] = variable is { IsInt: true } && ulong.TryParse(str, out var n) ? variable.FromStored(n) : str;
            }
        }
        return result;
    }

    public static void SetToggle(TweakDefinition t, bool on, ChangeSet cs) => Run(on ? t.On : t.Off, null, cs, t.Name);

    public static void ApplyValues(TweakDefinition t, IReadOnlyDictionary<string, string> values, ChangeSet cs)
    {
        foreach (var v in t.Variables)
            if (v.Validate(values.GetValueOrDefault(v.Id, "")) is { } err) throw new ArgumentException(err);
        // Convert what the user typed into what the registry stores (e.g. minutes -> milliseconds).
        var stored = t.Variables.ToDictionary(v => v.Id, v => v.ToStored(values.GetValueOrDefault(v.Id, "")));
        Run(t.Apply, stored, cs, t.Name);
    }

    public static void ResetValues(TweakDefinition t, ChangeSet cs) => Run(t.Reset, null, cs, t.Name);

    private static void Run(IEnumerable<TweakOp> ops, IReadOnlyDictionary<string, string>? vars, ChangeSet cs, string label)
    {
        foreach (var op in ops)
        {
            var loc = op.Location;
            if (op.DeleteKey) { cs.DeleteKey(loc, privileged: true, label); continue; }
            var name = op.Name ?? "";
            if (op.Delete) { if (RegistryService.Exists(loc)) cs.DeleteValue(loc, name, privileged: true, label); continue; }

            var text = Substitute(op.Value ?? "", vars);
            if (op.DeleteIfEmpty && text.Trim().Length == 0)
            {
                if (RegistryService.Exists(loc)) cs.DeleteValue(loc, name, privileged: true, label);
                continue;
            }
            cs.SetValue(loc, name, Encode(op, text), privileged: true, label);
        }
    }

    private static string Substitute(string text, IReadOnlyDictionary<string, string>? vars)
    {
        if (vars is null) return text;
        foreach (var (k, v) in vars) text = text.Replace("{" + k + "}", v.Trim());
        return text;
    }

    public static RawValue Encode(TweakOp op, string text) => op.Type switch
    {
        "dword" => RawValue.FromDword(checked((uint)ParseNumber(text))),
        "qword" => RawValue.FromQword(ParseNumber(text)),
        "expand" => RawValue.FromString(text, RawValue.EXPAND_SZ),
        "multi" => RawValue.FromMulti(text.Split('|')),
        _ => RawValue.FromString(text),
    };

    /// <summary>Decimal, or hexadecimal with a 0x prefix (e.g. 0x80000001).</summary>
    private static ulong ParseNumber(string text)
    {
        text = text.Trim();
        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : ulong.Parse(text, CultureInfo.InvariantCulture);
    }
}

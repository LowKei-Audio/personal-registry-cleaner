using Hivewright.Core;
using Hivewright.ViewModels;

namespace Hivewright.Scan;

/// <summary>Safe: low-risk leftovers. Review: usually fine, check first. Expert: can break software if wrong.</summary>
public enum Risk { Safe, Review, Expert }

public enum FixKind { DeleteValue, DeleteKey }

/// <summary>One scan result. Shows exactly what will change and why it was flagged.</summary>
public sealed class Finding : ObservableObject
{
    public required string CategoryId { get; init; }
    public required string Category { get; init; }
    public required string Title { get; init; }
    /// <summary>Plain-English reason, e.g. "Points to C:\Old\app.exe, which no longer exists."</summary>
    public required string Reason { get; init; }
    public required RegLocation Location { get; init; }
    public string? ValueName { get; init; }
    /// <summary>More values removed together with <see cref="ValueName"/> (e.g. both MUI cache entries of one program).</summary>
    public IReadOnlyList<string> ExtraValueNames { get; init; } = Array.Empty<string>();
    public required Risk Risk { get; init; }
    public required FixKind Fix { get; init; }

    private bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    private string _status = "";
    /// <summary>Result after cleaning ("Cleaned", "Failed: …").</summary>
    public string Status { get => _status; set => Set(ref _status, value); }

    /// <summary>Stable identity used for the permanent ignore list.</summary>
    public string Key => $"{CategoryId}|{Location.Short}|{ValueName}".ToLowerInvariant();

    public string Target => Fix == FixKind.DeleteKey
        ? $"Delete key  {Location.Short}"
        : ExtraValueNames.Count > 0
            ? $"Delete {ExtraValueNames.Count + 1} values  {string.Join(", ", new[] { ValueName! }.Concat(ExtraValueNames))}  in  {Location.Short}"
            : $"Delete value  {(string.IsNullOrEmpty(ValueName) ? "(Default)" : ValueName)}  in  {Location.Short}";

    public string RiskLabel => Risk.ToString();
}

/// <summary>A pluggable scan category.</summary>
public abstract class ScanCategory
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract Risk Risk { get; }
    /// <summary>Expert categories are only offered in Advanced mode.</summary>
    public virtual bool AdvancedOnly => Risk == Risk.Expert;

    public abstract IEnumerable<Finding> Scan(CancellationToken ct);

    protected Finding Make(string title, string reason, RegLocation loc, string? value, FixKind fix, Risk? risk = null,
        IReadOnlyList<string>? extraValues = null) => new()
    {
        CategoryId = Id, Category = Name, Title = title, Reason = reason, Location = loc,
        ValueName = value, ExtraValueNames = extraValues ?? Array.Empty<string>(),
        Risk = risk ?? Risk, Fix = fix, IsSelected = (risk ?? Risk) == Risk.Safe,
    };

    protected static IEnumerable<RegLocation> BothViews(RegRoot root, string path)
    {
        yield return new RegLocation(root, path, Microsoft.Win32.RegistryView.Registry64);
        yield return new RegLocation(root, path, Microsoft.Win32.RegistryView.Registry32);
    }

    /// <summary>Enumerates (value name, string data) pairs; non-string values are skipped.</summary>
    protected static IEnumerable<(string Name, string Data)> StringValues(RegLocation loc)
    {
        using var k = RegistryService.OpenRead(loc);
        if (k is null) yield break;
        foreach (var n in RegistryService.SafeValueNames(k))
        {
            RawValue? raw = null;
            try { raw = RegistryService.ReadRaw(k, n); } catch { /* unreadable value */ }
            if (raw is { IsString: true }) yield return (n, raw.AsString());
        }
    }

    protected static string[] SubKeys(RegLocation loc)
    {
        using var k = RegistryService.OpenRead(loc);
        return k is null ? Array.Empty<string>() : RegistryService.SafeSubKeyNames(k);
    }

    protected static string? DefaultString(RegLocation loc, string valueName = "")
    {
        try { var r = RegistryService.ReadRaw(loc, valueName); return r is { IsString: true } ? r.AsString() : null; }
        catch { return null; }
    }
}

using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Hivewright.Core;
using Hivewright.ViewModels;
using Microsoft.Win32;

namespace Hivewright.Editor;

/// <summary>Lazily-loaded tree node. Children are enumerated only when the node is expanded.</summary>
public sealed class KeyNode : ObservableObject
{
    private static readonly KeyNode Placeholder = new(new RegLocation(RegRoot.HKLM, "\0"), null) { _name = "Loading…" };

    public RegLocation Location { get; private set; }
    public KeyNode? Parent { get; }
    public ObservableCollection<KeyNode> Children { get; } = new();

    private string _name;
    public string Name { get => _name; private set => Set(ref _name, value); }

    private bool _loaded;
    public bool IsPlaceholder => ReferenceEquals(this, Placeholder);

    public KeyNode(RegLocation location, KeyNode? parent, bool isRoot = false)
    {
        Location = location;
        Parent = parent;
        _name = isRoot ? RegLocation.LongName(location.Root) : location.Name;
        if (!location.SubKey.Contains('\0')) Children.Add(Placeholder); // shows the expand arrow
    }

    private bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { if (Set(ref _expanded, value) && value) EnsureLoaded(); }
    }

    private bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    private bool _denied;
    /// <summary>The key exists but could not be read with normal rights.</summary>
    public bool IsDenied { get => _denied; set => Set(ref _denied, value); }

    private bool _offline;
    public bool IsOfflineHive { get => _offline; set => Set(ref _offline, value); }

    /// <summary>Loads children once. With <paramref name="privileged"/>, protected keys are listed using backup rights.</summary>
    public void EnsureLoaded(bool force = false, bool privileged = false)
    {
        if (_loaded && !force) return;
        _loaded = true;
        Children.Clear();
        string[] names;
        try
        {
            using var k = privileged ? RegistryService.OpenPrivileged(Location, false) : RegistryService.OpenRead(Location);
            if (k is null)
            {
                IsDenied = RegistryService.Probe(Location) == KeyState.Denied;
                return;
            }
            IsDenied = false;
            names = RegistryService.SafeSubKeyNames(k);
        }
        catch { IsDenied = true; return; }

        foreach (var n in names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            var child = new KeyNode(Location.Child(n), this);
            if (Location.Root == RegRoot.HKLM && Location.SubKey.Length == 0 && OfflineHiveService.IsOfflineRoot(child.Location))
                child.IsOfflineHive = true;
            Children.Add(child);
        }
    }

    public void Reload(bool privileged = false) => EnsureLoaded(force: true, privileged);

    public void Rename(string newName)
    {
        Location = Parent!.Location.Child(newName);
        Name = newName;
        Raise(nameof(Location));
        _loaded = false;
        Children.Clear();
        Children.Add(Placeholder);
    }

    public void SetView(RegistryView v)
    {
        Location = Location.WithView(v);
        foreach (var c in Children) if (!c.IsPlaceholder) c.SetView(v);
    }
}

/// <summary>A row in the values list.</summary>
public sealed class ValueRow
{
    public required string Name { get; init; }
    public RawValue? Value { get; init; }
    public string DisplayName => Name.Length == 0 ? "(Default)" : Name;
    public string TypeName => Value?.TypeName ?? "REG_SZ";
    public string Data => Value is null ? "(value not set)" : Value.Display();
    public bool IsUnset => Value is null;
}

/// <summary>A search hit.</summary>
public sealed record SearchHit(RegLocation Location, string Kind, string ValueName, string Data)
{
    public string Path => Location.Display;
    public string ValueDisplay => Kind == "Key" ? "" : ValueName.Length == 0 ? "(Default)" : ValueName;
}

/// <summary>Search options + matcher.</summary>
public sealed class SearchQuery
{
    public string Text { get; init; } = "";
    public bool Keys { get; init; } = true;
    public bool ValueNames { get; init; } = true;
    public bool Data { get; init; } = true;
    public bool MatchCase { get; init; }
    public bool WholeWord { get; init; }
    public bool UseRegex { get; init; }

    private Regex? _rx;

    /// <summary>Builds the matcher. Returns an error message for an invalid regular expression.</summary>
    public string? Prepare()
    {
        if (Text.Length == 0) return "Type something to search for.";
        var opts = (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant;
        var pattern = UseRegex ? Text : Regex.Escape(Text);
        if (WholeWord) pattern = $@"(?<![\w]){pattern}(?![\w])";
        try { _rx = new Regex(pattern, opts, TimeSpan.FromMilliseconds(200)); return null; }
        catch (ArgumentException ex) { return $"That pattern is not valid: {ex.Message}"; }
    }

    public bool IsMatch(string s)
    {
        if (s.Length == 0) return false;
        try { return _rx!.IsMatch(s); } catch (RegexMatchTimeoutException) { return false; }
    }
}

/// <summary>Background registry search. Streams hits; skips keys it cannot read.</summary>
public static class RegistrySearch
{
    public const int MaxHits = 5000;

    public static void Run(IEnumerable<RegLocation> roots, SearchQuery q, Action<SearchHit> hit, Action<long> progress, CancellationToken ct)
    {
        long keys = 0; int hits = 0;
        foreach (var root in roots)
        {
            using var k = RegistryService.OpenRead(root);
            if (k is null) continue;
            if (!Walk(k, root)) return;
        }

        bool Walk(RegistryKey key, RegLocation loc)
        {
            var stack = new Stack<(RegistryKey Key, RegLocation Loc, bool Owned)>();
            stack.Push((key, loc, false));
            while (stack.Count > 0)
            {
                var (k, l, owned) = stack.Pop();
                try
                {
                    if (ct.IsCancellationRequested) return false;
                    if (++keys % 500 == 0) progress(keys);

                    if (q.Keys && q.IsMatch(l.Name) && !Emit(new SearchHit(l, "Key", "", ""))) return false;
                    if (q.ValueNames || q.Data)
                        foreach (var vn in RegistryService.SafeValueNames(k))
                        {
                            if (q.ValueNames && q.IsMatch(vn)) { if (!Emit(new SearchHit(l, "Value name", vn, Describe(k, vn)))) return false; continue; }
                            if (!q.Data) continue;
                            var data = Describe(k, vn, forSearch: true);
                            if (q.IsMatch(data) && !Emit(new SearchHit(l, "Data", vn, Describe(k, vn)))) return false;
                        }

                    foreach (var sub in RegistryService.SafeSubKeyNames(k))
                    {
                        RegistryKey? child = null;
                        try { child = k.OpenSubKey(sub, false); } catch { /* denied: skip */ }
                        if (child is not null) stack.Push((child, l.Child(sub), true));
                    }
                }
                finally { if (owned) k.Dispose(); }
            }
            return true;
        }

        bool Emit(SearchHit h)
        {
            hit(h);
            return ++hits < MaxHits;
        }
        progress(keys);
    }

    private static string Describe(RegistryKey k, string name, bool forSearch = false)
    {
        try
        {
            var v = RegistryService.ReadRaw(k, name);
            if (v is null) return "";
            if (forSearch && v.Type == RawValue.MULTI_SZ) return string.Join("\n", v.AsMulti());
            if (forSearch && v.IsNumber) return $"{v.AsNumber()} 0x{v.AsNumber():x}";
            return v.Display();
        }
        catch { return ""; }
    }
}

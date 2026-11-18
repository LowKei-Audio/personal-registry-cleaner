using System.Collections.ObjectModel;
using Hivewright.Core;
using Hivewright.Tweaks;

namespace Hivewright.ViewModels;

/// <summary>One input box of a custom-value tweak.</summary>
public sealed class VariableInput : ObservableObject
{
    public required TweakVariable Variable { get; init; }
    public string Label => Variable.Label;
    public string Unit => Variable.Unit ?? "";
    public string Hint => Variable.Hint ?? (Variable.IsInt ? $"Allowed: {Variable.Min} to {Variable.Max}" : "");
    public string Range => Variable.IsInt ? $"{Variable.Min}–{Variable.Max}" : "";

    private string _text = "";
    public string Text { get => _text; set { if (Set(ref _text, value)) Error = Variable.Validate(value) ?? ""; } }

    private string _error = "";
    public string Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error.Length > 0;
}

/// <summary>A tweak card.</summary>
public sealed class TweakItem : ObservableObject
{
    private readonly TweaksViewModel _owner;
    public TweakDefinition Def { get; }

    public TweakItem(TweakDefinition def, TweaksViewModel owner)
    {
        Def = def; _owner = owner;
        foreach (var v in def.Variables) Inputs.Add(new VariableInput { Variable = v });
        ApplyCommand = new AsyncCommand(() => _owner.ApplyValuesAsync(this), () => CanChange && Inputs.All(i => !i.HasError));
        ResetCommand = new AsyncCommand(() => _owner.ResetAsync(this), () => CanChange && Def.Reset.Count > 0);
        ShowKeysCommand = new RelayCommand(() => KeysVisible = !KeysVisible);
        SearchText = string.Join(" ", def.Name, def.Description, def.Category, def.Details,
            string.Join(" ", def.On.Concat(def.Apply).Select(o => $"{o.Path} {o.Name}")));
        Refresh();
    }

    public string Name => Def.Name;
    public string Description => Def.Description;
    public string Category => Def.Category;
    public bool IsCommon => Def.Common;

    /// <summary>"Medium risk" / "High risk" badge (low risk shows no badge).</summary>
    public string RiskLabel => Def.Risk switch { "high" => "High risk", "medium" => "Medium risk", _ => "" };
    public bool HasRisk => RiskLabel.Length > 0;
    /// <summary>Risk enum for the shared badge colors: medium = Review (amber), high = Expert (red).</summary>
    public Scan.Risk RiskTier => Def.Risk == "high" ? Scan.Risk.Expert : Scan.Risk.Review;

    public string? EditionNote => Def.EditionNote;
    public string? Details => Def.Details;
    public bool HasDetails => !string.IsNullOrWhiteSpace(Def.Details);

    /// <summary>Everything the search box matches against.</summary>
    public string SearchText { get; } = "";
    public bool IsToggle => Def.IsToggle;
    public bool IsSupported => Def.IsSupported(WinVersion.Build);
    public bool NeedsAdmin => Def.TouchesMachine && !UserContext.IsAdmin;
    public bool CanChange => IsSupported && !NeedsAdmin && !Busy;
    public bool HasReset => Def.Reset.Count > 0;

    public string? Note => !IsSupported ? (Def.MinEditionTier > WinVersion.EditionTier
                                              ? $"Not available on this edition of Windows ({Def.EditionNote})."
                                              : "Not available on this version of Windows.")
                         : NeedsAdmin ? "Needs administrator rights. Restart Hivewright as administrator to change this."
                         : null;

    public string RestartLabel => Def.RestartNeed switch
    {
        RestartNeed.Explorer => "Explorer restart",
        RestartNeed.SignOut => "Sign out required",
        RestartNeed.Restart => "Restart required",
        _ => "",
    };
    public bool HasRestart => Def.RestartNeed != RestartNeed.None;

    /// <summary>Exact keys and values this tweak touches (transparency, shown on request).</summary>
    public string KeysText => string.Join("\n", (Def.IsToggle ? Def.On : Def.Apply).Select(o =>
        o.DeleteKey ? $"{o.Root}\\{o.Path}  (delete key)"
        : o.Delete ? $"{o.Root}\\{o.Path}  →  delete {(string.IsNullOrEmpty(o.Name) ? "(Default)" : o.Name)}"
        : $"{o.Root}\\{o.Path}  →  {(string.IsNullOrEmpty(o.Name) ? "(Default)" : o.Name)} = {o.Value} [{o.Type}]"))
        + (Def.Source is null ? "" : $"\nSource: {Def.Source} of the 150 Windows Registry Hacks guide");

    private bool _keysVisible;
    public bool KeysVisible { get => _keysVisible; set => Set(ref _keysVisible, value); }

    public ObservableCollection<VariableInput> Inputs { get; } = new();

    private bool _isOn;
    /// <summary>Bound two-way to the switch: flipping it applies the change immediately (one click).</summary>
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (_isOn == value || _suppress) return;
            _ = _owner.SetToggleAsync(this, value);
        }
    }

    private bool _suppress;
    internal void SetOnSilently(bool v) { _suppress = true; _isOn = v; _suppress = false; Raise(nameof(IsOn)); }

    private bool _busy;
    public bool Busy { get => _busy; set { Set(ref _busy, value); Raise(nameof(CanChange)); } }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    public AsyncCommand ApplyCommand { get; }
    public AsyncCommand ResetCommand { get; }
    public RelayCommand ShowKeysCommand { get; }

    public void Refresh()
    {
        try
        {
            if (IsToggle) SetOnSilently(TweakEngine.IsOn(Def));
            else
            {
                var current = TweakEngine.CurrentValues(Def);
                foreach (var i in Inputs) i.Text = current.GetValueOrDefault(i.Variable.Id, i.Variable.Default);
            }
        }
        catch (Exception ex) { Status = $"Could not read current state: {ex.Message}"; }
    }
}

/// <summary>A collapsible category on the Tweaks page.</summary>
public sealed class TweakGroup : ObservableObject
{
    public required string Name { get; init; }
    public ObservableCollection<TweakItem> All { get; } = new();
    public ObservableCollection<TweakItem> Visible { get; } = new();

    private bool _expanded = true;
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }

    public bool HasVisible => Visible.Count > 0;
    public string CountText => Visible.Count == All.Count ? $"{All.Count}" : $"{Visible.Count} of {All.Count}";

    public void Apply(Func<TweakItem, bool> pass)
    {
        Visible.Clear();
        foreach (var i in All) if (pass(i)) Visible.Add(i);
        Raise(nameof(HasVisible)); Raise(nameof(CountText));
    }
}

/// <summary>Tweaks page: switches plus custom-value tweaks in collapsible categories.</summary>
public sealed class TweaksViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    public ObservableCollection<TweakItem> Items { get; } = new();
    public ObservableCollection<TweakGroup> Groups { get; } = new();

    public TweaksViewModel(MainViewModel main)
    {
        _main = main;
        foreach (var t in TweakEngine.LoadCatalog()) Items.Add(new TweakItem(t, this));
        var order = TweakEngine.CategoryOrder.ToList();
        foreach (var g in Items.GroupBy(i => i.Category)
                     .OrderBy(g => order.IndexOf(g.Key) is var k && k >= 0 ? k : int.MaxValue).ThenBy(g => g.Key))
        {
            var group = new TweakGroup { Name = g.Key };
            foreach (var i in g) group.All.Add(i);
            Groups.Add(group);
        }
        ExpandAllCommand = new RelayCommand(() => { foreach (var g in Groups) g.IsExpanded = true; });
        CollapseAllCommand = new RelayCommand(() => { foreach (var g in Groups) g.IsExpanded = false; });
        Refilter();
    }

    public RelayCommand ExpandAllCommand { get; }
    public RelayCommand CollapseAllCommand { get; }

    private string _search = "";
    public string Search { get => _search; set { if (Set(ref _search, value)) Refilter(); } }

    private string _show = "Common";
    /// <summary>Common | All | Toggles | Custom</summary>
    public string Show
    {
        get => _show;
        set
        {
            if (!Set(ref _show, value)) return;
            // The short Common list reads best open; the long lists start folded so categories are scannable.
            foreach (var g in Groups) g.IsExpanded = value == "Common";
            Refilter();
        }
    }

    private bool _hideUnsupported = true;
    public bool HideUnsupported { get => _hideUnsupported; set { if (Set(ref _hideUnsupported, value)) Refilter(); } }

    /// <summary>Search looks through every tweak, whatever view is selected.</summary>
    private bool Passes(TweakItem i) =>
        (!HideUnsupported || i.IsSupported) &&
        (Search.Length > 0 || Show switch
        {
            "Common" => i.IsCommon,
            "Toggles" => i.IsToggle,
            "Custom" => !i.IsToggle,
            _ => true,
        }) &&
        (Search.Length == 0 || Search.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                                     .All(w => i.SearchText.Contains(w, StringComparison.OrdinalIgnoreCase)));

    private void Refilter()
    {
        foreach (var g in Groups)
        {
            g.Apply(Passes);
            if (Search.Length > 0 && g.HasVisible) g.IsExpanded = true; // show search hits
        }
        Raise(nameof(ShownCount)); Raise(nameof(NothingFound));
    }

    public int ShownCount => Groups.Sum(g => g.Visible.Count);
    public bool NothingFound => ShownCount == 0;

    public int OnCount => Items.Count(i => i.IsToggle && i.IsOn);
    public string Summary =>
        $"{Items.Count(i => i.IsSupported)} tweaks available on this PC · {OnCount} switches on · {Items.Count(i => !i.IsToggle)} with values you choose";

    public void RefreshStates()
    {
        foreach (var i in Items) i.Refresh();
        Raise(nameof(Summary));
    }

    internal async Task SetToggleAsync(TweakItem item, bool on)
    {
        // Risky tweaks carry their own warning; confirming it replaces the generic restart notice.
        bool warned = false;
        if (on && item.Def.ConfirmText is { } warning)
        {
            var text = item.Def.RestartNeed == RestartNeed.Restart && !warning.Contains("restart", StringComparison.OrdinalIgnoreCase)
                ? warning + "\n\nThis requires a restart." : warning;
            if (!Views.Dialogs.Confirm($"{item.Name}?", text, "Turn on anyway", danger: true)) { item.Refresh(); return; }
            warned = true;
        }
        await RunAsync(item, $"Tweak: {item.Name} ({(on ? "on" : "off")})", cs => TweakEngine.SetToggle(item.Def, on, cs),
            on ? "Turned on." : "Turned off (Windows default).", skipRestartNotice: warned);
    }

    internal async Task ApplyValuesAsync(TweakItem item)
    {
        bool warned = false;
        if (item.Def.ConfirmText is { } warning)
        {
            if (!Views.Dialogs.Confirm($"{item.Name}?", warning, "Apply anyway", danger: true)) return;
            warned = true;
        }
        await RunAsync(item, $"Tweak: {item.Name}", cs => TweakEngine.ApplyValues(item.Def, item.Inputs.ToDictionary(i => i.Variable.Id, i => i.Text), cs),
            "Applied.", skipRestartNotice: warned);
    }

    internal Task ResetAsync(TweakItem item) =>
        RunAsync(item, $"Tweak: {item.Name} (reset)", cs => TweakEngine.ResetValues(item.Def, cs), "Reset to the Windows default.");

    /// <summary>Applies a tweak inside its own backed-up ChangeSet so each one can be undone individually.</summary>
    private async Task RunAsync(TweakItem item, string label, Action<ChangeSet> work, string done, bool skipRestartNotice = false)
    {
        if (!item.CanChange) { item.Refresh(); return; }
        if (!skipRestartNotice && item.Def.RestartNeed == RestartNeed.Restart &&
            !Views.Dialogs.Confirm("This requires a restart", $"\"{item.Name}\" takes effect after you restart your PC. Hivewright will not restart it for you; you can restart when convenient.", "Continue"))
        {
            item.Refresh();
            return;
        }

        item.Busy = true; item.Status = "Working…";
        try
        {
            var rp = await _main.RestorePointAsync("tweaks", oncePerSession: true);
            var cs = ChangeSet.Begin(label);
            if (rp.Length > 0) cs.RestorePoint = rp;
            await Task.Run(() => work(cs));
            item.Status = cs.HasChanges ? done : "Already set. Nothing changed.";
            if (cs.HasChanges) _main.FlagRestart(item.Def.RestartNeed);
        }
        catch (Exception ex)
        {
            item.Status = $"Not changed: {ex.Message}";
            Log.Error($"Tweak {item.Def.Id} failed", ex);
        }
        finally
        {
            item.Busy = false;
            item.Refresh();
            Raise(nameof(Summary));
        }
    }
}

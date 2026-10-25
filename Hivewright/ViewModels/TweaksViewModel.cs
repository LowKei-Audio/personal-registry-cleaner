using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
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
        Refresh();
    }

    public string Name => Def.Name;
    public string Description => Def.Description;
    public string Category => Def.Category;
    public bool IsToggle => Def.IsToggle;
    public bool IsSupported => Def.IsSupported(WinVersion.Build);
    public bool NeedsAdmin => Def.TouchesMachine && !UserContext.IsAdmin;
    public bool CanChange => IsSupported && !NeedsAdmin && !Busy;
    public bool HasReset => Def.Reset.Count > 0;

    public string? Note => !IsSupported ? "Not available on this version of Windows."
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
        o.DeleteKey ? $"{o.Root}\\{o.Path}  (key)"
        : $"{o.Root}\\{o.Path}  →  {(string.IsNullOrEmpty(o.Name) ? "(Default)" : o.Name)} = {o.Value} [{o.Type}]"));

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

/// <summary>Tweaks page: 30 toggles plus custom-value hacks, grouped by area.</summary>
public sealed class TweaksViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    public ObservableCollection<TweakItem> Items { get; } = new();
    public ICollectionView View { get; }

    public TweaksViewModel(MainViewModel main)
    {
        _main = main;
        foreach (var t in TweakEngine.LoadCatalog()) Items.Add(new TweakItem(t, this));
        View = CollectionViewSource.GetDefaultView(Items);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TweakItem.Category)));
        View.Filter = o => o is TweakItem i && Passes(i);
    }

    private string _search = "";
    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }

    private string _show = "All";
    /// <summary>All | Toggles | Custom</summary>
    public string Show { get => _show; set { if (Set(ref _show, value)) View.Refresh(); } }

    private bool _hideUnsupported = true;
    public bool HideUnsupported { get => _hideUnsupported; set { if (Set(ref _hideUnsupported, value)) View.Refresh(); } }

    private bool Passes(TweakItem i) =>
        (!HideUnsupported || i.IsSupported) &&
        (Show == "All" || (Show == "Toggles") == i.IsToggle) &&
        (Search.Length == 0 || i.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
                            || i.Description.Contains(Search, StringComparison.OrdinalIgnoreCase)
                            || i.Category.Contains(Search, StringComparison.OrdinalIgnoreCase));

    public int OnCount => Items.Count(i => i.IsToggle && i.IsOn);
    public string Summary => $"{OnCount} of {Items.Count(i => i.IsToggle && i.IsSupported)} tweaks on · {Items.Count(i => !i.IsToggle)} custom values";

    public void RefreshStates()
    {
        foreach (var i in Items) i.Refresh();
        Raise(nameof(Summary));
    }

    internal async Task SetToggleAsync(TweakItem item, bool on)
    {
        await RunAsync(item, $"Tweak: {item.Name} ({(on ? "on" : "off")})", cs => TweakEngine.SetToggle(item.Def, on, cs),
            on ? "Turned on." : "Turned off (Windows default).");
    }

    internal Task ApplyValuesAsync(TweakItem item) =>
        RunAsync(item, $"Tweak: {item.Name}", cs => TweakEngine.ApplyValues(item.Def, item.Inputs.ToDictionary(i => i.Variable.Id, i => i.Text), cs), "Applied.");

    internal Task ResetAsync(TweakItem item) =>
        RunAsync(item, $"Tweak: {item.Name} (reset)", cs => TweakEngine.ResetValues(item.Def, cs), "Reset to the Windows default.");

    /// <summary>Applies a tweak inside its own backed-up ChangeSet so each one can be undone individually.</summary>
    private async Task RunAsync(TweakItem item, string label, Action<ChangeSet> work, string done)
    {
        if (!item.CanChange) { item.Refresh(); return; }
        if (item.Def.RestartNeed == RestartNeed.Restart &&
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

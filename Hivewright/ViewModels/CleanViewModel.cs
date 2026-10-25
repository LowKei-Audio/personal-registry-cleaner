using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using Hivewright.Core;
using Hivewright.Scan;

namespace Hivewright.ViewModels;

/// <summary>Clean page: review findings by category and risk, choose, and clean with backup.</summary>
public sealed class CleanViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    public ObservableCollection<Finding> Items { get; } = new();
    public ICollectionView View { get; }

    public CleanViewModel(MainViewModel main)
    {
        _main = main;
        View = CollectionViewSource.GetDefaultView(Items);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Finding.Category)));
        View.Filter = o => o is Finding f && PassesFilter(f);

        CleanCommand = new AsyncCommand(CleanSelectedAsync, () => SelectedCount > 0);
        SelectSafeCommand = new RelayCommand(() => SetSelection(f => f.Risk == Risk.Safe));
        SelectVisibleCommand = new RelayCommand(() => SetSelection(f => PassesFilter(f)));
        ClearCommand = new RelayCommand(() => SetSelection(_ => false));
        IgnoreCommand = new RelayCommand(p => { if (p is Finding f) Ignore(f); });
        OpenInEditorCommand = new RelayCommand(p => { if (p is Finding f) Views.EditorWindow.OpenAt(f.Location, f.ValueName); });
        ScanCommand = new RelayCommand(() => { _main.Navigate(Page.Scan); _main.ScanVm.ScanCommand.Execute(null); });
    }

    public void Load(HealthReport? report)
    {
        foreach (var f in Items) f.PropertyChanged -= OnItemChanged;
        Items.Clear();
        if (report is not null)
            foreach (var f in report.Findings.OrderBy(f => f.Risk).ThenBy(f => f.Category).ThenBy(f => f.Title))
            {
                f.PropertyChanged += OnItemChanged;
                Items.Add(f);
            }
        RaiseCounts();
    }

    private void OnItemChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Finding.IsSelected)) RaiseCounts();
    }

    // ---- filtering ----------------------------------------------------------------------
    private string _risk = "All";
    /// <summary>All | Safe | Review | Expert</summary>
    public string RiskFilter { get => _risk; set { if (Set(ref _risk, value)) View.Refresh(); } }

    private string _search = "";
    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }

    private bool PassesFilter(Finding f) =>
        (RiskFilter == "All" || f.Risk.ToString() == RiskFilter) &&
        (Search.Length == 0 || f.Title.Contains(Search, StringComparison.OrdinalIgnoreCase)
                            || f.Reason.Contains(Search, StringComparison.OrdinalIgnoreCase)
                            || f.Location.Display.Contains(Search, StringComparison.OrdinalIgnoreCase));

    // ---- selection ----------------------------------------------------------------------
    public bool HasItems => Items.Count > 0;
    public int SelectedCount => Items.Count(f => f.IsSelected);
    public int SafeCount => Items.Count(f => f.Risk == Risk.Safe);
    public int ReviewCount => Items.Count(f => f.Risk == Risk.Review);
    public int ExpertCount => Items.Count(f => f.Risk == Risk.Expert);
    public string CleanLabel => SelectedCount == 0 ? "Clean selected" : $"Clean {SelectedCount} selected";

    private void SetSelection(Func<Finding, bool> pick)
    {
        foreach (var f in Items) f.IsSelected = pick(f);
        RaiseCounts();
    }

    private void RaiseCounts()
    {
        foreach (var n in new[] { nameof(HasItems), nameof(SelectedCount), nameof(SafeCount), nameof(ReviewCount), nameof(ExpertCount), nameof(CleanLabel) })
            Raise(n);
        _main.RaiseCleanBadge();
    }

    private string _message = "";
    public string Message { get => _message; set => Set(ref _message, value); }

    public AsyncCommand CleanCommand { get; }
    public RelayCommand SelectSafeCommand { get; }
    public RelayCommand SelectVisibleCommand { get; }
    public RelayCommand ClearCommand { get; }
    public RelayCommand IgnoreCommand { get; }
    public RelayCommand OpenInEditorCommand { get; }
    public RelayCommand ScanCommand { get; }

    private void Ignore(Finding f)
    {
        AppSettings.Current.IgnoreList.Add(f.Key);
        AppSettings.Current.Save();
        f.PropertyChanged -= OnItemChanged;
        Items.Remove(f);
        _main.Report?.Findings.Remove(f);
        Message = $"\"{f.Title}\" will be ignored in future scans. You can change this in Settings.";
        RaiseCounts();
    }

    private async Task CleanSelectedAsync()
    {
        var items = Items.Where(f => f.IsSelected).ToList();
        int risky = items.Count(f => f.Risk != Risk.Safe);
        var detail = $"{items.Count} {(items.Count == 1 ? "item" : "items")} will be removed from the registry." +
                     (risky > 0 ? $" {risky} of them {(risky == 1 ? "is" : "are")} marked Review or Expert." : "") +
                     "\n\nEverything is backed up first, so you can undo this from the Undo Center.";
        if (!Views.Dialogs.Confirm("Clean the selected items?", detail, "Clean now", danger: risky > 0)) return;
        Message = await CleanAsync(items, "Clean selected items");
    }

    /// <summary>Shared by the Scan prompt and this page. Returns a summary sentence.</summary>
    public async Task<string> CleanAsync(List<Finding> items, string label)
    {
        if (items.Count == 0) return "Nothing to clean.";
        var rp = await _main.RestorePointAsync(label, oncePerSession: false);
        var cs = ChangeSet.Begin(label);
        cs.RestorePoint = rp;
        _main.Status = $"Cleaning {items.Count} items…";
        var (ok, bad) = await Task.Run(() => ScanEngine.Clean(items, cs));
        _main.Status = "";

        _main.Report?.AfterClean();
        Load(_main.Report);
        _main.ScanVm.RaiseReport();
        UndoService.Prune(AppSettings.Current.BackupRetention);

        var msg = $"Cleaned {ok} {(ok == 1 ? "item" : "items")}." + (bad > 0 ? $" {bad} could not be cleaned (see details beside each item)." : "");
        if (bad > 0)
        {
            // Keep failed items visible with their reason.
            foreach (var f in items.Where(f => f.Status.StartsWith("Not cleaned")).Where(f => !Items.Contains(f))) Items.Add(f);
        }
        return string.IsNullOrEmpty(rp) ? msg : $"{msg} {rp}";
    }
}

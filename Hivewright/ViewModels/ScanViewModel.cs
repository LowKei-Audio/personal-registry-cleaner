using System.Collections.ObjectModel;
using Hivewright.Core;
using Hivewright.Scan;

namespace Hivewright.ViewModels;

/// <summary>A scan category chip the user can switch on or off.</summary>
public sealed class CategoryToggle : ObservableObject
{
    public required ScanCategory Category { get; init; }
    public string Name => Category.Name;
    public string Description => Category.Description;
    public Risk Risk => Category.Risk;

    private bool _enabled;
    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (!Set(ref _enabled, value)) return;
            var s = AppSettings.Current;
            if (value) s.DisabledCategories.Remove(Category.Id); else s.DisabledCategories.Add(Category.Id);
            s.Save();
        }
    }
}

/// <summary>Scan page: one-click scan, live progress, Health Synopsis and the "clean now?" prompt.</summary>
public sealed class ScanViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private CancellationTokenSource? _cts;

    public ScanViewModel(MainViewModel main)
    {
        _main = main;
        RebuildCategories();
        ScanCommand = new AsyncCommand(ScanAsync, () => !IsScanning);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsScanning);
        CleanSafeCommand = new AsyncCommand(CleanSafeAsync, () => Report is { SafeCount: > 0 } && !IsScanning);
        ReviewCommand = new RelayCommand(() => _main.Navigate(Page.Clean));
        DismissPromptCommand = new RelayCommand(() => ShowPrompt = false);
    }

    public ObservableCollection<CategoryToggle> Categories { get; } = new();

    public void RebuildCategories()
    {
        Categories.Clear();
        foreach (var c in ScanEngine.Available(AppSettings.Current))
            Categories.Add(new CategoryToggle { Category = c, IsEnabled = !AppSettings.Current.DisabledCategories.Contains(c.Id) });
    }

    public AsyncCommand ScanCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncCommand CleanSafeCommand { get; }
    public RelayCommand ReviewCommand { get; }
    public RelayCommand DismissPromptCommand { get; }

    private bool _scanning;
    public bool IsScanning { get => _scanning; private set { Set(ref _scanning, value); Raise(nameof(ShowIntro)); } }

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    private string _current = "";
    public string CurrentStep { get => _current; private set => Set(ref _current, value); }

    public HealthReport? Report => _main.Report;
    public bool HasReport => Report is not null && !IsScanning;
    public bool ShowIntro => Report is null && !IsScanning;

    private bool _showPrompt;
    /// <summary>The end-of-scan "Clean safe items now?" prompt.</summary>
    public bool ShowPrompt { get => _showPrompt; set => Set(ref _showPrompt, value); }

    private string _result = "";
    public string ResultMessage { get => _result; set => Set(ref _result, value); }

    public string PromptText => Report is null ? "" :
        $"Clean {Report.SafeCount} safe {(Report.SafeCount == 1 ? "item" : "items")} now?";

    public string PromptDetail =>
        "Every change is backed up first, and you can undo it from the Undo Center at any time." +
        (Report is { ReviewCount: > 0 } r ? $" The {r.ReviewCount} review {(r.ReviewCount == 1 ? "item stays" : "items stay")} untouched until you choose." : "");

    private async Task ScanAsync()
    {
        _cts = new CancellationTokenSource();
        IsScanning = true; ShowPrompt = false; ResultMessage = ""; Progress = 0;
        RaiseReport();
        var progress = new Progress<(int Done, int Total, string Current)>(p =>
        {
            Progress = p.Total == 0 ? 100 : 100.0 * p.Done / p.Total;
            CurrentStep = p.Current;
        });
        try
        {
            var settings = AppSettings.Current;
            var report = await Task.Run(() => ScanEngine.Run(settings, progress, _cts.Token));
            _main.Report = report;
            ShowPrompt = report.SafeCount > 0;
        }
        catch (OperationCanceledException) { CurrentStep = "Scan cancelled."; }
        finally
        {
            IsScanning = false;
            RaiseReport();
        }
    }

    /// <summary>One-click: clean only Safe items, with backup and restore point.</summary>
    private async Task CleanSafeAsync()
    {
        if (Report is null) return;
        var items = Report.Findings.Where(f => f.Risk == Risk.Safe && f.Status != "Cleaned").ToList();
        ShowPrompt = false;
        ResultMessage = await _main.CleanVm.CleanAsync(items, "Clean safe items");
        RaiseReport();
    }

    /// <summary>Fresh copies so lists re-render after a clean changes the same report object.</summary>
    public List<CategoryResult> CategoryRows => Report?.Categories.Where(c => !c.Skipped).ToList() ?? new();
    public List<string> FactRows
    {
        get
        {
            if (Report is null) return new();
            var rows = new List<string>
            {
                $"Startup programs: {Report.StartupItems}",
                Report.PendingReboot.Count > 0 ? $"Restart pending: yes ({string.Join(", ", Report.PendingReboot)})" : "Restart pending: no",
                $"Scan time: {Report.Duration.TotalSeconds:0.0} seconds",
            };
            rows.AddRange(Report.HiveSizes.Select(h => $"{h.Name}: {SystemFacts.FormatBytes(h.Bytes)}"));
            return rows;
        }
    }

    // Pass-through values (raised explicitly, since the report object itself is not observable).
    public int Score => Report?.Score ?? 0;
    public string Grade => Report?.Grade ?? "";
    public string Verdict => Report?.Verdict ?? "";
    public int SafeCount => Report?.SafeCount ?? 0;
    public int ReviewCount => Report?.ReviewCount ?? 0;
    public int ExpertCount => Report?.ExpertCount ?? 0;
    public string ScannedAt => Report is null ? "" : $"Scanned {Report.When:MMM d, h:mm tt}";

    public void RaiseReport()
    {
        foreach (var n in new[] { nameof(Report), nameof(HasReport), nameof(ShowIntro), nameof(PromptText), nameof(PromptDetail),
                     nameof(CategoryRows), nameof(FactRows), nameof(Score), nameof(Grade), nameof(Verdict), nameof(SafeCount),
                     nameof(ReviewCount), nameof(ExpertCount), nameof(ScannedAt) })
            Raise(n);
        // Buttons such as "Clean safe items" depend on the report; re-query their enabled state now.
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
}

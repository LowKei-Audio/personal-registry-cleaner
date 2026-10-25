using Hivewright.Core;
using Hivewright.Scan;
using Hivewright.Tweaks;

namespace Hivewright.ViewModels;

public enum Page { Scan, Clean, Tweaks, Undo, Settings }

/// <summary>Shell state: navigation, shared scan report, restart banner and the restore-point policy.</summary>
public sealed class MainViewModel : ObservableObject
{
    public static MainViewModel Instance { get; private set; } = null!;

    public ScanViewModel ScanVm { get; }
    public CleanViewModel CleanVm { get; }
    public TweaksViewModel TweaksVm { get; }
    public UndoViewModel UndoVm { get; }
    public SettingsViewModel SettingsVm { get; }

    public MainViewModel()
    {
        Instance = this;
        ScanVm = new ScanViewModel(this);
        CleanVm = new CleanViewModel(this);
        TweaksVm = new TweaksViewModel(this);
        UndoVm = new UndoViewModel();
        SettingsVm = new SettingsViewModel(this);
        _current = ScanVm;
        NavigateCommand = new RelayCommand(p => { if (p is string s && Enum.TryParse<Page>(s, out var pg)) Navigate(pg); });
        RestartExplorerCommand = new RelayCommand(() => { ShellActions.RestartExplorer(); ClearRestart(RestartNeed.Explorer); });
        SignOutCommand = new RelayCommand(() =>
        {
            if (Views.Dialogs.Confirm("Sign out now?", "Save your work in other apps first. Windows will sign you out right away.", "Sign out"))
                ShellActions.SignOut();
        });
        RestartPcCommand = new RelayCommand(() =>
        {
            if (Views.Dialogs.Confirm("Restart your PC now?", "This restarts the computer in 5 seconds. Save your work in other apps first.", "Restart now", danger: true))
                ShellActions.RestartComputer();
        });
        DismissRestartCommand = new RelayCommand(() => PendingRestart = RestartNeed.None);
        RelaunchAdminCommand = new RelayCommand(RelaunchAsAdmin);
    }

    // ---- navigation -------------------------------------------------------------------
    private object _current;
    public object CurrentPage { get => _current; private set => Set(ref _current, value); }

    private Page _page = Page.Scan;
    public Page Page
    {
        get => _page;
        set { if (Set(ref _page, value)) Navigate(value); }
    }

    public RelayCommand NavigateCommand { get; }

    public void Navigate(Page p)
    {
        _page = p; Raise(nameof(Page));
        CurrentPage = p switch
        {
            Page.Clean => CleanVm,
            Page.Tweaks => TweaksVm,
            Page.Undo => UndoVm,
            Page.Settings => SettingsVm,
            _ => ScanVm,
        };
        if (p == Page.Undo) UndoVm.Refresh();
        if (p == Page.Tweaks) TweaksVm.RefreshStates();
    }

    // ---- shared scan report -----------------------------------------------------------
    private HealthReport? _report;
    public HealthReport? Report
    {
        get => _report;
        set { Set(ref _report, value); CleanVm.Load(value); RaiseCleanBadge(); }
    }

    public int CleanBadge => Report?.Findings.Count(f => f.Status != "Cleaned") ?? 0;
    public void RaiseCleanBadge() => Raise(nameof(CleanBadge));

    // ---- restart banner ---------------------------------------------------------------
    private RestartNeed _pendingRestart;
    public RestartNeed PendingRestart
    {
        get => _pendingRestart;
        set { if (Set(ref _pendingRestart, value)) Raise(nameof(RestartMessage)); }
    }

    public string RestartMessage => PendingRestart switch
    {
        RestartNeed.Explorer => "Some changes appear after File Explorer restarts. This closes and reopens open Explorer windows and the taskbar.",
        RestartNeed.SignOut => "Some changes take effect the next time you sign in.",
        RestartNeed.Restart => "This requires a restart. Some changes take effect after you restart your PC.",
        _ => "",
    };

    /// <summary>Raises the banner to the strongest requirement seen so far.</summary>
    public void FlagRestart(RestartNeed need) { if (need > PendingRestart) PendingRestart = need; }
    private void ClearRestart(RestartNeed done) { if (PendingRestart == done) PendingRestart = RestartNeed.None; }

    public RelayCommand RestartExplorerCommand { get; }
    public RelayCommand SignOutCommand { get; }
    public RelayCommand RestartPcCommand { get; }
    public RelayCommand DismissRestartCommand { get; }

    // ---- restore points ---------------------------------------------------------------
    private bool _tweakRestorePointDone;

    /// <summary>Creates a restore point if enabled. Tweaks request one per app session; cleans every time.</summary>
    public async Task<string> RestorePointAsync(string label, bool oncePerSession)
    {
        if (!AppSettings.Current.CreateRestorePoint) return "Restore point skipped (turned off in Settings).";
        if (oncePerSession && _tweakRestorePointDone) return "";
        Status = "Creating a System Restore point…";
        var r = await RestorePointService.CreateAsync($"Hivewright: {label}");
        if (oncePerSession) _tweakRestorePointDone = true;
        Status = "";
        return r.Message;
    }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    // ---- environment ------------------------------------------------------------------
    public bool IsAdmin => UserContext.IsAdmin;
    public string OsLine => WinVersion.Display;
    public string UserLine => UserContext.IsRedirected
        ? $"Working on {UserContext.InteractiveUserName}'s settings (elevated as another account)"
        : $"Signed in as {UserContext.InteractiveUserName}";
    public RelayCommand RelaunchAdminCommand { get; }

    private static void RelaunchAsAdmin()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Environment.ProcessPath!, "--elevated")
            { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory });
            System.Windows.Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception) { /* user declined */ }
    }
}

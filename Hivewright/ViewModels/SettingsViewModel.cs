using System.Collections.ObjectModel;
using Hivewright.Core;

namespace Hivewright.ViewModels;

/// <summary>Settings page.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private AppSettings S => AppSettings.Current;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        foreach (var k in S.IgnoreList.OrderBy(k => k)) Ignored.Add(k);
        RemoveIgnoreCommand = new RelayCommand(p => { if (p is string k) { S.IgnoreList.Remove(k); S.Save(); Ignored.Remove(k); } });
        OpenDataCommand = new RelayCommand(() => ShellActions.OpenFolder(AppPaths.DataDir));
    }

    /// <summary>Unlocks protected keys, offline hive files and the Expert scan category.</summary>
    public bool AdvancedMode
    {
        get => S.AdvancedMode;
        set
        {
            if (value == S.AdvancedMode) return;
            if (value && !Views.Dialogs.Confirm("Turn on Advanced mode?",
                    "Advanced mode lets you edit protected system keys, open registry hive files from other drives, and scan COM classes.\n\nWrong changes in these areas can stop Windows or apps from working. Every change is still backed up.",
                    "Turn on", danger: true))
            { Raise(); return; }
            S.AdvancedMode = value; S.Save(); Raise();
            _main.ScanVm.RebuildCategories();
        }
    }

    public bool CreateRestorePoint
    {
        get => S.CreateRestorePoint;
        set { S.CreateRestorePoint = value; S.Save(); Raise(); }
    }

    public string Retention
    {
        get => S.BackupRetention.ToString();
        set
        {
            if (int.TryParse(value, out var n) && n is >= 5 and <= 1000) { S.BackupRetention = n; S.Save(); RetentionError = ""; }
            else RetentionError = "Enter a number from 5 to 1000.";
            Raise();
        }
    }

    private string _retErr = "";
    public string RetentionError { get => _retErr; private set => Set(ref _retErr, value); }

    public ObservableCollection<string> Ignored { get; } = new();
    public RelayCommand RemoveIgnoreCommand { get; }
    public RelayCommand OpenDataCommand { get; }

    public string DataFolder => AppPaths.DataDir + (AppPaths.IsPortable ? "  (portable, next to Hivewright.exe)" : "  (fallback: the EXE folder is read-only)");
    public string About => $"Hivewright {typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3)} · {WinVersion.Display}";
    public string RightsLine => UserContext.IsAdmin ? "Running as administrator." : "Running without administrator rights (limited mode). Machine-wide changes are unavailable.";
    public string UserLine => _main.UserLine;
}

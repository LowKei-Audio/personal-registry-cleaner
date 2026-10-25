using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Hivewright.Core;
using Hivewright.Editor;
using Microsoft.Win32;

namespace Hivewright.Views;

/// <summary>
/// The Registry Editor modal. Every write goes through one ChangeSet per editor session,
/// so all edits are backed up and listed in the Undo Center as "Registry Editor edits".
/// </summary>
public partial class EditorWindow : Window
{
    private static EditorWindow? _open;

    private readonly List<KeyNode> _roots = new();
    private readonly ObservableCollection<SearchHit> _hits = new();
    private readonly HashSet<string> _unlocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _criticalOk = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SearchHit> _pendingHits = new();
    private readonly DispatcherTimer _flush;
    private KeyNode? _current;
    private RegistryView _view = RegistryView.Registry64;
    private ChangeSet? _cs;
    private CancellationTokenSource? _searchCts;
    private (RegLocation? Loc, string? Value) _initial;
    private bool _suppressBookmark;

    /// <summary>Keys where a wrong edit can stop Windows from starting; edits ask for confirmation first.</summary>
    private static readonly string[] Critical =
    {
        @"HKLM\SYSTEM\CurrentControlSet\Services", @"HKLM\SYSTEM\CurrentControlSet\Control", @"HKLM\SYSTEM\ControlSet00",
        @"HKLM\SYSTEM\Select", @"HKLM\SYSTEM\Setup", @"HKLM\SAM", @"HKLM\SECURITY", @"HKLM\BCD00000000",
        @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
        @"HKLM\SOFTWARE\Classes\CLSID", @"HKCR\CLSID", @"HKLM\SOFTWARE\Policies", @"HKCU\Software\Policies",
    };

    public EditorWindow()
    {
        InitializeComponent();
        Results.ItemsSource = _hits;
        BuildRoots();
        LoadBookmarks();
        AdvancedBar.Visibility = AppSettings.Current.AdvancedMode && UserContext.IsAdmin ? Visibility.Visible : Visibility.Collapsed;

        _flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _flush.Tick += (_, _) => FlushHits();

        CommandBindings.Add(new CommandBinding(EditorCommands.Find, (_, _) => { SearchBox.Focus(); SearchBox.SelectAll(); }));
        CommandBindings.Add(new CommandBinding(EditorCommands.FocusPath, (_, _) => { PathBox.Focus(); PathBox.SelectAll(); }));
        CommandBindings.Add(new CommandBinding(EditorCommands.Refresh, (_, _) => RefreshCurrent()));
        CommandBindings.Add(new CommandBinding(EditorCommands.Up, (_, _) => GoUp()));

        Loaded += (_, _) =>
        {
            if (_initial.Loc is { } l) NavigateTo(l, _initial.Value);
            else NavigateTo(new RegLocation(RegRoot.HKLM, ""));
        };
        Closing += (_, _) => _searchCts?.Cancel();
    }

    /// <summary>Opens the editor as a modal over the main window, optionally at a key/value.</summary>
    public static void OpenAt(RegLocation? location, string? valueName)
    {
        if (_open is not null) { _open.Activate(); if (location is not null) _open.NavigateTo(location, valueName); return; }
        var owner = Application.Current.MainWindow;
        var w = new EditorWindow { _initial = (location, valueName) };
        if (owner is { IsLoaded: true })
        {
            w.Owner = owner;
            // Large modal: about 90% of the main window, so the tree and values have room.
            w.Width = Math.Max(w.MinWidth, owner.ActualWidth * 0.92);
            w.Height = Math.Max(w.MinHeight, owner.ActualHeight * 0.92);
        }
        else { w.Width = 1180; w.Height = 760; w.WindowStartupLocation = WindowStartupLocation.CenterScreen; }
        _open = w;
        try { w.ShowDialog(); }
        finally
        {
            _open = null;
            MainViewModel_RefreshAfterEdits(w);
        }
    }

    private static void MainViewModel_RefreshAfterEdits(EditorWindow w)
    {
        if (w._cs is { HasChanges: true }) ViewModels.MainViewModel.Instance?.TweaksVm.RefreshStates();
    }

    private ChangeSet Changes => _cs ??= ChangeSet.Begin("Registry Editor edits");

    // ======================================================================================
    // Tree and navigation
    // ======================================================================================
    private void BuildRoots()
    {
        _roots.Clear();
        foreach (var r in new[] { RegRoot.HKCR, RegRoot.HKCU, RegRoot.HKLM, RegRoot.HKU, RegRoot.HKCC })
            _roots.Add(new KeyNode(new RegLocation(r, "", _view), null, isRoot: true));
        Tree.ItemsSource = null;
        Tree.ItemsSource = _roots;
    }

    public void NavigateTo(RegLocation target, string? valueName = null)
    {
        target = target.WithView(_view);
        var node = _roots.First(n => n.Location.Root == target.Root);
        var parts = target.SubKey.Length == 0 ? Array.Empty<string>() : target.SubKey.Split('\\');
        bool partial = false;
        foreach (var part in parts)
        {
            node.IsExpanded = true;
            var next = node.Children.FirstOrDefault(c => !c.IsPlaceholder && string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
            if (next is null) { partial = true; break; }
            node = next;
        }
        Select(node);
        if (partial) Status($"Could not find {target.Display}. Showing the closest key that exists.");
        if (valueName is not null)
        {
            var row = Values.Items.OfType<ValueRow>().FirstOrDefault(r => string.Equals(r.Name, valueName, StringComparison.OrdinalIgnoreCase));
            if (row is not null) { Values.SelectedItem = row; Values.ScrollIntoView(row); }
        }
    }

    private void Select(KeyNode node)
    {
        foreach (var r in _roots) if (r != node) r.IsSelected = false;
        node.IsSelected = true;
        SetCurrent(node);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => BringNodeIntoView(node));
    }

    /// <summary>Realizes virtualized TreeViewItems along the path so the selected key scrolls into view.</summary>
    private void BringNodeIntoView(KeyNode node)
    {
        var chain = new Stack<KeyNode>();
        for (var n = node; n is not null; n = n.Parent) chain.Push(n);
        ItemsControl parent = Tree;
        while (chain.Count > 0)
        {
            var n = chain.Pop();
            parent.UpdateLayout();
            if (parent.ItemContainerGenerator.ContainerFromItem(n) is not TreeViewItem item)
            {
                var index = parent.Items.IndexOf(n);
                if (index < 0 || FindChild<VirtualizingStackPanel>(parent) is not { } panel) return;
                panel.BringIndexIntoViewPublic(index);
                parent.UpdateLayout();
                item = parent.ItemContainerGenerator.ContainerFromItem(n) as TreeViewItem ?? null!;
                if (item is null) return;
            }
            if (chain.Count > 0)
            {
                item.IsExpanded = true;
                item.ApplyTemplate();
                (item.Template.FindName("ItemsHost", item) as ItemsPresenter)?.ApplyTemplate();
                item.UpdateLayout();
                parent = item;
            }
            else
            {
                item.IsSelected = true;
                item.BringIntoView();
            }
        }
    }

    private static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is KeyNode n && !n.IsPlaceholder && n != _current) SetCurrent(n);
    }

    private void SetCurrent(KeyNode node)
    {
        _current = node;
        PathBox.Text = node.Location.Display;
        KeyTitle.Text = node.Location.Display + (_view == RegistryView.Registry32 ? "   (32-bit view)" : "");
        LoadValues();
        UpdateNotice();
        UpdateStar();
        UnloadButton.IsEnabled = OfflineHiveService.IsOfflineRoot(node.Location);
    }

    private void GoUp()
    {
        if (_current?.Parent is { } p) Select(p);
    }

    private void RefreshCurrent()
    {
        if (_current is null) return;
        var loc = _current.Location;
        (_current.Parent ?? _current).Reload(IsUnlocked(loc));
        NavigateTo(loc);
    }

    private void Up_Click(object s, RoutedEventArgs e) => GoUp();
    private void Refresh_Click(object s, RoutedEventArgs e) => RefreshCurrent();
    private void Close_Click(object s, RoutedEventArgs e) => Close();

    private void Go_Click(object s, RoutedEventArgs e) => GoToTypedPath();
    private void PathBox_KeyDown(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { GoToTypedPath(); e.Handled = true; } }

    private void GoToTypedPath()
    {
        if (RegLocation.TryParse(PathBox.Text, _view, out var loc)) NavigateTo(loc);
        else Status("That does not look like a registry path. Start with HKLM, HKCU, HKCR, HKU or HKCC, or their full names.");
    }

    private void View_Changed(object s, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _view = View32.IsChecked == true ? RegistryView.Registry32 : RegistryView.Registry64;
        var at = _current?.Location;
        BuildRoots();
        NavigateTo(at ?? new RegLocation(RegRoot.HKLM, ""));
        Status(_view == RegistryView.Registry32
            ? "Showing the 32-bit view: what 32-bit programs see (WOW6432Node redirection applied)."
            : "Showing the native 64-bit view.");
    }

    // ======================================================================================
    // Values
    // ======================================================================================
    private void LoadValues()
    {
        Values.ItemsSource = null;
        if (_current is null) return;
        var rows = new List<ValueRow>();
        try
        {
            using var k = IsUnlocked(_current.Location) ? RegistryService.OpenPrivileged(_current.Location, false) : RegistryService.OpenRead(_current.Location);
            if (k is null) return;
            rows.Add(new ValueRow { Name = "", Value = SafeRead(k, "") });
            foreach (var n in RegistryService.SafeValueNames(k).Where(n => n.Length > 0).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                rows.Add(new ValueRow { Name = n, Value = SafeRead(k, n) });
        }
        catch (Exception ex) { Status($"Could not read values: {ex.Message}"); }
        Values.ItemsSource = rows;
    }

    private static RawValue? SafeRead(RegistryKey k, string n)
    {
        try { return RegistryService.ReadRaw(k, n); } catch { return null; }
    }

    private ValueRow? SelectedRow => Values.SelectedItem as ValueRow;

    private void Values_DoubleClick(object s, MouseButtonEventArgs e) { if (SelectedRow is not null) EditValue(); }

    private void Values_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { EditValue(); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteValue(); e.Handled = true; }
        else if (e.Key == Key.F2) { RenameValue(); e.Handled = true; }
    }

    private void NewValue_Click(object s, RoutedEventArgs e)
    {
        if (_current is null || _current.Location.SubKey.Length == 0 && _current.Location.Root != RegRoot.HKCU) { Status("Choose a key first. Values cannot be added to a hive root here."); return; }
        var names = Values.Items.OfType<ValueRow>().Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int i = 1; while (names.Contains($"New Value #{i}")) i++;
        var dlg = new ValueEditorDialog($"New Value #{i}", null, isNew: true) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;
        if (names.Contains(dlg.ResultName) && dlg.ResultName.Length > 0) { Dialogs.Info("Name already used", $"A value named \"{dlg.ResultName}\" already exists in this key. Edit it instead, or choose another name."); return; }
        var loc = _current.Location;
        if (Write(loc, p => Changes.SetValue(loc, dlg.ResultName, dlg.Result, p, "Editor: new value")))
            AfterValueEdit(dlg.ResultName, "Value added.");
    }

    private void EditValue_Click(object s, RoutedEventArgs e) => EditValue();

    private void EditValue()
    {
        if (_current is null || SelectedRow is not { } row) { Status("Select a value to edit."); return; }
        var dlg = new ValueEditorDialog(row.Name, row.Value, isNew: false) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;
        var loc = _current.Location;
        var renamed = !string.Equals(dlg.ResultName, row.Name, StringComparison.Ordinal);
        if (renamed && Values.Items.OfType<ValueRow>().Any(r => r.Name.Equals(dlg.ResultName, StringComparison.OrdinalIgnoreCase) && r != row))
        { Dialogs.Info("Name already used", $"A value named \"{dlg.ResultName}\" already exists in this key."); return; }

        if (Write(loc, p =>
            {
                Changes.SetValue(loc, dlg.ResultName, dlg.Result, p, "Editor: edit value");
                if (renamed && row.Value is not null) Changes.DeleteValue(loc, row.Name, p, "Editor: rename value");
            }))
            AfterValueEdit(dlg.ResultName, "Value saved.");
    }

    private void RenameValue_Click(object s, RoutedEventArgs e) => RenameValue();

    private void RenameValue()
    {
        if (_current is null || SelectedRow is not { } row) { Status("Select a value to rename."); return; }
        if (row.Name.Length == 0 || row.Value is null) { Status("The (Default) value cannot be renamed."); return; }
        var existing = Values.Items.OfType<ValueRow>().Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = Dialogs.Prompt("Rename value", "New name", row.Name,
            t => t.Length == 0 ? "A name is required." : !t.Equals(row.Name, StringComparison.OrdinalIgnoreCase) && existing.Contains(t) ? "That name is already used in this key." : null);
        if (name is null || name == row.Name) return;
        var loc = _current.Location;
        if (Write(loc, p => { Changes.SetValue(loc, name, row.Value, p, "Editor: rename value"); Changes.DeleteValue(loc, row.Name, p, "Editor: rename value"); }))
            AfterValueEdit(name, "Value renamed.");
    }

    private void DeleteValue_Click(object s, RoutedEventArgs e) => DeleteValue();

    private void DeleteValue()
    {
        if (_current is null || SelectedRow is not { } row) { Status("Select a value to delete."); return; }
        if (row.Value is null) { Status("The (Default) value is not set, so there is nothing to delete."); return; }
        if (!Dialogs.Confirm("Delete this value?", $"{row.DisplayName}\nin {_current.Location.Display}\n\nIt is backed up first, so you can undo this.", "Delete", danger: true)) return;
        var loc = _current.Location;
        if (Write(loc, p => Changes.DeleteValue(loc, row.Name, p, "Editor: delete value"))) AfterValueEdit(null, "Value deleted.");
    }

    private void AfterValueEdit(string? select, string message)
    {
        LoadValues();
        if (select is not null)
        {
            var r = Values.Items.OfType<ValueRow>().FirstOrDefault(x => x.Name == select);
            if (r is not null) { Values.SelectedItem = r; Values.ScrollIntoView(r); }
        }
        Status($"{message} Backed up in the Undo Center under \"Registry Editor edits\".");
    }

    // ======================================================================================
    // Keys
    // ======================================================================================
    private static string? ValidateKeyName(string t) =>
        t.Length == 0 ? "A name is required." : t.Contains('\\') ? "Key names cannot contain a backslash (\\)." : t.Length > 255 ? "Key names can be at most 255 characters." : null;

    private void NewKey_Click(object s, RoutedEventArgs e)
    {
        if (_current is null) return;
        var parent = _current;
        parent.IsExpanded = true;
        var used = parent.Children.Where(c => !c.IsPlaceholder).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int i = 1; while (used.Contains($"New Key #{i}")) i++;
        var name = Dialogs.Prompt("New key", $"Name for the new key inside {parent.Location.Short}", $"New Key #{i}",
            t => ValidateKeyName(t) ?? (used.Contains(t) ? "A key with that name already exists here." : null));
        if (name is null) return;
        var loc = parent.Location.Child(name);
        if (!Write(loc, p => Changes.CreateKey(loc, p, "Editor: new key"))) return;
        parent.Reload(IsUnlocked(parent.Location));
        NavigateTo(loc);
        Status("Key created. Backed up in the Undo Center.");
    }

    private void RenameKey_Click(object s, RoutedEventArgs e)
    {
        if (_current?.Parent is not { } parent) { Status("Hive roots cannot be renamed."); return; }
        if (IsHiveTop(_current.Location)) { Status("This is a top-level hive key and cannot be renamed."); return; }
        var node = _current;
        var name = Dialogs.Prompt("Rename key", "New name", node.Name,
            t => ValidateKeyName(t) ?? (!t.Equals(node.Name, StringComparison.OrdinalIgnoreCase) && parent.Children.Any(c => c.Name.Equals(t, StringComparison.OrdinalIgnoreCase)) ? "A key with that name already exists here." : null));
        if (name is null || name == node.Name) return;
        var loc = node.Location;
        if (!Write(loc, p => Changes.RenameKey(loc, name, p, "Editor: rename key"))) return;
        parent.Reload(IsUnlocked(parent.Location));
        NavigateTo(parent.Location.Child(name));
        Status("Key renamed. Backed up in the Undo Center.");
    }

    private void DeleteKey_Click(object s, RoutedEventArgs e)
    {
        if (_current?.Parent is not { } parent) { Status("Hive roots cannot be deleted."); return; }
        if (IsHiveTop(_current.Location))
        {
            Status(OfflineHiveService.IsOfflineRoot(_current.Location) ? "Use \"Unload hive\" to close a loaded hive file." : "This is a top-level hive key and cannot be deleted.");
            return;
        }
        var loc = _current.Location;
        int subkeys = _current.Children.Count(c => !c.IsPlaceholder);
        if (!Dialogs.Confirm("Delete this key?",
                $"{loc.Display}\n\nThe key, all of its values and every subkey beneath it will be removed. The whole branch is backed up first, so you can undo this.",
                "Delete key", danger: true)) return;
        if (!Write(loc, p => Changes.DeleteKey(loc, p, "Editor: delete key"))) return;
        parent.Reload(IsUnlocked(parent.Location));
        Select(parent);
        Status("Key deleted. You can restore it from the Undo Center.");
    }

    /// <summary>Direct children of HKLM/HKU are hive mount points (SOFTWARE, SYSTEM, user SIDs, loaded files).</summary>
    private static bool IsHiveTop(RegLocation l) =>
        l.Root is RegRoot.HKLM or RegRoot.HKU && l.SubKey.Length > 0 && !l.SubKey.Contains('\\');

    private void Export_Click(object s, RoutedEventArgs e)
    {
        if (_current is null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "Registration files (*.reg)|*.reg", FileName = SafeFileName(_current.Name) + ".reg",
            Title = "Export key", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (dlg.ShowDialog(this) != true) return;
        var view = _view == RegistryView.Registry32 ? "/reg:32" : "/reg:64";
        try
        {
            var psi = new ProcessStartInfo("reg.exe", $"export \"{RegistryService.RegExePath(_current.Location)}\" \"{dlg.FileName}\" /y {view}")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit(120_000);
            Status(p.ExitCode == 0 ? $"Exported to {dlg.FileName}" : $"Export failed: {err.Trim()}");
        }
        catch (Exception ex) { Status($"Export failed: {ex.Message}"); }
    }

    private static string SafeFileName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private void CopyPath_Click(object s, RoutedEventArgs e)
    {
        if (_current is null) return;
        try { Clipboard.SetText(_current.Location.Display); Status("Path copied."); }
        catch (Exception ex) { Status($"Could not copy: {ex.Message}"); }
    }

    // ======================================================================================
    // Protected keys, critical areas and offline hives
    // ======================================================================================
    private string UnlockKey(RegLocation l) => $"{(int)l.View}|{l.Root}\\{l.SubKey}";

    /// <summary>A key is unlocked if it or any parent was unlocked this session.</summary>
    private bool IsUnlocked(RegLocation l)
    {
        for (RegLocation? x = l; x is not null; x = x.Parent) if (_unlocked.Contains(UnlockKey(x))) return true;
        return false;
    }

    private static bool IsDenied(Exception e) =>
        e is UnauthorizedAccessException or SecurityException || e is Win32Exception { NativeErrorCode: 5 } || e.InnerException is UnauthorizedAccessException;

    /// <summary>
    /// Runs a write. Critical areas need a one-time confirmation. If Windows denies access,
    /// Advanced mode offers to retry with backup/restore privileges (no permission changes).
    /// </summary>
    private bool Write(RegLocation target, Action<bool> op)
    {
        var shortPath = $"{target.Root}\\{target.SubKey}";
        var critical = Critical.FirstOrDefault(c => shortPath.StartsWith(c, StringComparison.OrdinalIgnoreCase));
        if (critical is not null && !_criticalOk.Contains(critical))
        {
            if (!Dialogs.Confirm("This area controls how Windows starts",
                    $"You are changing something under {critical}.\n\nA wrong value here can stop Windows or a driver from starting. The change is backed up and can be undone from the Undo Center, but only while Windows still starts.",
                    "I understand, continue", danger: true)) return false;
            _criticalOk.Add(critical);
        }

        try { op(IsUnlocked(target)); return true; }
        catch (Exception e) when (IsDenied(e))
        {
            if (!UserContext.IsAdmin)
            {
                Dialogs.Info("Administrator rights needed", "Windows did not allow this change. Restart Hivewright as administrator and try again.");
                return false;
            }
            if (!AppSettings.Current.AdvancedMode)
            {
                Dialogs.Info("This key is protected", "Windows protects this key (it is owned by TrustedInstaller or SYSTEM). To edit protected keys, turn on Advanced mode in Settings.");
                return false;
            }
            if (!Dialogs.Confirm("Edit a protected key?",
                    $"{target.Display} is protected by Windows.\n\nHivewright can make this change using administrator backup rights. The key's owner and permissions are left exactly as they are, and the change is backed up first.",
                    "Edit anyway", danger: true)) return false;
            _unlocked.Add(UnlockKey(target));
            try { op(true); UpdateNotice(); return true; }
            catch (Exception ex2) { Dialogs.Error(ex2.Message); return false; }
        }
        catch (Exception e) { Dialogs.Error(e.Message); return false; }
    }

    private enum NoticeAction { None, UnlockRead, UnloadHive }
    private NoticeAction _noticeAction;

    private void UpdateNotice()
    {
        Notice.Visibility = Visibility.Collapsed;
        _noticeAction = NoticeAction.None;
        if (_current is null) return;
        var l = _current.Location;

        if (OfflineHiveService.LoadedKeys.Any(k => l.Root == RegRoot.HKLM && (l.SubKey.Equals(k, StringComparison.OrdinalIgnoreCase) || l.SubKey.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))))
        {
            ShowNotice("You are inside a hive file loaded from disk. Changes are written to that file. Unload it when you are done.", "Unload hive", NoticeAction.UnloadHive);
            return;
        }
        if (IsUnlocked(l))
        {
            ShowNotice("Protected key unlocked for this editor session. Edits use administrator backup rights and are still backed up.", null, NoticeAction.None);
            return;
        }
        if (RegistryService.Probe(l) == KeyState.Denied)
        {
            if (AppSettings.Current.AdvancedMode && UserContext.IsAdmin)
                ShowNotice("Windows does not allow reading this key with normal rights.", "Unlock and view", NoticeAction.UnlockRead);
            else
                ShowNotice("Windows does not allow reading this key. Advanced mode (with administrator rights) can open it.", null, NoticeAction.None);
        }
    }

    private void ShowNotice(string text, string? button, NoticeAction action)
    {
        NoticeText.Text = text;
        NoticeButton.Content = button;
        NoticeButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        _noticeAction = action;
        Notice.Visibility = Visibility.Visible;
    }

    private void NoticeButton_Click(object s, RoutedEventArgs e)
    {
        if (_current is null) return;
        if (_noticeAction == NoticeAction.UnlockRead)
        {
            _unlocked.Add(UnlockKey(_current.Location));
            _current.Reload(privileged: true);
            _current.IsExpanded = true;
            SetCurrent(_current);
        }
        else if (_noticeAction == NoticeAction.UnloadHive)
        {
            var top = _current;
            while (top.Parent is { } p && !(p.Location.Root == RegRoot.HKLM && p.Location.SubKey.Length == 0)) top = p;
            UnloadHive(top);
        }
    }

    private void LoadHive_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open a registry hive file",
            Filter = "Registry hive files|SYSTEM;SOFTWARE;SAM;SECURITY;DEFAULT;NTUSER.DAT;UsrClass.dat;*.hiv;*.dat|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        var suggested = Path.GetFileNameWithoutExtension(dlg.FileName);
        var name = Dialogs.Prompt("Name for the loaded hive", "It will appear under HKEY_LOCAL_MACHINE with the HW_ prefix.", suggested,
            t => t.Trim().Length == 0 ? "A name is required." : null);
        if (name is null) return;
        try
        {
            var loc = OfflineHiveService.Load(dlg.FileName, name);
            _roots.First(r => r.Location.Root == RegRoot.HKLM).Reload();
            NavigateTo(loc);
            Status($"Loaded {dlg.FileName} at {loc.Display}. It is unloaded automatically when Hivewright closes.");
        }
        catch (Exception ex)
        {
            Dialogs.Error($"The hive file could not be loaded. It may be in use by a running Windows, or it may not be a hive file.\n\n{ex.Message}");
        }
    }

    private void UnloadHive_Click(object s, RoutedEventArgs e)
    {
        if (_current is not null && OfflineHiveService.IsOfflineRoot(_current.Location)) UnloadHive(_current);
    }

    private void UnloadHive(KeyNode top)
    {
        var name = top.Location.SubKey;
        var hklm = _roots.First(r => r.Location.Root == RegRoot.HKLM);
        Select(hklm);
        Values.ItemsSource = null;
        try
        {
            OfflineHiveService.Unload(name);
            hklm.Reload();
            Status($"Unloaded HKLM\\{name}. The file is closed and saved.");
        }
        catch (Exception ex) { Dialogs.Error($"The hive could not be unloaded yet: {ex.Message}\n\nClose the Registry Editor and try again; Hivewright also unloads it when it exits."); }
    }

    // ======================================================================================
    // Bookmarks
    // ======================================================================================
    private void LoadBookmarks()
    {
        _suppressBookmark = true;
        Bookmarks.Items.Clear();
        Bookmarks.Items.Add(new ComboBoxItem { Content = "Bookmarks", IsEnabled = false });
        foreach (var b in AppSettings.Current.Bookmarks) Bookmarks.Items.Add(new ComboBoxItem { Content = b, Tag = b });
        Bookmarks.SelectedIndex = 0;
        _suppressBookmark = false;
    }

    private void UpdateStar()
    {
        var on = _current is not null && AppSettings.Current.Bookmarks.Contains(_current.Location.Short.Replace(" (32-bit)", ""), StringComparer.OrdinalIgnoreCase);
        StarButton.Content = on ? "" : "";
        StarButton.ToolTip = on ? "Remove bookmark" : "Bookmark this key";
        System.Windows.Automation.AutomationProperties.SetName(StarButton, (string)StarButton.ToolTip);
    }

    private void Star_Click(object s, RoutedEventArgs e)
    {
        if (_current is null) return;
        var key = _current.Location.Short.Replace(" (32-bit)", "");
        var list = AppSettings.Current.Bookmarks;
        var existing = list.FirstOrDefault(b => b.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) list.Remove(existing); else list.Add(key);
        AppSettings.Current.Save();
        LoadBookmarks();
        UpdateStar();
    }

    private void Bookmarks_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_suppressBookmark || Bookmarks.SelectedItem is not ComboBoxItem { Tag: string path }) return;
        if (RegLocation.TryParse(path, _view, out var loc)) NavigateTo(loc);
        _suppressBookmark = true; Bookmarks.SelectedIndex = 0; _suppressBookmark = false;
    }

    // ======================================================================================
    // Search
    // ======================================================================================
    private void SearchBox_KeyDown(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { StartSearch(); e.Handled = true; } }
    private void Search_Click(object s, RoutedEventArgs e) => StartSearch();
    private void Stop_Click(object s, RoutedEventArgs e) => _searchCts?.Cancel();

    private void ToggleResults_Click(object s, RoutedEventArgs e) =>
        Results.Visibility = Results.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private async void StartSearch()
    {
        var q = new SearchQuery
        {
            Text = SearchBox.Text, Keys = SKeys.IsChecked == true, ValueNames = SNames.IsChecked == true, Data = SData.IsChecked == true,
            MatchCase = SCase.IsChecked == true, WholeWord = SWord.IsChecked == true, UseRegex = SRegex.IsChecked == true,
        };
        if (!q.Keys && !q.ValueNames && !q.Data) { Status("Choose at least one of Keys, Value names or Data."); return; }
        if (q.Prepare() is { } err) { Status(err); return; }

        var roots = Scope.SelectedIndex switch
        {
            1 => new[] { new RegLocation(_current?.Location.Root ?? RegRoot.HKLM, "", _view) },
            // HKLM + HKU cover every loaded hive once (HKCR and HKCC are merged views of these).
            2 => new[] { new RegLocation(RegRoot.HKLM, "", _view), new RegLocation(RegRoot.HKU, "", _view) },
            _ => new[] { _current?.Location ?? new RegLocation(RegRoot.HKLM, "", _view) },
        };

        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        _hits.Clear();
        lock (_pendingHits) _pendingHits.Clear();
        Results.Visibility = Visibility.Visible;
        SearchButton.IsEnabled = false; StopButton.IsEnabled = true;
        long scanned = 0;
        var started = DateTime.Now;
        _flush.Start();
        Status("Searching…");
        try
        {
            await Task.Run(() => RegistrySearch.Run(roots, q,
                h => { lock (_pendingHits) _pendingHits.Add(h); },
                n => Interlocked.Exchange(ref scanned, n), cts.Token));
        }
        catch (Exception ex) { Status($"Search stopped: {ex.Message}"); }
        finally
        {
            _flush.Stop();
            FlushHits();
            SearchButton.IsEnabled = true; StopButton.IsEnabled = false;
        }
        var secs = (DateTime.Now - started).TotalSeconds;
        var capped = _hits.Count >= RegistrySearch.MaxHits ? $" Stopped at the first {RegistrySearch.MaxHits:N0} matches; narrow the search to see more." : "";
        Status($"{(cts.IsCancellationRequested ? "Search stopped. " : "")}Found {_hits.Count:N0} matches in {Interlocked.Read(ref scanned):N0} keys ({secs:0.0} s).{capped} Keys Windows does not allow reading were skipped.");
    }

    private void FlushHits()
    {
        List<SearchHit> batch;
        lock (_pendingHits) { batch = _pendingHits.ToList(); _pendingHits.Clear(); }
        foreach (var h in batch) _hits.Add(h);
        if (batch.Count > 0) Status($"Searching… {_hits.Count:N0} matches so far");
    }

    private void Results_DoubleClick(object s, MouseButtonEventArgs e) => OpenHit();
    private void Results_KeyDown(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { OpenHit(); e.Handled = true; } }

    private void OpenHit()
    {
        if (Results.SelectedItem is SearchHit h) NavigateTo(h.Location, h.Kind == "Key" ? null : h.ValueName);
    }

    private void Status(string s) => StatusText.Text = s;
}

using System.Collections.ObjectModel;
using Hivewright.Core;

namespace Hivewright.ViewModels;

/// <summary>Row wrapper so the list refreshes after an undo changes a session.</summary>
public sealed class SessionRow : ObservableObject
{
    public UndoSession Session { get; }
    public SessionRow(UndoSession s) => Session = s;

    public string Label => Session.Label;
    public string When => Session.Created.ToString("ddd, MMM d yyyy  h:mm tt");
    public string Counts => Session.FullyUndone ? $"Undone · {Session.Ops.Count} changes"
        : Session.ActiveCount == Session.Ops.Count ? $"{Session.Ops.Count} {(Session.Ops.Count == 1 ? "change" : "changes")}"
        : $"{Session.ActiveCount} of {Session.Ops.Count} changes active";
    public bool FullyUndone => Session.FullyUndone;
    public string RestorePoint => Session.RestorePoint;
    public List<UndoOp> Ops => Session.Ops.ToList();

    public void Changed() { Raise(nameof(Counts)); Raise(nameof(FullyUndone)); Raise(nameof(Ops)); }
}

/// <summary>Undo Center: every change Hivewright ever made, reversible one at a time or per session.</summary>
public sealed class UndoViewModel : ObservableObject
{
    public ObservableCollection<SessionRow> Sessions { get; } = new();

    public UndoViewModel()
    {
        UndoSessionCommand = new RelayCommand(UndoSelected, () => Selected is { FullyUndone: false });
        UndoOpCommand = new RelayCommand(p => { if (p is UndoOp op) UndoOne(op); }, p => p is UndoOp { Undone: false });
        OpenFolderCommand = new RelayCommand(() => ShellActions.OpenFolder(Selected?.Session.Folder ?? AppPaths.BackupsDir));
        DeleteCommand = new RelayCommand(DeleteSelected, () => Selected is not null);
        RefreshCommand = new RelayCommand(Refresh);
    }

    private SessionRow? _selected;
    public SessionRow? Selected { get => _selected; set { Set(ref _selected, value); Raise(nameof(HasSelection)); } }
    public bool HasSelection => Selected is not null;
    public bool IsEmpty => Sessions.Count == 0;

    private string _message = "";
    public string Message { get => _message; set => Set(ref _message, value); }

    public RelayCommand UndoSessionCommand { get; }
    public RelayCommand UndoOpCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand RefreshCommand { get; }

    public void Refresh()
    {
        var keep = Selected?.Session.Id;
        Sessions.Clear();
        foreach (var s in UndoService.LoadAll()) Sessions.Add(new SessionRow(s));
        Selected = Sessions.FirstOrDefault(r => r.Session.Id == keep) ?? Sessions.FirstOrDefault();
        Raise(nameof(IsEmpty));
    }

    private void UndoSelected()
    {
        if (Selected is null) return;
        if (!Views.Dialogs.Confirm("Undo these changes?", $"Hivewright will put back the {Selected.Session.ActiveCount} registry {(Selected.Session.ActiveCount == 1 ? "change" : "changes")} from \"{Selected.Label}\", newest first.", "Undo changes"))
            return;
        var errors = UndoService.UndoAll(Selected.Session);
        Message = errors.Count == 0 ? "All changes in this session were undone." : $"Undone, with {errors.Count} problem(s): {string.Join("; ", errors)}";
        Selected.Changed();
        AfterUndo();
    }

    private void UndoOne(UndoOp op)
    {
        if (Selected is null) return;
        try { UndoService.UndoOne(Selected.Session, op); Message = $"Undone: {op.KindLabel} {op.Summary}."; }
        catch (Exception ex) { Message = $"Could not undo: {ex.Message}"; }
        Selected.Changed();
        AfterUndo();
    }

    private static void AfterUndo()
    {
        MainViewModel.Instance.TweaksVm.RefreshStates();
    }

    private void DeleteSelected()
    {
        if (Selected is null) return;
        if (!Views.Dialogs.Confirm("Delete this backup?", "You will no longer be able to undo these changes. The registry itself is not changed.", "Delete backup", danger: true))
            return;
        UndoService.Delete(Selected.Session);
        Refresh();
    }
}

using Microsoft.Win32;

namespace Hivewright.Core;

/// <summary>Lists, reverts and prunes backup sessions recorded by <see cref="ChangeSet"/>.</summary>
public static class UndoService
{
    public static List<UndoSession> LoadAll() =>
        Directory.EnumerateDirectories(AppPaths.BackupsDir)
            .Select(UndoSession.Load)
            .Where(s => s is not null && s.Ops.Count > 0)
            .Select(s => s!)
            .OrderByDescending(s => s.Created)
            .ToList();

    /// <summary>Reverts every remaining change in a session, newest first. Returns failures.</summary>
    public static List<string> UndoAll(UndoSession session)
    {
        var errors = new List<string>();
        for (int i = session.Ops.Count - 1; i >= 0; i--)
        {
            var op = session.Ops[i];
            if (op.Undone) continue;
            try { Revert(op); op.Undone = true; }
            catch (Exception ex) { errors.Add($"{op.KindLabel} {op.Summary}: {ex.Message}"); Log.Error("Undo failed", ex); }
        }
        session.Save();
        return errors;
    }

    /// <summary>Reverts one change. Later changes to the same key in the same session are not touched.</summary>
    public static void UndoOne(UndoSession session, UndoOp op)
    {
        Revert(op);
        op.Undone = true;
        session.Save();
    }

    private static bool CanPrivilege => UserContext.IsAdmin;

    private static void Revert(UndoOp op)
    {
        switch (op.Kind)
        {
            case UndoKind.ValueChanged:
            {
                if (op.ExistedBefore && op.Before is not null)
                {
                    using var k = RegistryService.OpenWrite(op.Location, create: true, CanPrivilege);
                    RegistryService.WriteRaw(k, op.ValueName ?? "", op.Before);
                }
                else if (RegistryService.Exists(op.Location))
                {
                    using var k = RegistryService.OpenWrite(op.Location, create: false, CanPrivilege);
                    k.DeleteValue(op.ValueName ?? "", false);
                }
                break;
            }
            case UndoKind.KeyCreated:
            {
                var parent = op.Location.Parent;
                if (parent is null || !RegistryService.Exists(op.Location)) break;
                using var p = RegistryService.OpenWrite(parent, create: false, CanPrivilege);
                Native.Check(Native.RegDeleteTreeW(p.Handle, op.Location.Name), $"Removing {op.Location.Display}");
                if (RegistryService.Exists(op.Location)) p.DeleteSubKey(op.Location.Name, false);
                break;
            }
            case UndoKind.KeyDeleted:
            {
                if (op.Tree is null) throw new InvalidOperationException("No snapshot was stored for this key.");
                bool priv = op.Privileged && CanPrivilege;
                using var k = priv ? RegistryService.OpenPrivileged(op.Location, create: true)
                                   : RegistryService.OpenWrite(op.Location, create: true, CanPrivilege);
                Restore(k, op.Tree, priv);
                break;
            }
            case UndoKind.KeyRenamed:
            {
                var parent = op.Location.Parent!;
                using var p = RegistryService.OpenWrite(parent, create: false, CanPrivilege);
                Native.Check(Native.RegRenameKey(p.Handle, op.NewName!, op.Location.Name), "Renaming key back");
                break;
            }
        }
    }

    /// <summary>Writes a captured subtree back, byte-exact (values first, then children).</summary>
    private static void Restore(RegistryKey key, KeyTree tree, bool privileged)
    {
        foreach (var (name, raw) in tree.Values) RegistryService.WriteRaw(key, name, raw);
        foreach (var child in tree.Subkeys)
        {
            using var sub = privileged ? RegistryService.OpenChildPrivileged(key, child.Name, create: true)
                                       : key.CreateSubKey(child.Name, true);
            if (sub is null) throw new UnauthorizedAccessException($"Could not recreate subkey '{child.Name}'.");
            Restore(sub, child, privileged);
        }
    }

    /// <summary>Deletes the oldest sessions beyond the retention count.</summary>
    public static void Prune(int keep)
    {
        foreach (var old in LoadAll().Skip(Math.Max(keep, 5)))
            try { Directory.Delete(old.Folder, true); } catch (Exception ex) { Log.Error("Prune failed", ex); }
    }

    public static void Delete(UndoSession s) => Directory.Delete(s.Folder, true);

    /// <summary>Backup folders whose manifest exists but cannot be read (they cannot be undone).</summary>
    public static List<string> FindDamaged() =>
        Directory.EnumerateDirectories(AppPaths.BackupsDir).Where(Core.UndoSession.IsDamaged).ToList();

    /// <summary>Removes damaged backup folders. Returns how many were removed.</summary>
    public static int DeleteDamaged()
    {
        int n = 0;
        foreach (var f in FindDamaged())
            try { Directory.Delete(f, true); n++; } catch (Exception ex) { Log.Error($"Could not remove damaged backup {f}", ex); }
        return n;
    }
}

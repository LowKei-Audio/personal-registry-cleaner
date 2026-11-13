using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Hivewright.Core;

public enum UndoKind { ValueChanged, KeyCreated, KeyDeleted, KeyRenamed }

/// <summary>A captured key subtree (values + subkeys) used to restore deleted keys exactly.</summary>
public sealed class KeyTree
{
    public string Name { get; set; } = "";
    public Dictionary<string, RawValue> Values { get; set; } = new();
    public List<KeyTree> Subkeys { get; set; } = new();

    public int Count() => Values.Count + 1 + Subkeys.Sum(s => s.Count());
}

/// <summary>One reversible change.</summary>
public sealed class UndoOp
{
    public UndoKind Kind { get; set; }
    public RegLocation Location { get; set; } = new(RegRoot.HKLM, "");
    public string? ValueName { get; set; }
    public bool ExistedBefore { get; set; }
    public RawValue? Before { get; set; }
    public RawValue? After { get; set; }
    public KeyTree? Tree { get; set; }
    public string? RegFile { get; set; }
    public string? NewName { get; set; }
    public bool Privileged { get; set; }
    public string Description { get; set; } = "";
    public DateTime When { get; set; } = DateTime.Now;
    public bool Undone { get; set; }

    [JsonIgnore] public string Summary => Kind switch
    {
        UndoKind.ValueChanged => $"{(ValueName is "" ? "(Default)" : ValueName)} in {Location.Short}",
        UndoKind.KeyRenamed => $"{Location.Short} to {NewName}",
        _ => Location.Short,
    };
    [JsonIgnore] public string KindLabel => Kind switch
    {
        UndoKind.ValueChanged => After is null ? "Value deleted" : ExistedBefore ? "Value changed" : "Value added",
        UndoKind.KeyCreated => "Key created",
        UndoKind.KeyDeleted => "Key deleted",
        _ => "Key renamed",
    };
}

/// <summary>A group of changes made together (one clean, one tweak, one editor session).</summary>
public sealed class UndoSession
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public string RestorePoint { get; set; } = "";
    public List<UndoOp> Ops { get; set; } = new();

    [JsonIgnore] public string Folder => Path.Combine(AppPaths.BackupsDir, Id);
    [JsonIgnore] public bool FullyUndone => Ops.Count > 0 && Ops.All(o => o.Undone);
    [JsonIgnore] public int ActiveCount => Ops.Count(o => !o.Undone);

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Writes the manifest durably: the bytes are forced to disk (write-through + flush) BEFORE the
    /// atomic rename, and the rename happens before the registry change it describes. A power cut or
    /// sudden sleep therefore leaves either the previous complete manifest or the new complete one,
    /// never a zero-filled file.
    /// </summary>
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var tmp = Path.Combine(Folder, "manifest.json.tmp");
        DurableFile.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(this, Json));
        File.Move(tmp, Path.Combine(Folder, "manifest.json"), true); // atomic replace
    }

    public static UndoSession? Load(string folder)
    {
        try
        {
            var f = Path.Combine(folder, "manifest.json");
            return File.Exists(f) ? JsonSerializer.Deserialize<UndoSession>(File.ReadAllText(f), Json) : null;
        }
        catch (Exception ex) { Log.Error($"Unreadable backup manifest in {folder}", ex); return null; }
    }

    /// <summary>True when the folder has a manifest that cannot be read (for example after a power loss).</summary>
    public static bool IsDamaged(string folder) =>
        File.Exists(Path.Combine(folder, "manifest.json")) && Load(folder) is null;
}

/// <summary>Writes files so their contents are on disk before the call returns.</summary>
public static class DurableFile
{
    public static void WriteAllBytes(string path, byte[] data)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        fs.Write(data, 0, data.Length);
        fs.Flush(flushToDisk: true);
    }
}

/// <summary>
/// Records-then-applies registry changes. EVERY write in Hivewright goes through a ChangeSet,
/// so each change has a byte-exact backup on disk before it happens. The manifest is saved
/// after each operation, so a crash mid-batch still leaves a complete undo record.
/// </summary>
public sealed class ChangeSet
{
    /// <summary>Safety cap: refuse to delete a subtree too large to snapshot reliably.</summary>
    public const int MaxTreeItems = 200_000;

    public UndoSession Session { get; }
    private bool _saved;

    private ChangeSet(string label) => Session = new UndoSession
    {
        Id = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Sanitize(label)}",
        Label = label,
    };

    public static ChangeSet Begin(string label) => new(label);

    public bool HasChanges => Session.Ops.Count > 0;
    public string RestorePoint { set { Session.RestorePoint = value; if (_saved) Session.Save(); } }

    private void Record(UndoOp op)
    {
        Session.Ops.Add(op);
        Session.Save();
        _saved = true;
    }

    /// <summary>Runs the actual write; if it fails, the just-recorded ops are withdrawn so the journal stays truthful.</summary>
    private void Apply(int recordedOps, Action write)
    {
        try { write(); }
        catch
        {
            Session.Ops.RemoveRange(Session.Ops.Count - recordedOps, recordedOps);
            if (Session.Ops.Count > 0) Session.Save();
            else try { Directory.Delete(Session.Folder, true); _saved = false; } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>Sets a value, backing up the previous value (or its absence) first.</summary>
    public void SetValue(RegLocation loc, string name, RawValue value, bool privileged = false, string description = "")
    {
        bool keyExisted = RegistryService.Exists(loc);
        using var key = RegistryService.OpenWrite(loc, create: true, privileged);
        var before = RegistryService.ReadRaw(key, name);
        if (value.SameAs(before)) return; // no-op: nothing to record

        int n = 1;
        if (!keyExisted) { Record(new UndoOp { Kind = UndoKind.KeyCreated, Location = loc, Privileged = privileged, Description = description }); n++; }
        Record(new UndoOp
        {
            Kind = UndoKind.ValueChanged, Location = loc, ValueName = name, ExistedBefore = before is not null,
            Before = before, After = value, Privileged = privileged, Description = description,
        });
        Apply(n, () => RegistryService.WriteRaw(key, name, value));
    }

    public void DeleteValue(RegLocation loc, string name, bool privileged = false, string description = "")
    {
        using var key = RegistryService.OpenWrite(loc, create: false, privileged);
        var before = RegistryService.ReadRaw(key, name);
        if (before is null) return;
        Record(new UndoOp
        {
            Kind = UndoKind.ValueChanged, Location = loc, ValueName = name, ExistedBefore = true,
            Before = before, After = null, Privileged = privileged, Description = description,
        });
        Apply(1, () => key.DeleteValue(name, true));
    }

    public void CreateKey(RegLocation loc, bool privileged = false, string description = "")
    {
        if (RegistryService.Exists(loc)) return;
        Record(new UndoOp { Kind = UndoKind.KeyCreated, Location = loc, Privileged = privileged, Description = description });
        Apply(1, () => { using var _ = RegistryService.OpenWrite(loc, create: true, privileged); });
    }

    /// <summary>Deletes a key and all subkeys after capturing the full subtree and a .reg export.</summary>
    public void DeleteKey(RegLocation loc, bool privileged = false, string description = "")
    {
        var parent = loc.Parent ?? throw new InvalidOperationException("A root hive cannot be deleted.");
        var state = RegistryService.Probe(loc);
        if (state == KeyState.Missing) return;

        bool usePriv = privileged && UserContext.IsAdmin;
        KeyTree tree;
        using (var src = state == KeyState.Denied || usePriv ? RegistryService.OpenPrivileged(loc, false) : RegistryService.OpenRead(loc)!)
        {
            int budget = MaxTreeItems;
            tree = Capture(src, loc.Name, ref budget, usePriv || state == KeyState.Denied);
        }
        Record(new UndoOp
        {
            Kind = UndoKind.KeyDeleted, Location = loc, Tree = tree, Privileged = privileged, Description = description,
            RegFile = ExportRegFile(loc),
        });

        Apply(1, () =>
        {
            using var p = RegistryService.OpenWrite(parent, create: false, privileged);
            // RegDeleteTree with a subkey name removes that subkey and everything beneath it.
            Native.Check(Native.RegDeleteTreeW(p.Handle, loc.Name), $"Deleting {loc.Display}");
            if (RegistryService.Exists(loc)) p.DeleteSubKey(loc.Name, false);
        });
    }

    public void RenameKey(RegLocation loc, string newName, bool privileged = false, string description = "")
    {
        var parent = loc.Parent ?? throw new InvalidOperationException("A root hive cannot be renamed.");
        if (RegistryService.Exists(parent.Child(newName))) throw new IOException($"A key named '{newName}' already exists.");
        Record(new UndoOp { Kind = UndoKind.KeyRenamed, Location = loc, NewName = newName, Privileged = privileged, Description = description });
        Apply(1, () =>
        {
            using var p = RegistryService.OpenWrite(parent, create: false, privileged);
            Native.Check(Native.RegRenameKey(p.Handle, loc.Name, newName), $"Renaming {loc.Display}");
        });
    }

    // ---- helpers ------------------------------------------------------------------------
    /// <summary>Recursively snapshots a key. Privileged mode opens children with backup semantics.</summary>
    internal static KeyTree Capture(RegistryKey key, string name, ref int budget, bool privileged)
    {
        var t = new KeyTree { Name = name };
        foreach (var v in RegistryService.SafeValueNames(key))
        {
            if (--budget < 0) throw new InvalidOperationException("This key is too large to back up safely, so it was not changed.");
            var raw = RegistryService.ReadRaw(key, v);
            if (raw is not null) t.Values[v] = raw;
        }
        foreach (var s in RegistryService.SafeSubKeyNames(key))
        {
            using var sub = privileged ? RegistryService.OpenChildPrivileged(key, s) : key.OpenSubKey(s, false);
            if (sub is null)
                throw new UnauthorizedAccessException($"Subkey '{s}' could not be read, so the key was not changed (it could not be fully backed up).");
            t.Subkeys.Add(Capture(sub, s, ref budget, privileged));
        }
        return t;
    }

    /// <summary>Human-usable .reg export (secondary safety net; the JSON tree is authoritative).</summary>
    private string? ExportRegFile(RegLocation loc)
    {
        try
        {
            Directory.CreateDirectory(Session.Folder);
            var file = Path.Combine(Session.Folder, $"{Session.Ops.Count + 1:D3}-{Sanitize(loc.Name)}.reg");
            var view = loc.View == RegistryView.Registry32 ? "/reg:32" : "/reg:64";
            var psi = new ProcessStartInfo("reg.exe", $"export \"{RegistryService.RegExePath(loc)}\" \"{file}\" /y {view}")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            p.WaitForExit(60_000);
            return p.ExitCode == 0 && File.Exists(file) ? Path.GetFileName(file) : null;
        }
        catch (Exception ex) { Log.Error("reg export failed", ex); return null; }
    }

    private static string Sanitize(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => bad.Contains(c) || c == ' ' ? '_' : c).ToArray());
        return clean.Length > 40 ? clean[..40] : clean;
    }
}

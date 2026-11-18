using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Hivewright.Scan;
using Hivewright.Tweaks;
using Microsoft.Win32;

namespace Hivewright.Core;

/// <summary>
/// "Hivewright.exe --selftest &lt;report.txt&gt;" — verifies the engine against the live registry.
/// All writes happen under HKCU\Software\HivewrightSelfTest and are removed afterwards.
/// Privileged and offline-hive tests run only when the process is elevated.
/// </summary>
public static class SelfTest
{
    private const string TestPath = @"Software\HivewrightSelfTest";
    private static readonly StringBuilder Out = new();
    private static int _pass, _fail;

    public static int Run(string reportFile)
    {
        Line($"Hivewright self-test  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Line($"{WinVersion.Display}; admin={UserContext.IsAdmin}; user={UserContext.InteractiveUserName}; redirected={UserContext.IsRedirected}");
        Line($"Data folder: {AppPaths.DataDir} (portable={AppPaths.IsPortable})");
        Line("");

        Section("Path parsing", TestParsing);
        Section("Value encoding", TestEncoding);
        Section("Path resolver", TestResolver);
        Section("ChangeSet + undo round trip", TestUndoRoundTrip);
        Section("Byte-exact subtree restore", TestTreeRestore);
        Section("Durable backups and damaged-record detection", TestDurability);
        Section("Tweak catalog", TestTweakCatalog);
        Section("Tweak apply/revert (synthetic)", TestTweakApply);
        if (UserContext.IsAdmin)
        {
            Section("Protected key write via backup/restore privileges", TestPrivileged);
            Section("Offline hive load/unload", TestOfflineHive);
        }
        else Line("SKIP  privileged + offline hive tests (not elevated)");
        Section("Full scan (read-only)", TestScan);

        Cleanup();
        Line("");
        Line($"RESULT: {_pass} passed, {_fail} failed");
        File.WriteAllText(reportFile, Out.ToString());
        return _fail == 0 ? 0 : 1;
    }

    // ---- harness ------------------------------------------------------------------------
    private static void Line(string s) => Out.AppendLine(s);

    private static void Section(string name, Action body)
    {
        Line($"== {name}");
        try { body(); }
        catch (Exception ex) { Fail($"unhandled: {ex.GetType().Name}: {ex.Message}"); }
    }

    private static void Check(bool ok, string what)
    {
        if (ok) { _pass++; Line($"  PASS  {what}"); } else Fail(what);
    }

    private static void Fail(string what) { _fail++; Line($"  FAIL  {what}"); }

    private static RegLocation T(string sub = "") => new(RegRoot.HKCU, sub.Length == 0 ? TestPath : $"{TestPath}\\{sub}");

    private static void Cleanup()
    {
        UnlockKey("ReadOnly");
        UnlockKey("Locked");
        try
        {
            using var k = RegistryService.OpenWrite(new RegLocation(RegRoot.HKCU, "Software"), false, UserContext.IsAdmin);
            if (RegistryService.Exists(T())) Native.RegDeleteTreeW(k.Handle, "HivewrightSelfTest");
            k.DeleteSubKey("HivewrightSelfTest", false);
        }
        catch (Exception ex) { Line($"  note: cleanup: {ex.Message}"); }
    }

    // ---- tests --------------------------------------------------------------------------
    private static void TestParsing()
    {
        Check(RegLocation.TryParse(@"Computer\HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\", RegistryView.Registry64, out var a)
              && a.Root == RegRoot.HKLM && a.SubKey == @"SOFTWARE\Microsoft", "regedit address bar form");
        Check(RegLocation.TryParse("HKCU:\\Software\\\\X", RegistryView.Registry64, out var b) && b.Root == RegRoot.HKCU && b.SubKey == @"Software\X", "PowerShell drive form, doubled slash");
        Check(RegLocation.TryParse("\"hklm\"", RegistryView.Registry64, out var c) && c.SubKey == "", "quoted root only");
        Check(!RegLocation.TryParse("HKXX\\Foo", RegistryView.Registry64, out _), "rejects unknown root");
        Check(a.Parent!.SubKey == "SOFTWARE" && a.Child("Windows").SubKey == @"SOFTWARE\Microsoft\Windows", "parent/child");
    }

    private static void TestEncoding()
    {
        Check(RawValue.FromString("héllo").AsString() == "héllo", "REG_SZ round trip (unicode)");
        Check(RawValue.FromMulti(new[] { "a", "b c" }).AsMulti().SequenceEqual(new[] { "a", "b c" }), "REG_MULTI_SZ round trip");
        Check(RawValue.FromDword(0xDEADBEEF).AsNumber() == 0xDEADBEEF, "REG_DWORD round trip");
        Check(RawValue.FromQword(ulong.MaxValue).AsNumber() == ulong.MaxValue, "REG_QWORD round trip");
        Check(RawValue.TryParseHex("de,ad be:ef", out var h) && h.SequenceEqual(new byte[] { 0xde, 0xad, 0xbe, 0xef }), "hex parse mixed separators");
        Check(!RawValue.TryParseHex("abc", out _), "hex parse rejects odd digit count");
        Check(RawValue.TryParseNumber("0x1F", false, out var n) && n == 31, "number parse 0x prefix");
    }

    private static void TestResolver()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Check(PathResolver.TryGetTarget($"\"{win}\\notepad.exe\" /a", out var p1) && PathResolver.Exists(p1), "quoted existing exe with args");
        Check(PathResolver.IsMissing(@"C:\HivewrightNope\ghost.exe -x", out _), "unquoted missing exe is flagged");
        Check(!PathResolver.TryGetTarget("ctfmon.exe", out _), "bare name is indeterminate (not flagged)");
        Check(!PathResolver.TryGetTarget(@"cmd.exe /c C:\nope\x.bat", out _), "script host args are indeterminate");
        Check(!PathResolver.TryGetTarget(@"\\server\share\app.exe", out _), "network path is indeterminate");
        Check(!PathResolver.TryGetTarget(@"C:\Program Files\NoExtensionFolder thing", out _), "no extension anywhere is indeterminate");
        Check(PathResolver.TryGetTarget(@"rundll32.exe C:\HivewrightNope\x.dll,Start", out var p2) && p2.EndsWith("x.dll"), "rundll32 checks the DLL");
        Check(PathResolver.Exists(Path.Combine(win, "Sysnative", "notepad.exe")) || !Environment.Is64BitProcess, "Sysnative mapping");
        Check(PathResolver.StripIconIndex(@"C:\a\b.dll,-101") == @"C:\a\b.dll", "icon index strip");
    }

    private static void TestUndoRoundTrip()
    {
        Cleanup();
        var cs = ChangeSet.Begin("selftest-roundtrip");
        cs.SetValue(T("A"), "s", RawValue.FromString("one"));
        cs.SetValue(T("A"), "s", RawValue.FromString("two"));
        cs.SetValue(T("A"), "d", RawValue.FromDword(7));
        cs.CreateKey(T(@"A\Child"));
        cs.SetValue(T(@"A\Child"), "", RawValue.FromString("default"));
        cs.DeleteValue(T("A"), "d");
        cs.RenameKey(T(@"A\Child"), "Renamed");
        Check(RegistryService.ReadRaw(T("A"), "s")?.AsString() == "two", "value updated");
        Check(RegistryService.ReadRaw(T(@"A\Renamed"), "")?.AsString() == "default", "rename carried values");
        Check(File.Exists(Path.Combine(cs.Session.Folder, "manifest.json")), "manifest written to disk");

        var reloaded = UndoSession.Load(cs.Session.Folder)!;
        Check(reloaded.Ops.Count == cs.Session.Ops.Count, $"manifest reloads ({reloaded.Ops.Count} ops)");
        var errors = UndoService.UndoAll(reloaded);
        Check(errors.Count == 0, "undo completed without errors" + (errors.Count > 0 ? ": " + string.Join("; ", errors) : ""));
        Check(!RegistryService.Exists(T("A")), "state fully reverted (test key gone)");
        UndoService.Delete(reloaded);

        // A failing write must not leave a phantom journal entry. Uses a throwaway read-only key
        // (never a real system key, since this test may run elevated).
        CreateLockedKey("ReadOnly");
        var cs2 = ChangeSet.Begin("selftest-failure");
        try { cs2.DeleteKey(T("ReadOnly"), privileged: false); } catch { /* expected: access denied */ }
        Check(RegistryService.Exists(T("ReadOnly")), "a read-only key was NOT deleted without privileges");
        Check(cs2.Session.Ops.Count == 0, "failed change withdrew its journal entry");
        Check(!Directory.Exists(cs2.Session.Folder), "no empty backup folder left behind");
        UnlockKey("ReadOnly");
    }

    /// <summary>Creates a test key whose ACL allows only reading, for everyone (Administrators included).</summary>
    private static void CreateLockedKey(string name)
    {
        using var k = Registry.CurrentUser.CreateSubKey($@"{TestPath}\{name}");
        RegistryService.WriteRaw(k, "orig", RawValue.FromString("keep"));
        var sec = new RegistrySecurity();
        sec.SetAccessRuleProtection(true, false);
        sec.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            RegistryRights.ReadKey | RegistryRights.ReadPermissions, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        // The current user keeps ChangePermissions so the test can always unlock its own key.
        sec.AddAccessRule(new RegistryAccessRule(UserContext.ProcessUser, RegistryRights.ChangePermissions | RegistryRights.ReadKey,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
        k.SetAccessControl(sec);
    }

    private static void UnlockKey(string name)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{TestPath}\{name}", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadKey);
            if (k is null) return;
            var sec = new RegistrySecurity();
            sec.SetAccessRuleProtection(false, false); // re-inherit normal permissions from the parent
            k.SetAccessControl(sec);
        }
        catch (Exception ex) { Line($"  note: unlock {name}: {ex.Message}"); }
    }

    private static void TestTreeRestore()
    {
        Cleanup();
        // Build a tree with unusual types directly (outside the journal).
        using (var root = Registry.CurrentUser.CreateSubKey($@"{TestPath}\Tree"))
        using (var sub = root.CreateSubKey(@"Deep\Deeper"))
        {
            RegistryService.WriteRaw(root, "resource", new RawValue(RawValue.RESOURCE_LIST, new byte[] { 1, 2, 3, 4, 5 }));
            RegistryService.WriteRaw(root, "empty", new RawValue(RawValue.BINARY, Array.Empty<byte>()));
            RegistryService.WriteRaw(root, "none", new RawValue(RawValue.NONE, new byte[] { 9 }));
            RegistryService.WriteRaw(root, "multi", RawValue.FromMulti(new[] { "x", "y" }));
            RegistryService.WriteRaw(sub, "", RawValue.FromQword(42));
            RegistryService.WriteRaw(sub, "exp", RawValue.FromString("%SystemRoot%\\x", RawValue.EXPAND_SZ));
        }
        var before = Snapshot(T("Tree"));
        var cs = ChangeSet.Begin("selftest-tree");
        cs.DeleteKey(T("Tree"));
        Check(!RegistryService.Exists(T("Tree")), "subtree deleted");
        var op = cs.Session.Ops.Single();
        Check(op.RegFile is not null && File.Exists(Path.Combine(cs.Session.Folder, op.RegFile)), ".reg export created");
        UndoService.UndoAll(UndoSession.Load(cs.Session.Folder)!);
        var after = Snapshot(T("Tree"));
        Check(before == after, $"restored tree is byte-identical ({before.Split('\n').Length - 1} lines compared)");
        UndoService.Delete(cs.Session);
    }

    private static void TestDurability()
    {
        Cleanup();
        var cs = ChangeSet.Begin("selftest-durable");
        cs.SetValue(T("D"), "v", RawValue.FromDword(1));
        var manifest = Path.Combine(cs.Session.Folder, "manifest.json");
        Check(File.Exists(manifest) && !File.Exists(manifest + ".tmp"), "manifest written and temp file replaced");
        Check(!UndoSession.IsDamaged(cs.Session.Folder), "fresh manifest reads back as valid");
        UndoService.UndoAll(cs.Session);
        UndoService.Delete(cs.Session);

        // Simulate what a power loss left on Zombie: a manifest made only of zero bytes.
        var fake = Path.Combine(AppPaths.BackupsDir, "00000000-selftest-damaged");
        Directory.CreateDirectory(fake);
        File.WriteAllBytes(Path.Combine(fake, "manifest.json"), new byte[512]);
        Check(UndoService.FindDamaged().Contains(fake), "zero-filled manifest is reported as damaged");
        Check(UndoService.LoadAll().All(s => s.Folder != fake), "damaged record is kept out of the normal list (no crash)");
        Directory.Delete(fake, true);
        Check(!Directory.Exists(fake), "damaged test record removed");
    }

    private static string Snapshot(RegLocation loc)
    {
        using var k = RegistryService.OpenRead(loc);
        if (k is null) return "<missing>";
        int budget = 10_000;
        var tree = ChangeSet.Capture(k, loc.Name, ref budget, false);
        var sb = new StringBuilder();
        void Walk(KeyTree t, string path)
        {
            foreach (var (n, v) in t.Values.OrderBy(x => x.Key)) sb.Append(path).Append('|').Append(n).Append('|').Append(v.Type).Append('|').Append(Convert.ToHexString(v.Data)).Append('\n');
            foreach (var s in t.Subkeys.OrderBy(x => x.Name)) Walk(s, path + "\\" + s.Name);
        }
        Walk(tree, "");
        return sb.ToString();
    }

    private static void TestTweakCatalog()
    {
        var all = TweakEngine.LoadCatalog();
        // 30 + 10 original tweaks, 2 UAC tweaks, 115 added from the 150 Windows Registry Hacks guide.
        Check(all.Count == 157, $"157 tweaks in the catalog ({all.Count})");
        Check(all.Count(t => t.IsToggle) == 128, $"128 switches ({all.Count(t => t.IsToggle)})");
        Check(all.Count(t => !t.IsToggle) == 29, $"29 custom-value tweaks ({all.Count(t => !t.IsToggle)})");
        Check(all.Count(t => t.Common) == 54, $"54 tweaks in the Common view ({all.Count(t => t.Common)})");
        Check(all.Select(t => t.Id).Distinct().Count() == all.Count, "tweak ids are unique");
        var order = TweakEngine.CategoryOrder;
        Check(all.All(t => order.Contains(t.Category)), "every tweak's category is in categoryOrder");
        Check(all.All(t => t.Risk is "low" or "medium" or "high"), "every risk is low, medium or high");
        Check(all.Where(t => t.IsHighRisk).All(t => t.ConfirmText != null), "every high-risk tweak asks for confirmation");
        Check(all.All(t => t.MinEdition is null or "pro" or "enterprise"), "every minEdition is pro or enterprise");
        var uac = all.FirstOrDefault(t => t.Id == "uac-off");
        Check(uac is { IsHighRisk: true, ConfirmText: not null, RestartNeed: RestartNeed.Restart }, "UAC off is high risk, confirms and needs a restart");
        Check(all.Any(t => t.Id == "uac-no-prompts"), "UAC no-prompts tweak present");

        // Every {variable} used by an apply op is declared, and every declared variable is used.
        int unref = 0;
        foreach (var t in all.Where(t => !t.IsToggle))
        {
            var text = string.Join(" ", t.Apply.Select(o => o.Value ?? ""));
            foreach (var v in t.Variables) if (!text.Contains("{" + v.Id + "}")) { unref++; Line($"  unused variable: {t.Id}.{v.Id}"); }
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\{(\w+)\}"))
                if (t.Variables.All(v => v.Id != m.Groups[1].Value)) { unref++; Line($"  undeclared variable: {t.Id}.{m.Groups[1].Value}"); }
        }
        Check(unref == 0, "tweak variables and apply ops match");

        // Unit scaling: minutes typed by the user are stored as milliseconds and read back as minutes.
        var minutes = new TweakVariable { Id = "m", Label = "m", Type = "int", Min = 1, Max = 60, Scale = 60000 };
        Check(minutes.ToStored("5") == "300000" && minutes.FromStored(300000) == "5", "scaled value stored and read back");
        Check(TweakEngine.Encode(new TweakOp { Type = "dword" }, "0x10").AsNumber() == 16, "hex dword value encodes");
        int bad = 0;
        foreach (var t in all)
        {
            try
            {
                foreach (var op in t.On.Concat(t.Off).Concat(t.Reset).Where(o => !o.Delete && !o.DeleteKey)) TweakEngine.Encode(op, op.Value ?? "");
                foreach (var op in t.Apply) TweakEngine.Encode(op, Fill(t, op.Value ?? ""));
                _ = t.IsToggle ? TweakEngine.IsOn(t) : TweakEngine.CurrentValues(t).Count > 0;
                foreach (var v in t.Variables) if (v.Validate(v.Default) is { } e && v.IsInt) { bad++; Line($"  default invalid: {t.Id}.{v.Id}: {e}"); }
                if (!t.IsToggle && t.Apply.Count == 0) { bad++; Line($"  no apply ops: {t.Id}"); }
                if (t.IsToggle && (t.On.Count == 0 || t.Off.Count == 0)) { bad++; Line($"  missing on/off: {t.Id}"); }
            }
            catch (Exception ex) { bad++; Line($"  {t.Id}: {ex.Message}"); }
        }
        Check(bad == 0, "every tweak encodes, validates and reports state");
        var supported = all.Count(t => t.IsSupported(WinVersion.Build));
        Line($"  info  {supported} of {all.Count} tweaks supported on build {WinVersion.Build}");
        foreach (var t in all.Where(t => t.IsToggle)) Line($"  info  {(TweakEngine.IsOn(t) ? "ON " : "off")}  {t.Name}");
    }

    private static string Fill(TweakDefinition t, string s)
    {
        foreach (var v in t.Variables) s = s.Replace("{" + v.Id + "}", v.IsInt ? v.ToStored(v.Min.ToString()) : "x");
        return s;
    }

    private static void TestTweakApply()
    {
        Cleanup();
        var t = new TweakDefinition
        {
            Id = "synthetic", Name = "Synthetic", Kind = "toggle",
            On = { new TweakOp { Root = "HKCU", Path = $@"{TestPath}\Tw", Name = "Flag", Type = "dword", Value = "1" } },
            Off = { new TweakOp { Root = "HKCU", Path = $@"{TestPath}\Tw", Name = "Flag", Delete = true } },
        };
        Check(!TweakEngine.IsOn(t), "synthetic tweak starts off");
        var cs = ChangeSet.Begin("selftest-tweak");
        TweakEngine.SetToggle(t, true, cs);
        Check(TweakEngine.IsOn(t), "toggle on detected");
        TweakEngine.SetToggle(t, false, cs);
        Check(!TweakEngine.IsOn(t), "toggle off detected");

        var v = new TweakDefinition
        {
            Id = "synthetic-value", Name = "Synthetic value", Kind = "value",
            Variables = { new TweakVariable { Id = "ms", Label = "Delay", Type = "int", Min = 0, Max = 100, Default = "5" } },
            Apply = { new TweakOp { Root = "HKCU", Path = $@"{TestPath}\Tw", Name = "Delay", Type = "string", Value = "{ms}" } },
        };
        bool rejected = false;
        try { TweakEngine.ApplyValues(v, new Dictionary<string, string> { ["ms"] = "500" }, cs); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "out-of-range user value rejected before writing");
        TweakEngine.ApplyValues(v, new Dictionary<string, string> { ["ms"] = "42" }, cs);
        Check(TweakEngine.CurrentValues(v)["ms"] == "42", "user value written and read back");
        UndoService.UndoAll(cs.Session);
        Check(!RegistryService.Exists(T("Tw")), "tweak session undone");
        UndoService.Delete(cs.Session);
    }

    private static void TestPrivileged()
    {
        Cleanup();
        // A key that even Administrators may not write to, like TrustedInstaller-owned system keys.
        CreateLockedKey("Locked");
        bool denied = false;
        try { using var w = RegistryService.OpenWrite(T("Locked"), false, privileged: false); w.SetValue("x", 1); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { denied = true; }
        Check(denied, "normal write to locked key is denied");

        var cs = ChangeSet.Begin("selftest-privileged");
        cs.SetValue(T("Locked"), "added", RawValue.FromDword(5), privileged: true);
        Check(RegistryService.ReadRaw(T("Locked"), "added")?.AsNumber() == 5, "privileged write succeeded");
        string sddlBefore, sddlAfter;
        using (var r = RegistryService.OpenRead(T("Locked"))!) sddlBefore = r.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        cs.DeleteValue(T("Locked"), "added", privileged: true);
        using (var r = RegistryService.OpenRead(T("Locked"))!) sddlAfter = r.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        Check(sddlBefore == sddlAfter, "permissions unchanged by privileged edits (no ACL side effects)");

        cs.DeleteKey(T("Locked"), privileged: true);
        Check(!RegistryService.Exists(T("Locked")), "privileged subtree delete succeeded");
        var errors = UndoService.UndoAll(cs.Session);
        Check(errors.Count == 0 && RegistryService.ReadRaw(T("Locked"), "orig")?.AsString() == "keep", "privileged undo restored key" + (errors.Count > 0 ? ": " + string.Join("; ", errors) : ""));
        UndoService.Delete(cs.Session);
    }

    private static void TestOfflineHive()
    {
        Cleanup();
        using (var k = Registry.CurrentUser.CreateSubKey($@"{TestPath}\HiveSrc"))
            RegistryService.WriteRaw(k, "marker", RawValue.FromString("from-file"));
        var file = Path.Combine(AppPaths.DataDir, "selftest.hiv");
        if (File.Exists(file)) File.Delete(file);
        RegistryService.EnsurePrivileges();
        using (var k = Registry.CurrentUser.OpenSubKey($@"{TestPath}\HiveSrc")!)
            Native.Check(Native.RegSaveKeyExW(k.Handle, file, IntPtr.Zero, 2 /* REG_LATEST_FORMAT */), "RegSaveKeyEx");
        Check(File.Exists(file), "hive file saved");

        RegLocation loc;
        try { loc = OfflineHiveService.Load(file, "SelfTest"); }
        catch (InvalidOperationException ex) when (!OfflineHiveService.WindowsCanLoad(file))
        {
            // Windows' own reg.exe refuses the same file: an environment restriction, not a Hivewright defect.
            Line($"  SKIP  hive load blocked by Windows on this PC (reg.exe refuses it too): {ex.Message}");
            Check(ex.Message.Contains("Windows restriction"), "blocked load is explained to the user in plain words");
            try { File.Delete(file); } catch { /* ignore */ }
            return;
        }
        Check(RegistryService.ReadRaw(loc, "marker")?.AsString() == "from-file", $"hive loaded at {loc.Display} and readable");
        Check(OfflineHiveService.IsOfflineRoot(loc), "loaded hive is tracked");
        OfflineHiveService.Unload(loc.SubKey);
        Check(!RegistryService.Exists(loc), "hive unloaded");
        try { File.Delete(file); foreach (var f in Directory.GetFiles(AppPaths.DataDir, "selftest.hiv*")) File.Delete(f); } catch { /* log files may linger briefly */ }
    }

    private static void TestScan()
    {
        var s = new AppSettings { AdvancedMode = true, DisabledCategories = new() };
        var report = ScanEngine.Run(s, null, CancellationToken.None);
        Check(report.Categories.All(c => c.Error is null), "every category ran without error" +
              string.Concat(report.Categories.Where(c => c.Error is not null).Select(c => $" [{c.Id}: {c.Error}]")));
        Line($"  info  score {report.Score} ({report.Grade}) in {report.Duration.TotalSeconds:0.0}s; startup items {report.StartupItems}; reboot pending: {(report.PendingReboot.Count > 0 ? string.Join(", ", report.PendingReboot) : "no")}");
        Line($"  info  verdict: {report.Verdict}");
        foreach (var c in report.Categories) Line($"  info  {c.Name,-28} {c.Count,4}  ({c.Risk})");
        foreach (var g in report.Findings.GroupBy(f => f.Category))
            foreach (var f in g.Take(12))
                Line($"  item  [{f.Risk}] {f.Category} :: {f.Title} :: {f.Reason} :: {f.Target}");
        foreach (var (n, b) in report.HiveSizes) Line($"  hive  {n}: {SystemFacts.FormatBytes(b)}");
    }
}

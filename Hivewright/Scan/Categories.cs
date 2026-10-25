using Hivewright.Core;
using Microsoft.Win32;

namespace Hivewright.Scan;

// Each category flags only what it can PROVE is stale: a path that is fully qualified,
// on a present local drive, and missing in both the 64-bit and 32-bit file system views.

/// <summary>Run/RunOnce entries pointing at programs that no longer exist, plus orphaned "startup approved" flags.</summary>
public sealed class StartupCategory : ScanCategory
{
    public override string Id => "startup";
    public override string Name => "Startup entries";
    public override string Description => "Programs set to start with Windows that are no longer installed.";
    public override Risk Risk => Risk.Safe;

    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnce = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        foreach (var root in new[] { RegRoot.HKCU, RegRoot.HKLM })
            foreach (var path in new[] { Run, RunOnce })
                foreach (var loc in BothViews(root, path))
                    foreach (var (name, data) in StringValues(loc))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (PathResolver.IsMissing(data, out var file))
                            yield return Make($"Startup item \"{name}\"", $"Starts {file}, which no longer exists.", loc, name, FixKind.DeleteValue);
                    }

        // StartupApproved\Run(32) holds enable/disable flags for Run entries; flags whose entry is gone are leftovers.
        foreach (var (root, approvedSub, runView) in new[]
                 {
                     (RegRoot.HKCU, "Run", RegistryView.Registry64),
                     (RegRoot.HKLM, "Run", RegistryView.Registry64),
                     (RegRoot.HKLM, "Run32", RegistryView.Registry32),
                 })
        {
            var approvedLoc = new RegLocation(root, $"{Approved}\\{approvedSub}");
            using var ak = RegistryService.OpenRead(approvedLoc);
            if (ak is null) continue;
            using var rk = RegistryService.OpenRead(new RegLocation(root, Run, runView));
            var live = new HashSet<string>(rk is null ? Array.Empty<string>() : RegistryService.SafeValueNames(rk), StringComparer.OrdinalIgnoreCase);
            foreach (var n in RegistryService.SafeValueNames(ak))
                if (n.Length > 0 && !live.Contains(n))
                    yield return Make($"Startup flag \"{n}\"", "Enable/disable flag left behind for a startup item that no longer exists.", approvedLoc, n, FixKind.DeleteValue);
        }
    }
}

/// <summary>App Paths registrations for executables that were removed.</summary>
public sealed class AppPathsCategory : ScanCategory
{
    public override string Id => "apppaths";
    public override string Name => "App Paths";
    public override string Description => "Shortcuts Windows uses to launch programs by name (Win+R) that point to missing files.";
    public override Risk Risk => Risk.Safe;

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        const string ap = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        var locs = BothViews(RegRoot.HKLM, ap).Append(new RegLocation(RegRoot.HKCU, ap));
        foreach (var parent in locs)
            foreach (var sub in SubKeys(parent))
            {
                ct.ThrowIfCancellationRequested();
                var loc = parent.Child(sub);
                var target = DefaultString(loc);
                if (target is null) continue;
                var file = UserContext.ExpandForUser(target.Trim().Trim('"'));
                if (PathResolver.IsCheckable(file) && !PathResolver.Exists(file))
                    yield return Make($"App Path \"{sub}\"", $"Points to {file}, which no longer exists.", loc, null, FixKind.DeleteKey);
            }
    }
}

/// <summary>SharedDLLs reference counts for files that are gone.</summary>
public sealed class SharedDllsCategory : ScanCategory
{
    public override string Id => "shareddlls";
    public override string Name => "Shared DLL records";
    public override string Description => "Reference counts for shared files that have already been removed.";
    public override Risk Risk => Risk.Safe;

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        foreach (var loc in BothViews(RegRoot.HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs"))
        {
            using var k = RegistryService.OpenRead(loc);
            if (k is null) continue;
            foreach (var n in RegistryService.SafeValueNames(k))
            {
                ct.ThrowIfCancellationRequested();
                if (PathResolver.IsCheckable(n) && !PathResolver.Exists(n))
                    yield return Make($"Shared file record", $"Tracks {n}, which no longer exists.", loc, n, FixKind.DeleteValue);
            }
        }
    }
}

/// <summary>MUI cache: Explorer's cached display names for programs that no longer exist.</summary>
public sealed class MuiCacheCategory : ScanCategory
{
    public override string Id => "muicache";
    public override string Name => "Program name cache";
    public override string Description => "Cached program names for apps that are no longer on this PC.";
    public override Risk Risk => Risk.Safe;

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        var loc = new RegLocation(RegRoot.HKCU, @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache");
        using var k = RegistryService.OpenRead(loc);
        if (k is null) yield break;

        // Each program has up to two entries (name + company); report them as ONE item per program.
        var byFile = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in RegistryService.SafeValueNames(k))
        {
            if (n.StartsWith('@') || n.Length == 0) continue;               // resource strings, not files
            var dot = n.LastIndexOf('.');
            if (dot < 0 || n[(dot + 1)..] is not ("FriendlyAppName" or "ApplicationCompany")) continue;
            var file = n[..dot];
            if (!byFile.TryGetValue(file, out var list)) byFile[file] = list = new List<string>();
            list.Add(n);
        }
        foreach (var (file, names) in byFile)
        {
            ct.ThrowIfCancellationRequested();
            if (PathResolver.IsCheckable(file) && !PathResolver.Exists(file))
                yield return Make($"Cached name for {Path.GetFileName(file)}", $"Refers to {file}, which no longer exists.",
                    loc, names[0], FixKind.DeleteValue, extraValues: names.Skip(1).ToList());
        }
    }
}

/// <summary>Font registrations whose font file is missing.</summary>
public sealed class FontsCategory : ScanCategory
{
    public override string Id => "fonts";
    public override string Name => "Font registrations";
    public override string Description => "Fonts listed in the registry whose files were deleted.";
    public override Risk Risk => Risk.Safe;

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        const string path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
        var sysFonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
        var userFonts = Path.Combine(UserContext.ProfileDir, @"AppData\Local\Microsoft\Windows\Fonts");

        foreach (var (root, folder) in new[] { (RegRoot.HKLM, sysFonts), (RegRoot.HKCU, userFonts) })
        {
            var loc = new RegLocation(root, path);
            foreach (var (name, data) in StringValues(loc))
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(data)) continue;
                var expanded = UserContext.ExpandForUser(data.Trim());
                var file = Path.IsPathFullyQualified(expanded) ? expanded : Path.Combine(folder, expanded);
                if (PathResolver.IsCheckable(file) && !PathResolver.Exists(file))
                    yield return Make($"Font \"{name}\"", $"Font file {file} no longer exists.", loc, name, FixKind.DeleteValue);
            }
        }
    }
}

/// <summary>Installer folder records for folders that were removed.</summary>
public sealed class InstallerFoldersCategory : ScanCategory
{
    public override string Id => "installerfolders";
    public override string Name => "Installer folder records";
    public override string Description => "Folders Windows Installer remembers that no longer exist.";
    public override Risk Risk => Risk.Review;

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        var loc = new RegLocation(RegRoot.HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders");
        using var k = RegistryService.OpenRead(loc);
        if (k is null) yield break;
        foreach (var n in RegistryService.SafeValueNames(k))
        {
            ct.ThrowIfCancellationRequested();
            var dir = n.TrimEnd('\\');
            if (PathResolver.IsCheckable(dir) && !Directory.Exists(dir))
                yield return Make("Installer folder record", $"Remembers {n}, which no longer exists.", loc, n, FixKind.DeleteValue);
        }
    }
}

/// <summary>Programs list entries whose uninstaller and install folder are both gone.</summary>
public sealed class UninstallCategory : ScanCategory
{
    public override string Id => "uninstall";
    public override string Name => "Leftover program entries";
    public override string Description => "Programs listed in Settings > Apps whose uninstaller and folder are both gone.";
    public override Risk Risk => Risk.Review;

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var locs = BothViews(RegRoot.HKLM, path).Append(new RegLocation(RegRoot.HKCU, path));
        foreach (var parent in locs)
            foreach (var sub in SubKeys(parent))
            {
                ct.ThrowIfCancellationRequested();
                var loc = parent.Child(sub);
                var display = DefaultString(loc, "DisplayName");
                if (string.IsNullOrWhiteSpace(display)) continue;

                // Windows Installer products are tracked elsewhere too; deleting only this key would
                // hide them without truly removing them, so they are deliberately never flagged.
                var uninstall = DefaultString(loc, "UninstallString") ?? "";
                var msi = RegistryService.ReadRaw(loc, "WindowsInstaller");
                if ((msi is { IsNumber: true } && msi.AsNumber() == 1) || uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) continue;

                if (!PathResolver.IsMissing(uninstall, out var exe)) continue;
                var folder = DefaultString(loc, "InstallLocation");
                if (!string.IsNullOrWhiteSpace(folder))
                {
                    var f = UserContext.ExpandForUser(folder.Trim().Trim('"'));
                    if (!PathResolver.IsCheckable(f) || Directory.Exists(f)) continue; // folder still there: not certain
                }
                yield return Make($"\"{display}\"", $"Its uninstaller {exe} and install folder are gone, so it cannot be removed normally.", loc, null, FixKind.DeleteKey);
            }
    }
}

/// <summary>File extensions that point to a program type that does not exist.</summary>
public sealed class FileAssocCategory : ScanCategory
{
    public override string Id => "fileassoc";
    public override string Name => "Broken file types";
    public override string Description => "File extensions linked to a program type that was removed.";
    public override Risk Risk => Risk.Review;

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        var machine = new RegLocation(RegRoot.HKLM, @"SOFTWARE\Classes");
        var user = new RegLocation(RegRoot.HKCU, @"Software\Classes");
        using var mk = RegistryService.OpenRead(machine);
        using var uk = RegistryService.OpenRead(user);
        var progIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (mk is not null) progIds.UnionWith(RegistryService.SafeSubKeyNames(mk));
        if (uk is not null) progIds.UnionWith(RegistryService.SafeSubKeyNames(uk));

        foreach (var parent in new[] { machine, user })
            foreach (var ext in SubKeys(parent).Where(s => s.StartsWith('.')))
            {
                ct.ThrowIfCancellationRequested();
                var loc = parent.Child(ext);
                var progId = DefaultString(loc);
                if (string.IsNullOrWhiteSpace(progId) || progIds.Contains(progId)) continue;
                // Some extensions point at a class PATH such as "CLSID\{…}" rather than a ProgID name.
                if (progId.Contains('\\') && (RegistryService.Exists(machine.Child(progId)) || RegistryService.Exists(user.Child(progId)))) continue;
                yield return Make($"File type {ext}", $"Linked to \"{progId}\", which is not registered on this PC.", loc, "", FixKind.DeleteValue);
            }
    }
}

/// <summary>COM classes whose server file is missing. Expert: shared by many apps, Advanced mode only.</summary>
public sealed class ComCategory : ScanCategory
{
    public override string Id => "com";
    public override string Name => "COM / ActiveX classes";
    public override string Description => "Component registrations whose program file is missing. For experienced users.";
    public override Risk Risk => Risk.Expert;

    public override IEnumerable<Finding> Scan(CancellationToken ct)
    {
        foreach (var parent in BothViews(RegRoot.HKLM, @"SOFTWARE\Classes\CLSID"))
            foreach (var clsid in SubKeys(parent))
            {
                ct.ThrowIfCancellationRequested();
                var loc = parent.Child(clsid);
                foreach (var server in new[] { "InprocServer32", "LocalServer32" })
                {
                    var data = DefaultString(loc.Child(server));
                    if (data is null) continue;
                    if (PathResolver.IsMissing(data, out var file))
                    {
                        var name = DefaultString(loc) is { Length: > 0 } n ? n : clsid;
                        yield return Make($"COM class {name}", $"Its {server} file {file} no longer exists.", loc, null, FixKind.DeleteKey);
                        break;
                    }
                }
            }
    }
}

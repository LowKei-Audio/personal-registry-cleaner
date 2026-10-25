using Hivewright.Core;

namespace Hivewright.Scan;

/// <summary>Per-category totals for the Health Synopsis.</summary>
public sealed record CategoryResult(string Id, string Name, string Description, Risk Risk, int Count, bool Skipped, string? Error);

/// <summary>Everything the Health Synopsis shows.</summary>
public sealed class HealthReport
{
    public List<Finding> Findings { get; init; } = new();
    public List<CategoryResult> Categories { get; init; } = new();
    public List<string> PendingReboot { get; init; } = new();
    public List<(string Name, long Bytes)> HiveSizes { get; init; } = new();
    public int StartupItems { get; init; }
    public TimeSpan Duration { get; init; }
    public DateTime When { get; init; } = DateTime.Now;

    public int Score { get; private set; }
    public void SetScore(int s) => Score = s;

    /// <summary>Drops cleaned items and re-scores, so the synopsis reflects the registry as it is now.</summary>
    public void AfterClean()
    {
        Findings.RemoveAll(f => f.Status == "Cleaned");
        for (int i = 0; i < Categories.Count; i++)
        {
            var c = Categories[i];
            if (!c.Skipped && c.Error is null) Categories[i] = c with { Count = Findings.Count(f => f.CategoryId == c.Id) };
        }
        Score = ScanEngine.ComputeScore(Findings, PendingReboot.Count > 0, StartupItems);
    }
    public string Grade => Score switch { >= 90 => "A", >= 80 => "B", >= 70 => "C", >= 60 => "D", _ => "F" };

    public int SafeCount => Findings.Count(f => f.Risk == Risk.Safe);
    public int ReviewCount => Findings.Count(f => f.Risk == Risk.Review);
    public int ExpertCount => Findings.Count(f => f.Risk == Risk.Expert);

    /// <summary>One honest sentence: no scare language, no performance promises.</summary>
    public string Verdict
    {
        get
        {
            var head = Score switch
            {
                >= 90 => "Your registry is in good shape.",
                >= 75 => "Your registry is in fair shape.",
                _ => "Your registry has a number of leftovers worth tidying.",
            };
            if (Findings.Count == 0) return "Your registry is in great shape. Nothing needs attention.";
            var parts = new List<string>();
            if (SafeCount > 0) parts.Add($"{SafeCount} safe {Plural(SafeCount, "item")} can be cleaned now");
            if (ReviewCount > 0) parts.Add($"{ReviewCount} {Plural(ReviewCount, "item")} {(ReviewCount == 1 ? "is" : "are")} worth reviewing first");
            if (ExpertCount > 0) parts.Add($"{ExpertCount} expert {Plural(ExpertCount, "item")} {(ExpertCount == 1 ? "was" : "were")} found");
            return $"{head} {Capitalize(string.Join(", ", parts))}.";
        }
    }

    private static string Plural(int n, string word) => n == 1 ? word : word + "s";
    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];
}

/// <summary>Runs scan categories and scores the result.</summary>
public static class ScanEngine
{
    public static readonly IReadOnlyList<ScanCategory> All = new ScanCategory[]
    {
        new StartupCategory(), new AppPathsCategory(), new SharedDllsCategory(), new MuiCacheCategory(),
        new FontsCategory(), new InstallerFoldersCategory(), new UninstallCategory(), new FileAssocCategory(),
        new ComCategory(),
    };

    public static IEnumerable<ScanCategory> Available(AppSettings s) => All.Where(c => !c.AdvancedOnly || s.AdvancedMode);

    public static HealthReport Run(AppSettings settings, IProgress<(int Done, int Total, string Current)>? progress, CancellationToken ct)
    {
        var started = DateTime.Now;
        var cats = Available(settings).ToList();
        var findings = new List<Finding>();
        var results = new List<CategoryResult>();

        for (int i = 0; i < cats.Count; i++)
        {
            var c = cats[i];
            progress?.Report((i, cats.Count, c.Name));
            if (settings.DisabledCategories.Contains(c.Id)) { results.Add(new(c.Id, c.Name, c.Description, c.Risk, 0, true, null)); continue; }
            try
            {
                var found = Dedupe(c.Scan(ct)).Where(f => !settings.IgnoreList.Contains(f.Key)).ToList();
                findings.AddRange(found);
                results.Add(new(c.Id, c.Name, c.Description, c.Risk, found.Count, false, null));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Error($"Scan category {c.Id} failed", ex);
                results.Add(new(c.Id, c.Name, c.Description, c.Risk, 0, false, ex.Message));
            }
        }
        progress?.Report((cats.Count, cats.Count, "Summarizing"));

        var reboot = SystemFacts.PendingRebootReasons();
        int startup = CountStartup();
        var report = new HealthReport
        {
            Findings = findings, Categories = results, PendingReboot = reboot, HiveSizes = SystemFacts.HiveSizes(),
            StartupItems = startup, Duration = DateTime.Now - started,
        };
        report.SetScore(ComputeScore(findings, reboot.Count > 0, startup));
        return report;
    }

    /// <summary>
    /// Shared (non-redirected) keys appear identically in both views; keep one copy.
    /// </summary>
    private static IEnumerable<Finding> Dedupe(IEnumerable<Finding> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in items)
            if (seen.Add($"{f.Location.Root}|{f.Location.SubKey}|{f.ValueName}|{f.Reason}")) yield return f;
    }

    /// <summary>
    /// 100 minus diminishing-returns deductions: the first leftovers in each tier cost the most,
    /// and each tier has a ceiling. Hundreds of stale entries do not meaningfully slow a PC, so
    /// they move the score from "great" to "fair", never to an alarming grade on their own.
    /// Things that DO affect day-to-day use (many startup programs, a pending restart) weigh more.
    /// </summary>
    public static int ComputeScore(IReadOnlyCollection<Finding> f, bool rebootPending, int startupItems)
    {
        static double Tier(int n, double ceiling, double scale) => ceiling * (1 - Math.Exp(-n / scale));
        double d = Tier(f.Count(x => x.Risk == Risk.Safe), 10, 60)
                 + Tier(f.Count(x => x.Risk == Risk.Review), 8, 80)
                 + Tier(f.Count(x => x.Risk == Risk.Expert), 4, 100);
        if (rebootPending) d += 5;
        if (startupItems > 15) d += Math.Min(12, (startupItems - 15) * 0.75);
        return (int)Math.Round(Math.Clamp(100 - d, 0, 100));
    }

    private static int CountStartup()
    {
        int n = 0;
        foreach (var root in new[] { RegRoot.HKCU, RegRoot.HKLM })
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                if (root == RegRoot.HKCU && view == Microsoft.Win32.RegistryView.Registry32) continue; // shared with 64-bit
                using var k = RegistryService.OpenRead(new RegLocation(root, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", view));
                if (k is not null) n += RegistryService.SafeValueNames(k).Count(v => v.Length > 0);
            }
        return n;
    }

    /// <summary>Deletes the selected findings inside one backed-up ChangeSet.</summary>
    public static (int Cleaned, int Failed) Clean(IEnumerable<Finding> items, ChangeSet cs)
    {
        int ok = 0, bad = 0;
        foreach (var f in items)
        {
            try
            {
                if (f.Fix == FixKind.DeleteValue)
                {
                    cs.DeleteValue(f.Location, f.ValueName ?? "", privileged: false, f.Title);
                    foreach (var extra in f.ExtraValueNames) cs.DeleteValue(f.Location, extra, privileged: false, f.Title);
                }
                else cs.DeleteKey(f.Location, privileged: false, f.Title);
                f.Status = "Cleaned"; f.IsSelected = false; ok++;
            }
            catch (Exception ex)
            {
                f.Status = $"Not cleaned: {ex.Message}"; bad++;
                Log.Error($"Clean failed for {f.Target}", ex);
            }
        }
        return (ok, bad);
    }
}

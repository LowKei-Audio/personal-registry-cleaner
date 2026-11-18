# Hivewright

**Portable Windows registry health checker, cleaner, tweaker and editor.**
Every change explained. Every change reversible.

Hivewright is a single `Hivewright.exe` for Windows 10 and Windows 11 (64-bit). There is no installer and nothing to uninstall, and the target PC needs no .NET or SDK: the runtime is built into the EXE. Settings, logs and backups are stored in a `HivewrightData` folder next to the EXE, so it runs from a USB stick.

---

## What it does

| Area | What you get |
|---|---|
| **Scan** | One-click, read-only scan. Ends with a **Health Synopsis**: score, grade, plain-English verdict, counts by risk, per-category breakdown and system facts. |
| **Clean prompt** | At the end of each scan: *"Clean N safe items now?"* with **Clean safe items**, **Review first** or **Not now**. |
| **Clean** | Separate page to review every finding by category and risk, filter, select and clean. Review and Expert items are never pre-selected. |
| **Tweaks** | 157 tweaks in 12 collapsible categories: 128 one-click switches and 29 custom-value tweaks (you type the value; it is validated before anything is written). A **Common** view shows the 54 most useful; **All** shows everything. |
| **Registry Editor** | Large modal opened from the sidebar (or Ctrl+E): browse, search, create, edit, rename, delete, export, bookmarks, 64/32-bit views. |
| **Undo Center** | Every change, grouped by session. Undo a whole session or one change. |

## How it stays safe

- **Backup before every write.** Values are saved byte-for-byte (any registry type). Deleted keys are captured as a full subtree plus a human-readable `.reg` export.
- **Crash-safe journal.** The backup manifest is saved after each individual change and forced onto the disk before the registry is touched, so even a clean interrupted by a power cut can be undone.
- **Damaged records are shown, not hidden.** If a backup record cannot be read (for example after a power loss from an older version), the Undo Center says so and offers one-click removal.
- **Honest scanning.** An entry is only reported when it can be proven stale: a fully qualified path on a present, local drive that is missing in both the 64-bit and 32-bit file system views. Network paths, unplugged drives, bare program names and script-host arguments are never flagged.
- **Risk tiers.** *Safe* (selected by default), *Review* (check first), *Expert* (COM classes; Advanced mode only and off by default).
- **Windows Installer products are never touched** by the leftover-program check.
- **System Restore point** attempted before each clean and once per session for tweaks. Windows allows one per 24 hours, and the app tells you when it was skipped.
- **Right user's settings.** If you approve UAC with a different administrator account, Hivewright still edits the signed-in user's settings, not the administrator's.
- **No telemetry.** Nothing is sent anywhere.

## Advanced mode (Settings)

Requires administrator rights. When turned on:

- **Protected keys** (owned by TrustedInstaller or SYSTEM) can be read and edited using Windows backup/restore privileges. Ownership and permissions are **not** changed, so there is nothing to clean up afterwards. Each protected key asks for confirmation once per editor session.
- **Offline hive files** (`SYSTEM`, `SOFTWARE`, `SAM`, `NTUSER.DAT` and others from another drive or a Windows install that will not start) can be loaded under `HKLM\HW_<name>`, edited, and unloaded. Loaded hives are always unloaded when Hivewright closes.
- **COM / ActiveX scan** category becomes available.

Edits under areas that control startup (for example `HKLM\SYSTEM\CurrentControlSet\Services`, `Winlogon`, `BCD00000000`) always ask for an extra confirmation.

## Scan categories

| Category | Risk | Checks |
|---|---|---|
| Startup entries | Safe | Run / RunOnce programs that no longer exist, and orphaned startup on/off flags |
| App Paths | Safe | Win+R launch shortcuts pointing to missing files |
| Shared DLL records | Safe | Reference counts for shared files already removed |
| Program name cache | Safe | Cached program names for apps no longer present (one item per program) |
| Font registrations | Safe | Fonts whose font file was deleted |
| Installer folder records | Review | Folders Windows Installer remembers that no longer exist |
| Leftover program entries | Review | Programs list entries whose uninstaller and folder are both gone |
| Broken file types | Review | Extensions linked to a program type that is not registered |
| COM / ActiveX classes | Expert | Component registrations whose program file is missing |

### Health score

The score is 100 minus diminishing-returns deductions. The first leftovers in each tier count most and each tier has a ceiling, because hundreds of stale entries do not meaningfully slow a PC. Many startup programs and a pending restart weigh more, because they do affect day-to-day use. Grades: A 90+, B 80+, C 70+, D 60+, F below 60.

## Tweaks

The catalog holds **157 tweaks**: the original 40, two UAC tweaks, and 115 added from the *150 Windows Registry Hacks* guide (each of those cards says which hack number it came from).

| Category | Tweaks | In Common view |
|---|---|---|
| File Explorer | 13 | 9 |
| Taskbar, Start and Desktop | 18 | 11 |
| Right-click menu | 3 | 3 |
| Performance | 15 | 10 |
| System | 6 | 6 |
| Networking | 15 | 0 |
| Security | 15 | 1 |
| Sign-in and UAC | 14 | 6 |
| Privacy | 15 | 6 |
| Windows Update | 13 | 1 |
| Remote Desktop | 14 | 0 |
| Troubleshooting | 16 | 1 |

**How the page works**

- **Common** (the default) shows the 54 most useful tweaks with every category open. **All**, **Switches** and **Custom values** show the full lists with categories folded; click a category name, or use **Expand all** / **Collapse all**.
- **Search always covers every tweak**, whatever view is selected. It matches names, descriptions, details and registry paths.
- Each card shows whether it needs an **Explorer restart**, **sign out** or **restart**, plus a **Medium risk** or **High risk** badge where it applies.
- **Details and registry keys** shows when the tweak is useful, any notes, and exactly what it writes or deletes.
- **Edition-gated tweaks** (Group Policy settings that Windows Home ignores) are hidden on editions that do not honor them. Untick *Hide tweaks not available on this PC* to see them with an explanation.
- **Confirm first.** High-risk tweaks, and a few others that can lock you out or break hardware or older devices, show a specific warning before they are turned on. Tweaks that need a restart say so before they are applied. Hivewright never restarts the PC on its own; the banner offers *Restart Explorer*, *Sign out* or *Restart now* (with a confirmation).
- **Units you can read.** Custom values are typed in minutes, seconds or MB where that is clearer; Hivewright converts them to the milliseconds, seconds or KB the registry expects, and shows them back in the same units.

**Tweaks that ask for confirmation:** turn off UAC completely, allow insecure guest logons, NTLMv2 only, LSA protection, Credential Guard, remote admin with local accounts, block USB storage, read-only USB storage, disable TLS 1.0/1.1, and force a crash from the keyboard.

**Hacks from the guide that were not added, and why:**

| Hack | Reason |
|---|---|
| #037, #084, #088 | Same result as a tweak already in the catalog |
| #098 | Conflicts with the existing *No UAC prompts for administrators* tweak |
| #105 Automatic sign-in | Stores your password in plain text in the registry. Use Microsoft's Sysinternals *Autologon*, which encrypts it |
| #106 Block Microsoft accounts | Can lock you out of a PC signed in with a Microsoft account |
| #120 Point updates at a WSUS server | Breaks Windows Update on a home PC with no WSUS server |

Tweaks live in `Tweaks/tweaks.json`. Adding or correcting one is a data change, not a code change. Each entry declares `on`/`off` (or `apply`/`reset`) operations, a restart requirement, a risk level, and optional `minBuild` / `skipBuilds` / `minEdition` gating, `common`, `confirm` text and per-variable `scale` for unit conversion.

## Registry Editor shortcuts

| Keys | Action |
|---|---|
| Ctrl+E | Open the editor (from the main window) |
| Ctrl+L | Go to the path bar (paste `HKLM\...`, `Computer\HKEY_...` or `HKCU:\...`) |
| Ctrl+F | Search |
| F5 | Refresh |
| Alt+Up | Up one level |
| Enter / F2 / Delete | Edit / rename / delete the selected value |

Search covers key names, value names and data, with match case, whole word and regular expressions. Scope: this key and below, the whole hive, or all hives. Results stream in, can be stopped, and stop at 5,000 matches.

## Running

1. Copy `Hivewright.exe` anywhere (a folder you can write to, or a USB stick).
2. Double-click it. Windows asks once for administrator approval.
3. If you choose **No**, Hivewright runs in limited mode: per-user scans and tweaks work, and machine-wide changes are disabled. **Restart as administrator** in the sidebar elevates later.

Light and dark appearance follow your Windows setting automatically.

## Building from source

Requires the .NET 10 SDK on Windows (only to build; running the EXE needs nothing installed).

```powershell
cd Hivewright
dotnet build -c Debug
dotnet publish -c Release -o publish      # single self-contained Hivewright.exe
```

### Built-in diagnostics

```powershell
# Engine self-test against the live registry (uses only a throwaway test key; cleans up after itself).
# Run elevated to include the protected-key and offline-hive tests.
Hivewright.exe --selftest C:\Temp\selftest.txt

# Render every page to PNG in light and dark mode (read-only).
Hivewright.exe --render C:\Temp\hw-render

# Start without asking for administrator rights.
Hivewright.exe --no-elevate
```

## Project layout

| Folder | Contents |
|---|---|
| `Core/` | Registry gateway (views, user-hive routing, privileged access), raw value IO, ChangeSet/undo journal, restore points, offline hives, settings, self-test |
| `Scan/` | Path resolver, scan categories, scan engine and scoring |
| `Tweaks/` | `tweaks.json` catalog and the tweak engine |
| `Editor/` | Lazy tree nodes, search engine, value editor dialog, keyboard commands |
| `ViewModels/` | Page view models (no external MVVM library) |
| `Views/` | Pages, Registry Editor window, themed dialogs, score ring, render diagnostics |
| `Themes/` | Light and Dark palettes (all text pairs 7:1 or higher, WCAG AAA) and control styles |

## Data folder

```
HivewrightData/
  settings.json          your settings, bookmarks and ignore list
  Logs/yyyy-MM-dd.log    troubleshooting log
  Backups/<session>/     manifest.json (authoritative backup) + .reg exports of deleted keys
```

## Version history

| Version | Changes |
|---|---|
| 1.1.0 | 115 tweaks added from the *150 Windows Registry Hacks* guide (157 in total). Two UAC tweaks: no prompts for administrators, and turn UAC off completely. Tweaks page: collapsible categories, Common/All views, search across every tweak, risk badges, details, confirmation for risky tweaks, edition gating (Home / Pro / Enterprise), friendly units for custom values, hex values accepted. |
| 1.0.1 | Moved to .NET 10 (.NET 8 support ended Nov 10, 2026). Backups and settings are written through to disk before any change. Undo Center reports unreadable backups. Fixed: deleting a protected (locked) key now works in Advanced mode. When Windows itself refuses to load a hive file, Hivewright now says so plainly. |
| 1.0.0 | First release. |

## Known limits

- Undo restores values, keys and data exactly. It does not restore custom permissions of a deleted key (the key comes back with normal inherited permissions).
- In the 32-bit view, protected-key edits map `HKLM\SOFTWARE` and common `HKCR` class paths to `WOW6432Node` by hand, because Windows ignores the view flag for backup/restore access.
- Windows may skip restore points (once per 24 hours, or when System Protection is off). Hivewright's own backups protect every change either way.
- The single-file EXE is not code-signed, so SmartScreen may warn on first run.
- Edition gating reads `EditionID`. Group Policy tweaks are hidden on Windows Home because Home ignores those policy keys.
- Some PCs refuse to load hive files at all (Windows' own `reg load` fails the same way). Hivewright detects this and explains it; it cannot work around a Windows restriction.

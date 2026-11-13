HIVEWRIGHT
==========

Portable Windows registry health checker, cleaner, tweaker and editor.
Every change explained. Every change reversible.

Hivewright is a single Hivewright.exe for Windows 10 and Windows 11 (64-bit). There is no installer and nothing to uninstall, and the target PC needs no .NET or SDK: the runtime is built into the EXE. Settings, logs and backups are stored in a HivewrightData folder next to the EXE, so it runs from a USB stick.

------------------------------------------------------------


WHAT IT DOES
------------

  Area  |  What you get
  Scan  |  One-click, read-only scan. Ends with a Health Synopsis: score, grade, plain-English verdict, counts by risk, per-category breakdown and system facts.
  Clean prompt  |  At the end of each scan: "Clean N safe items now?" with Clean safe items, Review first or Not now.
  Clean  |  Separate page to review every finding by category and risk, filter, select and clean. Review and Expert items are never pre-selected.
  Tweaks  |  30 one-click switches plus 10 custom-value hacks (you type the value; it is validated before anything is written).
  Registry Editor  |  Large modal opened from the sidebar (or Ctrl+E): browse, search, create, edit, rename, delete, export, bookmarks, 64/32-bit views.
  Undo Center  |  Every change, grouped by session. Undo a whole session or one change.


HOW IT STAYS SAFE
-----------------

- Backup before every write. Values are saved byte-for-byte (any registry type). Deleted keys are captured as a full subtree plus a human-readable .reg export.
- Crash-safe journal. The backup manifest is saved after each individual change and forced onto the disk before the registry is touched, so even a clean interrupted by a power cut can be undone.
- Damaged records are shown, not hidden. If a backup record cannot be read (for example after a power loss from an older version), the Undo Center says so and offers one-click removal.
- Honest scanning. An entry is only reported when it can be proven stale: a fully qualified path on a present, local drive that is missing in both the 64-bit and 32-bit file system views. Network paths, unplugged drives, bare program names and script-host arguments are never flagged.
- Risk tiers. Safe (selected by default), Review (check first), Expert (COM classes; Advanced mode only and off by default).
- Windows Installer products are never touched by the leftover-program check.
- System Restore point attempted before each clean and once per session for tweaks. Windows allows one per 24 hours, and the app tells you when it was skipped.
- Right user's settings. If you approve UAC with a different administrator account, Hivewright still edits the signed-in user's settings, not the administrator's.
- No telemetry. Nothing is sent anywhere.


ADVANCED MODE (SETTINGS)
------------------------

Requires administrator rights. When turned on:

- Protected keys (owned by TrustedInstaller or SYSTEM) can be read and edited using Windows backup/restore privileges. Ownership and permissions are not changed, so there is nothing to clean up afterwards. Each protected key asks for confirmation once per editor session.
- Offline hive files (SYSTEM, SOFTWARE, SAM, NTUSER.DAT and others from another drive or a Windows install that will not start) can be loaded under HKLM\HW_<name>, edited, and unloaded. Loaded hives are always unloaded when Hivewright closes.
- COM / ActiveX scan category becomes available.

Edits under areas that control startup (for example HKLM\SYSTEM\CurrentControlSet\Services, Winlogon, BCD00000000) always ask for an extra confirmation.


SCAN CATEGORIES
---------------

  Category  |  Risk  |  Checks
  Startup entries  |  Safe  |  Run / RunOnce programs that no longer exist, and orphaned startup on/off flags
  App Paths  |  Safe  |  Win+R launch shortcuts pointing to missing files
  Shared DLL records  |  Safe  |  Reference counts for shared files already removed
  Program name cache  |  Safe  |  Cached program names for apps no longer present (one item per program)
  Font registrations  |  Safe  |  Fonts whose font file was deleted
  Installer folder records  |  Review  |  Folders Windows Installer remembers that no longer exist
  Leftover program entries  |  Review  |  Programs list entries whose uninstaller and folder are both gone
  Broken file types  |  Review  |  Extensions linked to a program type that is not registered
  COM / ActiveX classes  |  Expert  |  Component registrations whose program file is missing


Health score
------------

The score is 100 minus diminishing-returns deductions. The first leftovers in each tier count most and each tier has a ceiling, because hundreds of stale entries do not meaningfully slow a PC. Many startup programs and a pending restart weigh more, because they do affect day-to-day use. Grades: A 90+, B 80+, C 70+, D 60+, F below 60.


TWEAKS
------

Switches (30): show file extensions, show hidden files, show protected system files, open Explorer to This PC, hide recent/frequent items, full path in title bar, left-aligned taskbar (Win 11), "End task" on taskbar (Win 11 23H2+), seconds in the clock, hide Task View button, no web results in Start search, no Start suggestions, Copilot sidebar off, Widgets / News and interests off, classic right-click menu (Win 11), "Take ownership" menu, "Open PowerShell here (Admin)" menu, advertising ID off, diagnostic data limited to Required, no lock screen tips, no tailored experiences, activity history off, Fast Startup off, long paths on, detailed startup/shutdown messages, Num Lock on at startup, no Sticky Keys pop-up, no background game recording, no automatic restart while signed in, no startup app delay.

Custom values (10): menu open delay, mouse hover time, service shutdown timeout, app shutdown and hang timeouts, registered owner and organization, PC support information, background CPU reserve for media, network throttling index, taskbar preview delay, wallpaper image quality.

Each card shows whether it needs an Explorer restart, sign out or restart, and Show registry keys reveals exactly what it writes. Tweaks that need a restart say so before they are applied. Hivewright never restarts the PC on its own; the banner offers Restart Explorer, Sign out or Restart now (with a confirmation).

Tweaks live in Tweaks/tweaks.json. Adding or correcting one is a data change, not a code change. Each entry declares on/off (or apply/reset) operations, a restart requirement and optional minBuild / skipBuilds gating.


REGISTRY EDITOR SHORTCUTS
-------------------------

  Keys  |  Action
  Ctrl+E  |  Open the editor (from the main window)
  Ctrl+L  |  Go to the path bar (paste HKLM\..., Computer\HKEY_... or HKCU:\...)
  Ctrl+F  |  Search
  F5  |  Refresh
  Alt+Up  |  Up one level
  Enter / F2 / Delete  |  Edit / rename / delete the selected value

Search covers key names, value names and data, with match case, whole word and regular expressions. Scope: this key and below, the whole hive, or all hives. Results stream in, can be stopped, and stop at 5,000 matches.


RUNNING
-------

1. Copy Hivewright.exe anywhere (a folder you can write to, or a USB stick).
2. Double-click it. Windows asks once for administrator approval.
3. If you choose No, Hivewright runs in limited mode: per-user scans and tweaks work, and machine-wide changes are disabled. Restart as administrator in the sidebar elevates later.

Light and dark appearance follow your Windows setting automatically.


BUILDING FROM SOURCE
--------------------

Requires the .NET 10 SDK on Windows (only to build; running the EXE needs nothing installed).

cd Hivewright
dotnet build -c Debug
dotnet publish -c Release -o publish      # single self-contained Hivewright.exe


Built-in diagnostics
--------------------


ENGINE SELF-TEST AGAINST THE LIVE REGISTRY (USES ONLY A THROWAWAY TEST KEY; CLEANS UP AFTER ITSELF).
====================================================================================================

RUN ELEVATED TO INCLUDE THE PROTECTED-KEY AND OFFLINE-HIVE TESTS.
=================================================================
Hivewright.exe --selftest C:\Temp\selftest.txt


RENDER EVERY PAGE TO PNG IN LIGHT AND DARK MODE (READ-ONLY).
============================================================
Hivewright.exe --render C:\Temp\hw-render


START WITHOUT ASKING FOR ADMINISTRATOR RIGHTS.
==============================================
Hivewright.exe --no-elevate


PROJECT LAYOUT
--------------

  Folder  |  Contents
  Core/  |  Registry gateway (views, user-hive routing, privileged access), raw value IO, ChangeSet/undo journal, restore points, offline hives, settings, self-test
  Scan/  |  Path resolver, scan categories, scan engine and scoring
  Tweaks/  |  tweaks.json catalog and the tweak engine
  Editor/  |  Lazy tree nodes, search engine, value editor dialog, keyboard commands
  ViewModels/  |  Page view models (no external MVVM library)
  Views/  |  Pages, Registry Editor window, themed dialogs, score ring, render diagnostics
  Themes/  |  Light and Dark palettes (all text pairs 7:1 or higher, WCAG AAA) and control styles


DATA FOLDER
-----------

HivewrightData/
  settings.json          your settings, bookmarks and ignore list
  Logs/yyyy-MM-dd.log    troubleshooting log
  Backups/<session>/     manifest.json (authoritative backup) + .reg exports of deleted keys


VERSION HISTORY
---------------

  Version  |  Changes
  1.0.1  |  Moved to .NET 10 (.NET 8 support ended Nov 10, 2026). Backups and settings are written through to disk before any change. Undo Center reports unreadable backups. Fixed: deleting a protected (locked) key now works in Advanced mode. When Windows itself refuses to load a hive file, Hivewright now says so plainly.
  1.0.0  |  First release.


KNOWN LIMITS
------------

- Undo restores values, keys and data exactly. It does not restore custom permissions of a deleted key (the key comes back with normal inherited permissions).
- In the 32-bit view, protected-key edits map HKLM\SOFTWARE and common HKCR class paths to WOW6432Node by hand, because Windows ignores the view flag for backup/restore access.
- Windows may skip restore points (once per 24 hours, or when System Protection is off). Hivewright's own backups protect every change either way.
- The single-file EXE is not code-signed, so SmartScreen may warn on first run.
- Some PCs refuse to load hive files at all (Windows' own reg load fails the same way). Hivewright detects this and explains it; it cannot work around a Windows restriction.

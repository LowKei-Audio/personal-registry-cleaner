using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Hivewright.Core;
using Hivewright.Themes;

namespace Hivewright;

/// <summary>
/// Startup modes:
///   (none)                     normal app; relaunches itself elevated (one UAC prompt)
///   --no-elevate               run without administrator rights (limited mode)
///   --selftest &lt;report.txt&gt;    engine self-test, writes a report and exits
///   --render &lt;folder&gt;          renders every page to PNG in light and dark, then exits
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Unhandled (domain)", ev.ExceptionObject as Exception);

        if (Arg(args, "--selftest") is { } report)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code;
            try { code = SelfTest.Run(report); }
            catch (Exception ex) { File.WriteAllText(report, ex.ToString()); code = 2; }
            Shutdown(code);
            return;
        }

        if (Arg(args, "--render") is { } folder)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Views.RenderDiagnostics.Run(folder, args.Contains("--admin-preview"));
            return;
        }

        if (!UserContext.IsAdmin && !args.Contains("--no-elevate") && !args.Contains("--elevated") && TryRelaunchElevated(args))
        {
            Shutdown();
            return;
        }

        ThemeManager.Initialize();
        UndoService.Prune(AppSettings.Current.BackupRetention);
        Log.Info($"Hivewright started; {WinVersion.Display}; admin={UserContext.IsAdmin}");
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        OfflineHiveService.UnloadAll(); // never leave a hive file mounted (it would stay locked)
        AppSettings.Current.Save();
        base.OnExit(e);
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Asks for elevation once. If the user declines, the app continues in limited mode.</summary>
    private static bool TryRelaunchElevated(string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = "runas",
                Arguments = string.Join(' ', args.Select(a => $"\"{a}\"").Append("--elevated")),
                WorkingDirectory = AppContext.BaseDirectory,
            };
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // user chose "No" on the UAC prompt
        {
            Log.Info("Elevation declined; running in limited mode");
            return false;
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        Views.Dialogs.Error($"Something went wrong: {e.Exception.Message}\n\nDetails were saved to the log in {AppPaths.LogsDir}.");
        e.Handled = true;
    }
}

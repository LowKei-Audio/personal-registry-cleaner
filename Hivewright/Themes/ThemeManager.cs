using System.Windows;
using System.Windows.Interop;
using Hivewright.Core;
using Microsoft.Win32;

namespace Hivewright.Themes;

/// <summary>
/// Follows the Windows "app mode" (light/dark) automatically. There is no in-app toggle:
/// the theme changes live whenever the user changes it in Windows Settings.
/// </summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; }
    private static bool _applied;

    /// <summary>Optional override used by the --render diagnostics.</summary>
    public static bool? Forced { get; set; }

    public static void Initialize()
    {
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
                Application.Current?.Dispatcher.BeginInvoke(Apply);
        };
        // Every window gets a matching (dark or light) title bar as soon as it has a handle.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => StyleTitleBar((Window)s)));
    }

    /// <summary>Reads the signed-in user's AppsUseLightTheme (their hive, even when elevated as another admin).</summary>
    public static bool SystemPrefersDark()
    {
        var raw = RegistryService.ReadRaw(new RegLocation(RegRoot.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"), "AppsUseLightTheme");
        return raw is { IsNumber: true } && raw.AsNumber() == 0;
    }

    public static void Apply()
    {
        var dark = Forced ?? SystemPrefersDark();
        var app = Application.Current;
        if (app is null) return;
        if (_applied && IsDark == dark) return;
        _applied = true;
        IsDark = dark;
        app.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/{(dark ? "Dark" : "Light")}.xaml") };
        foreach (Window w in app.Windows) StyleTitleBar(w);
    }

    private static void StyleTitleBar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        int on = IsDark ? 1 : 0;
        // Attribute 20 on Windows 10 20H1+ and Windows 11; 19 on earlier Windows 10 builds.
        if (Native.DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
            Native.DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
    }
}

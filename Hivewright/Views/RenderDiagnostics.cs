using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hivewright.Core;
using Hivewright.Editor;
using Hivewright.Scan;
using Hivewright.Themes;
using Hivewright.ViewModels;

namespace Hivewright.Views;

/// <summary>
/// "Hivewright.exe --render &lt;folder&gt;": renders every page (light and dark) to PNG off-screen,
/// for visual review without clicking through the app. Read-only: runs a real scan but changes nothing.
/// </summary>
public static class RenderDiagnostics
{
    public static void Run(string folder, bool _)
    {
        Directory.CreateDirectory(folder);
        var log = new List<string>();
        HealthReport? report = null;
        try { report = ScanEngine.Run(AppSettings.Current, null, CancellationToken.None); }
        catch (Exception ex) { log.Add("scan failed: " + ex.Message); }

        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "dark" : "light";
            ThemeManager.Forced = dark;
            ThemeManager.Apply();
            try
            {
                var main = new MainWindow { Left = -30000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
                Application.Current.MainWindow = main;
                main.Show();
                var vm = (MainViewModel)main.DataContext;
                Shoot(main, $"01-scan-intro-{theme}", folder);

                if (report is not null)
                {
                    vm.Report = report;
                    vm.ScanVm.ShowPrompt = report.SafeCount > 0;
                    vm.ScanVm.RaiseReport();
                    Shoot(main, $"02-scan-synopsis-{theme}", folder);
                }
                vm.Navigate(Page.Clean); Shoot(main, $"03-clean-{theme}", folder);
                vm.Navigate(Page.Tweaks); Shoot(main, $"04-tweaks-{theme}", folder);
                vm.TweaksVm.Show = "Custom"; Shoot(main, $"05-tweaks-custom-{theme}", folder);
                vm.TweaksVm.Show = "All";
                vm.FlagRestart(Tweaks.RestartNeed.Restart);
                vm.Navigate(Page.Undo); Shoot(main, $"06-undo-{theme}", folder);
                vm.PendingRestart = Tweaks.RestartNeed.None;
                vm.Navigate(Page.Settings); Shoot(main, $"07-settings-{theme}", folder);

                var ed = new EditorWindow { Width = 1180, Height = 760, Left = -30000, ShowActivated = false };
                ed.Show();
                Pump();
                ed.NavigateTo(new RegLocation(RegRoot.HKLM, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"));
                Shoot(ed, $"08-editor-{theme}", folder);
                ed.Close();

                var dlg = new ValueEditorDialog("MenuShowDelay", RawValue.FromDword(400), isNew: false) { Left = -30000, ShowActivated = false };
                dlg.Show(); Shoot(dlg, $"09-value-editor-{theme}", folder); dlg.Close();

                main.Close();
            }
            catch (Exception ex) { log.Add($"{theme}: {ex}"); }
        }
        File.WriteAllLines(Path.Combine(folder, "render-log.txt"), log.Count == 0 ? new[] { "ok" } : log);
        Application.Current.Shutdown(log.Count == 0 ? 0 : 1);
    }

    private static void Pump()
    {
        for (int i = 0; i < 6; i++)
            Application.Current.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
    }

    private static void Shoot(Window w, string name, string folder)
    {
        Pump();
        w.UpdateLayout();
        Pump();
        if (w.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(root);
        var m = root.Margin;
        double fullW = root.ActualWidth + m.Left + m.Right, fullH = root.ActualHeight + m.Top + m.Bottom;
        int width = (int)Math.Ceiling(fullW * dpi.DpiScaleX), height = (int)Math.Ceiling(fullH * dpi.DpiScaleY);
        if (width == 0 || height == 0) return;
        var rtb = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        // Window background first, then the content through a VisualBrush placed at its margin offset.
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, fullW, fullH));
            // Absolute 1:1 viewbox over the full client area. The brush already includes the
            // element's margin offset, so it is drawn at the origin (no second offset, no rescaling).
            var full = new Rect(0, 0, fullW, fullH);
            var brush = new VisualBrush(root)
            {
                Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute, Viewbox = full,
            };
            dc.DrawRectangle(brush, null, full);
        }
        rtb.Render(v);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(folder, name + ".png"));
        enc.Save(fs);
    }
}

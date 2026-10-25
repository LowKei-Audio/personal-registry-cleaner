using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Hivewright.Views;

/// <summary>Themed dialogs (system MessageBox ignores dark mode and the app's high-visibility palette).</summary>
public static class Dialogs
{
    public static bool Confirm(string title, string message, string primary, bool danger = false, string cancel = "Cancel") =>
        Show(title, message, primary, cancel, danger) == true;

    public static void Info(string title, string message) => Show(title, message, "OK", null, false);

    public static void Error(string message) => Show("Something needs attention", message, "OK", null, false);

    /// <summary>Single-line text prompt. Returns null if cancelled.</summary>
    public static string? Prompt(string title, string label, string initial = "", Func<string, string?>? validate = null)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 0), MinWidth = 380 };
        var err = new TextBlock { Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Expert"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(box);
        panel.Children.Add(err);
        string? result = null;
        var ok = Show(title, null, "OK", "Cancel", false, panel, () =>
        {
            var e = validate?.Invoke(box.Text);
            err.Text = e ?? "";
            if (e is not null) return false;
            result = box.Text;
            return true;
        }, box);
        return ok == true ? result : null;
    }

    private static bool? Show(string title, string? message, string primary, string? cancel, bool danger,
        UIElement? extra = null, Func<bool>? onPrimary = null, IInputElement? focus = null)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
        var w = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is { IsLoaded: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = owner is null, MaxWidth = 620,
            Style = (Style)Application.Current!.FindResource("AppWindow"),
        };
        if (owner is { IsLoaded: true }) w.Owner = owner;

        var root = new StackPanel { Margin = new Thickness(28, 24, 28, 22) };
        root.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.FindResource("H2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        if (message is not null)
            root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 21, MaxWidth = 540 });
        if (extra is not null) root.Children.Add(extra);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var primaryBtn = new Button
        {
            Content = primary, IsDefault = true, MinWidth = 110,
            Style = (Style)Application.Current.FindResource(danger ? "DangerButton" : "PrimaryButton"),
        };
        primaryBtn.Click += (_, _) => { if (onPrimary is null || onPrimary()) w.DialogResult = true; };
        if (cancel is not null)
        {
            var c = new Button { Content = cancel, IsCancel = true, MinWidth = 100, Margin = new Thickness(0, 0, 10, 0) };
            buttons.Children.Add(c);
        }
        buttons.Children.Add(primaryBtn);
        root.Children.Add(buttons);
        w.Content = root;
        w.Loaded += (_, _) => (focus ?? (cancel is not null && danger ? buttons.Children[0] : primaryBtn) as IInputElement)?.Focus();
        if (cancel is null) w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.DialogResult = true; };
        return w.ShowDialog();
    }
}

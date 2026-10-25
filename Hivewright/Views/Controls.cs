using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Hivewright.Scan;

namespace Hivewright.Views;

/// <summary>Health score ring: grey track, colored arc, big number and letter grade.</summary>
public sealed class ScoreRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(int), typeof(ScoreRing),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty GradeProperty = DependencyProperty.Register(nameof(Grade), typeof(string), typeof(ScoreRing),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string Grade { get => (string)GetValue(GradeProperty); set => SetValue(GradeProperty, value); }

    public ScoreRing()
    {
        // Re-render when the theme palette is swapped.
        SetResourceReference(TrackProperty, "SurfaceAlt");
        SetResourceReference(TextBrushProperty, "Text");
        SetResourceReference(SubBrushProperty, "TextSecondary");
        SetResourceReference(GoodProperty, "Safe");
        SetResourceReference(FairProperty, "Review");
        SetResourceReference(PoorProperty, "Expert");
        AutomationProperties_SetName();
    }

    private void AutomationProperties_SetName() =>
        System.Windows.Automation.AutomationProperties.SetName(this, "Registry health score");

    private static DependencyProperty BrushDp(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(ScoreRing),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty TrackProperty = BrushDp("Track");
    private static readonly DependencyProperty TextBrushProperty = BrushDp("TextBrush");
    private static readonly DependencyProperty SubBrushProperty = BrushDp("SubBrush");
    private static readonly DependencyProperty GoodProperty = BrushDp("Good");
    private static readonly DependencyProperty FairProperty = BrushDp("Fair");
    private static readonly DependencyProperty PoorProperty = BrushDp("Poor");

    protected override Size MeasureOverride(Size available) => new(180, 180);

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight), stroke = 14, r = (size - stroke) / 2;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen((Brush)GetValue(TrackProperty), stroke), c, r, r);

        var arcBrush = (Brush)GetValue(Value >= 80 ? GoodProperty : Value >= 60 ? FairProperty : PoorProperty);
        var v = Math.Clamp(Value, 0, 100) / 100.0;
        if (v >= 0.999) dc.DrawEllipse(null, new Pen(arcBrush, stroke), c, r, r);
        else if (v > 0)
        {
            double a = v * 2 * Math.PI;
            var start = new Point(c.X, c.Y - r);
            var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(r, r), 0, v > 0.5, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, new Pen(arcBrush, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var num = new FormattedText(Value.ToString(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 48, (Brush)GetValue(TextBrushProperty), dpi);
        dc.DrawText(num, new Point(c.X - num.Width / 2, c.Y - num.Height / 2 - 10));
        var sub = new FormattedText($"Grade {Grade}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 15, (Brush)GetValue(SubBrushProperty), dpi);
        dc.DrawText(sub, new Point(c.X - sub.Width / 2, c.Y + num.Height / 2 - 12));
    }
}

/// <summary>Risk → foreground or background brush ("bg" parameter).</summary>
public sealed class RiskBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var key = value is Risk r ? r.ToString() : value?.ToString() ?? "Safe";
        if (key is not ("Safe" or "Review" or "Expert")) key = "Safe";
        return Application.Current.FindResource(p as string == "bg" ? key + "Bg" : key);
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>True → Visible (or Collapsed with "invert").</summary>
public sealed class BoolVisConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        bool b = value switch { bool x => x, int i => i != 0, string s => s.Length > 0, null => false, _ => true };
        if (p as string == "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Visible when the value's text equals the parameter (enum → visibility).</summary>
public sealed class EnumVis : IValueConverter
{
    public static readonly EnumVis Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        Equals(value?.ToString(), p?.ToString()) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>App-wide commands usable from any window or page.</summary>
public static class AppCommands
{
    public static readonly ViewModels.RelayCommand OpenEditor = new(() => EditorWindow.OpenAt(null, null));
}

/// <summary>Compares a value to the parameter (for segmented RadioButtons bound to a string).</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Equals(value?.ToString(), p?.ToString());
    public object ConvertBack(object value, Type t, object p, CultureInfo c) =>
        value is not true ? Binding.DoNothing : t.IsEnum ? Enum.Parse(t, p.ToString()!) : p;
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Hivewright.Core;

namespace Hivewright.Editor;

/// <summary>
/// Create/edit a registry value of any type. Strings, multi-strings, DWORD/QWORD
/// (hex or decimal) and binary (hex) get dedicated editors; uncommon types are edited
/// as hex while keeping their original type code.
/// </summary>
public sealed class ValueEditorDialog : Window
{
    private static readonly (string Label, int Type)[] Types =
    {
        ("String (REG_SZ)", RawValue.SZ), ("Expandable string (REG_EXPAND_SZ)", RawValue.EXPAND_SZ),
        ("Multi-string (REG_MULTI_SZ)", RawValue.MULTI_SZ), ("32-bit number (REG_DWORD)", RawValue.DWORD),
        ("64-bit number (REG_QWORD)", RawValue.QWORD), ("Binary (REG_BINARY)", RawValue.BINARY),
    };

    private readonly TextBox _name = new() { MinWidth = 460 };
    private readonly ComboBox _type = new() { MinWidth = 460 };
    private readonly TextBox _data = new() { MinWidth = 460, FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("MonoFont") };
    private readonly RadioButton _hex = new() { Content = "Hexadecimal", Style = (Style)Application.Current.FindResource("Segment"), GroupName = "base" };
    private readonly RadioButton _dec = new() { Content = "Decimal", Style = (Style)Application.Current.FindResource("Segment"), GroupName = "base", IsChecked = true };
    private readonly StackPanel _basePanel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontWeight = FontWeights.SemiBold };
    private readonly int? _fixedType;
    private int _lastType;

    public string ResultName { get; private set; } = "";
    public RawValue? Result { get; private set; }

    public ValueEditorDialog(string? name, RawValue? existing, bool isNew)
    {
        Style = (Style)Application.Current.FindResource("AppWindow");
        Title = isNew ? "New value" : "Edit value";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _hint.SetResourceReference(ForegroundProperty, "TextSecondary");
        _error.SetResourceReference(ForegroundProperty, "Expert");

        // Uncommon types (REG_NONE, REG_RESOURCE_LIST …) keep their exact type and are edited as hex.
        if (existing is not null && Types.All(t => t.Type != existing.Type)) _fixedType = existing.Type;

        foreach (var t in Types) _type.Items.Add(new ComboBoxItem { Content = t.Label, Tag = t.Type });
        if (_fixedType is int ft) { _type.Items.Add(new ComboBoxItem { Content = RawValue.TypeNameOf(ft), Tag = ft }); _type.IsEnabled = false; }
        var start = existing?.Type ?? RawValue.SZ;
        _type.SelectedItem = _type.Items.Cast<ComboBoxItem>().First(i => (int)i.Tag == start);
        _lastType = start;

        _name.Text = name ?? "";
        _name.IsEnabled = isNew || name is { Length: > 0 };   // (Default) cannot be renamed
        _dec.Checked += (_, _) => ConvertBase(toHex: false);
        _hex.Checked += (_, _) => ConvertBase(toHex: true);
        _basePanel.Children.Add(_dec); _basePanel.Children.Add(_hex);
        LoadData(existing, start);
        _type.SelectionChanged += (_, _) => OnTypeChanged();

        var root = new StackPanel { Margin = new Thickness(28, 22, 28, 22) };
        root.Children.Add(new TextBlock { Text = Title, Style = (Style)Application.Current.FindResource("H2"), Margin = new Thickness(0, 0, 0, 14) });
        root.Children.Add(Label("Name")); root.Children.Add(_name);
        if (name is "") root.Children.Add(new TextBlock { Text = "This is the key's (Default) value.", Margin = new Thickness(0, 4, 0, 0) });
        root.Children.Add(Label("Type")); root.Children.Add(_type);
        root.Children.Add(Label("Data")); root.Children.Add(_data); root.Children.Add(_basePanel);
        root.Children.Add(_hint); root.Children.Add(_error);

        var ok = new Button { Content = "Save", IsDefault = true, MinWidth = 100, Style = (Style)Application.Current.FindResource("PrimaryButton") };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 100, Margin = new Thickness(0, 0, 10, 0) };
        ok.Click += (_, _) => Save();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) => { (isNew ? _name : _data).Focus(); _data.SelectAll(); };
        UpdateLayoutForType();
    }

    private static TextBlock Label(string s) => new() { Text = s, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) };

    private int SelectedType => (int)((ComboBoxItem)_type.SelectedItem).Tag;

    private void LoadData(RawValue? v, int type)
    {
        if (v is null) { _data.Text = type is RawValue.DWORD or RawValue.QWORD ? "0" : ""; return; }
        _data.Text = type switch
        {
            RawValue.SZ or RawValue.EXPAND_SZ => v.AsString(),
            RawValue.MULTI_SZ => string.Join(Environment.NewLine, v.AsMulti()),
            RawValue.DWORD or RawValue.QWORD => v.AsNumber().ToString(CultureInfo.InvariantCulture),
            _ => RawValue.ToHex(v.Data),
        };
    }

    /// <summary>Carries the current text across a type change where it makes sense.</summary>
    private void OnTypeChanged()
    {
        var from = _lastType; var to = SelectedType; _lastType = to;
        bool fromText = from is RawValue.SZ or RawValue.EXPAND_SZ or RawValue.MULTI_SZ;
        bool toText = to is RawValue.SZ or RawValue.EXPAND_SZ or RawValue.MULTI_SZ;
        bool toNum = to is RawValue.DWORD or RawValue.QWORD;
        if (!(fromText && toText)) _data.Text = toNum ? "0" : "";
        _dec.IsChecked = true;
        _error.Text = "";
        UpdateLayoutForType();
    }

    private void UpdateLayoutForType()
    {
        var t = SelectedType;
        bool multi = t == RawValue.MULTI_SZ || (t != RawValue.SZ && t != RawValue.EXPAND_SZ && t != RawValue.DWORD && t != RawValue.QWORD);
        _data.AcceptsReturn = multi;
        _data.TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _data.MinHeight = multi ? 150 : 36;
        _data.MaxHeight = 320;
        _data.VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        _data.VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center;
        _basePanel.Visibility = t is RawValue.DWORD or RawValue.QWORD ? Visibility.Visible : Visibility.Collapsed;
        _hint.Text = t switch
        {
            RawValue.MULTI_SZ => "One entry per line.",
            RawValue.EXPAND_SZ => "Environment variables such as %SystemRoot% are kept as typed and expanded by Windows when read.",
            RawValue.DWORD => "Whole number from 0 to 4294967295 (0xFFFFFFFF).",
            RawValue.QWORD => "Whole number from 0 to 18446744073709551615.",
            RawValue.SZ => "",
            _ => "Hex bytes, for example: 01 a0 ff. Spaces, commas and line breaks are ignored.",
        };
    }

    private void ConvertBase(bool toHex)
    {
        if (!RawValue.TryParseNumber(_data.Text, !toHex, out var n)) return;
        _data.Text = toHex ? n.ToString("x", CultureInfo.InvariantCulture) : n.ToString(CultureInfo.InvariantCulture);
    }

    private void Save()
    {
        _error.Text = "";
        var name = _name.Text;
        var t = SelectedType;
        try
        {
            Result = t switch
            {
                RawValue.SZ or RawValue.EXPAND_SZ => RawValue.FromString(_data.Text, t),
                RawValue.MULTI_SZ => RawValue.FromMulti(_data.Text.Replace("\r", "").Split('\n')),
                RawValue.DWORD => RawValue.TryParseNumber(_data.Text, _hex.IsChecked == true, out var d) && d <= uint.MaxValue
                    ? RawValue.FromDword((uint)d) : throw new FormatException("Enter a whole number from 0 to 4294967295."),
                RawValue.QWORD => RawValue.TryParseNumber(_data.Text, _hex.IsChecked == true, out var q)
                    ? RawValue.FromQword(q) : throw new FormatException("Enter a whole number from 0 to 18446744073709551615."),
                _ => RawValue.TryParseHex(_data.Text, out var bytes) ? new RawValue(t, bytes)
                    : throw new FormatException("Binary data must be pairs of hex digits (0-9, a-f)."),
            };
        }
        catch (FormatException ex) { _error.Text = ex.Message; return; }

        ResultName = name;
        DialogResult = true;
    }
}

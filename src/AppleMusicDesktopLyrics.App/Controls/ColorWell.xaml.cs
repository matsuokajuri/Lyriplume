using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;

namespace AppleMusicDesktopLyrics.App.Controls;

/// <summary>Chooses a color: a few good ones to click, and a picker for any other.</summary>
public sealed partial class ColorWell : UserControl
{
    private static readonly string[] Presets =
    [
        "#FFF8FAFC", "#FFFF6F8E", "#FFFF453A", "#FFFF9F0A", "#FFFFD60A", "#FF30D158", "#FF3B82F6", "#FFBF5AF2"
    ];

    private static readonly Brush Spectrum = CreateSpectrum();

    private string _value = Presets[0];
    private (double Hue, double Saturation, double Brightness) _hsb;
    private bool _isUpdating;

    public ColorWell()
    {
        InitializeComponent();
        for (var index = 0; index < Presets.Length; index++)
        {
            var preset = Presets[index];
            var swatch = new RadioButton
            {
                Background = new SolidColorBrush(Parse(preset)),
                Style = (Style)Resources["Swatch"],
                Tag = preset
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, "#" + preset[3..]);
            swatch.Click += (_, _) => Choose(preset);
            Swatches.Children.Insert(index, swatch);
        }

        Show();
    }

    /// <summary>The user chose another color.</summary>
    public event EventHandler? ValueChanged;

    /// <summary>The color, as #AARRGGBB.</summary>
    public string Value
    {
        get => _value;
        set
        {
            if (value != _value)
            {
                _value = value;
                Show();
            }
        }
    }

    internal bool IsPickerOpen => Picker.IsOpen;

    /// <summary>As if the user had picked it.</summary>
    internal void Choose(string value)
    {
        if (value == _value)
        {
            return;
        }

        Value = value;
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Show()
    {
        var color = Parse(_value);
        var preset = Presets.Contains(_value, StringComparer.OrdinalIgnoreCase);
        foreach (var swatch in Swatches.Children.OfType<RadioButton>())
        {
            swatch.IsChecked = swatch == CustomSwatch
                ? !preset
                : string.Equals((string)swatch.Tag, _value, StringComparison.OrdinalIgnoreCase);
        }

        CustomSwatch.Background = preset ? Spectrum : new SolidColorBrush(color);

        // Gray has no hue and black no saturation; keep what the picker shows.
        var (hue, saturation, brightness) = ToHsb(color);
        if (ToColor(_hsb, 255) is var shown && (shown.R, shown.G, shown.B) != (color.R, color.G, color.B))
        {
            _hsb = (saturation == 0 ? _hsb.Hue : hue, saturation, brightness);
        }

        _isUpdating = true;
        HueSlider.Value = _hsb.Hue;
        OpacitySlider.Value = color.A / 255.0;
        _isUpdating = false;
        CodeBox.Text = color.A == 255 ? "#" + _value[3..] : _value;
        Sample.Background = new SolidColorBrush(color);
        FieldHue.Background = new SolidColorBrush(ToColor((_hsb.Hue, 1, 1), 255));
        OpacitySlider.Background = new LinearGradientBrush(
            Color.FromArgb(0, color.R, color.G, color.B), Color.FromRgb(color.R, color.G, color.B), 0);
        PlaceKnob();
    }

    private void PlaceKnob()
    {
        Canvas.SetLeft(FieldKnob, _hsb.Saturation * 228 - 8);
        Canvas.SetTop(FieldKnob, (1 - _hsb.Brightness) * Field.Height - 8);
    }

    private void CustomSwatch_OnClick(object sender, RoutedEventArgs e)
    {
        Show();
        Picker.IsOpen = true;
    }

    private void Field_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Field.CaptureMouse();
        Pick(e.GetPosition(Field));
    }

    private void Field_OnMouseMove(object sender, MouseEventArgs e)
    {
        if (Field.IsMouseCaptured)
        {
            Pick(e.GetPosition(Field));
        }
    }

    private void Field_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => Field.ReleaseMouseCapture();

    private void Pick(Point point)
    {
        _hsb = (
            _hsb.Hue,
            Math.Clamp(point.X / Field.ActualWidth, 0, 1),
            1 - Math.Clamp(point.Y / Field.ActualHeight, 0, 1));
        ChangeFromPicker();
    }

    private void Slider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdating)
        {
            return;
        }

        _hsb.Hue = HueSlider.Value;
        ChangeFromPicker();
    }

    private void ChangeFromPicker()
    {
        Choose(ToText(ToColor(_hsb, (byte)Math.Round(OpacitySlider.Value * 255))));
        // Also when the color is the same, such as another hue of black.
        FieldHue.Background = new SolidColorBrush(ToColor((_hsb.Hue, 1, 1), 255));
        PlaceKnob();
    }

    private void CodeBox_OnLostFocus(object sender, RoutedEventArgs e) => ReadCode();

    private void CodeBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ReadCode();
            CodeBox.SelectAll();
        }
    }

    private void ReadCode()
    {
        var code = "#" + CodeBox.Text.Trim().TrimStart('#');
        if (code.Length is 7 or 9 && code.Skip(1).All(char.IsAsciiHexDigit))
        {
            Choose(ToText(Parse(code)));
        }

        Show();
    }

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);

    private static string ToText(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private static (double Hue, double Saturation, double Brightness) ToHsb(Color color)
    {
        double red = color.R, green = color.G, blue = color.B;
        var largest = Math.Max(red, Math.Max(green, blue));
        var range = largest - Math.Min(red, Math.Min(green, blue));
        var hue = range == 0 ? 0
            : largest == red ? (green - blue) / range
            : largest == green ? 2 + (blue - red) / range
            : 4 + (red - green) / range;
        return ((hue * 60 + 360) % 360, largest == 0 ? 0 : range / largest, largest / 255);
    }

    private static Color ToColor((double Hue, double Saturation, double Brightness) hsb, byte alpha)
    {
        byte Channel(int offset)
        {
            var place = (offset + hsb.Hue / 60) % 6;
            return (byte)Math.Round(255 * hsb.Brightness
                * (1 - hsb.Saturation * Math.Clamp(Math.Min(place, 4 - place), 0, 1)));
        }

        return Color.FromArgb(alpha, Channel(5), Channel(3), Channel(1));
    }

    // All hues around a circle; WPF has no gradient of that kind.
    private static Brush CreateSpectrum()
    {
        const int parts = 48;
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            for (var part = 0; part < parts; part++)
            {
                Point At(double index) => new(
                    10 + 10 * Math.Sin(index / parts * 2 * Math.PI),
                    10 - 10 * Math.Cos(index / parts * 2 * Math.PI));
                var wedge = new PathFigure(new Point(10, 10), [
                    new LineSegment(At(part), false), new LineSegment(At(part + 1.2), false)], closed: true);
                context.DrawGeometry(
                    new SolidColorBrush(ToColor((part * 360.0 / parts, 0.85, 1), 255)), null, new PathGeometry([wedge]));
            }
        }

        var brush = new DrawingBrush(drawing);
        brush.Freeze();
        return brush;
    }
}

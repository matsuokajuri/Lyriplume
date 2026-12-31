using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Lyriplume.App;

/// <summary>
/// The light on one word while it is sung. Like light seen through a lens it is
/// brightest and almost white on the letters, close around them still pale, and wide
/// and faint farther out, where it takes the color of the text. It lies over the text:
/// light brightens the outline and the shadow of the letters too.
/// </summary>
internal sealed class WordGlow
{
    // Sizes are relative to the font size.
    private const double NearRadius = 0.28;
    private const double FarRadius = 1.15;
    // The far light comes from slightly thicker letters; thin ones would blur to nothing.
    private const double FarThickness = 0.14;
    // The letters keep their color, so that they still differ from those not sung yet.
    private const double CoreOpacity = 0.08;
    private const double NearOpacity = 0.22;
    private const double FarOpacity = 0.26;

    private readonly ContainerVisual _visual = new() { Opacity = 0 };
    private readonly Geometry _letters;
    private readonly Rect _bounds;
    private readonly Color _color;
    private readonly double _fontSize;
    private readonly LinearGradientBrush _edge = new(
        Color.FromArgb(255, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), new Point(), new Point())
    {
        MappingMode = BrushMappingMode.Absolute
    };

    public WordGlow(Geometry letters, Color color, double fontSize)
    {
        _letters = letters;
        _bounds = letters.Bounds;
        _color = color;
        _fontSize = fontSize;
    }

    public Visual Visual => _visual;

    /// <summary>How bright the light is, from 0 to 1.</summary>
    public double Level { get; private set; }

    /// <param name="level">From 0 to 1.</param>
    /// <param name="edge">Where the sung part of the line ends; the rest of the word
    /// is not lit yet.</param>
    /// <param name="feather">Half the width of the soft edge there.</param>
    public void Show(double level, double edge, double feather)
    {
        if (level < 0.004 || _bounds.IsEmpty)
        {
            Level = 0;
            if (_visual.Children.Count > 0)
            {
                _visual.Children.Clear();
                _visual.Opacity = 0;
            }

            return;
        }

        if (_visual.Children.Count == 0)
        {
            _visual.Children.Add(Blurred(FarRadius, Mix(0.35), FarOpacity, FarThickness));
            _visual.Children.Add(Blurred(NearRadius, Mix(0.6), NearOpacity, 0));
            // The outlines of letters are costly to draw anew. Twice as many pixels as shown
            // keep them sharp.
            var core = Letters(Mix(0.9), CoreOpacity, 0);
            core.CacheMode = new BitmapCache(2);
            _visual.Children.Add(core);
        }

        if (Math.Abs(level - _visual.Opacity) >= 0.004)
        {
            _visual.Opacity = level;
        }

        Level = level;
        // The light spreads farther than the letters. It has reached all around them when
        // the word is sung, and nothing of it is there before.
        var sung = Math.Clamp((edge - _bounds.Left) / Math.Max(1, _bounds.Width), 0, 1);
        if (sung >= 1)
        {
            _visual.OpacityMask = null;
            return;
        }

        edge += Math.Pow(sung, 3) * (FarRadius * _fontSize + feather) - Math.Pow(1 - sung, 3) * feather;

        if (_visual.OpacityMask is null || Math.Abs(_edge.EndPoint.X - edge - feather) >= 0.3)
        {
            _edge.StartPoint = new Point(edge - feather, 0);
            _edge.EndPoint = new Point(edge + feather, 0);
            _visual.OpacityMask = _edge;
        }
    }

    // Blurred once and kept as a picture: while the light comes and goes only its
    // opacity and place change.
    private ContainerVisual Blurred(double radius, Color color, double opacity, double thickness)
    {
        var letters = Letters(color, 1, thickness);
        letters.Effect = new BlurEffect { Radius = radius * _fontSize, KernelType = KernelType.Gaussian };
        return new ContainerVisual { Children = { letters }, Opacity = opacity, CacheMode = new BitmapCache() };
    }

    private DrawingVisual Letters(Color color, double opacity, double thickness)
    {
        Brush brush = new SolidColorBrush(color);
        brush.Freeze();
        var visual = new DrawingVisual { Opacity = opacity };
        using var context = visual.RenderOpen();
        context.DrawGeometry(brush, thickness > 0 ? new Pen(brush, thickness * _fontSize) : null, _letters);
        return visual;
    }

    private Color Mix(double white)
    {
        return Color.FromRgb(Channel(_color.R), Channel(_color.G), Channel(_color.B));
        byte Channel(byte value) => (byte)(value + (255 - value) * white);
    }
}

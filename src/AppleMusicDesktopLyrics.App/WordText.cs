using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AppleMusicDesktopLyrics.App;

/// <summary>
/// The text of one word, which goes very slightly out of focus while it is sung: its
/// edges melt a little. The radius of WPF's blur changes in whole steps and does nothing
/// below 2, so it cannot grow from nothing. Instead a copy with a fixed blur appears
/// under the text, which itself stays as it is and keeps its brightness.
/// </summary>
internal sealed class WordText
{
    // Relative to the font size.
    private const double BlurRatio = 0.055;
    private const double SmallestRadius = 2;
    private const double MostOpaque = 0.8;

    private readonly ContainerVisual _visual = new();
    private readonly Func<DrawingVisual> _draw;
    private readonly double _radius;
    private readonly double _strength;
    private readonly double _pixelsPerDip;
    private ContainerVisual? _blurred;

    /// <param name="draw">Draws the text.</param>
    /// <param name="fontSize">Its size, for the amount of blur.</param>
    /// <param name="pixelsPerDip">The resolution it is shown at.</param>
    public WordText(Func<DrawingVisual> draw, double fontSize, double pixelsPerDip)
    {
        _draw = draw;
        _pixelsPerDip = pixelsPerDip;
        _radius = Math.Max(SmallestRadius, Math.Round(fontSize * BlurRatio));
        // On small text the smallest radius is too much, and shows less.
        _strength = MostOpaque * Math.Min(1, fontSize * BlurRatio / _radius);
        _visual.Children.Add(draw());
    }

    public Visual Visual => _visual;

    /// <summary>How far the text is out of focus, from 0 to 1.</summary>
    public double Softness { get; private set; }

    public void Soften(double amount)
    {
        if (amount < 0.01)
        {
            if (_blurred is not null)
            {
                _visual.Children.Remove(_blurred);
                _blurred = null;
                Softness = 0;
            }

            return;
        }

        if (_blurred is not null && Math.Abs(amount - Softness) < 0.01)
        {
            return;
        }

        if (_blurred is null)
        {
            var copy = _draw();
            copy.Effect = new BlurEffect { Radius = _radius, KernelType = KernelType.Gaussian };
            // Blurred once and kept as a picture.
            _blurred = new ContainerVisual
            {
                Children = { copy },
                CacheMode = new BitmapCache(_pixelsPerDip)
            };
            _visual.Children.Insert(0, _blurred);
        }

        Softness = amount;
        _blurred.Opacity = amount * _strength;
    }
}

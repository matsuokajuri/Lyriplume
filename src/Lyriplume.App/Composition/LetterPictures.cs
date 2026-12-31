using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Windows.UI.Composition;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;

namespace Lyriplume.App.Composition;

/// <summary>A picture on the graphics card.</summary>
/// <param name="Place">Of one level of it, see <see cref="LetterRaster.SofterMasks"/>.</param>
internal sealed record Picture(CompositionDrawingSurface Surface, Rect Place, double Density, int Levels) : IDisposable
{
    public static Picture Of(CompositionDevice device, Raster raster, int levels = 1) =>
        new(device.CreateSurface(raster), raster.Place, raster.Density, levels);

    public CompositionSurfaceBrush CreateBrush(Compositor compositor)
    {
        var brush = compositor.CreateSurfaceBrush(Surface);
        brush.Stretch = CompositionStretch.None;
        brush.HorizontalAlignmentRatio = 0;
        brush.VerticalAlignmentRatio = 0;
        brush.Scale = new Vector2((float)(1 / Density));
        return brush;
    }

    /// <summary>Where the brush has to be to show a level.</summary>
    public float OffsetOf(int level) => (float)(-level * Place.Height);

    public void Dispose() => Surface.Dispose();
}

/// <summary>What the letters of one piece of a line look like. Colors come later.</summary>
internal sealed class LetterPictures : IDisposable
{
    /// <summary>How finely a word goes out of focus.</summary>
    public const int FocusLevels = 6;

    private readonly CompositionDevice _device;
    private readonly Geometry _letters;
    private readonly double _pixelsPerDip;

    /// <param name="shape">In the coordinates of the pictures.</param>
    /// <param name="fit">See <see cref="LineShape.Fit"/>.</param>
    /// <param name="density">Pixels for one unit as shown at the full size of the line.</param>
    public LetterPictures(
        CompositionDevice device, PieceShape shape, KaraokeTextControl look, double fit, double density, double pixelsPerDip, bool hasFocus)
    {
        _device = device;
        _pixelsPerDip = pixelsPerDip * fit;
        Shape = shape;
        _letters = new GeometryGroup { Children = { shape.Text, shape.Ruby }, FillRule = FillRule.Nonzero };
        Bounds = _letters.Bounds;
        if (Bounds.IsEmpty)
        {
            return;
        }

        density *= fit;
        var thickness = look.StrokeThickness;
        var radius = look.FontSize * density * KaraokeTextControl.SoftFocusRatio;
        var levels = hasFocus ? FocusLevels : 1;
        var place = LetterRaster.PlaceOf(Bounds, thickness + 3 * radius / density, density);
        Fill = Draw(context => LetterRaster.DrawFill(context, _letters));
        if (thickness > 0)
        {
            Stroke = Draw(context => DrawStroke(context, Brushes.White));
        }

        if (look.Shadow is { } shadow)
        {
            var blur = shadow.BlurRadius / fit;
            var shadowPlace = LetterRaster.PlaceOf(Bounds, thickness + blur, _pixelsPerDip);
            var (width, _) = LetterRaster.SizeOf(shadowPlace, _pixelsPerDip);
            Shadow = Picture.Of(device, LetterRaster.Mask(
                LetterRaster.Blur(
                    LetterRaster.Cover(shadowPlace, _pixelsPerDip, context =>
                    {
                        LetterRaster.DrawFill(context, _letters);
                        if (thickness > 0)
                        {
                            DrawStroke(context, look.StrokeBrush);
                        }
                    }),
                    width,
                    blur * _pixelsPerDip),
                shadowPlace,
                _pixelsPerDip));
        }

        Picture Draw(Action<DrawingContext> draw)
        {
            var cover = LetterRaster.Cover(place, density, draw);
            return Picture.Of(
                device,
                levels > 1
                    ? LetterRaster.SofterMasks(cover, place, density, levels, radius, density / _pixelsPerDip)
                    : LetterRaster.Mask(cover, place, density),
                levels);
        }

        void DrawStroke(DrawingContext context, System.Windows.Media.Brush brush)
        {
            context.DrawGeometry(null, new Pen(brush, thickness * KaraokeTextControl.RubyStrokeRatio), shape.Ruby);
            context.DrawGeometry(null, new Pen(brush, thickness), shape.Text);
        }
    }

    public PieceShape Shape { get; }
    public Rect Bounds { get; }
    public Picture? Fill { get; }
    public Picture? Stroke { get; }
    public Picture? Shadow { get; }

    /// <summary>The light around the letters, see <see cref="WordGlow"/>.</summary>
    public Picture CreateHaze(Color color, double fontSize)
    {
        // It is so soft that few pixels are enough.
        var density = Math.Max(0.6, _pixelsPerDip / 2);
        var far = WordGlow.FarRadius * fontSize;
        var thickness = WordGlow.FarThickness * fontSize;
        var place = LetterRaster.PlaceOf(Bounds, far + thickness, density);
        var (width, _) = LetterRaster.SizeOf(place, density);
        return Picture.Of(_device, LetterRaster.Paint(
            place,
            density,
            (LetterRaster.Blur(
                LetterRaster.Cover(place, density, context =>
                    context.DrawGeometry(Brushes.White, new Pen(Brushes.White, thickness), _letters)),
                width,
                far * density), WordGlow.Mix(color, WordGlow.FarWhite), WordGlow.FarOpacity),
            (LetterRaster.Blur(
                LetterRaster.Cover(place, density, context => LetterRaster.DrawFill(context, _letters)),
                width,
                WordGlow.NearRadius * fontSize * density), WordGlow.Mix(color, WordGlow.NearWhite), WordGlow.NearOpacity)));
    }

    public void Dispose()
    {
        Fill?.Dispose();
        Stroke?.Dispose();
        Shadow?.Dispose();
    }
}

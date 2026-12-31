using System.Windows;
using System.Windows.Media;
using Lyriplume.Core.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Lyriplume.App;

/// <summary>
/// The three dots of an interlude. Each dot is drawn in the colour of the next
/// line with the highlight colour fading in on top; the group is scaled as a
/// whole. Moving on only changes a transform and opacities.
/// </summary>
internal sealed class InterludeDotsControl : FrameworkElement
{
    internal const double DiameterRatio = 0.3;
    internal const double SpacingRatio = 0.62;

    private readonly VisualCollection _visuals;
    private readonly ContainerVisual _group = new();
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly DrawingVisual _base = new();
    private readonly DrawingVisual[] _lit = [new(), new(), new()];
    private readonly TimeSpan _start;
    private readonly TimeSpan _end;

    public InterludeDotsControl(TimeSpan start, TimeSpan end)
    {
        _start = start;
        _end = end;
        _group.Transform = _scale;
        _group.Children.Add(_base);
        foreach (var dot in _lit)
        {
            dot.Opacity = 0;
            _group.Children.Add(dot);
        }

        _visuals = new VisualCollection(this) { _group };
        // Asks for the children, so it has to come after them.
        IsHitTestVisible = false;
    }

    public TimeSpan Start => _start;

    public TimeSpan End => _end;

    protected override int VisualChildrenCount => _visuals.Count;

    protected override Visual GetVisualChild(int index) => _visuals[index];

    internal double FontSize { get; set; } = 32;
    internal Brush BaseBrush { get; set; } = Brushes.White;
    internal Brush HighlightBrush { get; set; } = Brushes.HotPink;
    internal Pen? Outline { get; set; }
    internal double HighlightOpacity { get; private set; } = 1;
    internal double BaseOpacity => _base.Opacity;

    public void ApplyAppearance(
        double fontSize,
        Brush baseBrush,
        double baseOpacity,
        Brush highlightBrush,
        double highlightOpacity,
        Pen? outline)
    {
        FontSize = fontSize;
        BaseBrush = baseBrush;
        HighlightBrush = highlightBrush;
        HighlightOpacity = highlightOpacity;
        Outline = outline;
        _base.Opacity = baseOpacity;
        InvalidateVisual();
    }

    /// <summary>Shows the dots at rest, before the interlude.</summary>
    public void Reset() => Apply(new InterludeState(1, 1, 0, 0, 0));

    public void Show(TimeSpan position) =>
        Apply(InterludeMotion.Evaluate(_start, _end, position));

    internal InterludeState Shown { get; private set; } = new(1, 1, 0, 0, 0);

    private void Apply(InterludeState state)
    {
        Shown = state;
        _scale.ScaleX = state.Scale;
        _scale.ScaleY = state.Scale;
        _group.Opacity = state.Opacity;
        _lit[0].Opacity = state.First * HighlightOpacity;
        _lit[1].Opacity = state.Second * HighlightOpacity;
        _lit[2].Opacity = state.Third * HighlightOpacity;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        _scale.CenterX = center.X;
        _scale.CenterY = center.Y;
        var radius = FontSize * DiameterRatio / 2;
        using var baseContext = _base.RenderOpen();
        for (var index = 0; index < _lit.Length; index++)
        {
            var dot = new Point(center.X + (index - 1) * FontSize * SpacingRatio, center.Y);
            baseContext.DrawEllipse(BaseBrush, Outline, dot, radius, radius);
            using var litContext = _lit[index].RenderOpen();
            litContext.DrawEllipse(HighlightBrush, Outline, dot, radius, radius);
        }
    }
}

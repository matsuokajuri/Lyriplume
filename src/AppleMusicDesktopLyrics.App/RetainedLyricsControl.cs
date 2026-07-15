using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;

namespace AppleMusicDesktopLyrics.App;

/// <summary>
/// Keeps every lyric line alive for the lifetime of the current selection and
/// transitions by scrolling the retained list and updating per-line visual state.
/// Text is never replaced while an animation is running.
/// </summary>
public sealed class RetainedLyricsControl : Grid
{
    private const double LineSlotHeight = 52;
    private const double FutureLineScale = 18d / 32d;
    private const double FutureLineOpacity = 0.78;
    private static readonly Duration TransitionDuration =
        new(TimeSpan.FromMilliseconds(800));

    private readonly Canvas _lineCanvas = new();
    private readonly TranslateTransform _scrollTransform = new();
    private readonly List<LineVisual> _lines = [];
    private int _activeIndex = -1;

    public RetainedLyricsControl()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        _lineCanvas.RenderTransform = _scrollTransform;
        Children.Add(_lineCanvas);
        SizeChanged += (_, _) => UpdateLineWidths();
    }

    public MediaBrush HighlightBrush { get; set; } = MediaBrushes.HotPink;
    public MediaBrush SecondaryBrush { get; set; } = MediaBrushes.White;
    public MediaBrush StrokeBrush { get; set; } = MediaBrushes.DarkRed;

    public void SetLines(IEnumerable<string> lines)
    {
        StopAnimations();
        _lineCanvas.Children.Clear();
        _lines.Clear();
        _activeIndex = -1;
        _scrollTransform.Y = 0;

        foreach (var text in lines)
        {
            var visual = CreateLineVisual(text);
            Canvas.SetTop(visual.Container, _lines.Count * LineSlotHeight);
            _lineCanvas.Children.Add(visual.Container);
            _lines.Add(visual);
        }

        _lineCanvas.Height = _lines.Count * LineSlotHeight;
        UpdateLineWidths();
    }

    public void ShowMessage(string message)
    {
        SetLines([message]);
        ShowIndex(0, false);
    }

    public void ShowIndex(int index, bool animate)
    {
        if (index < 0 || index >= _lines.Count || index == _activeIndex)
        {
            return;
        }

        AnimateScrollTo(-index * LineSlotHeight, animate && _activeIndex >= 0);
        for (var lineIndex = 0; lineIndex < _lines.Count; lineIndex++)
        {
            var isCurrent = lineIndex == index;
            var isNext = lineIndex == index + 1;
            var visual = _lines[lineIndex];
            AnimateScale(
                visual.Scale,
                isCurrent ? 1 : isNext ? FutureLineScale : 0.96,
                animate && _activeIndex >= 0);
            AnimateOpacity(
                visual.Highlight,
                isCurrent ? 1 : 0,
                animate && _activeIndex >= 0);
            AnimateOpacity(
                visual.Secondary,
                isNext ? FutureLineOpacity : 0,
                animate && _activeIndex >= 0);
        }

        _activeIndex = index;
    }

    private LineVisual CreateLineVisual(string text)
    {
        var scale = new ScaleTransform(0.96, 0.96);
        var container = new Grid
        {
            Height = LineSlotHeight,
            RenderTransform = scale,
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
            IsHitTestVisible = false
        };
        var secondary = CreateTextLayer(text, SecondaryBrush, 0.9);
        var highlight = CreateTextLayer(text, HighlightBrush, 1.35);
        secondary.Opacity = 0;
        highlight.Opacity = 0;
        container.Children.Add(secondary);
        container.Children.Add(highlight);
        return new LineVisual(container, highlight, secondary, scale);
    }

    private KaraokeTextControl CreateTextLayer(
        string text,
        MediaBrush baseBrush,
        double strokeThickness) => new()
    {
        Text = text,
        Margin = new Thickness(8, 0, 8, 0),
        FontSize = 32,
        BaseBrush = baseBrush,
        StrokeBrush = StrokeBrush,
        StrokeThickness = strokeThickness,
        IsHitTestVisible = false
    };

    private void UpdateLineWidths()
    {
        _lineCanvas.Width = Math.Max(0, ActualWidth);
        foreach (var visual in _lines)
        {
            visual.Container.Width = Math.Max(0, ActualWidth);
        }
    }

    private void AnimateScrollTo(double target, bool animate)
    {
        var current = _scrollTransform.Y;
        _scrollTransform.BeginAnimation(TranslateTransform.YProperty, null);
        _scrollTransform.Y = target;
        if (!animate || Math.Abs(current - target) < 0.01)
        {
            return;
        }

        _scrollTransform.BeginAnimation(
            TranslateTransform.YProperty,
            CreateAnimation(current, target));
    }

    private static void AnimateScale(ScaleTransform scale, double target, bool animate)
    {
        var currentX = scale.ScaleX;
        var currentY = scale.ScaleY;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = target;
        scale.ScaleY = target;
        if (!animate)
        {
            return;
        }

        if (Math.Abs(currentX - target) >= 0.001)
        {
            scale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(currentX, target));
        }

        if (Math.Abs(currentY - target) >= 0.001)
        {
            scale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(currentY, target));
        }
    }

    private static void AnimateOpacity(UIElement element, double target, bool animate)
    {
        var current = element.Opacity;
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = target;
        if (!animate || Math.Abs(current - target) < 0.001)
        {
            return;
        }

        element.BeginAnimation(OpacityProperty, CreateAnimation(current, target));
    }

    private static DoubleAnimation CreateAnimation(double from, double to) => new(from, to, TransitionDuration)
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop
    };

    private void StopAnimations()
    {
        _scrollTransform.BeginAnimation(TranslateTransform.YProperty, null);
        foreach (var visual in _lines)
        {
            visual.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            visual.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            visual.Highlight.BeginAnimation(OpacityProperty, null);
            visual.Secondary.BeginAnimation(OpacityProperty, null);
        }
    }

    private sealed record LineVisual(
        Grid Container,
        KaraokeTextControl Highlight,
        KaraokeTextControl Secondary,
        ScaleTransform Scale);
}

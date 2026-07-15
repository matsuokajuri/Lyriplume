using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace AppleMusicDesktopLyrics_WinUI;

public sealed partial class RetainedLyricsControl : Microsoft.UI.Xaml.Controls.UserControl
{
    private const double MinimumLineSlotHeight = 52;
    private const double DefaultFutureLineScale = 18d / 32d;
    private readonly SpringValue _scrollSpring = new(
        0,
        0.9,
        Math.Sqrt(170) * 2.2,
        170);
    private readonly List<LineState> _lines = [];
    private DateTimeOffset? _lastRenderingTime;
    private LyricsAppearanceSettings _appearance = new();
    private double _lineSlotHeight = MinimumLineSlotHeight;
    private int _activeIndex = -1;

    public RetainedLyricsControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => ClearGeometryCache();
    }

    public void ApplyAppearance(LyricsAppearanceSettings settings)
    {
        _appearance = settings.Normalize();
        _lineSlotHeight = Math.Max(
            MinimumLineSlotHeight,
            _appearance.CurrentFontSize * 1.35);
        if (_activeIndex >= 0)
        {
            _scrollSpring.SetPosition(-_activeIndex * _lineSlotHeight);
        }
        ClearGeometryCache();
        ApplyCurrentTargets(false);
        LyricsCanvas.Invalidate();
    }

    public void SetLines(IEnumerable<string> lines)
    {
        _lines.Clear();
        _activeIndex = -1;
        _scrollSpring.SetPosition(0);
        foreach (var text in lines)
        {
            _lines.Add(new LineState(text, new SpringValue(0.96, 2, 25, 100)));
        }

        LyricsCanvas.Invalidate();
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

        var shouldAnimate = animate && _activeIndex >= 0;
        var scrollTarget = -index * _lineSlotHeight;
        if (shouldAnimate)
        {
            _scrollSpring.SetTargetPosition(scrollTarget);
        }
        else
        {
            _scrollSpring.SetPosition(scrollTarget);
        }

        var now = DateTimeOffset.UtcNow;
        var futureScale = _appearance.NextFontSize / _appearance.CurrentFontSize;
        for (var lineIndex = 0; lineIndex < _lines.Count; lineIndex++)
        {
            var line = _lines[lineIndex];
            var isCurrent = lineIndex == index;
            var isNext = lineIndex == index + 1;
            var scaleTarget = isCurrent ? 1 : isNext ? futureScale : 0.96;
            if (shouldAnimate)
            {
                line.Scale.SetTargetPosition(scaleTarget);
            }
            else
            {
                line.Scale.SetPosition(scaleTarget);
            }

            line.Highlight.SetTarget(isCurrent ? _appearance.CurrentOpacity : 0, now, shouldAnimate);
            line.Secondary.SetTarget(isNext ? _appearance.NextOpacity : 0, now, shouldAnimate);
        }

        _activeIndex = index;
        LyricsCanvas.Invalidate();
    }

    private void ApplyCurrentTargets(bool animate)
    {
        if (_activeIndex < 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var futureScale = _appearance.NextFontSize / _appearance.CurrentFontSize;
        for (var lineIndex = 0; lineIndex < _lines.Count; lineIndex++)
        {
            var line = _lines[lineIndex];
            var isCurrent = lineIndex == _activeIndex;
            var isNext = lineIndex == _activeIndex + 1;
            line.Scale.SetPosition(isCurrent ? 1 : isNext ? futureScale : 0.96);
            line.Highlight.SetTarget(isCurrent ? _appearance.CurrentOpacity : 0, now, animate);
            line.Secondary.SetTarget(isNext ? _appearance.NextOpacity : 0, now, animate);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _lastRenderingTime = null;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
        _lastRenderingTime = null;
    }

    private void OnRendering(object? sender, object e)
    {
        var now = DateTimeOffset.UtcNow;
        if (_lastRenderingTime is null)
        {
            _lastRenderingTime = now;
            return;
        }

        var delta = (now - _lastRenderingTime.Value).TotalSeconds;
        _lastRenderingTime = now;
        if (delta <= 0)
        {
            return;
        }

        _scrollSpring.Update(delta);
        foreach (var line in _lines)
        {
            line.Scale.Update(delta);
        }

        LyricsCanvas.Invalidate();
    }

    private void LyricsCanvas_OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_lines.Count == 0 || sender.ActualWidth <= 16 || sender.ActualHeight <= 8)
        {
            return;
        }

        var drawingSession = args.DrawingSession;
        var width = (float)sender.ActualWidth;
        var viewportHeight = (float)sender.ActualHeight;
        var scroll = (float)_scrollSpring.CurrentPosition;
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < _lines.Count; index++)
        {
            var top = (float)(index * _lineSlotHeight) + scroll;
            if (top < -_lineSlotHeight * 1.5 || top > viewportHeight + _lineSlotHeight)
            {
                continue;
            }

            var line = _lines[index];
            var highlightOpacity = line.Highlight.GetValue(now);
            var secondaryOpacity = line.Secondary.GetValue(now);
            if (highlightOpacity <= 0.001 && secondaryOpacity <= 0.001)
            {
                continue;
            }

            var geometry = GetGeometry(line, sender, width);
            var scale = (float)line.Scale.CurrentPosition;
            var center = new Vector2(width / 2, (float)_lineSlotHeight / 2);
            drawingSession.Transform =
                Matrix3x2.CreateScale(scale, center)
                * Matrix3x2.CreateTranslation(0, top);

            if (secondaryOpacity > 0.001)
            {
                DrawText(drawingSession, geometry, ParseColor(_appearance.NextColor),
                    (float)secondaryOpacity);
            }

            if (highlightOpacity > 0.001)
            {
                DrawText(drawingSession, geometry, ParseColor(_appearance.CurrentColor),
                    (float)highlightOpacity);
            }
        }

        drawingSession.Transform = Matrix3x2.Identity;
    }

    private CanvasGeometry GetGeometry(LineState line, CanvasControl sender, float width)
    {
        if (line.Geometry is not null && Math.Abs(line.GeometryWidth - width) < 0.5)
        {
            return line.Geometry;
        }

        line.Geometry?.Dispose();
        using var format = new CanvasTextFormat
        {
            FontFamily = _appearance.FontFamily,
            FontSize = (float)_appearance.CurrentFontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Center,
            WordWrapping = CanvasWordWrapping.NoWrap,
            TrimmingGranularity = CanvasTextTrimmingGranularity.Character
        };
        using var layout = new CanvasTextLayout(
            sender,
            line.Text,
            format,
            Math.Max(1, width - 16),
            (float)_lineSlotHeight);
        line.Geometry = CanvasGeometry.CreateText(layout);
        line.GeometryWidth = width;
        return line.Geometry;
    }

    private void DrawText(
        CanvasDrawingSession drawingSession,
        CanvasGeometry geometry,
        Color fillColor,
        float opacity)
    {
        if (_appearance.ShadowEnabled)
        {
            using var commandList = new CanvasCommandList(drawingSession);
            using (var shadowSession = commandList.CreateDrawingSession())
            {
                shadowSession.FillGeometry(geometry, Color.FromArgb((byte)(148 * opacity), 0, 0, 0));
            }

            using var blur = new GaussianBlurEffect
            {
                Source = commandList,
                BlurAmount = 5.5f,
                BorderMode = EffectBorderMode.Soft
            };
            drawingSession.DrawImage(blur, 7, 7);
        }

        if (_appearance.StrokeEnabled)
        {
            var stroke = ParseColor(_appearance.StrokeColor, opacity);
            drawingSession.DrawGeometry(
                geometry,
                stroke,
                (float)_appearance.StrokeThickness);
        }

        drawingSession.FillGeometry(geometry, WithOpacity(fillColor, opacity));
    }

    private void ClearGeometryCache()
    {
        foreach (var line in _lines)
        {
            line.Geometry?.Dispose();
            line.Geometry = null;
            line.GeometryWidth = 0;
        }
    }

    private static Color ParseColor(string value, double opacity = 1)
    {
        var hex = value.TrimStart('#');
        var alpha = Convert.ToByte(hex[..2], 16);
        return Color.FromArgb(
            (byte)(alpha * Math.Clamp(opacity, 0, 1)),
            Convert.ToByte(hex.Substring(2, 2), 16),
            Convert.ToByte(hex.Substring(4, 2), 16),
            Convert.ToByte(hex.Substring(6, 2), 16));
    }

    private static Color WithOpacity(Color color, float opacity) => Color.FromArgb(
        (byte)(color.A * Math.Clamp(opacity, 0, 1)), color.R, color.G, color.B);

    private sealed class LineState(string text, SpringValue scale)
    {
        public string Text { get; } = text;
        public SpringValue Scale { get; } = scale;
        public OpacityAnimationState Highlight { get; } = new();
        public OpacityAnimationState Secondary { get; } = new();
        public CanvasGeometry? Geometry { get; set; }
        public double GeometryWidth { get; set; }
    }

    private sealed class OpacityAnimationState
    {
        private double _from;
        private double _to;
        private DateTimeOffset _startedAt;
        private bool _animate;

        public void SetTarget(double value, DateTimeOffset now, bool animate)
        {
            _from = GetValue(now);
            _to = value;
            _startedAt = now;
            _animate = animate && Math.Abs(_from - _to) >= 0.001;
            if (!_animate)
            {
                _from = _to;
            }
        }

        public double GetValue(DateTimeOffset now)
        {
            if (!_animate)
            {
                return _to;
            }

            var progress = Math.Clamp((now - _startedAt).TotalMilliseconds / 400, 0, 1);
            if (progress >= 1)
            {
                _animate = false;
                return _to;
            }

            var eased = CubicBezierEase(progress);
            return _from + (_to - _from) * eased;
        }

        private static double CubicBezierEase(double x)
        {
            var t = x;
            for (var iteration = 0; iteration < 5; iteration++)
            {
                var estimate = Cubic(t, 0.25, 0.25) - x;
                var derivative = CubicDerivative(t, 0.25, 0.25);
                if (Math.Abs(derivative) < 0.0001)
                {
                    break;
                }

                t = Math.Clamp(t - estimate / derivative, 0, 1);
            }

            return Cubic(t, 0.1, 1);
        }

        private static double Cubic(double t, double p1, double p2)
        {
            var inverse = 1 - t;
            return 3 * inverse * inverse * t * p1
                + 3 * inverse * t * t * p2
                + t * t * t;
        }

        private static double CubicDerivative(double t, double p1, double p2)
        {
            var inverse = 1 - t;
            return 3 * inverse * inverse * p1
                + 6 * inverse * t * (p2 - p1)
                + 3 * t * t * (1 - p2);
        }
    }

    // Kept byte-for-byte equivalent to the stabilized WPF spring solver.
    private sealed class SpringValue(
        double currentPosition,
        double mass,
        double damping,
        double stiffness)
    {
        public double CurrentPosition { get; private set; } = currentPosition;
        private double TargetPosition { get; set; } = currentPosition;
        private double Velocity { get; set; }
        private double Mass { get; set; } = mass;
        private double Damping { get; set; } = damping;
        private double Stiffness { get; set; } = stiffness;

        public void SetPosition(double position)
        {
            CurrentPosition = position;
            TargetPosition = position;
            Velocity = 0;
        }

        public void SetTargetPosition(double position) => TargetPosition = position;

        public void Update(double delta)
        {
            if (Math.Abs(TargetPosition - CurrentPosition) < 0.0001
                && Math.Abs(Velocity) < 0.0001)
            {
                CurrentPosition = TargetPosition;
                Velocity = 0;
                return;
            }

            var distance = TargetPosition - CurrentPosition;
            var dampingRatio = Damping / (2 * Math.Sqrt(Stiffness * Mass));
            if (dampingRatio >= 1)
            {
                UpdateStableSpring(distance, delta);
            }
            else
            {
                UpdateUnderdampedSpring(distance, delta);
            }
        }

        private void UpdateStableSpring(double distance, double delta)
        {
            var angularFrequency = Math.Sqrt(Stiffness / Mass);
            var leftover = angularFrequency * distance - Velocity;
            var decay = Math.Exp(-angularFrequency * delta);
            var decayingDistance = distance + delta * leftover;
            CurrentPosition = TargetPosition - decayingDistance * decay;
            Velocity = (angularFrequency * decayingDistance - leftover) * decay;
        }

        private void UpdateUnderdampedSpring(double distance, double delta)
        {
            var dampingFrequency = Math.Sqrt(
                4 * Mass * Stiffness - Damping * Damping);
            var leftover =
                (Damping * distance - 2 * Mass * Velocity) / dampingFrequency;
            var oscillation = 0.5 * dampingFrequency / Mass;
            var decayRate = -0.5 * Damping / Mass;
            var angle = delta * oscillation;
            var cosine = Math.Cos(angle);
            var sine = Math.Sin(angle);
            var decayingDistance = distance * cosine + leftover * sine;
            var derivative =
                -distance * oscillation * sine + leftover * oscillation * cosine;
            var decay = Math.Exp(delta * decayRate);
            CurrentPosition = TargetPosition - decayingDistance * decay;
            Velocity = -(derivative + decayRate * decayingDistance) * decay;
        }
    }
}

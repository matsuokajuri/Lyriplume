using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AppleMusicDesktopLyrics.Core.Services;
using AppleMusicDesktopLyrics.Core.Models;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace AppleMusicDesktopLyrics.App;

public sealed record LyricsDisplayLine(
    string Text,
    LyricsLanguage Language,
    IReadOnlyList<FuriganaSegment>? FuriganaSegments = null,
    IReadOnlyList<LyricWord>? Words = null);

/// <summary>
/// Keeps every lyric line alive for the lifetime of the current selection and
/// transitions by scrolling the retained list and updating per-line visual state.
/// Text is never replaced while an animation is running.
/// </summary>
public sealed class RetainedLyricsControl : Grid
{
    private const double MinimumLineSlotHeight = 52;
    private const double TextRenderPadding = 4;
    private const double DefaultViewportBottomPadding = 6;
    private const double AdditionalViewportBottomPadding = 15;
    private const double DefaultFutureLineScale = 18d / 32d;
    private const double DefaultFutureLineOpacity = 0.78;
    // Not-yet-sung text of a word-timed current line, relative to its opacity.
    private const double UnsungOpacityFactor = 0.45;
    private static readonly Duration OpacityDuration =
        new(TimeSpan.FromMilliseconds(400));

    private readonly Canvas _lineCanvas = new();
    private readonly TranslateTransform _scrollTransform = new();
    private readonly SpringValue _scrollSpring = new(
        0,
        0.9,
        Math.Sqrt(170) * 2.2,
        170);
    private readonly List<LineVisual> _lines = [];
    private readonly Dictionary<LyricsLanguage, MediaFontFamily> _fontFamilies = [];
    private TimeSpan? _lastRenderingTime;
    private bool _isLoaded;
    private bool _isRenderingSubscribed;
    private bool _revealAnimating;
    private bool _wordMotionEnabled = true;
    // The word fill moves slowly and has a soft edge: 30 steps a second look
    // continuous and cost a fraction of rendering every display frame.
    private readonly DispatcherTimer _revealTimer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.FromSeconds(1.0 / 30)
    };
    private long _lastVisualDiagnosticsTimestamp;
    private int _activeIndex = -1;
    private double _futureLineScale = DefaultFutureLineScale;
    private double _currentOpacity = 1;
    private double _futureLineOpacity = DefaultFutureLineOpacity;
    private double _currentFontSize = 32;
    private double _strokeThickness = 1.35;
    private double _lineSlotHeight = MinimumLineSlotHeight;
    private bool _hasFurigana;
    private LyricsAppearanceSettings _appearance = new LyricsAppearanceSettings().Normalize();
    private Effect? _textEffect;

    public RetainedLyricsControl()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        _lineCanvas.RenderTransform = _scrollTransform;
        Children.Add(_lineCanvas);
        SizeChanged += (_, _) => UpdateLineWidths();
        Loaded += OnLoaded;
        _revealTimer.Tick += OnRevealTick;
        Unloaded += OnUnloaded;
    }

    public MediaBrush HighlightBrush { get; set; } = MediaBrushes.HotPink;
    public MediaBrush SecondaryBrush { get; set; } = MediaBrushes.White;
    public MediaBrush StrokeBrush { get; set; } = MediaBrushes.DarkRed;

    /// <summary>
    /// Reads the lyric position each frame while a word-timed line is being
    /// sung, so the fill moves smoothly between the overlay's line updates.
    /// </summary>
    public Func<TimeSpan>? PlaybackPositionSource { get; set; }

    public double PreferredViewportHeight =>
        _lineSlotHeight * 2
        + DefaultViewportBottomPadding
        + AdditionalViewportBottomPadding;

    public void ApplyAppearance(LyricsAppearanceSettings settings)
    {
        _wordMotionEnabled = settings.WordMotionEnabled;
        foreach (var visual in _lines)
        {
            visual.Highlight.WordMotionEnabled = _wordMotionEnabled;
            visual.Secondary.WordMotionEnabled = _wordMotionEnabled;
        }

        settings = settings.Normalize();
        _appearance = settings;
        _fontFamilies.Clear();
        _currentFontSize = settings.CurrentFontSize;
        _futureLineScale = settings.NextFontSize / settings.CurrentFontSize;
        _currentOpacity = settings.CurrentOpacity;
        _futureLineOpacity = settings.NextOpacity;
        _strokeThickness = settings.StrokeEnabled ? settings.StrokeThickness : 0;
        RecalculateLineSlotHeight();
        HighlightBrush = CreateBrush(settings.CurrentColor);
        SecondaryBrush = CreateBrush(settings.NextColor);
        StrokeBrush = CreateBrush(settings.StrokeColor);
        _textEffect = settings.ShadowEnabled
            ? new DropShadowEffect
            {
                Color = Colors.Black,
                Direction = 315,
                BlurRadius = 8,
                ShadowDepth = 4,
                Opacity = 0.4,
                RenderingBias = RenderingBias.Quality
            }
            : null;
        // One immutable effect is shared by every text layer.
        _textEffect?.Freeze();

        foreach (var visual in _lines)
        {
            ApplyAppearance(visual.Highlight, HighlightBrush, visual.Language);
            ApplyAppearance(visual.Secondary, SecondaryBrush, visual.Language);
        }

        UpdateLineLayout();
        ApplyCurrentVisualState();
    }

    public void SetLines(IEnumerable<LyricsDisplayLine> lines)
    {
        var materializedLines = lines.ToArray();
        StopAnimations();
        _lineCanvas.Children.Clear();
        _lines.Clear();
        _activeIndex = -1;
        StopReveal();
        _scrollTransform.Y = 0;
        _scrollSpring.SetPosition(0);
        _hasFurigana = materializedLines.Any(line =>
            line.FuriganaSegments?.Any(segment => segment.HasReading) == true);
        RecalculateLineSlotHeight();

        foreach (var line in materializedLines)
        {
            var visual = CreateLineVisual(line);
            Canvas.SetTop(visual.Container, _lines.Count * _lineSlotHeight);
            _lineCanvas.Children.Add(visual.Container);
            _lines.Add(visual);
        }

        _lineCanvas.Height = _lines.Count * _lineSlotHeight;
        UpdateLineWidths();
    }

    public void ShowMessage(string message)
    {
        SetLines([new LyricsDisplayLine(message, LyricsLanguage.Unknown)]);
        ShowIndex(0, false);
    }

    public void ShowIndex(int index, bool animate)
    {
        if (index < 0 || index >= _lines.Count || index == _activeIndex)
        {
            return;
        }

        var shouldAnimate = animate && _activeIndex >= 0;
        // Earlier lines stay sung (words risen) while they fade out, the new
        // current line starts unsung, later lines are at rest.
        for (var lineIndex = 0; lineIndex < _lines.Count; lineIndex++)
        {
            var visual = _lines[lineIndex];
            if (!visual.Highlight.HasWordTiming)
            {
                continue;
            }

            foreach (var layer in (ReadOnlySpan<KaraokeTextControl>)[visual.Highlight, visual.Secondary])
            {
                if (lineIndex < index)
                {
                    layer.CompleteReveal();
                }
                else if (lineIndex == index)
                {
                    layer.ResetReveal();
                }
                else
                {
                    layer.ClearReveal();
                }
            }
        }

        StopReveal();
        AnimateScrollTo(-index * _lineSlotHeight, shouldAnimate);
        for (var lineIndex = 0; lineIndex < _lines.Count; lineIndex++)
        {
            var isCurrent = lineIndex == index;
            var isNext = lineIndex == index + 1;
            var visual = _lines[lineIndex];
            UpdateLineVisibility(visual, lineIndex, index);
            AnimateScale(
                visual,
                isCurrent ? 1 : isNext ? _futureLineScale : 0.96,
                shouldAnimate);
            AnimateOpacity(
                visual.Highlight,
                isCurrent ? _currentOpacity : 0,
                shouldAnimate);
            AnimateOpacity(
                visual.Secondary,
                SecondaryOpacity(visual, isCurrent, isNext),
                shouldAnimate);
        }

        _activeIndex = index;
    }

    /// <summary>
    /// Only the lines that can be on screen take part in layout and rendering:
    /// the previous one (fading out while the list scrolls), the current one
    /// and the next two. Animated transitions move by one line at most.
    /// </summary>
    private static void UpdateLineVisibility(LineVisual visual, int lineIndex, int activeIndex)
    {
        var visibility = lineIndex >= activeIndex - 1 && lineIndex <= activeIndex + 2
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (visual.Container.Visibility != visibility)
        {
            visual.Container.Visibility = visibility;
        }
    }

    /// <summary>
    /// Advances the word-by-word fill of the current line. Called with the lyric
    /// position on every overlay update; while playing, a 30 Hz timer keeps
    /// the fill moving until the line's last word ends.
    /// </summary>
    public void UpdatePlayback(TimeSpan position, bool isPlaying)
    {
        if (_activeIndex < 0 || _activeIndex >= _lines.Count
            || !_lines[_activeIndex].Highlight.HasWordTiming)
        {
            StopReveal();
            return;
        }

        var visual = _lines[_activeIndex];
        visual.Highlight.SetReveal(position);
        visual.Secondary.SetReveal(position);
        if (isPlaying && position < visual.Highlight.MotionEnd)
        {
            _revealAnimating = true;
            if (_isLoaded && !_revealTimer.IsEnabled)
            {
                _revealTimer.Start();
            }
        }
        else
        {
            StopReveal();
        }
    }

    private void StopReveal()
    {
        _revealAnimating = false;
        _revealTimer.Stop();
    }

    private void OnRevealTick(object? sender, EventArgs e) => AdvanceReveal();

    private void AdvanceReveal()
    {
        if (!_revealAnimating || PlaybackPositionSource is not { } positionSource
            || _activeIndex < 0 || _activeIndex >= _lines.Count)
        {
            StopReveal();
            return;
        }

        var visual = _lines[_activeIndex];
        var position = positionSource();
        visual.Highlight.SetReveal(position);
        visual.Secondary.SetReveal(position);
        if (position >= visual.Highlight.MotionEnd)
        {
            StopReveal();
        }
    }

    // A word-timed current line shows its unsung text dimmed underneath the
    // progressively revealed highlight layer.
    private double SecondaryOpacity(LineVisual visual, bool isCurrent, bool isNext) =>
        isCurrent && visual.Highlight.HasWordTiming
            ? _currentOpacity * UnsungOpacityFactor
            : isNext ? _futureLineOpacity : 0;

    private LineVisual CreateLineVisual(LyricsDisplayLine line)
    {
        var scale = new ScaleTransform(0.96, 0.96);
        var container = new Grid
        {
            Height = _lineSlotHeight,
            RenderTransform = scale,
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        var secondary = CreateTextLayer(
            line.Text,
            SecondaryBrush,
            line.Language,
            line.FuriganaSegments);
        var highlight = CreateTextLayer(
            line.Text,
            HighlightBrush,
            line.Language,
            line.FuriganaSegments);
        secondary.Opacity = 0;
        highlight.Opacity = 0;
        // Both layers move each sung word together; only the top one is
        // revealed progressively and glows.
        highlight.Words = line.Words;
        highlight.GlowEnabled = true;
        highlight.WordMotionEnabled = _wordMotionEnabled;
        secondary.Words = line.Words;
        secondary.MasksUnsungText = false;
        secondary.WordMotionEnabled = _wordMotionEnabled;
        container.Children.Add(secondary);
        container.Children.Add(highlight);
        return new LineVisual(
            container,
            highlight,
            secondary,
            scale,
            new SpringValue(0.96, 2, 25, 100),
            line.Language);
    }

    private KaraokeTextControl CreateTextLayer(
        string text,
        MediaBrush baseBrush,
        LyricsLanguage language,
        IReadOnlyList<FuriganaSegment>? furiganaSegments) => new()
    {
        Text = text,
        FuriganaSegments = furiganaSegments,
        Margin = new Thickness(8, 0, 8, 0),
        FontSize = _currentFontSize,
        FontFamily = ResolveFontFamily(language),
        TextCulture = ResolveCulture(language),
        BaseBrush = baseBrush,
        StrokeBrush = StrokeBrush,
        StrokeThickness = _strokeThickness,
        Effect = _textEffect,
        IsHitTestVisible = false
    };

    private void ApplyAppearance(
        KaraokeTextControl text,
        MediaBrush baseBrush,
        LyricsLanguage language)
    {
        text.FontSize = _currentFontSize;
        text.FontFamily = ResolveFontFamily(language);
        text.TextCulture = ResolveCulture(language);
        text.BaseBrush = baseBrush;
        text.StrokeBrush = StrokeBrush;
        text.StrokeThickness = _strokeThickness;
        text.Effect = _textEffect;
    }

    private MediaFontFamily ResolveFontFamily(LyricsLanguage language)
    {
        if (!_fontFamilies.TryGetValue(language, out var family))
        {
            family = new MediaFontFamily(_appearance.GetFontFamily(language));
            _fontFamilies[language] = family;
        }

        return family;
    }

    private static CultureInfo ResolveCulture(LyricsLanguage language) => language switch
    {
        LyricsLanguage.ChineseSimplified => CultureInfo.GetCultureInfo("zh-CN"),
        LyricsLanguage.ChineseTraditional => CultureInfo.GetCultureInfo("zh-TW"),
        LyricsLanguage.Japanese => CultureInfo.GetCultureInfo("ja-JP"),
        LyricsLanguage.Korean => CultureInfo.GetCultureInfo("ko-KR"),
        LyricsLanguage.English => CultureInfo.GetCultureInfo("en-US"),
        _ => CultureInfo.CurrentUICulture
    };

    private void RecalculateLineSlotHeight()
    {
        var largestFontSize = Math.Max(
            _appearance.CurrentFontSize,
            _appearance.NextFontSize);
        var largestScale = Math.Max(1, _futureLineScale);
        var furiganaHeight = _hasFurigana
            ? _appearance.CurrentFontSize * 0.5
            : 0;
        _lineSlotHeight = Math.Max(
            MinimumLineSlotHeight,
            Math.Ceiling(
                largestFontSize * 1.5
                + furiganaHeight
                + TextRenderPadding
                + _strokeThickness * 2 * largestScale));
    }

    private void ApplyCurrentVisualState()
    {
        if (_activeIndex < 0)
        {
            return;
        }

        for (var lineIndex = 0; lineIndex < _lines.Count; lineIndex++)
        {
            var visual = _lines[lineIndex];
            var isCurrent = lineIndex == _activeIndex;
            var isNext = lineIndex == _activeIndex + 1;
            UpdateLineVisibility(visual, lineIndex, _activeIndex);
            AnimateScale(visual, isCurrent ? 1 : isNext ? _futureLineScale : 0.96, false);
            AnimateOpacity(visual.Highlight, isCurrent ? _currentOpacity : 0, false);
            AnimateOpacity(visual.Secondary, SecondaryOpacity(visual, isCurrent, isNext), false);
        }
    }

    private static MediaBrush CreateBrush(string value)
    {
        System.Windows.Media.Color color;
        try
        {
            color = (System.Windows.Media.Color)
                System.Windows.Media.ColorConverter.ConvertFromString(value);
        }
        catch (FormatException)
        {
            // Settings are validated on load; never let a bad value break rendering.
            color = System.Windows.Media.Colors.White;
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void UpdateLineWidths()
    {
        _lineCanvas.Width = Math.Max(0, ActualWidth);
        foreach (var visual in _lines)
        {
            visual.Container.Width = Math.Max(0, ActualWidth);
        }
    }

    private void UpdateLineLayout()
    {
        for (var index = 0; index < _lines.Count; index++)
        {
            var visual = _lines[index];
            visual.Container.Height = _lineSlotHeight;
            Canvas.SetTop(visual.Container, index * _lineSlotHeight);
        }

        _lineCanvas.Height = _lines.Count * _lineSlotHeight;
        if (_activeIndex >= 0)
        {
            var target = -_activeIndex * _lineSlotHeight;
            _scrollSpring.SetPosition(target);
            _scrollTransform.Y = target;
        }
    }

    private void AnimateScrollTo(double target, bool animate)
    {
        if (!animate)
        {
            _scrollSpring.SetPosition(target);
            _scrollTransform.Y = target;
            return;
        }

        _scrollSpring.SetTargetPosition(target);
        EnsureRendering();
    }

    private void AnimateScale(LineVisual visual, double target, bool animate)
    {
        if (!animate)
        {
            visual.ScaleSpring.SetPosition(target);
            visual.Scale.ScaleX = target;
            visual.Scale.ScaleY = target;
            return;
        }

        visual.ScaleSpring.SetTargetPosition(target);
        EnsureRendering();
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

        element.BeginAnimation(OpacityProperty, CreateOpacityAnimation(current, target));
    }

    private static DoubleAnimationUsingKeyFrames CreateOpacityAnimation(double from, double to)
    {
        // AMLL uses the CSS default "ease" curve for lyric-line opacity.
        // KeySpline is the WPF equivalent of cubic-bezier(.25, .1, .25, 1).
        var animation = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop
        };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(
            from,
            KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(
            to,
            KeyTime.FromTimeSpan(OpacityDuration.TimeSpan),
            new KeySpline(0.25, 0.1, 0.25, 1)));
        return animation;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        // Frames are requested only while a spring is moving; an always-on
        // subscription would make WPF run its frame loop even when nothing
        // changes. Diagnostics therefore record frames during transitions.
        if (!AreSpringsSettled())
        {
            EnsureRendering();
        }

        if (_revealAnimating)
        {
            _revealTimer.Start();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        StopRendering();
        _revealTimer.Stop();
    }

    private void EnsureRendering()
    {
        if (_isRenderingSubscribed || !_isLoaded)
        {
            return;
        }

        _lastRenderingTime = null;
        CompositionTarget.Rendering += OnRendering;
        _isRenderingSubscribed = true;
    }

    private void StopRendering()
    {
        if (!_isRenderingSubscribed)
        {
            return;
        }

        CompositionTarget.Rendering -= OnRendering;
        _isRenderingSubscribed = false;
        _lastRenderingTime = null;
    }

    private bool AreSpringsSettled()
    {
        if (!_scrollSpring.IsSettled)
        {
            return false;
        }

        foreach (var visual in _lines)
        {
            if (!visual.ScaleSpring.IsSettled)
            {
                return false;
            }
        }

        return true;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs renderingArgs)
        {
            return;
        }

        if (_lastRenderingTime is null)
        {
            _lastRenderingTime = renderingArgs.RenderingTime;
            return;
        }

        var delta = (renderingArgs.RenderingTime - _lastRenderingTime.Value).TotalSeconds;
        _lastRenderingTime = renderingArgs.RenderingTime;
        if (delta <= 0)
        {
            return;
        }

        _scrollSpring.Update(delta);
        _scrollTransform.Y = _scrollSpring.CurrentPosition;
        foreach (var visual in _lines)
        {
            if (visual.ScaleSpring.IsSettled)
            {
                continue;
            }

            visual.ScaleSpring.Update(delta);
            var scale = visual.ScaleSpring.CurrentPosition;
            visual.Scale.ScaleX = scale;
            visual.Scale.ScaleY = scale;
        }

        if (_revealAnimating)
        {
            // Frames are being drawn anyway while the line moves.
            AdvanceReveal();
        }

        WriteVisualDiagnostics();
        if (AreSpringsSettled())
        {
            StopRendering();
            PlaybackDiagnostics.Write("ui.visual-settled", new
            {
                activeIndex = _activeIndex,
                scrollY = _scrollTransform.Y,
                expectedScrollY = -_activeIndex * _lineSlotHeight
            });
        }
    }

    private void WriteVisualDiagnostics()
    {
        if (!PlaybackDiagnostics.Enabled || _activeIndex < 0)
        {
            return;
        }

        var timestamp = Stopwatch.GetTimestamp();
        if (_lastVisualDiagnosticsTimestamp != 0
            && Stopwatch.GetElapsedTime(_lastVisualDiagnosticsTimestamp, timestamp)
                < TimeSpan.FromMilliseconds(12))
        {
            return;
        }

        _lastVisualDiagnosticsTimestamp = timestamp;
        var active = _lines[_activeIndex];
        var previous = _activeIndex > 0 ? _lines[_activeIndex - 1] : null;
        var next = _activeIndex + 1 < _lines.Count ? _lines[_activeIndex + 1] : null;
        PlaybackDiagnostics.Write("ui.visual-frame", new
        {
            activeIndex = _activeIndex,
            activeText = active.Highlight.Text,
            scrollY = _scrollTransform.Y,
            activeHighlightOpacity = active.Highlight.Opacity,
            activeSecondaryOpacity = active.Secondary.Opacity,
            activeScale = active.Scale.ScaleX,
            previousHighlightOpacity = previous?.Highlight.Opacity ?? 0,
            previousScale = previous?.Scale.ScaleX ?? 0,
            nextSecondaryOpacity = next?.Secondary.Opacity ?? 0,
            nextScale = next?.Scale.ScaleX ?? 0
        });
    }

    private void StopAnimations()
    {
        foreach (var visual in _lines)
        {
            visual.Highlight.BeginAnimation(OpacityProperty, null);
            visual.Secondary.BeginAnimation(OpacityProperty, null);
        }
    }

    private sealed record LineVisual(
        Grid Container,
        KaraokeTextControl Highlight,
        KaraokeTextControl Secondary,
        ScaleTransform Scale,
        SpringValue ScaleSpring,
        LyricsLanguage Language);

    /// <summary>
    /// Analytic damped spring that preserves velocity when its target changes.
    /// Its solver and parameter behavior mirror AMLL's lyric transform spring.
    /// </summary>
    private sealed class SpringValue(
        double currentPosition,
        double mass,
        double damping,
        double stiffness)
    {
        public double CurrentPosition { get; private set; } = currentPosition;
        private double TargetPosition { get; set; } = currentPosition;
        private double Velocity { get; set; }

        public bool IsSettled =>
            Math.Abs(TargetPosition - CurrentPosition) < 0.0001
            && Math.Abs(Velocity) < 0.0001;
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
            // AMLL intentionally uses this critically damped response for both
            // critically damped and overdamped parameter sets.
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

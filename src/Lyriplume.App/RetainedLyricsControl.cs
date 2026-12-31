using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Lyriplume.Core.Services;
using Lyriplume.Core.Models;
using Lyriplume.App.Composition;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace Lyriplume.App;

public sealed record LyricsDisplayLine(
    string Text,
    LyricsLanguage Language,
    IReadOnlyList<FuriganaSegment>? FuriganaSegments = null,
    IReadOnlyList<LyricWord>? Words = null)
{
    /// <summary>Set for an interlude, shown as three dots instead of text.</summary>
    public (TimeSpan Start, TimeSpan End)? Interlude { get; init; }
}

/// <summary>
/// Keeps every lyric line alive for the lifetime of the current selection and
/// shows up to two of them, one per row, or only one if the user prefers that. Each line moves to its row on its own, so
/// that while two voices sing, one row can change without the other. Text is never
/// replaced while an animation is running.
/// Vertical lyrics are the same, turned by a quarter to the right: the upper row is the
/// right column then, or the left one if they are mirrored. Everything in here is named
/// as for horizontal ones.
/// After <see cref="UseScene"/> Windows draws and moves the lines, as a
/// <see cref="LineScene"/> each. This control then only decides what they do; what WPF
/// would draw is hidden, but knows where everything will be, to take over if needed.
/// </summary>
public sealed class RetainedLyricsControl : Grid
{
    private const double MinimumLineSlotHeight = 52;
    private const double TextRenderPadding = 4;
    private const double DefaultViewportBottomPadding = 6;
    private const double AdditionalViewportBottomPadding = 15;
    private const double DefaultFutureLineScale = 18d / 32d;
    private const double DefaultFutureLineOpacity = 0.78;
    private static readonly Duration OpacityDuration =
        new(TimeSpan.FromMilliseconds(400));
    // A line leaving the lower row makes way for another line in the same place.
    private static readonly Duration ReplacedOpacityDuration =
        new(TimeSpan.FromMilliseconds(180));
    // Where a line starts from that enters the upper row without having been the
    // preview, in line heights.
    private const double DirectEntryOffset = 0.35;
    // Between the edges of this control and the longest line that fits.
    private const double LineMargin = 8;
    private const double TextMargin = LineMargin + 8;
    // Room above the upper row for the light on its words, relative to the font size.
    private const double GlowRoom = 1;

    private readonly Canvas _lineCanvas = new();
    private readonly List<LineVisual> _lines = [];
    private readonly Dictionary<LyricsLanguage, MediaFontFamily> _fontFamilies = [];
    private TimeSpan? _lastRenderingTime;
    private bool _isLoaded;
    private bool _isRenderingSubscribed;
    private bool _revealAnimating;
    private bool _wordMotionEnabled = true;
    // The word fill moves slowly and has a soft edge: more steps do not look different.
    private readonly DispatcherTimer _revealTimer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.FromMilliseconds(16)
    };
    private long _lastVisualDiagnosticsTimestamp;
    private LyricsStage? _stage;
    private double _futureLineScale = DefaultFutureLineScale;
    private double _currentOpacity = 1;
    private double _futureLineOpacity = DefaultFutureLineOpacity;
    private double _currentFontSize = 32;
    private double _strokeThickness = 1.35;
    private double _lineSlotHeight = MinimumLineSlotHeight;
    private bool _hasFurigana;
    // Moves like the scale of the lines, so that a line growing into the upper row
    // and the width around it stay in step. To a tenth of a pixel is enough.
    private readonly SpringValue _widthSpring = CreateScaleSpring(0, 0.1);
    private LyricsAppearanceSettings _appearance = new LyricsAppearanceSettings().Normalize();
    private DropShadowEffect? _textEffect;
    private LyricsScene? _scene;
    private Window? _sceneWindow;
    // Until when the springs have been followed. With a scene nothing does so all the time.
    private long _motionTime;
    // How many times it may still be made anew after a fault of the graphics card.
    private int _sceneRetries = 2;
    private bool _followsWidth;
    private (TimeSpan Position, bool IsPlaying)? _playback;

    public RetainedLyricsControl()
    {
        IsHitTestVisible = false;
        Children.Add(_lineCanvas);
        SizeChanged += (_, _) =>
        {
            TurnCanvas();
            UpdateLineWidths();
            UpdateShownWidth(false);
            UpdateClip();
            RedrawScene();
        };
        LayoutUpdated += (_, _) => PlaceScene();
        Loaded += OnLoaded;
        _revealTimer.Tick += (_, _) =>
        {
            // The frames of moving lines advance it too.
            if (!_isRenderingSubscribed)
            {
                AdvanceReveal();
            }
        };
        Unloaded += OnUnloaded;
    }

    public MediaBrush HighlightBrush { get; set; } = MediaBrushes.HotPink;
    public SolidColorBrush SecondaryBrush { get; private set; } = MediaBrushes.White;
    public MediaBrush StrokeBrush { get; set; } = MediaBrushes.DarkRed;

    /// <summary>
    /// Reads the lyric position each frame while a word-timed line is being
    /// sung, so the fill moves smoothly between the overlay's line updates.
    /// </summary>
    public Func<TimeSpan>? PlaybackPositionSource { get; set; }

    private bool IsVertical => _appearance.Vertical;

    /// <summary>The room for a line, from its beginning to its end.</summary>
    private double LineRoom => IsVertical ? ActualHeight : ActualWidth;

    /// <summary>The width of the lines on screen (the height of vertical ones). It follows
    /// them while they move.</summary>
    public double ShownWidth => _widthSpring.CurrentPosition;

    public event EventHandler? ShownWidthChanged;

    /// <summary>The width of the widest line, shown or not.</summary>
    public double WidestLine => _lines.Count == 0
        ? 0
        : _lines.Max(visual => visual.Highlight.NaturalWidth) * LargestScale;

    // Without a next line, its size does not matter.
    private double LargestScale => _appearance.SingleLine ? 1 : Math.Max(1, _futureLineScale);

    /// <summary>For vertical lyrics this is the width.</summary>
    public double PreferredViewportHeight =>
        _lineSlotHeight * RowCount
        + DefaultViewportBottomPadding
        + AdditionalViewportBottomPadding;

    public void ApplyAppearance(LyricsAppearanceSettings settings)
    {
        _wordMotionEnabled = settings.WordMotionEnabled;
        foreach (var visual in _lines)
        {
            foreach (var layer in visual.Layers)
            {
                layer.WordMotionEnabled = _wordMotionEnabled;
            }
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
                // To the lower right on the screen, whichever way the text runs.
                Direction = settings.Vertical ? 45 : 315,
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
            if (visual.Secondary is { } secondary)
            {
                ApplyAppearance(secondary, SecondaryBrush, visual.Language);
            }

            if (visual.Glow is { } glow)
            {
                ApplyAppearance(glow, HighlightBrush, visual.Language);
                glow.Shadow = null;
            }

            ApplyAppearance(visual.Dots);
        }

        UpdateLineLayout();
        TurnCanvas();
        UpdateLineWidths();
        UpdateClip();
        ApplyCurrentVisualState();
        RedrawScene();
    }

    private void UpdateClip()
    {
        var room = _currentFontSize * GlowRoom;
        Clip = new RectangleGeometry(IsVertical
            ? new Rect(_appearance.IsMirrored ? -room : 0, 0, ActualWidth + room, ActualHeight)
            : new Rect(0, -room, ActualWidth, ActualHeight + room));
    }

    // The rows begin at the right side, or end at the left one.
    private void TurnCanvas() => _lineCanvas.RenderTransform = IsVertical
        ? new MatrixTransform(0, 1, -1, 0, _appearance.IsMirrored ? RowCount * _lineSlotHeight : ActualWidth, 0)
        : Transform.Identity;

    private int RowCount => _appearance.SingleLine ? 1 : 2;

    /// <param name="position">In mirrored lyrics the first row is the last one.</param>
    private double OffsetOf(double position) => _appearance.IsMirrored
        ? (RowCount - 1) * _lineSlotHeight - position
        : position;

    private void SetOffset(LineVisual visual, double position) => visual.Offset.Y = OffsetOf(position);

    public void SetLines(IEnumerable<LyricsDisplayLine> lines)
    {
        var materializedLines = lines.ToArray();
        StopAnimations();
        foreach (var visual in _lines)
        {
            RemoveScene(visual);
        }

        _lineCanvas.Children.Clear();
        _lines.Clear();
        _stage = null;
        _playback = null;
        StopReveal();
        _hasFurigana = materializedLines.Any(line =>
            line.FuriganaSegments?.Any(segment => segment.HasReading) == true);
        RecalculateLineSlotHeight();
        TurnCanvas();

        foreach (var line in materializedLines)
        {
            var visual = CreateLineVisual(line);
            _lineCanvas.Children.Add(visual.Container);
            _lines.Add(visual);
        }

        UpdateLineWidths();
    }

    public void ShowMessage(string message, LyricsLanguage language = LyricsLanguage.Unknown)
    {
        SetLines([new LyricsDisplayLine(message, language)]);
        ShowIndex(0, false);
    }

    /// <summary>Shows one line as the current one and the line after it as the
    /// preview, unless there is only one row.</summary>
    public void ShowIndex(int index, bool animate) => ShowStage(
        new LyricsStage(
            TimeSpan.Zero, index, !_appearance.SingleLine && index + 1 < _lines.Count ? index + 1 : -1, false),
        animate);

    public void ShowStage(LyricsStage stage, bool animate)
    {
        if (stage.Top < 0 || stage.Top >= _lines.Count || stage.Bottom >= _lines.Count
            || stage == _stage)
        {
            return;
        }

        FollowMotion();
        var previous = _stage;
        var shouldAnimate = animate && previous is not null;
        var newest = NewestSung(stage);
        var isForward = previous is null || newest >= NewestSung(previous);
        _stage = stage;
        StopReveal();
        for (var index = 0; index < _lines.Count; index++)
        {
            var visual = _lines[index];
            var placement = PlacementOf(stage, index);
            var before = visual.Placement;
            visual.Placement = placement;
            // The line after the shown ones is laid out ahead of time.
            SetVisible(
                visual,
                placement != LinePlacement.None || before != LinePlacement.None || index == Math.Max(newest, stage.Bottom) + 1);
            if (placement == LinePlacement.None)
            {
                if (before == LinePlacement.None)
                {
                    visual.Glow?.ClearGlow();
                }

                Leave(visual, before, isForward, shouldAnimate);
                SetRevealState(visual, index < newest ? RevealState.Sung : RevealState.Rest);
                MoveScene(visual);
                continue;
            }

            if (before == LinePlacement.None)
            {
                MoveTo(visual, EntryPosition(placement, isForward), false);
            }

            MoveTo(visual, RowPosition(placement), shouldAnimate);
            AnimateScale(visual, TargetScale(placement), shouldAnimate);
            AnimateText(visual, placement, shouldAnimate, OpacityDuration);
            AnimateDots(visual, 1, shouldAnimate, OpacityDuration);
            if (!IsSung(placement))
            {
                SetRevealState(visual, RevealState.Rest);
            }
            else if (!IsSung(before))
            {
                SetRevealState(visual, RevealState.Unsung);
            }

            MoveScene(visual);
        }

        UpdateShownWidth(shouldAnimate);
        InvalidateVisual();
    }

    private void UpdateShownWidth(bool animate)
    {
        if (_stage is not { } stage)
        {
            return;
        }

        var target = Math.Max(WidthOf(stage.Top), stage.Bottom < 0 ? 0 : WidthOf(stage.Bottom));
        if (animate && (_scene is null || FollowsWidth))
        {
            _widthSpring.SetTargetPosition(target);
            EnsureRendering();
        }
        else if (target != ShownWidth || !_widthSpring.IsSettled)
        {
            _widthSpring.SetPosition(target);
            ShownWidthChanged?.Invoke(this, EventArgs.Empty);
        }

        double WidthOf(int index)
        {
            var visual = _lines[index];
            var available = LineRoom > 0 ? Math.Max(0, LineRoom - 2 * TextMargin) : double.PositiveInfinity;
            return Math.Min(visual.Highlight.NaturalWidth, available) * TargetScale(visual.Placement);
        }
    }

    internal int LineCount => _lines.Count;

    /// <summary>Whether frames or timer steps are being requested.</summary>
    internal bool IsAnimating => _isRenderingSubscribed || _revealTimer.IsEnabled;

    /// <summary>How a line is shown at this moment.</summary>
    internal LineState GetLineState(int index)
    {
        FollowMotion();
        var visual = _lines[index];
        return new LineState(
            visual.Placement,
            visual.OffsetSpring.CurrentPosition / _lineSlotHeight,
            visual.ScaleSpring.CurrentPosition,
            visual.Highlight.Opacity,
            visual.Container.Visibility == Visibility.Visible,
            visual.Highlight,
            visual.Glow,
            visual.Dots,
            visual.Scene);
    }

    /// <param name="Row">Vertical position in rows: 0 upper, 1 lower.</param>
    internal sealed record LineState(
        LinePlacement Placement,
        double Row,
        double Scale,
        double Opacity,
        bool IsVisible,
        KaraokeTextControl Highlight,
        KaraokeTextControl? Glow,
        InterludeDotsControl? Dots,
        LineScene? Scene);

    private static int NewestSung(LyricsStage stage) =>
        stage.BottomIsSung ? Math.Max(stage.Top, stage.Bottom) : stage.Top;

    private static LinePlacement PlacementOf(LyricsStage stage, int index) =>
        index == stage.Top ? LinePlacement.Top
        : index != stage.Bottom ? LinePlacement.None
        : stage.BottomIsSung ? LinePlacement.Bottom
        : LinePlacement.Preview;

    private static bool IsSung(LinePlacement placement) =>
        placement is LinePlacement.Top or LinePlacement.Bottom;

    private double RowPosition(LinePlacement placement) =>
        placement == LinePlacement.Top ? 0 : _lineSlotHeight;

    private double EntryPosition(LinePlacement placement, bool isForward) => placement switch
    {
        LinePlacement.Top => _lineSlotHeight * (isForward ? DirectEntryOffset : -1),
        _ => _lineSlotHeight * 2
    };

    private double TargetScale(LinePlacement placement) =>
        placement == LinePlacement.Preview ? _futureLineScale : 1;

    /// <summary>
    /// A line without word timing has a layer for each look, and one fades into the
    /// other. Word-timed text has both looks itself: the words not sung yet look like
    /// the next line.
    /// </summary>
    private void AnimateText(LineVisual visual, LinePlacement placement, bool animate, Duration duration)
    {
        var highlighted = IsSung(placement) ? _currentOpacity : 0;
        if (visual.Secondary is { } secondary)
        {
            Fade(visual, LineLayer.Secondary, secondary, placement == LinePlacement.Preview ? _futureLineOpacity : 0, animate, duration);
            Fade(visual, LineLayer.Highlight, visual.Highlight, highlighted, animate, duration);
        }
        else
        {
            Fade(visual, LineLayer.Highlight, visual.Highlight, placement == LinePlacement.None ? 0 : 1, animate, duration);
        }

        // The light belongs to the sung text.
        if (visual.Glow is { } glow)
        {
            Fade(visual, LineLayer.Glow, glow, highlighted, animate, duration);
        }
    }

    private void Leave(LineVisual visual, LinePlacement before, bool isForward, bool animate)
    {
        var duration = OpacityDuration;
        if (before == LinePlacement.Top)
        {
            MoveTo(visual, isForward ? -_lineSlotHeight : _lineSlotHeight, animate);
        }
        else if (before != LinePlacement.None)
        {
            MoveTo(visual, isForward ? _lineSlotHeight : _lineSlotHeight * 2, animate);
            duration = ReplacedOpacityDuration;
        }

        if (before != LinePlacement.None)
        {
            // Below full size only where the line moves away as it fades.
            AnimateScale(visual, before == LinePlacement.Preview ? _futureLineScale : 0.96, animate);
        }

        AnimateText(visual, LinePlacement.None, animate, duration);
        AnimateDots(visual, 0, animate, duration);
    }

    private void AnimateDots(LineVisual visual, double opacity, bool animate, Duration duration)
    {
        if (visual.Dots is { } dots)
        {
            Fade(visual, LineLayer.Dots, dots, opacity, animate, duration);
        }
    }

    private void Fade(LineVisual visual, LineLayer layer, UIElement element, double opacity, bool animate, Duration duration)
    {
        AnimateOpacity(element, opacity, animate && _scene is null, duration);
        visual.Scene?.Fade(layer, opacity, animate ? duration.TimeSpan : null);
    }

    private enum RevealState
    {
        Rest,
        Unsung,
        Sung
    }

    private static void SetRevealState(LineVisual visual, RevealState state)
    {
        if (state != visual.Reveal)
        {
            visual.Reveal = state;
            ShowReveal(visual);
        }

        if (state != RevealState.Sung)
        {
            visual.Dots?.Reset();
        }

        if (!visual.Highlight.HasWordTiming)
        {
            return;
        }

        foreach (var layer in visual.Layers)
        {
            switch (state)
            {
                // Sung lines stay as they are while they fade out.
                case RevealState.Sung:
                    layer.CompleteReveal();
                    break;
                case RevealState.Unsung:
                    layer.ResetReveal();
                    break;
                default:
                    layer.ClearReveal();
                    break;
            }
        }
    }

    // Only lines that can be on screen take part in layout and rendering.
    private void SetVisible(LineVisual visual, bool isVisible)
    {
        var visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
        if (visual.Container.Visibility != visibility)
        {
            visual.Container.Visibility = visibility;
            KeepPictures(visual);
        }

        if (!isVisible)
        {
            RemoveScene(visual);
        }
        else if (visual.Placement != LinePlacement.None)
        {
            EnsureScene(visual);
        }
        else if (_scene is not null)
        {
            // When there is time for it.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (visual.Container.Visibility == Visibility.Visible && _lines.Contains(visual))
                {
                    EnsureScene(visual);
                }
            });
        }
    }

    /// <summary>
    /// Advances the word-by-word fill of the lines being sung. Called with the
    /// lyric position on every overlay update; while playing, the fill then keeps moving
    /// by itself until the last word ends.
    /// </summary>
    public void UpdatePlayback(TimeSpan position, bool isPlaying)
    {
        CheckScene();
        _playback = (position, isPlaying);
        if (_revealTimer.IsEnabled && isPlaying && PlaybackPositionSource is not null)
        {
            // It goes on by itself, more often than this is called.
            return;
        }

        if (RevealSungLines(position) && isPlaying)
        {
            _revealAnimating = true;
            if (_isLoaded)
            {
                _revealTimer.Start();
            }
        }
        else
        {
            StopReveal();
        }
    }

    // ---- The scene ----

    /// <summary>Has Windows draw the lyrics over the content of the window this is in.</summary>
    /// <returns>Whether it can.</returns>
    internal bool UseScene(Window window)
    {
        _sceneWindow = window;
        StopRendering();
        StopReveal();
        StopAnimations();
        _scene = LyricsScene.TryCreate(window);
        _lineCanvas.Visibility = _scene is null ? Visibility.Visible : Visibility.Collapsed;
        ApplyCurrentVisualState();
        PlaceScene();
        RedrawScene();
        InvalidateVisual();
        return _scene is not null;
    }

    /// <summary>Goes back to drawing with WPF.</summary>
    internal void LeaveScene()
    {
        if (_scene is not { } scene)
        {
            return;
        }

        foreach (var visual in _lines)
        {
            RemoveScene(visual);
        }

        _scene = null;
        try
        {
            scene.Dispose();
        }
        catch (COMException)
        {
            // It may be broken already.
        }

        _lineCanvas.Visibility = Visibility.Visible;
        ApplyCurrentVisualState();
        InvalidateVisual();
    }

    /// <summary>Whether Windows draws the lyrics.</summary>
    internal bool HasScene => _scene is not null;

    /// <summary>Whether the lyrics of a scene are seen: it does not follow the opacity of
    /// the window.</summary>
    internal bool IsSceneVisible
    {
        set
        {
            if (_scene is not null)
            {
                _scene.IsVisible = value;
            }
        }
    }

    /// <summary>Whether <see cref="ShownWidth"/> has to move with the lines, because
    /// something on screen depends on it. With a scene that would be the only work left.</summary>
    internal bool FollowsWidth
    {
        get => _followsWidth;
        set
        {
            _followsWidth = value;
            if (!value && _scene is not null && !_widthSpring.IsSettled)
            {
                _widthSpring.SetPosition(_widthSpring.TargetPosition);
                ShownWidthChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void CheckScene()
    {
        if (_scene?.Device.IsLost == true)
        {
            // The graphics driver was updated or had to start again.
            PlaybackDiagnostics.Write("ui.scene-lost");
            LeaveScene();
            if (_sceneRetries-- > 0)
            {
                UseScene(_sceneWindow!);
            }
        }
    }

    private void PlaceScene()
    {
        if (_scene is not null && _sceneWindow is { } window && IsDescendantOf(window))
        {
            _scene.Place(
                new Rect(TranslatePoint(default, window), RenderSize),
                Clip?.Bounds ?? new Rect(RenderSize),
                _lineCanvas.RenderTransform.Value);
        }
    }

    // Everything about the lines may have changed.
    private void RedrawScene()
    {
        if (_scene is null)
        {
            return;
        }

        PlaceScene();
        foreach (var visual in _lines)
        {
            RemoveScene(visual);
            if (visual.Container.Visibility == Visibility.Visible)
            {
                EnsureScene(visual);
            }
        }

        if (_playback is { } playback)
        {
            RevealSungLines(playback.IsPlaying ? PlaybackPositionSource?.Invoke() ?? playback.Position : playback.Position);
        }

        InvalidateVisual();
    }

    private void RemoveScene(LineVisual visual)
    {
        if (visual.Scene is { } line)
        {
            _scene?.Remove(line);
            line.Dispose();
            visual.Scene = null;
        }
    }

    private void EnsureScene(LineVisual visual)
    {
        if (_scene is null || visual.Scene is not null || LineRoom <= 0)
        {
            return;
        }

        LineScene line;
        try
        {
            line = new LineScene(
                _scene,
                visual.Highlight,
                visual.Secondary,
                visual.Dots,
                new System.Windows.Size(LineRoom, _lineSlotHeight),
                LineMargin,
                _appearance.SingleLine ? 1 : _futureLineScale);
        }
        catch (Exception exception) when (exception is COMException or OutOfMemoryException or ArgumentException)
        {
            // The graphics card fails or has no room left. WPF can do without it.
            PlaybackDiagnostics.Write("ui.scene-error", new { type = exception.GetType().FullName, exception.Message });
            LeaveScene();
            return;
        }

        visual.Scene = line;
        foreach (var (layer, element) in new (LineLayer, UIElement?)[]
        {
            (LineLayer.Highlight, visual.Highlight), (LineLayer.Secondary, visual.Secondary),
            (LineLayer.Glow, visual.Glow), (LineLayer.Dots, visual.Dots)
        })
        {
            if (element is not null)
            {
                line.Fade(layer, element.Opacity, null);
            }
        }

        MoveScene(visual);
        ShowReveal(visual);
        _scene.Add(line);
    }

    // Hands the way the springs go from here on to the line.
    private void MoveScene(LineVisual visual)
    {
        if (visual.Scene is not { } line)
        {
            return;
        }

        var isPreview = visual.Placement == LinePlacement.Preview;
        if (visual.OffsetSpring.IsSettled && visual.ScaleSpring.IsSettled)
        {
            line.Place(OffsetOf(visual.OffsetSpring.CurrentPosition), visual.ScaleSpring.CurrentPosition, isPreview);
        }
        else
        {
            // As short as possible: see LineScene. A line that leaves is gone when it has faded.
            var longest = visual.Placement == LinePlacement.None ? OpacityDuration.TimeSpan.TotalSeconds : 5;
            line.Move(
                visual.OffsetSpring.Sample(0.04, 0.12, longest, OffsetOf),
                visual.ScaleSpring.Sample(0.0002, 0.0006, longest, scale => scale),
                isPreview);
        }
    }

    private static void ShowReveal(LineVisual visual)
    {
        if (visual.Reveal == RevealState.Sung)
        {
            visual.Scene?.Complete();
        }
        else
        {
            visual.Scene?.Rest();
        }
    }

    // Nothing moves the springs while the scene moves the lines.
    private void FollowMotion()
    {
        if (_scene is null)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var delta = Stopwatch.GetElapsedTime(_motionTime, now).TotalSeconds;
        _motionTime = now;
        foreach (var visual in _lines)
        {
            visual.OffsetSpring.Update(delta);
            visual.ScaleSpring.Update(delta);
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (_scene is null || _stage is null)
        {
            return;
        }

        // Windows gives the pointer to a window only where WPF has drawn something. This
        // cannot be seen, but the lyrics can be pointed at.
        drawingContext.PushTransform(_lineCanvas.RenderTransform);
        foreach (var visual in _lines.Where(visual => visual.Placement != LinePlacement.None))
        {
            var width = Math.Min(visual.Highlight.NaturalWidth * TargetScale(visual.Placement), LineRoom);
            drawingContext.DrawRectangle(
                BarelyThere,
                null,
                new Rect((LineRoom - width) / 2, OffsetOf(RowPosition(visual.Placement)), width, _lineSlotHeight));
        }

        drawingContext.Pop();
    }

    private static readonly SolidColorBrush BarelyThere = CreateBrush("#01000000");

    /// <returns>Whether any word is still to be sung or settling.</returns>
    private bool RevealSungLines(TimeSpan position)
    {
        if (_stage is not { } stage)
        {
            return false;
        }

        var continues = Reveal(stage.Top);
        return (stage.BottomIsSung && Reveal(stage.Bottom)) || continues;

        bool Reveal(int index)
        {
            var visual = _lines[index];
            if (_scene is not null)
            {
                return visual.Scene?.Reveal(position) == true;
            }

            if (visual.Dots is { } dots)
            {
                dots.Show(position);
                return position < dots.End;
            }

            if (!visual.Highlight.HasWordTiming)
            {
                return false;
            }

            foreach (var layer in visual.Layers)
            {
                layer.SetReveal(position);
            }

            return position < visual.Highlight.MotionEnd;
        }
    }

    private void StopReveal()
    {
        _revealAnimating = false;
        _revealTimer.Stop();
    }

    private void AdvanceReveal()
    {
        if (!_revealAnimating || PlaybackPositionSource is not { } positionSource
            || !RevealSungLines(positionSource()))
        {
            StopReveal();
        }
    }

    private LineVisual CreateLineVisual(LyricsDisplayLine line)
    {
        var scale = new ScaleTransform(0.96, 0.96);
        var offset = new TranslateTransform();
        var container = new Grid
        {
            Height = _lineSlotHeight,
            RenderTransform = new TransformGroup { Children = { scale, offset } },
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        var highlight = CreateTextLayer(
            line.Text,
            HighlightBrush,
            line.Language,
            line.FuriganaSegments);
        KaraokeTextControl? secondary = null;
        KaraokeTextControl? glow = null;
        KaraokeTextControl[] layers;
        if (line.Words is { Count: > 0 })
        {
            glow = CreateTextLayer(
                line.Text,
                HighlightBrush,
                line.Language,
                line.FuriganaSegments,
                RevealPart.Glow);
            glow.Shadow = null;
            layers = [highlight, glow];
        }
        else
        {
            secondary = CreateTextLayer(
                line.Text,
                SecondaryBrush,
                line.Language,
                line.FuriganaSegments);
            layers = [secondary, highlight];
        }

        foreach (var layer in layers)
        {
            layer.Opacity = 0;
            layer.Words = line.Words;
            layer.WordMotionEnabled = _wordMotionEnabled;
            container.Children.Add(layer);
        }

        InterludeDotsControl? dots = null;
        if (line.Interlude is { } interlude)
        {
            dots = new InterludeDotsControl(interlude.Start, interlude.End) { Opacity = 0 };
            ApplyAppearance(dots);
            container.Children.Add(dots);
        }

        return new LineVisual(
            container,
            highlight,
            secondary,
            glow,
            layers,
            dots,
            scale,
            CreateScaleSpring(0.96),
            offset,
            new SpringValue(0, 0.9, Math.Sqrt(170) * 2.2, 170),
            line.Language);
    }

    private KaraokeTextControl CreateTextLayer(
        string text,
        MediaBrush baseBrush,
        LyricsLanguage language,
        IReadOnlyList<FuriganaSegment>? furiganaSegments,
        RevealPart part = RevealPart.Text)
    {
        var layer = new KaraokeTextControl
        {
            RevealPart = part,
            Text = text,
            FuriganaSegments = furiganaSegments,
            Margin = new Thickness(LineMargin, 0, LineMargin, 0),
            IsHitTestVisible = false
        };
        ApplyAppearance(layer, baseBrush, language);
        return layer;
    }

    private void ApplyAppearance(
        KaraokeTextControl text,
        MediaBrush baseBrush,
        LyricsLanguage language)
    {
        text.IsVertical = IsVertical;
        text.FontSize = _currentFontSize;
        text.FontFamily = ResolveFontFamily(language);
        text.TextCulture = ResolveCulture(language);
        text.BaseBrush = baseBrush;
        text.SetUnsungLook(SecondaryBrush.Color, _currentOpacity, _futureLineOpacity);
        text.StrokeBrush = StrokeBrush;
        text.StrokeThickness = _strokeThickness;
        text.Shadow = _textEffect;
    }

    private void ApplyAppearance(InterludeDotsControl? dots)
    {
        if (dots is null)
        {
            return;
        }

        dots.Effect = _textEffect;
        dots.ApplyAppearance(
            _currentFontSize,
            SecondaryBrush,
            _futureLineOpacity,
            HighlightBrush,
            _currentOpacity,
            _strokeThickness > 0 ? new System.Windows.Media.Pen(StrokeBrush, _strokeThickness) : null);
    }

    private MediaFontFamily ResolveFontFamily(LyricsLanguage language)
    {
        if (!_fontFamilies.TryGetValue(language, out var family))
        {
            family = LyricsFonts.Create(_appearance.GetFontFamily(language));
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
        var largestScale = LargestScale;
        var largestFontSize = _appearance.CurrentFontSize * largestScale;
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
        foreach (var visual in _lines)
        {
            if (visual.Placement == LinePlacement.None)
            {
                continue;
            }

            MoveTo(visual, RowPosition(visual.Placement), false);
            AnimateScale(visual, TargetScale(visual.Placement), false);
            AnimateText(visual, visual.Placement, false, OpacityDuration);
        }

        UpdateShownWidth(false);
    }

    private static SpringValue CreateScaleSpring(double value, double tolerance = 0.0001) =>
        new(value, 2, 25, 100, tolerance);

    private static SolidColorBrush CreateBrush(string value)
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
            visual.Container.Width = LineRoom;
        }
    }

    private void UpdateLineLayout()
    {
        foreach (var visual in _lines)
        {
            visual.Container.Height = _lineSlotHeight;
        }
    }

    /// <summary>Whether a line keeps pictures of itself, and how large they are.</summary>
    private static void KeepPictures(LineVisual visual)
    {
        // Twice as many pixels as shown, for sharp letters between two pixels too. A line
        // that changes its size has a picture for both.
        var (now, target) = (visual.ScaleSpring.CurrentPosition, visual.ScaleSpring.TargetPosition);
        var scale = visual.Container.Visibility != Visibility.Visible ? 0
            : visual.ScaleSpring.IsSettled ? 2 * target
            : 2 * Math.Sqrt(Math.Min(now, target) * Math.Max(now, target));
        foreach (var layer in visual.Layers)
        {
            layer.PictureScale = scale;
        }
    }

    private void MoveTo(LineVisual visual, double target, bool animate)
    {
        if (!animate)
        {
            visual.OffsetSpring.SetPosition(target);
            SetOffset(visual, target);
            return;
        }

        visual.OffsetSpring.SetTargetPosition(target);
        if (_scene is null)
        {
            EnsureRendering();
        }
        else
        {
            SetOffset(visual, target);
        }
    }

    private void AnimateScale(LineVisual visual, double target, bool animate)
    {
        if (!animate)
        {
            visual.ScaleSpring.SetPosition(target);
            visual.Scale.ScaleX = target;
            visual.Scale.ScaleY = target;
            KeepPictures(visual);
            return;
        }

        visual.ScaleSpring.SetTargetPosition(target);
        KeepPictures(visual);
        if (_scene is null)
        {
            EnsureRendering();
        }
        else
        {
            (visual.Scale.ScaleX, visual.Scale.ScaleY) = (target, target);
        }
    }

    private static void AnimateOpacity(
        UIElement element,
        double target,
        bool animate,
        Duration? duration = null)
    {
        var current = element.Opacity;
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = target;
        if (!animate || Math.Abs(current - target) < 0.001)
        {
            return;
        }

        element.BeginAnimation(OpacityProperty, CreateOpacityAnimation(
            current, target, duration ?? OpacityDuration));
    }

    private static DoubleAnimationUsingKeyFrames CreateOpacityAnimation(
        double from,
        double to,
        Duration duration)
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
            KeyTime.FromTimeSpan(duration.TimeSpan),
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
        if (!_widthSpring.IsSettled)
        {
            return false;
        }

        if (_scene is not null)
        {
            return true;
        }

        foreach (var visual in _lines)
        {
            if (!visual.ScaleSpring.IsSettled || !visual.OffsetSpring.IsSettled)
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

        foreach (var visual in _scene is null ? _lines : [])
        {
            if (!visual.OffsetSpring.IsSettled)
            {
                visual.OffsetSpring.Update(delta);
                SetOffset(visual, visual.OffsetSpring.CurrentPosition);
            }

            if (visual.ScaleSpring.IsSettled)
            {
                continue;
            }

            visual.ScaleSpring.Update(delta);
            var scale = visual.ScaleSpring.CurrentPosition;
            visual.Scale.ScaleX = scale;
            visual.Scale.ScaleY = scale;
            if (visual.ScaleSpring.IsSettled)
            {
                KeepPictures(visual);
            }
        }

        if (!_widthSpring.IsSettled)
        {
            _widthSpring.Update(delta);
            ShownWidthChanged?.Invoke(this, EventArgs.Empty);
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
                activeIndex = _stage?.Top ?? -1,
                activeOffset = _stage is { } shown ? _lines[shown.Top].OffsetSpring.CurrentPosition : 0
            });
        }
    }

    private void WriteVisualDiagnostics()
    {
        if (!PlaybackDiagnostics.Enabled || _stage is not { } stage)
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
        var active = _lines[stage.Top];
        var previous = stage.Top > 0 ? _lines[stage.Top - 1] : null;
        var next = stage.Bottom >= 0 ? _lines[stage.Bottom] : null;
        PlaybackDiagnostics.Write("ui.visual-frame", new
        {
            activeIndex = stage.Top,
            activeText = active.Highlight.Text,
            bottomIsSung = stage.BottomIsSung,
            activeOffset = active.OffsetSpring.CurrentPosition,
            activeHighlightOpacity = active.Highlight.Opacity,
            activeSecondaryOpacity = active.Secondary?.Opacity ?? 0,
            activeScale = active.Scale.ScaleX,
            previousHighlightOpacity = previous?.Highlight.Opacity ?? 0,
            previousScale = previous?.Scale.ScaleX ?? 0,
            nextSecondaryOpacity = (next?.Secondary ?? next?.Highlight)?.Opacity ?? 0,
            nextScale = next?.Scale.ScaleX ?? 0
        });
    }

    private void StopAnimations()
    {
        foreach (var visual in _lines)
        {
            foreach (var layer in visual.Layers)
            {
                layer.BeginAnimation(OpacityProperty, null);
            }

            visual.Dots?.BeginAnimation(OpacityProperty, null);
        }
    }

    private sealed record LineVisual(
        Grid Container,
        KaraokeTextControl Highlight,
        // As the next line. Only for text without word timing.
        KaraokeTextControl? Secondary,
        // Only for text with it.
        KaraokeTextControl? Glow,
        // The ones above, from the bottom up.
        KaraokeTextControl[] Layers,
        InterludeDotsControl? Dots,
        ScaleTransform Scale,
        SpringValue ScaleSpring,
        TranslateTransform Offset,
        SpringValue OffsetSpring,
        LyricsLanguage Language)
    {
        public LinePlacement Placement { get; set; }
        public RevealState Reveal { get; set; }
        public LineScene? Scene { get; set; }
    }

    internal enum LinePlacement
    {
        None,
        // Sung, in the upper row.
        Top,
        // Sung at the same time as the upper row.
        Bottom,
        // The next line, small, in the lower row.
        Preview
    }

    /// <summary>
    /// Analytic damped spring that preserves velocity when its target changes.
    /// Its solver and parameter behavior mirror AMLL's lyric transform spring.
    /// </summary>
    private sealed class SpringValue(
        double currentPosition,
        double mass,
        double damping,
        double stiffness,
        double tolerance = 0.0001)
    {
        public double CurrentPosition { get; private set; } = currentPosition;
        public double TargetPosition { get; private set; } = currentPosition;
        private double Velocity { get; set; }

        public bool IsSettled =>
            Math.Abs(TargetPosition - CurrentPosition) < tolerance
            && Math.Abs(Velocity) < tolerance;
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

        /// <summary>The way from here to the target.</summary>
        /// <param name="accuracy">How far the track may be from it.</param>
        /// <param name="rest">What is left at the end, too little to see.</param>
        /// <param name="longest">In seconds.</param>
        public Track Sample(double accuracy, double rest, double longest, Func<double, double> convert)
        {
            const double step = 1 / 120d;
            var track = new Track(accuracy);
            var spring = (SpringValue)MemberwiseClone();
            track.Add(0, convert(spring.CurrentPosition));
            var time = step;
            for (; time < longest && !spring.IsWithin(rest); time += step)
            {
                spring.Update(step);
                track.Add(time, convert(spring.CurrentPosition));
            }

            if (spring.IsWithin(rest))
            {
                track.Add(time, convert(TargetPosition));
            }

            return track;
        }

        private bool IsWithin(double distance) =>
            Math.Abs(TargetPosition - CurrentPosition) < distance && Math.Abs(Velocity) < 10 * distance;

        public void Update(double delta)
        {
            if (IsSettled)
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

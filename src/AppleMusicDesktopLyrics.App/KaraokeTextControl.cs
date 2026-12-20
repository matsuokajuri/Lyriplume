using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace AppleMusicDesktopLyrics.App;

public enum RevealPart
{
    Text,
    // Only the light on the words being sung.
    Glow
}

public sealed class KaraokeTextControl : FrameworkElement
{
    private const double RubyFontScale = 0.42;
    // Space between furigana and kanji as seen, relative to the font size.
    private const double RubyGapRatio = 0.2;
    // Soft edge of the word-by-word fill, relative to the font size.
    private const double RevealFeatherRatio = 0.35;
    // The fill goes this far past a word where there is room, as slanted letters and
    // outlines do.
    private const double RevealOverhang = 0.15;
    private const double MinimumRevealStep = 0.3;
    // Room on each side of the text, for its outline and glow.
    private const double SidePadding = 8;
    // A line without word timing gets no smaller than this to fit.
    private const double MinimumFit = 0.5;
    // Word motion: how far a sung word rises (relative to the font size) and how
    // much it swells while sung. With the swell it goes slightly out of focus.
    private const double RiseRatio = 0.07;
    private const double SwellScale = 0.06;
    private const double SoftFocusRatio = 0.011;
    private readonly VisualCollection _pieceVisuals;
    private IReadOnlyList<FuriganaSegment>? _furiganaSegments;
    private IReadOnlyList<LyricWord>? _words;
    private (double Left, double Right)[]? _wordBounds;
    private PieceVisual[]? _pieces;
    private RevealState _revealState = RevealState.Rest;
    private TimeSpan _revealPosition;
    // The color of the words, which changes where the sung part ends.
    private LinearGradientBrush? _fill;
    private (double From, double To) _revealed = (double.NaN, double.NaN);
    private double _fit = 1;
    private bool _wordMotionEnabled = true;
    private double? _naturalWidth;
    private Color _unsungColor = Colors.White;
    private double _unsungOpacity = 1;

    public KaraokeTextControl()
    {
        _pieceVisuals = new VisualCollection(this);
    }

    private enum RevealState
    {
        // Not the current line: nothing sung, words at rest.
        Rest,
        // Current line, sung up to the reveal position.
        Singing,
        // Already sung: whole text, every word risen.
        Sung
    }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(KaraokeTextControl),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize),
        typeof(double),
        typeof(KaraokeTextControl),
        new FrameworkPropertyMetadata(
            31d,
            FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = DependencyProperty.Register(
        nameof(FontFamily),
        typeof(FontFamily),
        typeof(KaraokeTextControl),
        new FrameworkPropertyMetadata(
            new FontFamily("Microsoft YaHei UI"),
            FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontWeightProperty = DependencyProperty.Register(
        nameof(FontWeight),
        typeof(FontWeight),
        typeof(KaraokeTextControl),
        new FrameworkPropertyMetadata(
            FontWeights.SemiBold,
            FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextCultureProperty = DependencyProperty.Register(
        nameof(TextCulture),
        typeof(CultureInfo),
        typeof(KaraokeTextControl),
        new FrameworkPropertyMetadata(
            CultureInfo.CurrentUICulture,
            FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaseBrushProperty = DependencyProperty.Register(
        nameof(BaseBrush),
        typeof(Brush),
        typeof(KaraokeTextControl),
        new FrameworkPropertyMetadata(
            Brushes.White,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(
        nameof(StrokeBrush),
        typeof(Brush),
        typeof(KaraokeTextControl),
        new FrameworkPropertyMetadata(
            new SolidColorBrush(Color.FromArgb(210, 71, 30, 42)),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness),
        typeof(double),
        typeof(KaraokeTextControl),
        new FrameworkPropertyMetadata(1.35d, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public CultureInfo TextCulture
    {
        get => (CultureInfo)GetValue(TextCultureProperty);
        set => SetValue(TextCultureProperty, value);
    }

    public Brush BaseBrush
    {
        get => (Brush)GetValue(BaseBrushProperty);
        set => SetValue(BaseBrushProperty, value);
    }

    public Brush StrokeBrush
    {
        get => (Brush)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public IReadOnlyList<FuriganaSegment>? FuriganaSegments
    {
        get => _furiganaSegments;
        set
        {
            _furiganaSegments = value;
            _naturalWidth = null;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// Per-word timing of <see cref="Text"/>. When set, each word is drawn as its
    /// own layer so it can move, and <see cref="SetReveal"/> shows only the part
    /// of the line sung by a given playback position.
    /// </summary>
    public IReadOnlyList<LyricWord>? Words
    {
        get => _words;
        set
        {
            _words = value is { Count: > 0 } ? value : null;
            _naturalWidth = null;
            ClearPieces();
            InvalidateVisual();
            ApplyReveal();
        }
    }

    /// <summary>What this layer of a word-timed line shows: the text, or (for the one
    /// on top) the light.</summary>
    public RevealPart RevealPart { get; init; } = RevealPart.Text;

    /// <summary>How the words not sung yet look. <see cref="BaseBrush"/> and the first
    /// opacity are for the sung ones.</summary>
    public void SetUnsungLook(Color color, double sungOpacity, double unsungOpacity)
    {
        (_unsungColor, SungOpacity, _unsungOpacity) = (color, sungOpacity, unsungOpacity);
        InvalidateVisual();
    }

    internal double SungOpacity { get; private set; } = 1;

    /// <summary>Whether sung words rise, swell and glow.</summary>
    public bool WordMotionEnabled
    {
        get => _wordMotionEnabled;
        set
        {
            _wordMotionEnabled = value;
            ApplyMotion();
        }
    }

    public bool HasWordTiming => _words is not null;

    /// <summary>The width of the text at its full size. With less room than this it
    /// is drawn smaller.</summary>
    public double NaturalWidth => _naturalWidth ??= string.IsNullOrWhiteSpace(Text)
        ? 0
        : CreateRubyLayouts(Segments, Typeface, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            .Sum(layout => layout.Width);

    public TimeSpan WordsEnd => _words is null ? TimeSpan.Zero : WordReveal.End(_words);

    /// <summary>When the last word's motion has settled.</summary>
    public TimeSpan MotionEnd => WordsEnd + (_wordMotionEnabled ? WordMotion.Afterglow : TimeSpan.Zero);

    /// <summary>Shows the part of the line sung by <paramref name="position"/>.</summary>
    public void SetReveal(TimeSpan position) => SetRevealState(RevealState.Singing, position);

    /// <summary>Shows nothing sung yet (the line has just become current).</summary>
    public void ResetReveal() => SetRevealState(RevealState.Singing, TimeSpan.MinValue);

    /// <summary>Shows the line as sung: whole text, every word risen.</summary>
    public void CompleteReveal() => SetRevealState(RevealState.Sung, TimeSpan.Zero);

    /// <summary>Shows the line at rest: nothing sung, no word risen.</summary>
    public void ClearReveal() => SetRevealState(RevealState.Rest, TimeSpan.Zero);

    private void SetRevealState(RevealState state, TimeSpan position)
    {
        if (state == _revealState && position == _revealPosition)
        {
            return;
        }

        _revealState = state;
        _revealPosition = position;
        ApplyReveal();
        ApplyMotion();
    }

    /// <summary>How the separately moving pieces of the line are shown.</summary>
    internal IReadOnlyList<(WordPiece Piece, double Rise, double Scale, double Softness, double Glow)> PieceStates =>
        _pieces?.Select(piece => (
            piece.Piece, piece.Rise, piece.Scale, piece.Softness, piece.Glow?.Level ?? 0)).ToArray() ?? [];

    internal bool IsBeingSung => _revealState == RevealState.Singing;

    /// <summary>Where the sung part ends, or null when the line is not being
    /// sung.</summary>
    internal double? RevealEdge => IsBeingSung && _fill is not null
        ? (_revealed.From + _revealed.To) / 2
        : null;

    private Typeface Typeface => new(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal);

    private bool HasFurigana => FuriganaSegments is { Count: > 0 } segments
        && segments.Any(segment => segment.HasReading)
        && segments.Sum(segment => segment.Text.Length) == Text.Length;

    // The parts that are laid out next to each other.
    private IReadOnlyList<FuriganaSegment> Segments =>
        HasFurigana ? FuriganaSegments! : [new FuriganaSegment(Text, null)];

    protected override int VisualChildrenCount => _pieceVisuals.Count;

    protected override Visual GetVisualChild(int index) => _pieceVisuals[index];

    // Where the sung part ends. Until the layout is known (first render), nothing is
    // sung rather than the whole line for a moment.
    private (double X, double Softness) SungEdge => _words is null || _wordBounds is null
        ? (double.NegativeInfinity, 0)
        : WordReveal.Reveal(_words, _wordBounds, _revealPosition) ?? (double.NegativeInfinity, 0);

    private double RevealFeather => Math.Max(2, FontSize * RevealFeatherRatio);

    /// <summary>
    /// Colors the line up to where it is sung. The color changes within the text itself,
    /// so that also half transparent pixels, at the edges of the letters, get it. With
    /// the sung text over the other one, both would show there.
    /// </summary>
    private void ApplyReveal()
    {
        if (_fill is null)
        {
            return;
        }

        var (x, softness) = _revealState switch
        {
            RevealState.Rest => (double.NegativeInfinity, 0),
            RevealState.Sung => (double.PositiveInfinity, 0),
            _ => SungEdge
        };
        var feather = Math.Max(0.5, RevealFeather * softness);
        var edge = Math.Clamp(x, -2 * RevealFeather, ActualWidth + 2 * RevealFeather);
        var (from, to) = (edge - feather, edge + feather);
        // Sub-pixel moves (and pauses between words) do not need a new frame.
        if (Math.Abs(_revealed.From - from) < MinimumRevealStep && Math.Abs(_revealed.To - to) < MinimumRevealStep)
        {
            return;
        }

        _revealed = (from, to);
        // The words are drawn at their full size and then made to fit.
        _fill.StartPoint = new Point(from / _fit, 0);
        _fill.EndPoint = new Point(to / _fit, 0);
        if (OpacityMask is LinearGradientBrush mask)
        {
            mask.StartPoint = new Point(from, 0);
            mask.EndPoint = new Point(to, 0);
        }
    }

    private static LinearGradientBrush CreateRevealBrush(Color sung, Color unsung) =>
        new(sung, unsung, new Point(), new Point()) { MappingMode = BrushMappingMode.Absolute };

    private void ApplyMotion()
    {
        if (_pieces is null || _words is null)
        {
            return;
        }

        var riseDistance = FontSize * RiseRatio;
        if (_wordMotionEnabled && _revealState == RevealState.Sung)
        {
            // The line is leaving. A word that still swells or glows fades with it.
            foreach (var piece in _pieces)
            {
                piece.Move(riseDistance, piece.Scale);
            }

            return;
        }

        var edge = RevealPart == RevealPart.Glow ? SungEdge.X : 0;
        foreach (var piece in _pieces)
        {
            var (rise, emphasis, glow) = _wordMotionEnabled && _revealState == RevealState.Singing
                ? WordMotion.Evaluate(_words, piece.Piece, _revealPosition)
                : (0, 0, 0);
            piece.Move(rise * riseDistance, 1 + SwellScale * emphasis);
            piece.Soften(emphasis);
            piece.Glow?.Show(glow, edge / piece.Fit, RevealFeather / piece.Fit);
        }
    }

    /// <summary>Takes the light off a line that is no longer on screen.</summary>
    public void ClearGlow()
    {
        foreach (var piece in _pieces ?? [])
        {
            piece.Glow?.Show(0, 0, 0);
        }
    }

    private void ClearPieces()
    {
        _wordBounds = null;
        _pieces = null;
        _fill = null;
        _revealed = (double.NaN, double.NaN);
        OpacityMask = null;
        if (_pieceVisuals.Count > 0)
        {
            _pieceVisuals.Clear();
        }
    }

    private (double Left, double Right)[] MeasureWords(
        Func<int, int, Rect?> measureRange)
    {
        var bounds = new (double Left, double Right)[_words!.Count];
        var lastRight = 0d;
        for (var index = 0; index < bounds.Length; index++)
        {
            var word = _words[index];
            var start = Math.Clamp(word.TextStart, 0, Text.Length);
            var length = Math.Clamp(word.TextLength, 0, Text.Length - start);
            // Characters hidden by trimming have no bounds; such words complete
            // at the last visible position.
            if (length > 0 && measureRange(start, length) is { IsEmpty: false } rect)
            {
                bounds[index] = (rect.Left, rect.Right);
                lastRight = rect.Right;
            }
            else
            {
                bounds[index] = (lastRight, lastRight);
            }
        }

        return bounds;
    }

    private static (double Left, double Right)[] WithOverhang(double most, (double Left, double Right)[] bounds) =>
        [.. bounds.Select(word =>
        {
            // Half of the space before the next word, if there is one.
            var next = bounds.Where(other => other.Left >= word.Right - 0.01 && other.Right > word.Right)
                .Select(other => other.Left)
                .DefaultIfEmpty(double.PositiveInfinity)
                .Min();
            return (word.Left, word.Right + Math.Clamp((next - word.Right) / 2, 0, most));
        })];

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // Applying the settings again creates the same font family anew.
        if ((e.Property == TextProperty
                || e.Property == FontSizeProperty
                || e.Property == FontFamilyProperty
                || e.Property == FontWeightProperty
                || e.Property == TextCultureProperty)
            && !Equals(e.OldValue, e.NewValue))
        {
            _naturalWidth = null;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 340 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? FontSize * 1.8 : availableSize.Height;
        return new Size(Math.Max(0, width), Math.Max(0, height));
    }

    protected override void OnRender(System.Windows.Media.DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (string.IsNullOrWhiteSpace(Text) || ActualWidth <= 2 * SidePadding || ActualHeight <= 8)
        {
            ClearPieces();
            return;
        }

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = Typeface;
        if (_words is not null)
        {
            BuildWordPieces(pixelsPerDip, typeface);
            ApplyReveal();
            ApplyMotion();
            return;
        }

        ClearPieces();
        if (HasFurigana)
        {
            DrawWithFurigana(drawingContext, pixelsPerDip, typeface);
            return;
        }

        var formattedText = CreateFormattedText(
            Text,
            typeface,
            FontSize,
            pixelsPerDip);
        var availableWidth = ActualWidth - 2 * SidePadding;
        var fit = Math.Clamp(
            availableWidth / Math.Max(1, formattedText.WidthIncludingTrailingWhitespace), MinimumFit, 1);
        // A little wider, so that rounding does not break a line that just fits.
        formattedText.MaxTextWidth = availableWidth / fit + 1;
        formattedText.MaxTextHeight = Math.Max(1, (ActualHeight - 4) / fit);
        formattedText.TextAlignment = TextAlignment.Center;
        formattedText.Trimming = TextTrimming.CharacterEllipsis;
        var origin = new Point(
            SidePadding / fit - 0.5,
            Math.Max(1, (ActualHeight / fit - formattedText.Height) / 2));
        drawingContext.PushTransform(new ScaleTransform(fit, fit));
        DrawTextGeometry(drawingContext, formattedText, origin, StrokeThickness);
        drawingContext.Pop();
    }

    /// <summary>
    /// Lays the line out on one line (scaled down to fit when too wide) and
    /// draws each word, with any furigana over it, as its own visual.
    /// </summary>
    private void BuildWordPieces(double pixelsPerDip, Typeface typeface)
    {
        ClearPieces();
        var segments = Segments;
        var layouts = CreateRubyLayouts(segments, typeface, pixelsPerDip);
        var totalWidth = layouts.Sum(layout => layout.Width);
        if (totalWidth <= 0)
        {
            return;
        }

        var fit = Math.Min(1, (ActualWidth - 2 * SidePadding) / totalWidth);
        _fit = fit;
        var sungColor = (BaseBrush as SolidColorBrush)?.Color ?? Colors.White;
        if (RevealPart == RevealPart.Text)
        {
            _fill = CreateRevealBrush(sungColor, _unsungColor);
            if (SungOpacity < 1 || _unsungOpacity < 1)
            {
                OpacityMask = CreateRevealBrush(
                    Color.FromScRgb((float)SungOpacity, 0, 0, 0), Color.FromScRgb((float)_unsungOpacity, 0, 0, 0));
            }
        }

        var baseHeight = layouts.Max(layout => layout.Base.Height);
        var rubySpace = MeasureRubySpace(layouts, typeface, pixelsPerDip);
        var rubyY = Math.Max(0, (ActualHeight / fit - (baseHeight + rubySpace)) / 2);
        var baseY = rubyY + rubySpace;
        var segmentStarts = new int[layouts.Length];
        var baseOrigins = new Point[layouts.Length];
        var rubyOrigins = new Point[layouts.Length];
        var textIndex = 0;
        var x = (ActualWidth / fit - totalWidth) / 2;
        for (var index = 0; index < layouts.Length; index++)
        {
            var layout = layouts[index];
            segmentStarts[index] = textIndex;
            textIndex += segments[index].Text.Length;
            baseOrigins[index] = new Point(
                x + (layout.Width - layout.Base.WidthIncludingTrailingWhitespace) / 2, baseY);
            rubyOrigins[index] = new Point(
                x + (layout.Width - (layout.Ruby?.WidthIncludingTrailingWhitespace ?? 0)) / 2, rubyY);
            x += layout.Width;
        }

        // Word extents for the reveal mask, in this element's coordinates.
        _wordBounds = WithOverhang(FontSize * fit * RevealOverhang, MeasureWords((start, length) =>
        {
            Rect? union = null;
            for (var index = 0; index < layouts.Length; index++)
            {
                var segmentStart = segmentStarts[index];
                var from = Math.Max(start, segmentStart);
                var to = Math.Min(start + length, segmentStart + segments[index].Text.Length);
                if (from >= to
                    || layouts[index].Base.BuildHighlightGeometry(
                        baseOrigins[index], from - segmentStart, to - from)?.Bounds
                        is not { IsEmpty: false } rect)
                {
                    continue;
                }

                var scaled = new Rect(rect.Left * fit, rect.Top * fit, rect.Width * fit, rect.Height * fit);
                union = union is { } existing ? Rect.Union(existing, scaled) : scaled;
            }

            return union;
        }));

        // A reading stays whole, so words under one reading move together.
        var unbreakable = segments
            .Select((segment, index) => (segment, index))
            .Where(item => item.segment.HasReading)
            .Select(item => (segmentStarts[item.index], segmentStarts[item.index] + item.segment.Text.Length));
        var pen = StrokeThickness > 0 ? new System.Windows.Media.Pen(StrokeBrush, StrokeThickness) : null;
        var rubyPen = StrokeThickness > 0 ? new System.Windows.Media.Pen(StrokeBrush, StrokeThickness * 0.65) : null;
        var pieces = new List<PieceVisual>();
        foreach (var piece in WordMotion.Pieces(_words!, Text.Length, unbreakable))
        {
            var baseGeometry = new GeometryGroup();
            var rubyGeometry = new GeometryGroup();
            for (var index = 0; index < layouts.Length; index++)
            {
                var segmentStart = segmentStarts[index];
                var from = Math.Max(piece.TextStart, segmentStart);
                var to = Math.Min(piece.TextEnd, segmentStart + segments[index].Text.Length);
                if (from >= to)
                {
                    continue;
                }

                baseGeometry.Children.Add(BuildRangeGeometry(
                    layouts[index].Base,
                    segments[index].Text,
                    baseOrigins[index],
                    from - segmentStart,
                    to - from,
                    typeface,
                    pixelsPerDip));
                if (layouts[index].Ruby is { } ruby && from == segmentStart)
                {
                    rubyGeometry.Children.Add(ruby.BuildGeometry(rubyOrigins[index]));
                }
            }

            var visual = new ContainerVisual();
            WordGlow? glow = null;
            DrawingVisual? words = null;
            if (RevealPart == RevealPart.Glow)
            {
                glow = new WordGlow(
                    new GeometryGroup { Children = { baseGeometry, rubyGeometry }, FillRule = FillRule.Nonzero },
                    sungColor,
                    FontSize);
                visual.Children.Add(glow.Visual);
            }
            else
            {
                words = new DrawingVisual();
                using var context = words.RenderOpen();
                context.DrawGeometry(_fill, pen, baseGeometry);
                if (rubyGeometry.Children.Count > 0)
                {
                    context.DrawGeometry(_fill, rubyPen, rubyGeometry);
                }

                visual.Children.Add(words);
            }

            var bounds = baseGeometry.Bounds;
            var center = bounds.IsEmpty
                ? new Point(0, 0)
                : new Point((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
            _pieceVisuals.Add(visual);
            pieces.Add(new PieceVisual(
                piece, visual, center, fit, words, FontSize * fit * pixelsPerDip * SoftFocusRatio, glow));
        }

        _pieces = [.. pieces];
    }

    /// <summary>
    /// Geometry of characters [from, from + length) of a laid-out text, at the
    /// place they occupy in the whole text.
    /// </summary>
    private Geometry BuildRangeGeometry(
        FormattedText whole,
        string text,
        Point origin,
        int from,
        int length,
        Typeface typeface,
        double pixelsPerDip)
    {
        if (from == 0 && length == text.Length)
        {
            return whole.BuildGeometry(origin);
        }

        var part = CreateFormattedText(text.Substring(from, length), typeface, FontSize, pixelsPerDip);
        var left = whole.BuildHighlightGeometry(origin, from, length)?.Bounds.Left ?? origin.X;
        // Align baselines: fallback fonts can give the part different metrics.
        return part.BuildGeometry(new Point(left, origin.Y + whole.Baseline - part.Baseline));
    }

    /// <summary>
    /// How far below the furigana the text starts. Line boxes include the font's
    /// own leading, up to half a character in some fonts, so the distance is
    /// measured between the glyphs. It is never wider than the line boxes need.
    /// </summary>
    private double MeasureRubySpace(
        RubyLayoutSegment[] layouts,
        Typeface typeface,
        double pixelsPerDip)
    {
        var rubies = layouts.Where(layout => layout.Ruby is not null).Select(layout => layout.Ruby!).ToArray();
        if (rubies.Length == 0)
        {
            return 0;
        }

        var kana = CreateFormattedText(
            "あ", typeface, Math.Max(8, FontSize * RubyFontScale), pixelsPerDip);
        var kanji = CreateFormattedText("国", typeface, FontSize, pixelsPerDip);
        var rubyBottom = rubies.Max(ruby => ruby.Baseline)
            + kana.BuildGeometry(new Point()).Bounds.Bottom - kana.Baseline;
        var textTop = layouts.Min(layout => layout.Base.Baseline)
            + kanji.BuildGeometry(new Point()).Bounds.Top - kanji.Baseline;
        return Math.Min(
            rubies.Max(ruby => ruby.Height) + Math.Max(1, FontSize * 0.035),
            rubyBottom + FontSize * RubyGapRatio - textTop);
    }

    private RubyLayoutSegment[] CreateRubyLayouts(
        IReadOnlyList<FuriganaSegment> segments,
        Typeface typeface,
        double pixelsPerDip)
    {
        var rubyFontSize = Math.Max(8, FontSize * RubyFontScale);
        return segments
            .Select(segment =>
            {
                var baseText = CreateFormattedText(segment.Text, typeface, FontSize, pixelsPerDip);
                var rubyText = segment.HasReading
                    ? CreateFormattedText(segment.Reading!, typeface, rubyFontSize, pixelsPerDip)
                    : null;
                return new RubyLayoutSegment(
                    baseText,
                    rubyText,
                    Math.Max(
                        baseText.WidthIncludingTrailingWhitespace,
                        rubyText?.WidthIncludingTrailingWhitespace ?? 0));
            })
            .ToArray();
    }

    private void DrawWithFurigana(
        System.Windows.Media.DrawingContext drawingContext,
        double pixelsPerDip,
        Typeface typeface)
    {
        var layouts = CreateRubyLayouts(FuriganaSegments!, typeface, pixelsPerDip);
        var totalWidth = layouts.Sum(layout => layout.Width);
        if (totalWidth <= 0)
        {
            return;
        }

        var scale = Math.Min(1, (ActualWidth - 2 * SidePadding) / totalWidth);
        var baseHeight = layouts.Max(layout => layout.Base.Height);
        var rubySpace = MeasureRubySpace(layouts, typeface, pixelsPerDip);
        var contentHeight = baseHeight + rubySpace;
        var logicalWidth = ActualWidth / scale;
        var logicalHeight = ActualHeight / scale;
        var x = (logicalWidth - totalWidth) / 2;
        var rubyY = Math.Max(0, (logicalHeight - contentHeight) / 2);
        var baseY = rubyY + rubySpace;

        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        foreach (var layout in layouts)
        {
            if (layout.Ruby is not null)
            {
                DrawTextGeometry(
                    drawingContext,
                    layout.Ruby,
                    new Point(
                        x + (layout.Width - layout.Ruby.WidthIncludingTrailingWhitespace) / 2,
                        rubyY),
                    StrokeThickness * 0.65);
            }

            DrawTextGeometry(
                drawingContext,
                layout.Base,
                new Point(
                    x + (layout.Width - layout.Base.WidthIncludingTrailingWhitespace) / 2,
                    baseY),
                StrokeThickness);
            x += layout.Width;
        }

        drawingContext.Pop();
    }

    private FormattedText CreateFormattedText(
        string text,
        Typeface typeface,
        double fontSize,
        double pixelsPerDip) => new(
            text,
            TextCulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            fontSize,
            BaseBrush,
            pixelsPerDip);

    private void DrawTextGeometry(
        System.Windows.Media.DrawingContext drawingContext,
        FormattedText formattedText,
        Point origin,
        double strokeThickness)
    {
        var geometry = formattedText.BuildGeometry(origin);

        drawingContext.DrawGeometry(
            BaseBrush,
            strokeThickness > 0
                ? new System.Windows.Media.Pen(StrokeBrush, strokeThickness)
                : null,
            geometry);
    }

    /// <summary>One piece of a word-timed line, drawn as its own visual.</summary>
    private sealed class PieceVisual
    {
        private readonly MatrixTransform _transform = new();
        private readonly Point _center;
        private readonly DrawingVisual? _text;
        private readonly double _softRadius;
        private SoftFocusEffect? _softFocus;

        /// <param name="visual">The whole piece, which is moved.</param>
        /// <param name="text">The text in it, if this is not the light.</param>
        /// <param name="softRadius">The blur at its strongest, in pixels.</param>
        public PieceVisual(
            WordPiece piece,
            ContainerVisual visual,
            Point center,
            double fit,
            DrawingVisual? text,
            double softRadius,
            WordGlow? glow)
        {
            Piece = piece;
            Fit = fit;
            _text = text;
            _softRadius = softRadius;
            Glow = glow;
            _center = center;
            visual.Transform = _transform;
            Move(0, 1);
        }

        public WordPiece Piece { get; }
        public double Fit { get; }
        public WordGlow? Glow { get; }

        /// <summary>How far the text is out of focus, from 0 to 1.</summary>
        public double Softness { get; private set; }
        public double Rise { get; private set; } = double.NaN;
        public double Scale { get; private set; } = double.NaN;

        public void Move(double rise, double scale)
        {
            // Changes too small to see do not cost a frame.
            if (Math.Abs(rise - Rise) < 0.03 && Math.Abs(scale - Scale) < 0.0005)
            {
                return;
            }

            var matrix = Matrix.Identity;
            matrix.ScaleAt(scale, scale, _center.X, _center.Y);
            matrix.Translate(0, -rise);
            matrix.Scale(Fit, Fit);
            _transform.Matrix = matrix;
            (Rise, Scale) = (rise, scale);
        }

        public void Soften(double amount)
        {
            if (_text is null || (amount == Softness))
            {
                return;
            }

            if (amount < 0.01)
            {
                _text.Effect = null;
                Softness = 0;
                return;
            }

            if (Softness > 0 && Math.Abs(amount - Softness) < 0.01)
            {
                return;
            }

            _softFocus ??= new SoftFocusEffect(_softRadius);
            _softFocus.Amount = amount;
            Softness = amount;
            if (_text.Effect is null)
            {
                _text.Effect = _softFocus;
            }
        }
    }

    private sealed record RubyLayoutSegment(
        FormattedText Base,
        FormattedText? Ruby,
        double Width);
}

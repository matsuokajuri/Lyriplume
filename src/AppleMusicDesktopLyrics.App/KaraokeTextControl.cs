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

public sealed class KaraokeTextControl : FrameworkElement
{
    private const double RubyFontScale = 0.42;
    // Soft edge of the word-by-word fill, relative to the font size.
    private const double RevealFeatherRatio = 0.35;
    private const double MinimumRevealStep = 0.3;
    private IReadOnlyList<FuriganaSegment>? _furiganaSegments;
    private IReadOnlyList<LyricWord>? _words;
    private (double Left, double Right)[]? _wordBounds;
    private TimeSpan? _revealPosition;
    private LinearGradientBrush? _revealMask;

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
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// Per-word timing of <see cref="Text"/>. When set, <see cref="SetReveal"/>
    /// shows only the part of the line sung by a given playback position.
    /// </summary>
    public IReadOnlyList<LyricWord>? Words
    {
        get => _words;
        set
        {
            _words = value is { Count: > 0 } ? value : null;
            _wordBounds = null;
            InvalidateVisual();
            ApplyReveal();
        }
    }

    public bool HasWordTiming => _words is not null;

    public TimeSpan WordsEnd => _words is null ? TimeSpan.Zero : WordReveal.End(_words);

    /// <summary>Shows the part of the line sung by <paramref name="position"/>.</summary>
    public void SetReveal(TimeSpan position)
    {
        _revealPosition = position;
        ApplyReveal();
    }

    /// <summary>Shows nothing yet (the line has just become current).</summary>
    public void ResetReveal()
    {
        _revealPosition = TimeSpan.MinValue;
        ApplyReveal();
    }

    /// <summary>Shows the whole line, as without word timing.</summary>
    public void ClearReveal()
    {
        _revealPosition = null;
        ApplyReveal();
    }

    private void ApplyReveal()
    {
        if (_words is null || _revealPosition is not { } position)
        {
            if (OpacityMask is not null)
            {
                OpacityMask = null;
            }

            return;
        }

        var feather = Math.Max(2, FontSize * RevealFeatherRatio);
        // Until the layout is known (first render), reveal nothing rather than
        // flash the whole line.
        var x = _wordBounds is null
            ? double.NegativeInfinity
            : WordReveal.RevealedX(_words, _wordBounds, position) ?? double.NegativeInfinity;
        var edge = double.IsNegativeInfinity(x) ? -2 * feather : x;
        _revealMask ??= CreateRevealMask();
        // Absolute mapping in this element's coordinates: opaque left of the
        // start point, transparent right of the end point. Moving the points
        // changes the mask only; text geometry is not rebuilt.
        // Sub-pixel moves (and pauses between words) do not need a new frame.
        if (ReferenceEquals(OpacityMask, _revealMask)
            && Math.Abs(_revealMask.StartPoint.X - (edge - feather)) < MinimumRevealStep
            && Math.Abs(_revealMask.EndPoint.X - (edge + feather)) < MinimumRevealStep)
        {
            return;
        }

        _revealMask.StartPoint = new Point(edge - feather, 0);
        _revealMask.EndPoint = new Point(edge + feather, 0);
        if (!ReferenceEquals(OpacityMask, _revealMask))
        {
            OpacityMask = _revealMask;
        }
    }

    private static LinearGradientBrush CreateRevealMask()
    {
        var mask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            SpreadMethod = GradientSpreadMethod.Pad
        };
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        return mask;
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

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 340 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? FontSize * 1.8 : availableSize.Height;
        return new Size(Math.Max(0, width), Math.Max(0, height));
    }

    protected override void OnRender(System.Windows.Media.DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (string.IsNullOrWhiteSpace(Text) || ActualWidth <= 16 || ActualHeight <= 8)
        {
            _wordBounds = null;
            return;
        }

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(
            FontFamily,
            FontStyles.Normal,
            FontWeight,
            FontStretches.Normal);
        if (FuriganaSegments is { Count: > 0 }
            && FuriganaSegments.Any(segment => segment.HasReading))
        {
            DrawWithFurigana(drawingContext, pixelsPerDip, typeface);
            return;
        }

        var formattedText = CreateFormattedText(
            Text,
            typeface,
            FontSize,
            pixelsPerDip);
        formattedText.MaxTextWidth = Math.Max(1, ActualWidth - 16);
        formattedText.MaxTextHeight = Math.Max(1, ActualHeight - 4);
        formattedText.TextAlignment = TextAlignment.Center;
        formattedText.Trimming = TextTrimming.CharacterEllipsis;
        var origin = new Point(8, Math.Max(1, (ActualHeight - formattedText.Height) / 2));
        DrawTextGeometry(drawingContext, formattedText, origin, StrokeThickness);
        if (_words is not null)
        {
            _wordBounds = MeasureWords((start, length) =>
                formattedText.BuildHighlightGeometry(origin, start, length)?.Bounds);
            ApplyReveal();
        }
    }

    private void DrawWithFurigana(
        System.Windows.Media.DrawingContext drawingContext,
        double pixelsPerDip,
        Typeface typeface)
    {
        var rubyFontSize = Math.Max(8, FontSize * RubyFontScale);
        var layouts = FuriganaSegments!
            .Select(segment =>
            {
                var baseText = CreateFormattedText(
                    segment.Text,
                    typeface,
                    FontSize,
                    pixelsPerDip);
                var rubyText = segment.HasReading
                    ? CreateFormattedText(
                        segment.Reading!,
                        typeface,
                        rubyFontSize,
                        pixelsPerDip)
                    : null;
                return new RubyLayoutSegment(
                    baseText,
                    rubyText,
                    Math.Max(
                        baseText.WidthIncludingTrailingWhitespace,
                        rubyText?.WidthIncludingTrailingWhitespace ?? 0));
            })
            .ToArray();
        var totalWidth = layouts.Sum(layout => layout.Width);
        if (totalWidth <= 0)
        {
            return;
        }

        var availableWidth = Math.Max(1, ActualWidth - 16);
        var scale = Math.Min(1, availableWidth / totalWidth);
        var baseHeight = layouts.Max(layout => layout.Base.Height);
        var rubyHeight = layouts
            .Where(layout => layout.Ruby is not null)
            .Select(layout => layout.Ruby!.Height)
            .DefaultIfEmpty(0)
            .Max();
        var gap = Math.Max(1, FontSize * 0.035);
        var contentHeight = baseHeight + rubyHeight + gap;
        var logicalWidth = ActualWidth / scale;
        var logicalHeight = ActualHeight / scale;
        var x = (logicalWidth - totalWidth) / 2;
        var rubyY = Math.Max(0, (logicalHeight - contentHeight) / 2);
        var baseY = rubyY + rubyHeight + gap;

        var segmentStarts = new int[layouts.Length];
        var baseOrigins = new Point[layouts.Length];
        var textIndex = 0;
        var segmentX = x;
        for (var index = 0; index < layouts.Length; index++)
        {
            segmentStarts[index] = textIndex;
            textIndex += FuriganaSegments![index].Text.Length;
            baseOrigins[index] = new Point(
                segmentX + (layouts[index].Width - layouts[index].Base.WidthIncludingTrailingWhitespace) / 2,
                baseY);
            segmentX += layouts[index].Width;
        }

        if (_words is not null)
        {
            // Union of the base-text bounds of every segment a word overlaps, in
            // this element's (scaled) coordinates.
            _wordBounds = MeasureWords((start, length) =>
            {
                Rect? union = null;
                for (var index = 0; index < layouts.Length; index++)
                {
                    var segmentStart = segmentStarts[index];
                    var segmentEnd = segmentStart + FuriganaSegments![index].Text.Length;
                    var from = Math.Max(start, segmentStart);
                    var to = Math.Min(start + length, segmentEnd);
                    if (from >= to
                        || layouts[index].Base.BuildHighlightGeometry(
                            baseOrigins[index], from - segmentStart, to - from)?.Bounds
                            is not { IsEmpty: false } rect)
                    {
                        continue;
                    }

                    var scaled = new Rect(rect.Left * scale, rect.Top * scale,
                        rect.Width * scale, rect.Height * scale);
                    union = union is { } existing ? Rect.Union(existing, scaled) : scaled;
                }

                return union;
            });
        }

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
        ApplyReveal();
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

    private sealed record RubyLayoutSegment(
        FormattedText Base,
        FormattedText? Ruby,
        double Width);
}

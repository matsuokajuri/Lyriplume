using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AppleMusicDesktopLyrics.Core.Models;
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
    private IReadOnlyList<FuriganaSegment>? _furiganaSegments;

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

    private sealed record RubyLayoutSegment(
        FormattedText Base,
        FormattedText? Ruby,
        double Width);
}

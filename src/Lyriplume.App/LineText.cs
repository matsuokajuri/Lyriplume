using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Lyriplume.Core.Services;
using Point = System.Windows.Point;

namespace Lyriplume.App;

/// <summary>
/// The letters of a text on one line. A vertical line is laid out from left to right as
/// well and turned as a whole when it is shown; its upright characters are turned back
/// here.
/// </summary>
internal abstract class LineText(string text, Func<string, FormattedText> create)
{
    protected string Text { get; } = text;
    protected FormattedText Whole { get; } = create(text);

    /// <summary>Includes spaces at the end.</summary>
    public abstract double Width { get; }
    public double Height => Whole.Height;
    public double Baseline => Whole.Baseline;

    public Geometry BuildGeometry(Point origin) => BuildGeometry(origin, 0, Text.Length);

    /// <summary>Characters [from, from + length), at the place they have in the whole
    /// text.</summary>
    public abstract Geometry BuildGeometry(Point origin, int from, int length);

    /// <summary>Where these characters begin and end, or null if they take no room.</summary>
    public abstract (double Left, double Right)? Extent(double left, int from, int length);

    protected FormattedText Create(string part) => create(part);

    /// <param name="spacing">Between the characters of a vertical line, relative to their
    /// size.</param>
    public static LineText Create(
        string text, bool isVertical, double spacing, CultureInfo culture, Func<string, FormattedText> create) =>
        isVertical ? new Vertical(text, spacing, culture, create) : new Horizontal(text, create);

    private sealed class Horizontal(string text, Func<string, FormattedText> create) : LineText(text, create)
    {
        public override double Width => Whole.WidthIncludingTrailingWhitespace;

        public override Geometry BuildGeometry(Point origin, int from, int length)
        {
            if (from == 0 && length == Text.Length)
            {
                return Whole.BuildGeometry(origin);
            }

            var part = Create(Text.Substring(from, length));
            var left = Extent(origin.X, from, length)?.Left ?? origin.X;
            // Align baselines: fallback fonts can give the part different metrics.
            return part.BuildGeometry(new Point(left, origin.Y + Baseline - part.Baseline));
        }

        public override (double Left, double Right)? Extent(double left, int from, int length) =>
            Whole.BuildHighlightGeometry(new Point(left, 0), from, length)?.Bounds is { IsEmpty: false } bounds
                ? (bounds.Left, bounds.Right)
                : null;
    }

    private sealed class Vertical : LineText
    {
        // The middle of an ideograph above the baseline, relative to the font size.
        private const double MiddleRatio = 0.38;
        private const double SmallKanaShift = 0.1;
        private const string Ideograph = "国";

        private readonly List<Cell> _cells = [];
        private readonly double _size;
        private readonly bool _isChinese;

        /// <param name="Text">An upright character, or a run of those on their side. It is in
        /// the middle, with half of the spacing on each side.</param>
        private sealed record Cell(int Start, FormattedText Text, int Length, VerticalForm Form, double Left, double Width)
        {
            public int End => Start + Length;
            public double TextLeft => Left + (Width - Text.WidthIncludingTrailingWhitespace) / 2;
        }

        public Vertical(string text, double spacing, CultureInfo culture, Func<string, FormattedText> create) : base(text, create)
        {
            // An ideograph is as wide as the font is high.
            _size = create(Ideograph).WidthIncludingTrailingWhitespace;
            _isChinese = culture.TwoLetterISOLanguageName == "zh";
            var left = 0d;
            for (var start = 0; start < text.Length;)
            {
                var form = FormAt(start, out var end);
                // Letters on their side stay together, with the distances of the font.
                while (form == VerticalForm.Sideways && end < text.Length
                    && FormAt(end, out var next) == VerticalForm.Sideways)
                {
                    end = next;
                }

                var part = create(text[start..end]);
                var width = IsUpright(form) ? _size : part.WidthIncludingTrailingWhitespace;
                // The dots of an omission go on at the same distance.
                width += form == VerticalForm.SidewaysCentered ? 0 : spacing * _size;
                _cells.Add(new Cell(start, part, end - start, form, left, width));
                left += width;
                start = end;
            }

            Width = left;

            VerticalForm FormAt(int start, out int end)
            {
                end = start + StringInfo.GetNextTextElementLength(text.AsSpan(start));
                return VerticalWriting.FormOf(text.AsSpan(start, end - start), _isChinese);
            }
        }

        public override double Width { get; }

        private static bool IsUpright(VerticalForm form) => form is not (
            VerticalForm.Sideways or VerticalForm.SidewaysMirrored or VerticalForm.SidewaysCentered);

        public override Geometry BuildGeometry(Point origin, int from, int length)
        {
            var letters = new GeometryGroup();
            foreach (var cell in _cells)
            {
                var start = Math.Max(from, cell.Start);
                var end = Math.Min(from + length, cell.End);
                if (start < end)
                {
                    letters.Children.Add(cell.Form == VerticalForm.Sideways && end - start < cell.Length
                        ? BuildPart(cell, origin, start, end)
                        : Build(cell, origin));
                }
            }

            return letters;
        }

        public override (double Left, double Right)? Extent(double left, int from, int length)
        {
            (double Left, double Right)? extent = null;
            foreach (var cell in _cells)
            {
                var start = Math.Max(from, cell.Start);
                var end = Math.Min(from + length, cell.End);
                if (start >= end)
                {
                    continue;
                }

                var (cellLeft, cellRight) = (left + cell.Left, left + cell.Left + cell.Width);
                if (end - start < cell.Length)
                {
                    if (cell.Text.BuildHighlightGeometry(new Point(left + cell.TextLeft, 0), start - cell.Start, end - start)?.Bounds
                        is not { IsEmpty: false } bounds)
                    {
                        continue;
                    }

                    (cellLeft, cellRight) = (bounds.Left, bounds.Right);
                }

                extent = (Math.Min(extent?.Left ?? cellLeft, cellLeft), Math.Max(extent?.Right ?? cellRight, cellRight));
            }

            return extent;
        }

        private Geometry BuildPart(Cell cell, Point origin, int start, int end)
        {
            var part = Create(Text[start..end]);
            var left = Extent(origin.X, start, end - start)?.Left ?? origin.X + cell.TextLeft;
            return part.BuildGeometry(new Point(left, origin.Y + Baseline - part.Baseline));
        }

        private Geometry Build(Cell cell, Point origin)
        {
            var center = new Point(
                origin.X + cell.Left + cell.Width / 2, origin.Y + Baseline - MiddleRatio * _size);
            var place = new Point(origin.X + cell.TextLeft, origin.Y + Baseline - cell.Text.Baseline);
            var letters = _isChinese && cell.Form is (VerticalForm.Comma or VerticalForm.UprightCentered)
                ? BuildMark(cell, place)
                : cell.Text.BuildGeometry(place);
            var ink = letters.Bounds;
            if (cell.Form == VerticalForm.Sideways || ink.IsEmpty)
            {
                return letters;
            }

            var toCenter = center - new Point((ink.Left + ink.Right) / 2, (ink.Top + ink.Bottom) / 2);
            var turn = Matrix.Identity;
            switch (cell.Form)
            {
                case VerticalForm.SidewaysMirrored:
                    turn.ScaleAt(1, -1, center.X, center.Y);
                    break;
                case VerticalForm.SidewaysCentered:
                    turn.Translate(0, toCenter.Y);
                    break;
                case VerticalForm.UprightCentered:
                    turn.Translate(toCenter.X, 0);
                    break;
                // Fonts for traditional Chinese have these in the middle, where they stay.
                case VerticalForm.Comma:
                    turn.Translate(2 * toCenter.X, 2 * toCenter.Y);
                    break;
                case VerticalForm.SmallKana:
                    turn.Translate(SmallKanaShift * _size, -SmallKanaShift * _size);
                    break;
            }

            if (IsUpright(cell.Form))
            {
                turn.RotateAt(-90, center.X, center.Y);
            }

            return new GeometryGroup { Children = { letters }, Transform = new MatrixTransform(turn) };
        }

        /// <summary>A mark as it is next to an ideograph. On its own a font for several
        /// languages does not give it the shape and place of the language of the text.</summary>
        private Geometry BuildMark(Cell cell, Point place)
        {
            var text = Create(Ideograph + Text[cell.Start..cell.End]);
            var letters = PathGeometry.CreateFromGeometry(text.BuildGeometry(new Point(
                place.X - _size, place.Y + cell.Text.Baseline - text.Baseline)));
            return new PathGeometry(letters.Figures.Where(figure => new PathGeometry([figure]).Bounds.Left >= place.X - 0.01));
        }
    }
}

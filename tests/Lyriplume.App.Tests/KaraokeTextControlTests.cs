using System.Globalization;
using System.Windows.Controls;
using System.Windows.Media;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;

namespace Lyriplume.App.Tests;

/// <summary>How a single line of lyrics is drawn.</summary>
public sealed class KaraokeTextControlTests
{
    private static readonly LyricWord[] English =
    [
        Word(10, 10.4, 0, 5), Word(10.4, 11, 6, 6), Word(11.2, 12.5, 13, 5)
    ];

    [Theory]
    [InlineData("Hello bright world", "0-5 6-6 13-5", false)]
    [InlineData("夜空に光る", "0-1 1-1 2-1 3-2", false)]
    [InlineData("夜空、Hello world「光る」", "0-1 1-2 3-3 6-2 9-5 14-3 17-1", true)]
    public Task WordsDrawnSeparatelyLineUpWithTheWholeLine(string text, string ranges, bool isVertical) => Ui.RunAsync(async () =>
    {
        var words = ranges.Split(' ').Select(range => range.Split('-').Select(int.Parse).ToArray())
            .Select((range, index) => Word(index, index + 1, range[0], range[1])).ToArray();
        var (first, second) = (Control(text), Control(text, words));
        first.IsVertical = second.IsVertical = isVertical;
        var whole = await DrawAsync(first);
        var separate = await DrawAsync(second);

        var ink = whole.Count((x, y) => whole.Brightness(x, y) > 120);
        var different = whole.Count((x, y) => Math.Abs(whole.Brightness(x, y) - separate.Brightness(x, y)) > 60);
        Assert.True(ink > 500, $"Only {ink} text pixels.");
        Assert.True(different <= ink / 50, $"{different} of {ink} text pixels differ.");
    });

    [Fact]
    public Task CharactersStandUprightInAVerticalLine() => Ui.RunAsync(async () =>
    {
        var horizontal = await DrawAsync(Control("国"));
        var control = Control("国");
        control.IsVertical = true;
        // The line is turned by a quarter to the right when it is shown.
        var vertical = await DrawAsync(control);
        var (from, to) = (InkOf(horizontal), InkOf(vertical));
        Assert.Equal((from.Width, from.Height), (to.Height, to.Width));
        var ink = 0;
        var different = 0;
        for (var y = 0; y < (int)from.Height; y++)
        {
            for (var x = 0; x < (int)from.Width; x++)
            {
                var expected = horizontal.Brightness((int)from.X + x, (int)from.Y + y);
                var turned = vertical.Brightness((int)to.X + y, (int)to.Bottom - 1 - x);
                ink += expected > 120 ? 1 : 0;
                different += Math.Abs(expected - turned) > 90 ? 1 : 0;
            }
        }

        Assert.True(ink > 200 && different < ink / 10, $"{different} of {ink} text pixels differ.");
    });

    [Theory]
    [InlineData("ja-JP", "国、", true)]
    [InlineData("zh-CN", "国。", true)]
    [InlineData("zh-TW", "国。", false)]
    public Task ACommaMovesToTheUpperRightUnlessItIsInTheMiddle(string culture, string text, bool moves) => Ui.RunAsync(async () =>
    {
        var control = Control(text);
        control.IsVertical = true;
        control.FontFamily = LyricsFonts.Create(LyricsFonts.Included);
        control.TextCulture = CultureInfo.GetCultureInfo(culture);
        var pixels = await DrawAsync(control);
        // Two squares of 32 with a little space around, lying on their side: up is to the
        // right.
        var character = InkOf(pixels, 323, 360);
        var mark = InkOf(pixels, 361, 397);
        var (down, right) = (mark.X + mark.Width / 2 - 361.3, (character.Top + character.Bottom - mark.Top - mark.Bottom) / 2);
        if (moves)
        {
            Assert.InRange(down, 3, 11);
            Assert.InRange(right, 5, 14);
        }
        else
        {
            Assert.InRange(down, 13, 19);
            Assert.InRange(right, -3, 3);
        }
    });

    [Fact]
    public Task AVerticalLineIsAsLongAsItsCharacters() => Ui.RunAsync(() =>
    {
        // Korean letters are narrower than high; Latin ones lie on their side.
        const double space = 0.08 * 32;
        double Length(string text, bool isVertical)
        {
            var control = Control(text);
            control.IsVertical = isVertical;
            return control.NaturalWidth;
        }

        Assert.Equal(5 * (32 + space), Length("노래か、っ", true), 1);
        Assert.Equal(Length("Hello world", false) + space, Length("Hello world", true), 1);
        Assert.Equal(32 + Length("Hello", false) + 2 * space, Length("Hello歌", true), 1);
    });

    [Fact]
    public Task SungWordsRiseOneAfterAnotherAndStayRisen() => Ui.RunAsync(async () =>
    {
        var control = Control("Hello bright world", English);
        var window = await Ui.ShowAsync(control, 720, 60);

        control.SetReveal(TimeSpan.FromSeconds(9.9));
        Assert.All(control.PieceStates, piece => Assert.Equal((0d, 1d), (piece.Rise, piece.Scale)));
        Assert.True(control.RevealEdge < 0, "Nothing is sung yet.");

        control.SetReveal(TimeSpan.FromSeconds(10.7));
        var (first, second, third) = (control.PieceStates[0], control.PieceStates[1], control.PieceStates[2]);
        Assert.True(first.Rise > second.Rise && second.Rise > 0 && third.Rise == 0);
        Assert.True(second.Scale > 1.02);
        Assert.Equal(1, third.Scale);
        var edge = control.RevealEdge!.Value;

        control.SetReveal(TimeSpan.FromSeconds(13));
        Assert.True(control.RevealEdge > edge);
        Assert.All(control.PieceStates, piece => Assert.Equal((first.Rise, 1d), (piece.Rise, piece.Scale)));

        control.CompleteReveal();
        Assert.Null(control.RevealEdge);
        Assert.All(control.PieceStates, piece => Assert.Equal(first.Rise, piece.Rise));
        control.ClearReveal();
        Assert.All(control.PieceStates, piece => Assert.Equal(0, piece.Rise));

        control.WordMotionEnabled = false;
        control.SetReveal(TimeSpan.FromSeconds(10.7));
        Assert.All(control.PieceStates, piece => Assert.Equal((0d, 1d), (piece.Rise, piece.Scale)));
        Assert.Equal(edge, control.RevealEdge!.Value, 1);
        window.Close();
    });

    [Fact]
    public Task TheWordBeingSungIsSlightlyOutOfFocus() => Ui.RunAsync(async () =>
    {
        // Both show the same at rest and swell alike; only the second word is sung.
        var control = Control("la shine", Word(10, 10.2, 0, 2), Word(11, 13, 3, 5));
        var host = Host(control);
        var window = await Ui.ShowAsync(host, 720, 60);
        double[] Softness(double at)
        {
            control.SetReveal(TimeSpan.FromSeconds(at));
            window.UpdateLayout();
            return control.PieceStates.Select(piece => piece.Softness).ToArray();
        }

        // Pixels that are neither background nor text: the edges.
        (int Text, int Edges) Count()
        {
            var pixels = Ui.Capture(host);
            return (pixels.Count((x, y) => pixels.Brightness(x, y) > 200),
                pixels.Count((x, y) => pixels.Brightness(x, y) is > 12 and < 200));
        }

        Assert.Equal([0d, 0d], Softness(9));
        Assert.Equal([0d, 1d], Softness(12.9));
        var sung = Count();
        Assert.Equal([0d, 0d], Softness(14));
        var sharp = Count();
        Assert.True(sung.Edges > sharp.Edges * 1.15, $"{sung.Edges} soft pixels, {sharp.Edges} without.");
        // Only a little, and the text stays bright.
        Assert.True(sung.Edges < sharp.Edges * 3, $"{sung.Edges} soft pixels, {sharp.Edges} without.");
        Assert.True(sung.Text > sharp.Text * 0.9, $"{sung.Text} bright pixels, {sharp.Text} without.");

        // It comes and goes without a step.
        var all = Enumerable.Range(0, 90).Select(step => Softness(11 + step * 0.03)[1]).ToArray();
        Assert.All(all.Zip(all.Skip(1)), pair => Assert.InRange(pair.Second - pair.First, -0.2, 0.3));

        control.WordMotionEnabled = false;
        Assert.Equal([0d, 0d], Softness(12));
        window.Close();
    });

    [Fact]
    public Task OnlyTheWordBeingSungIsDrawnAnew() => Ui.RunAsync(async () =>
    {
        var control = Control("aa bb cc", Word(1, 2, 0, 2), Word(2, 3, 3, 2), Word(3, 4, 6, 2));
        control.PictureScale = 2;
        control.ClearReveal();
        var window = await Ui.ShowAsync(Host(control), 720, 60);
        // At rest there is one picture of the whole line.
        Assert.NotNull(control.CacheMode);
        Assert.Equal([false, false, false], control.PiecePictures);

        control.SetReveal(TimeSpan.FromSeconds(2.5));
        Assert.Null(control.CacheMode);
        Assert.Equal([true, false, true], control.PiecePictures);

        control.CompleteReveal();
        Assert.NotNull(control.CacheMode);
        window.Close();
    });

    [Fact]
    public Task TheLightFollowsTheSungPartAndFadesSlowly() => Ui.RunAsync(async () =>
    {
        // A quick word, then one held for two seconds.
        var control = Control(RevealPart.Glow, "la shine", Word(10, 10.2, 0, 2), Word(10.2, 12.2, 3, 5));
        var host = Host(control);
        var window = await Ui.ShowAsync(host, 720, 100);
        double[] Levels(double at)
        {
            control.SetReveal(TimeSpan.FromSeconds(at));
            window.UpdateLayout();
            return control.PieceStates.Select(piece => piece.Glow).ToArray();
        }

        // Where there is light: the left, the middle and the right of the second word.
        int[] Light()
        {
            var pixels = Ui.Capture(host);
            var (left, right) = (360 - control.NaturalWidth / 2 + 40, 360 + control.NaturalWidth / 2);
            return [.. Enumerable.Range(0, 3).Select(third => pixels.Count((x, y) =>
                x >= left + (right - left) * third / 3 && x < left + (right - left) * (third + 1) / 3
                && pixels.Brightness(x, y) > 20))];
        }

        Assert.Equal([0d, 0d], Levels(9.9));
        Assert.Equal(0, Light().Sum());
        // The quick word is only touched by it, and still faintly lit after its end.
        Assert.InRange(Levels(10.2)[0], 0.2, 0.4);
        Assert.InRange(Levels(10.5)[0], 0.05, 0.25);
        Assert.Equal(0, Levels(11)[0]);

        Assert.Equal(WordMotion.BrightestGlow, Levels(11.1)[1], 2);
        var half = Light();
        Assert.True(half[0] > 200 && half[2] == 0, $"Lit: {string.Join(", ", half)}.");
        Levels(12.2);
        Assert.True(Light()[2] > 200);

        // No step from one moment to the next.
        var all = Enumerable.Range(0, 330).Select(step => Levels(10 + step * 0.01)).ToArray();
        Assert.All(all.Zip(all.Skip(1)), pair =>
            Assert.All(pair.First.Zip(pair.Second), level => Assert.InRange(level.Second - level.First, -0.04, 0.04)));
        Assert.Equal([0d, 0d], all[^1]);

        // A line that leaves keeps its light while it fades, then gives it back.
        Levels(12);
        control.CompleteReveal();
        Assert.Equal(WordMotion.BrightestGlow, control.PieceStates[1].Glow, 2);
        control.ClearGlow();
        Assert.Equal(0, control.PieceStates[1].Glow);

        control.WordMotionEnabled = false;
        Assert.Equal([0d, 0d], Levels(12));
        window.Close();
    });

    [Fact]
    public Task TheColorChangesWithinTheTextUpToItsEdges() => Ui.RunAsync(async () =>
    {
        // Red up to where it is sung, and swelling, out of focus and white from there.
        var control = Control("Hello bright world", English);
        control.BaseBrush = Brushes.Red;
        control.FontSize = 64;
        var host = Host(control);
        var window = await Ui.ShowAsync(host, 900, 120);
        control.SetReveal(TimeSpan.FromSeconds(10.7));
        Assert.True(control.PieceStates[1].Softness > 0.5);
        window.UpdateLayout();
        var pixels = Ui.Capture(host);
        int Red(int x, int y) => pixels.Bytes[(y * pixels.Width + x) * 4 + 2];
        int Green(int x, int y) => pixels.Bytes[(y * pixels.Width + x) * 4 + 1];

        var edge = (int)control.RevealEdge!.Value;
        Assert.Equal(0, pixels.Count((x, y) => x < edge - 30 && Green(x, y) > 5));
        Assert.Equal(0, pixels.Count((x, y) => x > edge + 30 && Math.Abs(Red(x, y) - Green(x, y)) > 5));
        Assert.True(pixels.Count((x, y) => x < edge - 30 && Red(x, y) > 200) > 100);
        Assert.True(pixels.Count((x, y) => x > edge + 30 && Green(x, y) > 200) > 100);

        // In between, the faint edges of the letters have the color of the letters there.
        var compared = 0;
        for (var x = edge - 28; x < edge + 28; x++)
        {
            var solid = Enumerable.Range(0, pixels.Height).Where(y => Red(x, y) > 250).ToArray();
            if (solid.Length < 3)
            {
                continue;
            }

            var white = solid.Average(y => Green(x, y) / 255.0);
            foreach (var y in Enumerable.Range(0, pixels.Height).Where(y => Red(x, y) is > 60 and < 200))
            {
                compared++;
                Assert.True(
                    Math.Abs(Green(x, y) / (double)Red(x, y) - white) < 0.1,
                    $"{Green(x, y)}/{Red(x, y)} at {x - edge}, where the text is {white:0.00} white.");
            }
        }

        Assert.True(compared > 20, $"Only {compared} pixels compared.");
        window.Close();
    });

    [Fact]
    public Task WhatIsSungIsFilledCompletely() => Ui.RunAsync(async () =>
    {
        // A pause after the second character.
        LyricWord[] words = [Word(1, 2, 0, 1), Word(2, 3, 1, 1), Word(4, 5, 2, 1), Word(5, 6, 3, 1)];
        var control = Control("国国国国", words);
        control.BaseBrush = Brushes.Red;
        var host = Host(control);
        var window = await Ui.ShowAsync(host, 720, 60);

        // Pixels with the color of the text not sung yet, in each quarter of the line.
        int[] Ink()
        {
            window.UpdateLayout();
            var pixels = Ui.Capture(host);
            var left = 360 - control.NaturalWidth / 2;
            return [.. Enumerable.Range(0, 4).Select(character => pixels.Count((x, y) =>
                x >= left + character * 32 && x < left + (character + 1) * 32 && pixels.Bytes[(y * pixels.Width + x) * 4 + 1] > 40))];
        }

        control.ResetReveal();
        var all = Ink();
        Assert.All(all, ink => Assert.True(ink > 100));
        control.SetReveal(TimeSpan.FromSeconds(3.5));
        Assert.Equal([0, 0, all[2], all[3]], Ink());
        // While the last character still swells, and after that.
        foreach (var at in new[] { 6, 6.1, 9 })
        {
            control.SetReveal(TimeSpan.FromSeconds(at));
            Assert.Equal([0, 0, 0, 0], Ink());
        }

        control.CompleteReveal();
        Assert.Equal([0, 0, 0, 0], Ink());
        window.Close();
    });

    [Fact]
    public Task WordsUnderOneReadingMoveTogether() => Ui.RunAsync(async () =>
    {
        var control = Control("夜空に光る",
            Word(1, 2, 0, 1), Word(2, 3, 1, 1), Word(3, 4, 2, 1), Word(4, 5, 3, 1), Word(5, 6, 4, 1));
        control.FuriganaSegments = [new("夜空", "よぞら"), new("に", null), new("光", "ひか"), new("る", null)];
        var window = await Ui.ShowAsync(control, 720, 90);

        Assert.Equal([(0, 2), (2, 3), (3, 4), (4, 5)],
            control.PieceStates.Select(piece => (piece.Piece.TextStart, piece.Piece.TextEnd)));
        window.Close();
    });

    [Theory]
    [InlineData("Yu Gothic UI")]
    [InlineData("Microsoft YaHei UI")]
    [InlineData("Meiryo UI")]
    public Task FuriganaKeepsTheSameDistanceInEveryFont(string font) => Ui.RunAsync(async () =>
    {
        foreach (var words in new LyricWord[]?[] { null, [Word(1, 2, 0, 1)] })
        {
            var control = Control("国", words ?? []);
            control.FontFamily = new FontFamily(font);
            control.FontSize = 40;
            control.FuriganaSegments = [new("国", "あ")];
            var pixels = await DrawAsync(control, 100);

            var rows = Enumerable.Range(0, pixels.Height).Where(pixels.HasInkInRow).ToArray();
            var gap = rows.Zip(rows.Skip(1)).Max(pair => pair.Second - pair.First) - 1;
            // 0.2 of the font size between the glyphs.
            Assert.InRange(gap, 5, 11);
        }
    });

    [Fact]
    public Task ALongWordTimedLineShrinksToFit() => Ui.RunAsync(async () =>
    {
        var text = string.Concat(Enumerable.Repeat("長い歌詞", 12));
        var words = Enumerable.Range(0, text.Length).Select(index => Word(index, index + 1, index, 1)).ToArray();
        var pixels = await DrawAsync(Control(text, words));

        var columns = Enumerable.Range(0, pixels.Width).Where(pixels.HasInkInColumn).ToArray();
        Assert.InRange(columns[0], 4, 40);
        Assert.InRange(columns[^1], pixels.Width - 40, pixels.Width - 4);
    });

    [Fact]
    public Task ALongLineWithoutWordTimingShrinksToFitToo() => Ui.RunAsync(async () =>
    {
        // One third too long, and the last character is still there.
        var control = Control(string.Concat(Enumerable.Repeat("一", 29)) + "国");
        Assert.Equal(960, control.NaturalWidth, 1);
        var pixels = await DrawAsync(control);
        var columns = Enumerable.Range(0, pixels.Width).Where(pixels.HasInkInColumn).ToArray();
        Assert.InRange(columns[0], 4, 40);
        Assert.InRange(columns[^1], pixels.Width - 40, pixels.Width - 4);
        // The last character is as tall as the line, unlike the dots of a cut-off text.
        var last = Enumerable.Range(0, pixels.Height)
            .Where(y => Enumerable.Range(columns[^1] - 12, 13).Any(x => pixels.Brightness(x, y) > 100)).ToArray();
        Assert.True(last[^1] - last[0] > 14, $"Only {last[^1] - last[0]} high.");
    });

    [Fact]
    public Task TheNaturalWidthFollowsTheTextAndItsFont() => Ui.RunAsync(() =>
    {
        var control = Control("国");
        Assert.Equal(32, control.NaturalWidth, 1);
        control.FontSize = 64;
        Assert.Equal(64, control.NaturalWidth, 1);
        // A long reading makes room for itself.
        control.FuriganaSegments = [new("国", "国国国国国国")];
        Assert.Equal(6 * 64 * 0.42, control.NaturalWidth, 1);
        control.Text = "";
        Assert.Equal(0, control.NaturalWidth);
    });

    [Fact]
    public Task EmptyTextIsDrawnWithoutFailing() => Ui.RunAsync(async () =>
    {
        var pixels = await DrawAsync(Control("", Word(1, 2, 0, 0)));
        Assert.Equal(0, pixels.Count((x, y) => pixels.Brightness(x, y) > 0));
    });

    private static LyricWord Word(double start, double end, int textStart, int length) =>
        new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), textStart, length);

    private static KaraokeTextControl Control(string text, params LyricWord[] words) =>
        Control(RevealPart.Text, text, words);

    private static KaraokeTextControl Control(RevealPart part, string text, params LyricWord[] words) => new()
    {
        RevealPart = part,
        Text = text,
        Words = words,
        FontSize = 32,
        FontFamily = new FontFamily("Yu Gothic UI"),
        TextCulture = CultureInfo.GetCultureInfo("ja-JP"),
        BaseBrush = Brushes.White,
        StrokeThickness = 0
    };

    private static Grid Host(KaraokeTextControl control) =>
        new() { Background = Brushes.Black, Children = { control } };

    private static System.Windows.Rect InkOf(Pixels pixels, int left = 0, int right = 720)
    {
        var columns = Enumerable.Range(left, right - left).Where(pixels.HasInkInColumn).ToArray();
        var rows = Enumerable.Range(0, pixels.Height)
            .Where(y => Enumerable.Range(left, right - left).Any(x => pixels.Brightness(x, y) > 100)).ToArray();
        return new(columns[0], rows[0], columns[^1] - columns[0] + 1, rows[^1] - rows[0] + 1);
    }

    private static async Task<Pixels> DrawAsync(KaraokeTextControl control, double height = 60)
    {
        var host = Host(control);
        var window = await Ui.ShowAsync(host, 720, height);
        var pixels = Ui.Capture(host);
        window.Close();
        return pixels;
    }
}

using System.Windows;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;
using static Lyriplume.App.RetainedLyricsControl;

namespace Lyriplume.App.Tests;

/// <summary>The two rows of lyrics and the movement between them.</summary>
public sealed class RetainedLyricsControlTests
{
    private const double NextScale = 0.5;
    private const double NextOpacity = 0.6;

    [Fact]
    public Task TheNextLineMovesUpAndBecomesTheCurrentOne() => RunAsync(async (control, _) =>
    {
        control.SetLines([Line("一", 1, 4), Line("二", 4, 7), Line("三", 7, 9)]);
        control.ShowStage(Stage(0, 1), animate: false);
        AssertState(control, 0, LinePlacement.Top, 0, 1);
        AssertState(control, 1, LinePlacement.Preview, 1, NextScale);

        control.ShowStage(Stage(1, 2), animate: true);
        Assert.True(control.IsAnimating);
        // Still on its way up.
        Assert.InRange(control.GetLineState(1).Row, 0.5, 1);
        await Ui.UntilAsync(() => !control.IsAnimating, "the lines have settled");

        AssertState(control, 1, LinePlacement.Top, 0, 1);
        AssertState(control, 2, LinePlacement.Preview, 1, NextScale);
        Assert.Equal(LinePlacement.None, control.GetLineState(0).Placement);
        Assert.Equal(-1, control.GetLineState(0).Row, 2);
        await Ui.UntilAsync(() => control.GetLineState(0).Opacity == 0, "the old line has faded");
    });

    [Fact]
    public Task AWordTimedLineIsFilledWhilePlayingAndRestsAfterwards() => RunAsync(async (control, clock) =>
    {
        control.SetLines([Line("一二三", 1, 1.6), Line("四", 5, 6)]);
        control.ShowStage(Stage(0, 1), animate: false);
        await Ui.SettleAsync();
        clock.Start(at: 1.05);
        control.UpdatePlayback(clock.Now, isPlaying: true);
        Assert.True(control.IsAnimating);
        var edge = control.GetLineState(0).Highlight.RevealEdge;

        await Ui.UntilAsync(() => control.GetLineState(0).Highlight.RevealEdge > edge + 10, "the fill moves");
        await Ui.UntilAsync(() => !control.IsAnimating, "the last word has settled");
        Assert.True(clock.Now >= TimeSpan.FromSeconds(1.6), "Stopped before the line ended.");
        // The next line stays at rest, unsung text as the next line looks.
        Assert.Null(control.GetLineState(1).Highlight.RevealEdge);
        Assert.All(control.GetLineState(0).Glow!.PieceStates, piece => Assert.Equal(0, piece.Glow, 2));

        control.UpdatePlayback(TimeSpan.FromSeconds(1.1), isPlaying: false);
        Assert.False(control.IsAnimating);
    });

    [Fact]
    public Task ASungLineKeepsItsColorWhileItFades() => RunAsync(async (control, _) =>
    {
        control.ApplyAppearance((Appearance with
        {
            CurrentColor = "#FFFF0000", NextColor = "#FFFFFFFF", NextOpacity = 1, StrokeEnabled = false, WordMotionEnabled = false
        }).Normalize());
        // Nothing but the first line is drawn.
        control.SetLines([Line("国国国", 1, 2), new(" ", LyricsLanguage.Japanese)]);
        control.ShowStage(Stage(0, 1), animate: false);
        control.UpdatePlayback(TimeSpan.FromSeconds(3), isPlaying: false);
        await Ui.SettleAsync();

        control.ShowStage(Stage(1, -1), animate: true);
        var dimmed = 0;
        await Ui.UntilAsync(() =>
        {
            var opacity = control.GetLineState(0).Opacity;
            if (opacity is > 0.2 and < 0.8)
            {
                dimmed++;
                var pixels = Ui.Capture(control);
                var white = Enumerable.Range(0, pixels.Width * pixels.Height).Count(index => pixels.Bytes[index * 4 + 1] > 12);
                Assert.True(white == 0, $"{white} pixels are not red at {opacity:0.00}.");
            }

            return dimmed > 0 && opacity == 0;
        }, "the old line has faded");
    });

    [Fact]
    public Task TheLightLeavesWithItsLine() => RunAsync(async (control, _) =>
    {
        control.SetLines([Line("長", 1, 3), Line("二", 3, 5), Line("三", 5, 7), new("無", LyricsLanguage.Japanese)]);
        control.ShowStage(Stage(0, 1), animate: false);
        await Ui.SettleAsync();
        control.UpdatePlayback(TimeSpan.FromSeconds(2.9), isPlaying: false);
        double Light(int line) => control.GetLineState(line).Glow!.PieceStates[0].Glow;
        Assert.Equal(WordMotion.BrightestGlow, Light(0), 2);

        // Still lit, it fades together with the text.
        control.ShowStage(Stage(1, 2), animate: true);
        Assert.Equal(WordMotion.BrightestGlow, Light(0), 2);
        Assert.Equal(control.GetLineState(0).Opacity, control.GetLineState(0).Glow!.Opacity, 2);
        await Ui.UntilAsync(() => control.GetLineState(0).Glow!.Opacity == 0, "the light has faded");

        // Out of sight, it is put away.
        control.ShowStage(Stage(2, 3), animate: true);
        Assert.Equal(0, Light(0));
        Assert.Null(control.GetLineState(3).Glow);
    });

    [Fact]
    public Task TwoVoicesHaveARowEach() => RunAsync(async (control, _) =>
    {
        control.SetLines([Line("甲一", 1, 5), Line("乙一", 3, 8), Line("甲二", 5, 9), Line("後", 9, 10)]);
        control.ShowStage(Stage(0, 1), animate: false);
        control.ShowStage(Stage(0, 1, bothSung: true), animate: false);
        control.UpdatePlayback(TimeSpan.FromSeconds(4), isPlaying: false);
        await Ui.SettleAsync();
        AssertState(control, 0, LinePlacement.Top, 0, 1);
        AssertState(control, 1, LinePlacement.Bottom, 1, 1);
        // Each is filled by its own times.
        Assert.True(control.GetLineState(0).Highlight.PieceStates[1].Rise > 0);
        Assert.Equal(0, control.GetLineState(1).Highlight.PieceStates[1].Rise);

        // The upper voice goes on; the lower line does not move or start over.
        control.ShowStage(Stage(2, 1, bothSung: true), animate: true);
        control.UpdatePlayback(TimeSpan.FromSeconds(5.1), isPlaying: false);
        await Ui.UntilAsync(() =>
        {
            AssertState(control, 1, LinePlacement.Bottom, 1, 1);
            return !control.IsAnimating;
        }, "the lines have settled");
        AssertState(control, 2, LinePlacement.Top, 0, 1);
        Assert.True(control.GetLineState(1).Highlight.PieceStates[0].Rise > 0);

        control.ShowStage(Stage(2, 3), animate: true);
        await Ui.UntilAsync(() => !control.IsAnimating, "the lines have settled");
        AssertState(control, 2, LinePlacement.Top, 0, 1);
        AssertState(control, 3, LinePlacement.Preview, 1, NextScale);
        await Ui.UntilAsync(() => control.GetLineState(1).Opacity == 0, "the finished voice has faded");
    });

    [Fact]
    public Task AnInterludeShowsDotsThatFollowThePlayback() => RunAsync(async (control, _) =>
    {
        control.SetLines(
        [
            Line("前", 1, 2),
            new LyricsDisplayLine("", LyricsLanguage.Unknown) { Interlude = (Seconds(2), Seconds(14)) },
            Line("後", 14, 15)
        ]);
        control.ShowStage(Stage(0, 1), animate: false);
        var dots = control.GetLineState(1).Dots!;
        Assert.Equal((0, 1), (dots.Shown.First, dots.Opacity));

        control.ShowStage(Stage(1, 2), animate: false);
        control.UpdatePlayback(Seconds(7.5), isPlaying: true);
        Assert.True(control.IsAnimating);
        Assert.True(dots.Shown is { First: 1, Second: > 0 and < 1, Third: 0 });
        await Ui.SettleAsync();
        var pixels = Ui.Capture(control);
        Assert.True(pixels.Count((x, y) => y < pixels.Height / 3 && pixels.Brightness(x, y) > 120) > 100);

        // Going back shows them unlit again.
        control.ShowStage(Stage(0, 1), animate: false);
        Assert.Equal(0, dots.Shown.First);
        control.ShowStage(Stage(1, 2), animate: false);
        control.UpdatePlayback(Seconds(14), isPlaying: true);
        Assert.Equal(0, dots.Shown.Opacity);
        Assert.False(control.IsAnimating);
    });

    [Fact]
    public Task TheWidthFollowsTheLinesOnScreen() => RunAsync(async (control, _) =>
    {
        var changes = 0;
        control.ShownWidthChanged += (_, _) => changes++;
        control.SetLines([Line("一二", 1, 4), Line("一二三四五六", 4, 7), Line("一", 7, 9), Line("二", 9, 10)]);
        Assert.Equal(6 * 36, control.WidestLine, 1);
        control.ShowStage(Stage(0, 1), animate: false);
        // The wide line is still the small one below.
        Assert.Equal(6 * 36 * NextScale, control.ShownWidth, 1);

        changes = 0;
        control.ShowStage(Stage(1, 2), animate: true);
        Assert.Equal(0, changes);
        await Ui.UntilAsync(() =>
        {
            var line = control.GetLineState(1);
            Assert.True(
                control.ShownWidth >= line.Highlight.NaturalWidth * line.Scale - 0.5,
                $"{control.ShownWidth} for a line of {line.Highlight.NaturalWidth * line.Scale}.");
            return !control.IsAnimating;
        }, "the lines have settled");
        Assert.True(changes > 3, $"Only {changes} steps.");
        Assert.Equal(6 * 36, control.ShownWidth, 0);

        control.ShowStage(Stage(2, 3), animate: true);
        await Ui.UntilAsync(() => !control.IsAnimating, "the lines have settled");
        Assert.Equal(36, control.ShownWidth, 0);

        // With every way the width can change at once.
        control.ApplyAppearance((Appearance with { CurrentFontSize = 60 }).Normalize());
        Assert.Equal(60, control.ShownWidth, 1);
        control.ShowMessage(new string('一', 40));
        Assert.Equal(700 - 32, control.ShownWidth, 1);
    });

    [Fact]
    public Task OnlyLinesNearTheScreenAreLaidOut() => RunAsync((control, _) =>
    {
        control.SetLines(Enumerable.Range(0, 40).Select(index => Line("行", index, index + 1)));
        control.ShowStage(Stage(20, 21), animate: false);
        Assert.Equal([20, 21, 22], VisibleLines());
        // A jump does not leave lines behind.
        control.ShowStage(Stage(3, 4), animate: false);
        Assert.InRange(VisibleLines().Length, 3, 5);
        Assert.Contains(3, VisibleLines());
        control.ShowStage(Stage(4, 5), animate: false);
        Assert.Equal([3, 4, 5, 6], VisibleLines());
        return Task.CompletedTask;

        int[] VisibleLines() => Enumerable.Range(0, control.LineCount)
            .Where(index => control.GetLineState(index).IsVisible).ToArray();
    });

    [Fact]
    public Task AMessageReplacesTheLyrics() => RunAsync((control, _) =>
    {
        control.SetLines([Line("一", 1, 4), Line("二", 4, 7)]);
        control.ShowStage(Stage(0, 1), animate: false);
        control.ShowMessage("没有找到匹配歌词");
        Assert.Equal(1, control.LineCount);
        AssertState(control, 0, LinePlacement.Top, 0, 1);
        // A stage of the replaced lyrics is ignored.
        control.ShowStage(Stage(1, 2), animate: true);
        Assert.Equal(LinePlacement.Top, control.GetLineState(0).Placement);
        control.UpdatePlayback(Seconds(3), isPlaying: true);
        Assert.False(control.IsAnimating);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ChangedAppearanceAppliesToTheShownLines() => RunAsync((control, _) =>
    {
        control.SetLines([Line("一", 1, 4), Line("二", 4, 7)]);
        control.ShowStage(Stage(0, 1), animate: false);
        var height = control.PreferredViewportHeight;
        control.ApplyAppearance((Appearance with { CurrentFontSize = 60, NextFontSize = 40, CurrentOpacity = 0.7 }).Normalize());

        Assert.True(control.PreferredViewportHeight > height);
        Assert.Equal((0.7, 60d), (control.GetLineState(0).Highlight.SungOpacity, control.GetLineState(0).Highlight.FontSize));
        Assert.Equal((1d, 40d / 60), (control.GetLineState(1).Row, control.GetLineState(1).Scale));
        return Task.CompletedTask;
    });

    [Fact]
    public Task WithOneRowThereIsNoNextLine() => RunAsync(async (control, _) =>
    {
        var height = control.PreferredViewportHeight;
        control.ApplyAppearance((Appearance with { SingleLine = true, NextFontSize = 42, CurrentFontSize = 20 }).Normalize());
        Assert.InRange(control.PreferredViewportHeight, 60, height - 40);
        control.SetLines([Line("一", 1, 4), Line("二", 4, 7), Line("三", 7, 9)]);
        control.ShowIndex(0, animate: false);
        await Ui.SettleAsync();
        AssertState(control, 0, LinePlacement.Top, 0, 1);
        Assert.Equal((LinePlacement.None, 0d), (control.GetLineState(1).Placement, control.GetLineState(1).Opacity));

        control.ShowIndex(1, animate: true);
        // It comes from just below and does not grow from the size of a next line.
        Assert.InRange(control.GetLineState(1).Row, 0.1, 0.5);
        await Ui.UntilAsync(() => !control.IsAnimating, "the lines have settled");
        await Ui.UntilAsync(() => control.GetLineState(0).Opacity == 0, "the old line has faded");
        AssertState(control, 1, LinePlacement.Top, 0, 1);
    });

    [Theory]
    [InlineData(VerticalScrollDirection.LeftToRight)]
    [InlineData(VerticalScrollDirection.RightToLeft)]
    public Task TheNextVerticalLineIsWhereTheyScrollFrom(VerticalScrollDirection direction) => Ui.RunAsync(async () =>
    {
        var control = new RetainedLyricsControl();
        control.ApplyAppearance((Appearance with
        {
            Vertical = true, VerticalScroll = direction, NextFontSize = 36, ShadowEnabled = false, CurrentColor = "#FF0000", NextColor = "#00FF00", NextOpacity = 1
        }).Normalize());
        control.SetLines([new("国国国国国国", LyricsLanguage.ChineseSimplified), new("国国", LyricsLanguage.ChineseSimplified)]);
        control.ShowIndex(0, animate: false);
        var host = new System.Windows.Controls.Grid { Background = System.Windows.Media.Brushes.Black, Children = { control } };
        var window = await Ui.ShowAsync(host, control.PreferredViewportHeight, 500);
        var pixels = Ui.Capture(host);

        var (current, next) = (InkOf(2), InkOf(1));
        var isMirrored = direction == VerticalScrollDirection.RightToLeft;
        Assert.True(
            isMirrored ? current.Right < next.Left : next.Right < current.Left, $"{current}, and then {next}.");
        // Both in the middle from top to bottom, and as long as their characters.
        Assert.Equal((250d, 250d), ((current.Top + current.Bottom) / 2, (next.Top + next.Bottom) / 2), new Near(3));
        Assert.Equal((6 * 38.88 - 2.88, 2 * 38.88 - 2.88), (current.Height, next.Height), new Near(6));
        Assert.InRange(current.Width, 28, 38);
        Assert.Equal(6 * 38.88, control.ShownWidth, 1);

        // The next one comes to the place of the current one.
        control.ShowIndex(1, animate: true);
        await Ui.UntilAsync(() => !control.IsAnimating, "the lines have settled");
        await Ui.UntilAsync(() => control.GetLineState(0).Opacity == 0, "the old line has faded");
        pixels = Ui.Capture(host);
        window.Close();
        var moved = InkOf(2);
        Assert.Equal((current.Left, current.Right), (moved.Left, moved.Right), new Near(3));

        Rect InkOf(int channel)
        {
            var ink = Rect.Empty;
            pixels.Count((x, y) =>
            {
                if (pixels.Bytes[(y * pixels.Width + x) * 4 + channel] > 128)
                {
                    ink.Union(new Rect(x, y, 1, 1));
                }

                return false;
            });
            return ink;
        }
    });

    private sealed class Near(double distance) : IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double) first, (double, double) second) =>
            Math.Abs(first.Item1 - second.Item1) <= distance && Math.Abs(first.Item2 - second.Item2) <= distance;

        public int GetHashCode((double, double) value) => 0;
    }

    private static readonly LyricsAppearanceSettings Appearance = new()
    {
        CurrentFontSize = 36,
        NextFontSize = 18,
        NextOpacity = NextOpacity
    };

    private static Task RunAsync(Func<RetainedLyricsControl, Clock, Task> test) => Ui.RunAsync(async () =>
    {
        var clock = new Clock();
        var control = new RetainedLyricsControl { PlaybackPositionSource = () => clock.Now };
        control.ApplyAppearance(Appearance.Normalize());
        var window = await Ui.ShowAsync(control, 700, control.PreferredViewportHeight);
        try
        {
            await test(control, clock);
        }
        finally
        {
            window.Close();
        }
    });

    private static void AssertState(
        RetainedLyricsControl control, int index, LinePlacement placement, double row, double scale)
    {
        var state = control.GetLineState(index);
        Assert.Equal(placement, state.Placement);
        Assert.True(state.IsVisible);
        Assert.Equal(row, state.Row, 2);
        Assert.Equal(scale, state.Scale, 2);
        Assert.Equal(1, state.Opacity, 2);
        if (state.Highlight.HasWordTiming && state.Highlight.IsArrangeValid)
        {
            // The next line looks as if nothing of it was sung.
            Assert.Equal(placement != LinePlacement.Preview, state.Highlight.IsBeingSung);
        }
    }

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);

    private static LyricsStage Stage(int top, int bottom, bool bothSung = false) =>
        new(TimeSpan.Zero, top, bottom, bothSung);

    private static LyricsDisplayLine Line(string text, double start, double end) => new(
        text,
        LyricsLanguage.ChineseTraditional,
        null,
        Enumerable.Range(0, text.Length)
            .Select(index => new LyricWord(
                Seconds(start + (end - start) * index / text.Length),
                Seconds(start + (end - start) * (index + 1) / text.Length),
                index,
                1))
            .ToArray());

    private sealed class Clock
    {
        private readonly System.Diagnostics.Stopwatch _watch = new();
        private double _start;

        public TimeSpan Now => Seconds(_start) + _watch.Elapsed;

        public void Start(double at)
        {
            _start = at;
            _watch.Restart();
        }
    }
}

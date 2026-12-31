using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lyriplume.App.Composition;
using static Lyriplume.App.RetainedLyricsControl;

namespace Lyriplume.App.Tests;

/// <summary>The lyrics as Windows draws them. What it shows cannot be read back, so this is
/// about when it is told what, and about WPF taking over.</summary>
public sealed class LyricsSceneTests
{
    private const string Lyrics = "[00:01.00]第一句\n[00:04.00]第二句\n[00:07.00]第三句\n[00:10.00]第四句";

    private const string Words = """
        <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" itunes:timing="Word" xml:lang="zh-Hans"><head><metadata><ttm:agent type="person" xml:id="v1"/></metadata></head><body><div>
        <p begin="1.000" end="5.000" ttm:agent="v1" itunes:key="L1"><span begin="1.000" end="3.000">第一</span><span begin="3.000" end="5.000">句</span></p>
        <p begin="6.000" end="9.000" ttm:agent="v1" itunes:key="L2"><span begin="6.000" end="9.000">第二句</span></p>
        </div></body></tt>
        """;

    [Fact]
    public Task OnlyLinesOnScreenAndTheNextOneHavePictures() => RunAsync(Lyrics, async overlay =>
    {
        var viewport = overlay.Viewport;
        overlay.Seek(2);
        await Ui.UntilAsync(() => viewport.GetLineState(1).Placement == LinePlacement.Top, "the first line is current");
        await Ui.UntilAsync(() => viewport.GetLineState(3).Scene is not null, "the line after them is prepared");
        Assert.NotNull(viewport.GetLineState(1).Scene);
        Assert.NotNull(viewport.GetLineState(2).Scene);
        Assert.Null(viewport.GetLineState(4).Scene);

        overlay.Seek(11);
        await Ui.UntilAsync(() => viewport.GetLineState(4).Placement == LinePlacement.Top, "the last line is current");
        Assert.NotNull(viewport.GetLineState(4).Scene);
    });

    [Fact]
    public Task LinesMoveWithoutWpf() => RunAsync(Lyrics, async overlay =>
    {
        var viewport = overlay.Viewport;
        // While playing, the clock goes on from a second and a half later than this.
        overlay.Seek(1, isPlaying: true);
        await Ui.UntilAsync(() => viewport.GetLineState(1).Placement == LinePlacement.Top, "the first line is current");
        await Ui.UntilAsync(() => viewport.GetLineState(2).Placement == LinePlacement.Top, "the second line is current");
        Assert.False(viewport.IsAnimating);
        Assert.InRange(viewport.GetLineState(2).Row, 0.01, 1);
        await Ui.UntilAsync(() => viewport.GetLineState(2).Row < 0.001, "it has arrived");
        Assert.False(viewport.IsAnimating);
    });

    [Fact]
    public Task WordsStopWithTheMusic() => RunAsync(Words, async overlay =>
    {
        var viewport = overlay.Viewport;
        overlay.Seek(1.5, isPlaying: true);
        await Ui.UntilAsync(() => viewport.IsAnimating, "the words move");
        overlay.Seek(4);
        await Ui.UntilAsync(() => !viewport.IsAnimating, "they have stopped");
    });

    [Fact]
    public Task WpfTakesOverInTheMiddleOfALine() => RunAsync(Words, async overlay =>
    {
        var viewport = overlay.Viewport;
        overlay.Seek(4);
        await Ui.UntilAsync(() => viewport.GetLineState(1).Placement == LinePlacement.Top, "the line is current");
        Assert.Null(viewport.GetLineState(1).Highlight.RevealEdge);

        viewport.LeaveScene();
        Assert.False(viewport.HasScene);
        Assert.Null(viewport.GetLineState(1).Scene);
        await Ui.UntilAsync(() => viewport.GetLineState(1).Highlight.RevealEdge is not null, "WPF shows the sung part");
        Assert.Equal(1, viewport.GetLineState(1).Scale);
        Assert.Equal(0, viewport.GetLineState(1).Row);

        Assert.True(viewport.UseScene(overlay.Window));
        Assert.NotNull(viewport.GetLineState(1).Scene);
    });

    [Fact]
    public Task AnotherLookIsDrawnAnew() => RunAsync(Words, async overlay =>
    {
        var viewport = overlay.Viewport;
        overlay.Seek(4);
        await Ui.UntilAsync(() => viewport.GetLineState(1).Placement == LinePlacement.Top, "the line is current");
        foreach (var look in new[]
        {
            new LyricsAppearanceSettings { StrokeEnabled = true, NextOpacity = 0.5, NextFontSize = 18 },
            new LyricsAppearanceSettings { Vertical = true, ShadowEnabled = false },
            new LyricsAppearanceSettings { SingleLine = true, WordMotionEnabled = false }
        })
        {
            var former = viewport.GetLineState(1).Scene;
            viewport.ApplyAppearance(look);
            await Ui.SettleAsync();
            Assert.True(viewport.HasScene);
            Assert.NotNull(viewport.GetLineState(1).Scene);
            Assert.NotSame(former, viewport.GetLineState(1).Scene);
        }
    });

    [Fact]
    public Task TheWidthFollowsTheLinesOnlyWhileItIsSeen() => RunAsync("[00:01.00]短\n[00:04.00]短\n[00:07.00]这一句比前面的长很多很多\n[00:10.00]短", async overlay =>
    {
        var viewport = overlay.Viewport;
        // While playing, the clock goes on from a second and a half later than this.
        overlay.Seek(1, isPlaying: true);
        await Ui.UntilAsync(() => viewport.GetLineState(1).Placement == LinePlacement.Top, "the first line is current");
        var narrow = viewport.ShownWidth;
        await Ui.UntilAsync(() => viewport.GetLineState(2).Placement == LinePlacement.Top, "the second line is current");
        Assert.False(viewport.IsAnimating);
        Assert.True(viewport.ShownWidth > 3 * narrow);
    });

    [Fact]
    public void ATrackKeepsCloseToItsValuesWithFewPoints()
    {
        var track = new Track(0.05);
        for (var step = 0; step <= 200; step++)
        {
            track.Add(step / 100d, 10 * Math.Sin(step / 100d));
        }

        var points = track.Points;
        Assert.InRange(points.Count, 3, 40);
        Assert.Equal(2, points[^1].Time, 6);
        for (var step = 0; step <= 200; step++)
        {
            var time = step / 100d;
            var index = Math.Clamp(points.ToList().FindIndex(point => point.Time >= time), 1, points.Count - 1);
            var (from, to) = (points[index - 1], points[index]);
            var value = from.Value + (to.Value - from.Value) * (time - from.Time) / (to.Time - from.Time);
            Assert.Equal(10 * Math.Sin(time), value, 0.11);
        }
    }

    [Fact]
    public void ATrackWithoutChangeNeedsNoAnimation()
    {
        var track = new Track(0.05);
        for (var step = 0; step < 50; step++)
        {
            track.Add(step, 3);
        }

        Assert.Equal(3, Assert.Single(track.Points).Value);
    }

    [Fact]
    public void ABlurKeepsTheAmountOfLight()
    {
        const int size = 61;
        var cover = new float[size * size];
        cover[30 * size + 30] = 1;
        var blurred = LetterRaster.Blur(cover, size, 12);
        Assert.Equal(1, blurred.Sum(), 3);
        Assert.True(blurred[30 * size + 30] < 0.05);
        Assert.Equal(blurred[30 * size + 25], blurred[25 * size + 30], 6);
        Assert.Equal(0, blurred[30 * size + 15]);
    }

    [Fact]
    public Task LettersAreDrawnWhereTheyBelong() => Ui.RunAsync(() =>
    {
        var square = new RectangleGeometry(new Rect(10, 20, 4, 6));
        var place = LetterRaster.PlaceOf(square.Bounds, 2, 2);
        var (width, _) = LetterRaster.SizeOf(place, 2);
        var cover = LetterRaster.Cover(place, 2, context => LetterRaster.DrawFill(context, square));
        Assert.Equal(4 * 6 * 2 * 2, cover.Sum(), 0.5);
        float At(double x, double y) => cover[(int)((y - place.Y) * 2) * width + (int)((x - place.X) * 2)];
        Assert.Equal(1, At(12, 23));
        Assert.Equal(0, At(9, 23));
        Assert.Equal(0, At(12, 27));
    });

    private static Task RunAsync(string lyrics, Func<Overlay, Task> test) => Ui.RunAsync(async () =>
    {
        using var overlay = new Overlay(usesScene: true);
        overlay.Window.Show();
        // A computer without any graphics, as some that only run tests are.
        if (!overlay.Viewport.HasScene)
        {
            return;
        }

        await overlay.PlayAsync(lyrics);
        await Ui.UntilAsync(() => overlay.Viewport.LineCount > 2, "the lyrics are shown");
        await test(overlay);
    });
}

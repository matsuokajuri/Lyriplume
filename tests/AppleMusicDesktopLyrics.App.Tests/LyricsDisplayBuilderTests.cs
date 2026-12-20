using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.App.Tests;

/// <summary>From the lyrics of a song to what the overlay shows.</summary>
public sealed class LyricsDisplayBuilderTests
{
    private readonly LyricsDisplayBuilder _builder = new();
    private readonly LyricsAppearanceSettings _appearance = new() { FuriganaEnabled = true };

    [Fact]
    public void InterludesOfEightSecondsAndMoreHaveDots()
    {
        Assert.Equal(
            ["0 dots 20", "20 一", "32 二", "40 三", "43 dots 60"],
            Describe(Build([Line("一", 20, 25), Line("二", 32, 35), Line("三", 40, 43)], duration: 60)));
        Assert.Equal(
            ["0 ♪", "5 一", "10 dots 18", "18 二"],
            Describe(Build([Line("一", 5, 10), Line("二", 18, 20)], duration: 27)));
        Assert.Equal(["0 一"], Describe(Build([Line("一", 0, 3)], duration: 0)));
        Assert.Empty(Build([], duration: 60).Entries);
    }

    [Fact]
    public void AnInterludeWaitsForTheLastVoice()
    {
        var display = Build(
            [Line("甲", 0, 4, "v1"), Line("乙", 2, 10, "v2"), Line("後", 20, 22, "v1")], duration: 22);

        Assert.Equal(["0 甲", "2 乙", "10 dots 20", "20 後"], Describe(display));
        Assert.Contains(display.Stages, stage => stage is { Top: 0, Bottom: 1, BottomIsSung: true });
        Assert.True(display.Entries[2].ToDisplayLine().Interlude is not null);
        Assert.Null(display.Entries[3].ToDisplayLine().Interlude);
    }

    [Fact]
    public void JapaneseLinesHaveFuriganaFromTheirPronunciation()
    {
        LyricLine[] lines =
        [
            Line("時間を止めて", 0, 4) with { Readings = [new LyricReading(0, 6, "toki o tomete")] },
            Line("かなだけのうた", 4, 8)
        ];
        var display = Build(lines, 8);

        Assert.True(display.HasJapanese);
        Assert.Equal("とき", display.Entries[0].FuriganaSegments![0].Reading);
        Assert.Null(display.Entries[1].FuriganaSegments);
        Assert.All(
            _builder.Build(lines, TimeSpan.FromSeconds(8), _appearance with { FuriganaEnabled = false }).Entries,
            entry => Assert.Null(entry.FuriganaSegments));
        Assert.False(Build([Line("没有日文的歌词", 0, 4)], 4).HasJapanese);
    }

    [Fact]
    public void WordTimingFollowsTheDisplayedText()
    {
        LyricLine[] lines =
        [
            Line("愛情轉移", 0, 4) with
            {
                Words = [new LyricWord(TimeSpan.Zero, TimeSpan.FromSeconds(4), 0, 4)]
            }
        ];
        var simplified = _appearance with { ChineseConversionMode = ChineseLyricsConversionMode.Simplified };

        var entry = Assert.Single(_builder.Build(lines, TimeSpan.Zero, simplified).Entries);
        Assert.Equal("爱情转移", entry.Text);
        // Characters timed together rise one by one.
        Assert.Equal(4, entry.Words!.Count);
        Assert.Null(Assert.Single(_builder.Build(
            lines, TimeSpan.Zero, _appearance with { WordByWordEnabled = false }).Entries).Words);
    }

    private LyricsDisplay Build(LyricLine[] lines, double duration) =>
        _builder.Build(lines, TimeSpan.FromSeconds(duration), _appearance);

    private static LyricLine Line(string text, double start, double end, string? singer = null) =>
        new(TimeSpan.FromSeconds(start), text, TimeSpan.FromSeconds(end), Singer: singer);

    private static IEnumerable<string> Describe(LyricsDisplay display) => display.Entries.Select(entry =>
        $"{entry.Start.TotalSeconds} " + (entry.IsInterlude ? $"dots {entry.End!.Value.TotalSeconds}" : entry.Text));
}

using Lyriplume.Core.Services;

namespace Lyriplume.Core.Tests;

/// <summary>Which lines the two rows of the overlay show over time.</summary>
public sealed class LyricsStagingTests
{
    [Fact]
    public void OneVoiceShowsTheCurrentAndTheNextLine() =>
        Assert.Equal(
            ["1 A|next B", "4 B|next C", "7 C|-"],
            Stages(("A", 1, 4, "v1"), ("B", 4, 7, "v1"), ("C", 7, 9, "v2")));

    [Fact]
    public void AHeldLastNoteDoesNotOpenASecondRow() =>
        Assert.Equal(
            ["1 A|next B", "4 B|next C", "7 C|-"],
            // 0.4 s between two singers, 1 s of the same one.
            Stages(("A", 1, 4.4, "v1"), ("B", 4, 8, "v2"), ("C", 7, 9, "v2")));

    [Fact]
    public void TwoVoicesKeepTheirRowsWhileTheyAlternate() =>
        Assert.Equal(
            [
                "1 A1|next B1", "3 A1|sung B1",
                // The first voice goes on while the second finishes its line.
                "5 A2|sung B1", "6.35 A2|next B2", "7 A2|sung B2",
                // Only the lower row changes, then only the upper one.
                "9 A3|sung B2", "10.35 A3|next B3", "11 A3|sung B3",
                // Alone again.
                "15 C|-"
            ],
            Stages(("A1", 1, 5, "v1"), ("B1", 3, 6, "v2"), ("A2", 5, 9, "v1"), ("B2", 7, 10, "v2"),
                ("A3", 9, 14, "v1"), ("B3", 11, 14.5, "v2"), ("C", 15, 18, "v1")));

    [Fact]
    public void LinesThatStartTogetherAppearTogetherWithTheFirstSingerAbove()
    {
        // Apple's times differ by some milliseconds, in either direction.
        Assert.Equal(
            ["1 X|next A", "4 A|sung B", "8 Y|-"],
            Stages(("X", 1, 4, "v1"), ("B", 4, 8, "v2"), ("A", 4.01, 8, "v1"), ("Y", 8, 9, "v1")));
        Assert.Equal(
            ["1 X|next A", "4 A|sung B", "8 Y|-"],
            Stages(("X", 1, 4, "v1"), ("A", 4, 8, "v1"), ("B", 4.01, 8, "v2"), ("Y", 8, 9, "v1")));
    }

    [Fact]
    public void AFinishedLowerLineMakesRoomForThePreview() =>
        Assert.Equal(
            // B ends at 4 and settles until 4.35; A goes on until 9.
            ["1 A|next B", "2 A|sung B", "4.35 A|next C", "9 C|-"],
            Stages(("A", 1, 9, "v1"), ("B", 2, 4, "v2"), ("C", 9, 12, "v1")));

    [Fact]
    public void ThePreviewIsSkippedWhenItWouldOnlyFlash() =>
        Assert.Equal(
            ["1 A|next B", "2 A|sung B", "9 C|-"],
            Stages(("A", 1, 9, "v1"), ("B", 2, 8.5, "v2"), ("C", 9, 12, "v1")));

    [Fact]
    public void DuetsCreditedToOneSingerNeedALongerOverlap()
    {
        Assert.Equal(
            ["1 A|next B", "3 A|sung B", "7.35 A|next C", "8 C|-"],
            Stages(("A", 1, 6, "v1"), ("B", 3, 7, "v1"), ("C", 8, 9, "v1")));
        Assert.Equal(
            ["1 A|next B", "5 B|next C", "9 C|-"],
            Stages(("A", 1, 6, "v1"), ("B", 5, 9, "v1"), ("C", 9, 12, "v1")));
    }

    [Fact]
    public void AThirdVoiceReplacesTheLineThatEndsFirst() =>
        Assert.Equal(
            ["1 A|next B", "2 A|sung B", "4 A|sung C", "9.35 A|next D", "12 D|-"],
            Stages(("A", 1, 10, "v1"), ("B", 2, 6, "v2"), ("C", 4, 9, "v3"), ("D", 12, 13, "v1")));

    [Fact]
    public void ALyricAndItsTranslationAreNotADuet() =>
        Assert.Equal(
            ["1 A|next T", "1 T|next B", "5 B|-"],
            Stages(("A", 1, 5, null), ("T", 1, 5, null), ("B", 5, 9, null)));

    [Fact]
    public void StagesAreFoundByPosition()
    {
        var stages = LyricsStaging.Build(
            [Line(1, 4, "v1"), Line(4, 7, "v1"), Line(7, 9, "v1")]);

        Assert.Equal(0, LyricsStaging.Find(stages, TimeSpan.Zero));
        Assert.Equal(0, LyricsStaging.Find(stages, TimeSpan.FromSeconds(3.9)));
        Assert.Equal(1, LyricsStaging.Find(stages, TimeSpan.FromSeconds(4)));
        Assert.Equal(2, LyricsStaging.Find(stages, TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void ASingleRowShowsTheLineThatBeganLast()
    {
        // B begins while A is held; when B has ended, A does not come back.
        Assert.Equal(["1:0", "2:1", "9:2"], Single(Line(1, 9, "v1"), Line(2, 4, "v2"), Line(9, 12, "v1")));
        // Of two that begin at once, the upper one, in whatever order they are listed.
        Assert.Equal(["1:0", "4:1", "8:3"],
            Single(Line(1, 4, "v1"), Line(4, 8, "v1"), Line(4.01, 8, "v2"), Line(8, 9, "v1")));
        Assert.Equal(["1:0", "4:2", "8:3"],
            Single(Line(1, 4, "v1"), Line(4, 8, "v2"), Line(4.01, 8, "v1"), Line(8, 9, "v1")));

        static IEnumerable<string> Single(params StagedLine[] lines) => LyricsStaging.BuildSingleRow(lines).Select(stage =>
        {
            Assert.Equal((-1, false), (stage.Bottom, stage.BottomIsSung));
            return $"{stage.Start.TotalSeconds:0.##}:{stage.Top}";
        });
    }

    [Fact]
    public void ParserKeepsSingersAndOverlappingEnds()
    {
        const string ttml = """
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" itunes:timing="Line">
              <body><div>
                <p begin="1.0" end="6.0" ttm:agent="v1">first voice</p>
                <p begin="3.0" end="8.0" ttm:agent="v2">second voice</p>
              </div></body>
            </tt>
            """;
        var lines = new LrcParser().ParseSynced(ttml);

        Assert.Equal(["v1", "v2"], lines.Select(line => line.Singer));
        Assert.Equal(TimeSpan.FromSeconds(6), lines[0].End);

        // Times without an end are estimated and stop at the next line.
        var lrc = new LrcParser().ParseSynced("[00:01.00]a rather long first line of text\n[00:02.00]second");
        Assert.Equal(lrc[1].Start, lrc[0].End);
        Assert.Null(lrc[0].Singer);
    }

    private static StagedLine Line(double start, double end, string? singer) =>
        new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), singer);

    private static IEnumerable<string> Stages(params (string Name, double Start, double End, string? Singer)[] lines)
    {
        var names = lines.Select(line => line.Name).ToArray();
        return LyricsStaging
            .Build(lines.Select(line => Line(line.Start, line.End, line.Singer)).ToArray())
            .Select(stage => FormattableString.Invariant($"{stage.Start.TotalSeconds:0.##} {names[stage.Top]}|")
                + (stage.Bottom < 0 ? "-" : (stage.BottomIsSung ? "sung " : "next ") + names[stage.Bottom]));
    }
}

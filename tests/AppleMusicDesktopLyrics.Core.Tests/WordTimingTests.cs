using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>
/// Apple Music word-timed TTML. The fixtures mirror the structure of real
/// responses (spans per word, whitespace text between them, x-bg background
/// vocals); the words themselves are made up.
/// </summary>
public sealed class WordTimingTests
{
    private const string WordTtml = """
        <tt xmlns="http://www.w3.org/ns/ttml" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" xmlns:ttm="http://www.w3.org/ns/ttml#metadata" itunes:timing="Word" xml:lang="en">
          <body dur="3:00.000">
            <div begin="10.000" end="20.000">
              <p begin="10.000" end="12.500" itunes:key="L1" ttm:agent="v1"><span begin="10.000" end="10.400">Hello</span> <span begin="10.400" end="11.000">bright</span> <span begin="11.200" end="12.500">world</span></p>
              <p begin="13.000" end="16.000" itunes:key="L2" ttm:agent="v1"><span begin="13.000" end="13.500">Sing</span> <span begin="13.500" end="14.000">along</span> <span ttm:role="x-bg"><span begin="14.200" end="15.000">(oh</span> <span begin="15.000" end="16.000">yeah)</span></span></p>
            </div>
          </body>
        </tt>
        """;

    private const string CjkWordTtml = """
        <tt xmlns="http://www.w3.org/ns/ttml" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" itunes:timing="Word" xml:lang="zh-Hant">
          <body><div><p begin="28.497" end="33.352"><span begin="28.497" end="28.769">一</span><span begin="28.769" end="29.585">二三</span><span begin="31.877" end="32.172">四</span></p></div></body>
        </tt>
        """;

    private const string LineTtml = """
        <tt xmlns="http://www.w3.org/ns/ttml" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" itunes:timing="Line">
          <body><div><p begin="10.000" end="12.500">Hello bright world</p></div></body>
        </tt>
        """;

    private readonly LrcParser _parser = new();

    [Fact]
    public void WordTimedLinesKeepTheirTextAndGainWordRanges()
    {
        var lines = _parser.ParseSynced(WordTtml);

        var first = lines[0];
        Assert.Equal("Hello bright world", first.Text);
        Assert.Equal(
            ["Hello", "bright", "world"],
            first.Words!.Select(word => first.Text.Substring(word.TextStart, word.TextLength)));
        Assert.Equal(TimeSpan.FromSeconds(11.2), first.Words![2].Start);
        Assert.Equal(TimeSpan.FromSeconds(12.5), first.Words![2].End);

        var second = lines[1];
        Assert.Equal("Sing along (oh yeah)", second.Text);
        Assert.Equal([false, false, true, true], second.Words!.Select(word => word.IsBackground));
        Assert.Equal("(oh", second.Text.Substring(second.Words![2].TextStart, second.Words[2].TextLength));
    }

    [Fact]
    public void CjkSpansWithoutSpacesMapToCharacters()
    {
        var line = _parser.ParseSynced(CjkWordTtml).Single();

        Assert.Equal("一二三四", line.Text);
        Assert.Equal([(0, 1), (1, 2), (3, 1)], line.Words!.Select(word => (word.TextStart, word.TextLength)));
    }

    [Fact]
    public void LineTimedTtmlHasNoWords()
    {
        var line = _parser.ParseSynced(LineTtml).Single();

        Assert.Equal("Hello bright world", line.Text);
        Assert.Null(line.Words);
    }

    [Fact]
    public void AppleWordTimedVariantIsPreferredOverLineTimed()
    {
        Assert.Same(WordTtml, AppleMusicCatalogLyricsProvider.ChooseTtml(LineTtml, WordTtml));
        // A syllable variant that is itself only line-timed adds nothing.
        var lineTimedSyllable = LineTtml.Replace("Hello", "Other");
        Assert.Same(LineTtml, AppleMusicCatalogLyricsProvider.ChooseTtml(LineTtml, lineTimedSyllable));
        Assert.Same(WordTtml, AppleMusicCatalogLyricsProvider.ChooseTtml(null, WordTtml));
        Assert.Null(AppleMusicCatalogLyricsProvider.ChooseTtml(null, null));
    }

    [Fact]
    public void RevealFollowsWordsAndRestsInGaps()
    {
        var words = _parser.ParseSynced(WordTtml)[0].Words!;
        (double, double)[] bounds = [(0, 50), (60, 120), (130, 200)];

        Assert.Null(WordReveal.RevealedX(words, bounds, TimeSpan.FromSeconds(9.9)));
        Assert.Equal(25, WordReveal.RevealedX(words, bounds, TimeSpan.FromSeconds(10.2))!.Value, 3);
        // Between "bright" (ends 11.0) and "world" (starts 11.2) the fill waits.
        Assert.Equal(120, WordReveal.RevealedX(words, bounds, TimeSpan.FromSeconds(11.1))!.Value, 3);
        Assert.Equal(200, WordReveal.RevealedX(words, bounds, TimeSpan.FromSeconds(30))!.Value, 3);
        Assert.Equal(TimeSpan.FromSeconds(12.5), WordReveal.End(words));
    }

    [Fact]
    public void OverlappingBackgroundVocalsDoNotMoveTheFillBackwards()
    {
        LyricWord[] words =
        [
            new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), 0, 4),
            new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 5, 4, IsBackground: true)
        ];
        (double, double)[] bounds = [(0, 40), (50, 90)];

        Assert.Equal(90, WordReveal.RevealedX(words, bounds, TimeSpan.FromSeconds(2.5))!.Value, 3);
    }

    [Fact]
    public void SungWordsRiseAndStayRisenWhileTheSwellFades()
    {
        var start = TimeSpan.FromSeconds(10);
        var end = TimeSpan.FromSeconds(11);
        TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

        Assert.Equal(0, WordMotion.Rise(start, end, At(9.9)));
        Assert.Equal(0, WordMotion.Emphasis(start, end, At(9.9)));
        Assert.InRange(WordMotion.Rise(start, end, At(10.5)), 0.4, 0.6);
        Assert.Equal(1, WordMotion.Emphasis(start, end, At(10.5)), 3);
        // After the word: fully risen for good, swell gone after the release.
        Assert.Equal(1, WordMotion.Rise(start, end, At(30)));
        Assert.InRange(WordMotion.Emphasis(start, end, At(11.1)), 0.1, 0.99);
        Assert.Equal(0, WordMotion.Emphasis(start, end, end + WordMotion.Release));
        // Short words swell less than held notes.
        Assert.True(WordMotion.Emphasis(start, At(10.2), At(10.15))
            < WordMotion.Emphasis(start, end, At(10.5)));
    }

    [Fact]
    public void PiecesCoverTheTextAndKeepReadingsWhole()
    {
        var words = _parser.ParseSynced(WordTtml)[0].Words!;

        var pieces = WordMotion.Pieces(words, "Hello bright world".Length);
        Assert.Equal([(0, 6), (6, 13), (13, 18)], pieces.Select(piece => (piece.TextStart, piece.TextEnd)));

        // A reading over "bright world" moves both words as one piece.
        var merged = WordMotion.Pieces(words, 18, [(6, 18)]);
        Assert.Equal(2, merged.Count);
        Assert.Equal([1, 2], merged[1].WordIndices);
        var (rise, emphasis) = WordMotion.Evaluate(words, merged[1], TimeSpan.FromSeconds(11.9));
        Assert.True(rise is > 0 and < 1);
        Assert.True(emphasis > 0);
    }

    [Fact]
    public async Task CachedLineTimedAppleLyricsAreUpgradedOnce()
    {
        var track = TestData.Track("Hello bright world", "Test Artist");
        var lineVersion = TestData.Candidate(AppleMusicCatalogLyricsProvider.ProviderName, "42", track, LineTtml);
        var wordVersion = lineVersion with { SyncedLyrics = WordTtml };
        var apple = new FakeProvider(AppleMusicCatalogLyricsProvider.ProviderName)
        {
            Search = (_, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>([lineVersion]),
            GetById = _ => Task.FromResult<LyricsCandidate?>(wordVersion)
        };
        using var fixture = new CoordinatorFixture(apple);
        // State left by an earlier version: line-timed lyrics cached and matched.
        var fingerprint = new TrackMatcher().CreateFingerprint(track);
        await fixture.Store.SaveAutomaticMatchAsync(
            fingerprint, [lineVersion], lineVersion, fixture.Providers.ProviderSignature);

        await fixture.Coordinator.LoadTrackAsync(track);

        Assert.Equal(0, apple.SearchCount);
        Assert.Equal(1, apple.GetByIdCount);
        Assert.NotNull(fixture.Coordinator.CurrentSelection!.Lines[0].Words);
        Assert.True(AppleMusicCatalogLyricsProvider.HasWordTiming(
            (await fixture.Store.GetCachedCandidateAsync(lineVersion.Provider, lineVersion.ProviderId))?.SyncedLyrics));

        // Checked once: later plays use the cache without asking Apple again.
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(1, apple.GetByIdCount);
        Assert.NotNull(fixture.Coordinator.CurrentSelection!.Lines[0].Words);
    }

    [Fact]
    public async Task FreshlySearchedAppleLyricsAreNotFetchedAgain()
    {
        var track = TestData.Track("Hello bright world", "Test Artist");
        var apple = new FakeProvider(AppleMusicCatalogLyricsProvider.ProviderName)
        {
            Search = (t, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [TestData.Candidate(AppleMusicCatalogLyricsProvider.ProviderName, "7", t, LineTtml)])
        };
        using var fixture = new CoordinatorFixture(apple);

        await fixture.Coordinator.LoadTrackAsync(track);
        await fixture.Coordinator.LoadTrackAsync(track);

        Assert.Equal(1, apple.SearchCount);
        Assert.Equal(0, apple.GetByIdCount);
    }
}

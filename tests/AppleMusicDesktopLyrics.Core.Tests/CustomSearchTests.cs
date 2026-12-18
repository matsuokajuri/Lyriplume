using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>Looking for lyrics with details typed by the user.</summary>
public sealed class CustomSearchTests
{
    private static readonly TrackMetadata Playing = TestData.Track("Playing Song", "Playing Artist");
    private readonly TrackMatcher _matcher = new();

    [Theory]
    [InlineData("3:45", 225)]
    [InlineData(" 3：45 ", 225)]
    [InlineData("225", 225)]
    [InlineData("225秒", 225)]
    [InlineData("3分45秒", 225)]
    [InlineData("4分", 240)]
    [InlineData("1:02:03", 3723)]
    [InlineData("75:10", 4510)]
    public void DurationsAreReadInTheUsualNotations(string text, int seconds)
    {
        Assert.True(LyricsSearchQuery.TryParseDuration(text, out var duration));
        Assert.Equal(TimeSpan.FromSeconds(seconds), duration);
    }

    [Theory]
    [InlineData("3:75")]
    [InlineData("3.45")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("3:")]
    public void OtherDurationsAreRejected(string text) =>
        Assert.False(LyricsSearchQuery.TryParseDuration(text, out _));

    [Fact]
    public void BlankFieldsMakeAnEmptyQuery()
    {
        Assert.True(LyricsSearchQuery.TryParseDuration("  ", out var duration));
        Assert.Null(duration);
        Assert.True(new LyricsSearchQuery(" ", null, "", duration).IsEmpty);
        Assert.False(new LyricsSearchQuery(null, null, null, TimeSpan.FromSeconds(1)).IsEmpty);
        Assert.False(new LyricsSearchQuery(null, null, "Album", null).IsEmpty);
    }

    [Fact]
    public void DurationAloneSearchesTheSongBeingPlayed()
    {
        var track = new LyricsSearchQuery(null, null, null, TimeSpan.FromSeconds(200)).ToSearchTrack(Playing);

        Assert.Equal(Playing.Title, track.Title);
        Assert.Equal(Playing.Artist, track.Artist);
        Assert.Equal(TimeSpan.FromSeconds(200), track.Duration);

        // With any text, nothing of the song being played is mixed in.
        var byArtist = new LyricsSearchQuery(null, "Someone", null, null).ToSearchTrack(Playing);
        Assert.Equal(string.Empty, byArtist.Title);
        Assert.Equal(TimeSpan.Zero, byArtist.Duration);
    }

    [Theory]
    [InlineData("Title", "Artist", "Album", "Title Artist")]
    [InlineData("Title", "", "Album", "Title Album")]
    [InlineData("", "Artist", "Album", "Artist Album")]
    [InlineData("", "Artist", "", "Artist")]
    [InlineData("", "", "Album", "Album")]
    public void SearchWordsUseWhatWasFilledIn(string title, string artist, string album, string expected)
    {
        var track = new LyricsSearchQuery(title, artist, album, null).ToSearchTrack(Playing);
        Assert.Equal(expected, LyricsKeywords.For(track));
    }

    [Fact]
    public void AutomaticMatchingStillNeedsATitle()
    {
        var track = new TrackMetadata("", "Artist", "Album", TimeSpan.FromMinutes(3), "test");
        Assert.Null(LyricsKeywords.For(track));
        Assert.Equal("Title", LyricsKeywords.For(track with { Title = "Title", Artist = "" }));
    }

    [Fact]
    public void BlankFieldsDoNotLowerTheScore()
    {
        var found = new LyricsCandidate(
            "lrclib", "1", "Title", "Artist", "Album", 200, false, null, "[00:01.00]a");
        double Score(string? title, string? artist, string? album, int? seconds) => _matcher.Score(
            new LyricsSearchQuery(title, artist, album,
                seconds is { } value ? TimeSpan.FromSeconds(value) : null).ToSearchTrack(Playing),
            found).Score;

        var full = Score("Title", "Artist", "Album", 200);
        Assert.Equal(100, full);
        Assert.Equal(full, Score("Title", null, null, null));
        Assert.Equal(full, Score(null, "Artist", null, null));
        Assert.Equal(full, Score(null, null, "Album", null));
        // A filled-in field that differs does count.
        Assert.True(Score("Title", null, null, 260) < full);
        Assert.True(Score("Title", "Nobody", null, null) < full);
        Assert.True(Score(null, null, "Album", 260) >= 0);
    }

    [Fact]
    public void ASearchWithoutTitleDoesNotPenaliseLiveVersions()
    {
        var live = new LyricsCandidate(
            "lrclib", "1", "Title (Live)", "Artist", "", 200, false, null, "[00:01.00]a");
        var byArtist = new LyricsSearchQuery(null, "Artist", null, null).ToSearchTrack(Playing);
        Assert.Equal(100, _matcher.Score(byArtist, live).Score);
    }

    [Fact]
    public async Task ResultsAreOnlyShownAndRememberedOnceChosen()
    {
        var searched = new List<TrackMetadata>();
        var provider = new FakeProvider("lrclib")
        {
            Search = (track, _) =>
            {
                searched.Add(track);
                return Task.FromResult<IReadOnlyList<LyricsCandidate>>(track.IsCustomQuery
                    ? [
                        TestData.Candidate("lrclib", "other", track with { Title = "Something Else" }),
                        TestData.Candidate("lrclib", "wanted", track)
                    ]
                    : []);
            }
        };
        using var fixture = new CoordinatorFixture(provider);
        await fixture.Coordinator.LoadTrackAsync(Playing);
        var before = fixture.Coordinator.CurrentSelection!;
        Assert.Null(before.Selected);

        var result = await fixture.Coordinator.SearchCustomAsync(
            new LyricsSearchQuery("Real Title", null, null, null), Playing);

        Assert.Equal("Real Title", searched[^1].Title);
        Assert.Equal("wanted", result.Candidates[0].ProviderId);
        Assert.Same(before, fixture.Coordinator.CurrentSelection);

        await fixture.Coordinator.SelectCandidateAsync(before.Fingerprint, result.Candidates[0]);

        var chosen = fixture.Coordinator.CurrentSelection!;
        Assert.Equal("wanted", chosen.Selected!.ProviderId);
        Assert.Contains(chosen.Candidates, candidate => candidate.ProviderId == "wanted");
        Assert.NotEmpty(chosen.Lines);
        Assert.Null(chosen.StatusMessage);

        // The next time the song plays, the choice is used without searching.
        var searches = provider.SearchCount;
        await fixture.Coordinator.LoadTrackAsync(Playing);
        Assert.Equal("wanted", fixture.Coordinator.CurrentSelection!.Selected!.ProviderId);
        Assert.True(fixture.Coordinator.CurrentSelection.IsRememberedChoice);
        Assert.Equal(searches, provider.SearchCount);
    }

    [Theory]
    [InlineData(212.6, "3:33")]
    [InlineData(239.7, "4:00")]
    [InlineData(59.2, "0:59")]
    public void ListedDurationsAreNotRoundedUpToTheNextMinute(double seconds, string expected)
    {
        var candidate = TestData.Candidate("lrclib", "1", Playing) with { DurationSeconds = seconds };
        Assert.Contains($" · {expected} · ", candidate.DisplayName);
    }

    [Fact]
    public async Task AnEmptyQueryIsRefused()
    {
        var provider = new FakeProvider("lrclib");
        using var fixture = new CoordinatorFixture(provider);

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Coordinator.SearchCustomAsync(
            new LyricsSearchQuery("", " ", null, null), Playing));
        Assert.Equal(0, provider.SearchCount);
    }
}

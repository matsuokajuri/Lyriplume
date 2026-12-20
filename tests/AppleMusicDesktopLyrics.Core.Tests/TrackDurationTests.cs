using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>
/// After a track change Apple Music reports the previous track's duration for a
/// moment. Matching with it picked other songs and versions.
/// </summary>
public sealed class TrackDurationTests
{
    private const string Apple = AppleMusicCatalogLyricsProvider.ProviderName;
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private readonly TrackMatcher _matcher = new();

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void ThePreviousTracksDurationIsNotTaken()
    {
        var tracker = new TrackDurationTracker();
        tracker.ChangeTrack(S(243), Now, Now, isFirst: true);
        Assert.Equal(S(243), tracker.Confirmed);

        // New title, old timeline.
        tracker.ChangeTrack(S(243), Now, Now + S(100), isFirst: false);
        Assert.Equal(TimeSpan.Zero, tracker.Confirmed);
        // Seen again without a new publication, then the new timeline.
        Assert.False(tracker.Observe(S(243), Now, Now + S(100.1)));
        Assert.True(tracker.Observe(S(210), Now + S(100.5), Now + S(100.5)));
        Assert.Equal(S(210), tracker.Confirmed);
        Assert.False(tracker.Observe(S(210), Now + S(101.5), Now + S(101.5)));

        // A timeline that is already the new track's is taken at once.
        tracker.ChangeTrack(S(180), Now + S(200), Now + S(200), isFirst: false);
        Assert.Equal(S(180), tracker.Confirmed);
    }

    [Fact]
    public void TwoTracksOfTheSameLengthAreRecognisedAfterAWhile()
    {
        var tracker = new TrackDurationTracker();
        tracker.ChangeTrack(S(200), Now, Now, isFirst: true);
        tracker.ChangeTrack(S(200), Now, Now + S(50), isFirst: false);

        Assert.False(tracker.Observe(S(200), Now + S(50.1), Now + S(50.1)));
        Assert.False(tracker.Observe(S(200), Now + S(50.2), Now + S(50.2)));
        Assert.False(tracker.Observe(S(200), Now + S(50.3), Now + S(50.3)));
        Assert.True(tracker.Observe(S(200), Now + S(51.6), Now + S(51.6)));
        Assert.Equal(S(200), tracker.Confirmed);
    }

    [Fact]
    public void SkippingQuicklyDoesNotCarryADurationAlong()
    {
        var tracker = new TrackDurationTracker();
        tracker.ChangeTrack(S(299), Now, Now, isFirst: true);
        tracker.ChangeTrack(S(299), Now, Now + S(10), isFirst: false);
        tracker.ChangeTrack(S(299), Now, Now + S(10.4), isFirst: false);

        Assert.Equal(TimeSpan.Zero, tracker.Confirmed);
        Assert.True(tracker.Observe(S(205), Now + S(11), Now + S(11)));
    }

    [Fact]
    public void AppleLyricsOfAnotherSongAreNotPreferred()
    {
        var track = new TrackMetadata("Own Title", "Artist", "", S(210), "test");
        var ranked = _matcher.Rank(track,
        [
            Candidate(Apple, "other", "Different", "Artist", 211),
            Candidate("lrclib", "own", "Own Title", "Artist", 210)
        ]);
        // Same artist and length, but Apple may list this title in another
        // language: then it stays first.
        Assert.Equal("other", ranked[0].ProviderId);

        ranked = _matcher.Rank(track,
        [
            Candidate(Apple, "other", "Different", "Artist", 216),
            Candidate("lrclib", "own", "Own Title", "Artist", 210)
        ]);
        Assert.Equal("own", ranked[0].ProviderId);
    }

    [Fact]
    public void TheRightVersionWinsByItsDuration()
    {
        LyricsCandidate[] candidates =
        [
            Candidate(Apple, "slowed", "Song (降调减速版)", "Artist", 253),
            Candidate(Apple, "original", "Song", "Artist", 203)
        ];
        Assert.Equal("original", _matcher.Rank(Track(203), candidates)[0].ProviderId);
        // Without a duration the plain title decides; before, every candidate was
        // marked down alike and could fall below the limit for Apple's lyrics.
        var unknown = _matcher.Rank(Track(0), candidates);
        Assert.Equal("original", unknown[0].ProviderId);
        Assert.True(unknown[0].Score > 80);

        static TrackMetadata Track(double seconds) => new("Song", "Artist", "", S(seconds), "test");
    }

    [Fact]
    public void UnrelatedLyricsAreNotShownAutomatically()
    {
        var track = new TrackMetadata("圓", "陳奕迅", "", S(250), "test");
        var unrelated = _matcher.Rank(track, [Candidate("netease", "1", "别的歌", "某人", 250)]);
        Assert.Null(_matcher.ChooseAutomatically(unrelated));
        // The same song in the other Chinese script.
        var simplified = _matcher.Rank(track, [Candidate("qqmusic", "2", "圆", "陈奕迅", 250)]);
        Assert.NotNull(_matcher.ChooseAutomatically(simplified));
    }

    [Fact]
    public async Task TheSearchWaitsForTheTracksOwnDuration()
    {
        var searched = new List<TimeSpan>();
        var provider = new FakeProvider(Apple)
        {
            Search = (track, _) =>
            {
                searched.Add(track.Duration);
                return Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                    [Candidate(Apple, "long", "Song", "Artist", 253), Candidate(Apple, "short", "Song", "Artist", 203)]);
            }
        };
        using var fixture = new CoordinatorFixture(
            track => track with { Duration = S(203) }, provider);

        await fixture.Coordinator.LoadTrackAsync(new TrackMetadata("Song", "Artist", "", TimeSpan.Zero, "test"));

        Assert.Equal([S(203)], searched);
        Assert.Equal("short", fixture.Coordinator.CurrentSelection!.Selected!.ProviderId);
        Assert.Equal(S(203), fixture.Coordinator.CurrentSelection.Track.Duration);
    }

    [Fact]
    public async Task AWrongMatchOfAnEarlierVersionIsCorrected()
    {
        var track = new TrackMetadata("Own Title", "Artist", "", S(210), "test");
        var wrong = Candidate(Apple, "wrong", "Different", "Artist", 243);
        var right = Candidate(Apple, "right", "Own Title", "Artist", 210);
        var provider = new FakeProvider(Apple)
        {
            Search = (_, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>([right])
        };
        using var fixture = new CoordinatorFixture(provider);
        var fingerprint = _matcher.CreateFingerprint(track);
        await fixture.Store.SaveAutomaticMatchAsync(
            fingerprint, [wrong, right], wrong, fixture.Providers.ProviderSignature.Replace("v4|", "v3|"));

        await fixture.Coordinator.LoadTrackAsync(track);

        // Shown at once from the cache, then corrected.
        Assert.Contains(fixture.Published, selection => selection.Selected?.ProviderId == "wrong");
        Assert.Equal("right", fixture.Coordinator.CurrentSelection!.Selected!.ProviderId);

        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(1, provider.SearchCount);
        Assert.Equal("right", fixture.Coordinator.CurrentSelection!.Selected!.ProviderId);
    }

    [Fact]
    public async Task AnOutageKeepsTheCachedLyrics()
    {
        var track = new TrackMetadata("Song", "Artist", "", S(210), "test");
        var cached = Candidate("lrclib", "1", "Song", "Artist", 210);
        var provider = new FakeProvider("lrclib")
        {
            Search = (_, _) => throw new HttpRequestException("offline")
        };
        using var fixture = new CoordinatorFixture(provider);
        var fingerprint = _matcher.CreateFingerprint(track);
        await fixture.Store.SaveAutomaticMatchAsync(fingerprint, [cached], cached, "v3|lrclib");

        await fixture.Coordinator.LoadTrackAsync(track);
        await fixture.Coordinator.LoadTrackAsync(track);

        Assert.Equal("1", fixture.Coordinator.CurrentSelection!.Selected!.ProviderId);
        Assert.Single(await fixture.Store.GetAutomaticCandidatesAsync(fingerprint));
    }

    [Fact]
    public async Task ACachedVersionThatIsNoLongerFoundStaysAvailable()
    {
        var track = new TrackMetadata("Song", "Artist", "", S(210), "test");
        var cached = Candidate("lrclib", "good", "Song", "Artist", 210);
        var provider = new FakeProvider("lrclib")
        {
            Search = (_, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [Candidate("lrclib", "live", "Song (Live)", "Artist", 260)])
        };
        using var fixture = new CoordinatorFixture(provider);
        await fixture.Store.SaveAutomaticMatchAsync(
            _matcher.CreateFingerprint(track), [cached], cached, "v3|lrclib");

        await fixture.Coordinator.LoadTrackAsync(track);

        Assert.Equal("good", fixture.Coordinator.CurrentSelection!.Selected!.ProviderId);
    }

    private static LyricsCandidate Candidate(
        string provider, string id, string title, string artist, double seconds) =>
        new(provider, id, title, artist, "", seconds, false, null, "[00:01.00]一\n[00:04.00]二");
}

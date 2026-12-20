using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

public sealed class LyricsCoordinatorTests
{
    private static Task<IReadOnlyList<LyricsCandidate>> Found(params LyricsCandidate[] candidates) =>
        Task.FromResult<IReadOnlyList<LyricsCandidate>>(candidates);

    private static Task<IReadOnlyList<LyricsCandidate>> NetworkDown() =>
        Task.FromException<IReadOnlyList<LyricsCandidate>>(new HttpRequestException("offline"));

    [Fact]
    public async Task FailedSearchIsNotCachedAsNoLyrics()
    {
        var provider = new FakeProvider("netease") { Search = (_, _) => NetworkDown() };
        using var fixture = new CoordinatorFixture(provider);
        var track = TestData.Track();

        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Null(fixture.Coordinator.CurrentSelection!.Selected);
        Assert.Equal("status.incomplete", fixture.Coordinator.CurrentSelection.StatusMessage?.Key);

        // Network back: the next play must search again and find the lyrics.
        provider.Search = (t, _) => Found(TestData.Candidate("netease", "1", t));
        await fixture.Coordinator.LoadTrackAsync(track);

        Assert.Equal(2, provider.SearchCount);
        Assert.Equal("1", fixture.Coordinator.CurrentSelection!.Selected?.ProviderId);
        Assert.NotEmpty(fixture.Coordinator.CurrentSelection.Lines);
    }

    [Fact]
    public async Task CompleteSearchIsCachedAndNotRepeated()
    {
        var provider = new FakeProvider("netease")
        {
            Search = (t, _) => Found(TestData.Candidate("netease", "1", t))
        };
        using var fixture = new CoordinatorFixture(provider);
        var track = TestData.Track();

        await fixture.Coordinator.LoadTrackAsync(track);
        await fixture.Coordinator.LoadTrackAsync(track);

        Assert.Equal(1, provider.SearchCount);
        Assert.Equal("1", fixture.Coordinator.CurrentSelection!.Selected?.ProviderId);
    }

    [Fact]
    public async Task IncompleteCacheIsShownAndSearchedAgainWithoutReset()
    {
        var good = new FakeProvider("netease")
        {
            Search = (t, _) => Found(TestData.Candidate("netease", "1", t))
        };
        var flaky = new FakeProvider("qqmusic") { Search = (_, _) => NetworkDown() };
        using var fixture = new CoordinatorFixture(good, flaky);
        var track = TestData.Track();
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal("1", fixture.Coordinator.CurrentSelection!.Selected?.ProviderId);

        fixture.Published.Clear();
        flaky.Search = (_, _) => Found();
        await fixture.Coordinator.LoadTrackAsync(track);

        // The cached lyrics are published immediately, searched again, and not
        // republished (which would reset the view) when the result is the same.
        Assert.Equal(2, good.SearchCount);
        Assert.Equal(2, flaky.SearchCount);
        Assert.DoesNotContain(fixture.Published, selection => selection.StatusMessage?.Key == "status.searching");
        Assert.Single(fixture.Published, selection => selection.Selected is not null);

        // That search was complete, so a third play uses the cache only.
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(2, good.SearchCount);
    }

    [Fact]
    public async Task SupersededLoadNeitherThrowsNorPublishes()
    {
        var release = new TaskCompletionSource();
        var provider = new FakeProvider("netease")
        {
            Search = async (t, token) =>
            {
                if (t.Title == "旧歌")
                {
                    await release.Task.WaitAsync(token);
                }

                return [TestData.Candidate("netease", t.Title, t)];
            }
        };
        using var fixture = new CoordinatorFixture(provider);

        var oldLoad = fixture.Coordinator.LoadTrackAsync(TestData.Track("旧歌"));
        await fixture.Coordinator.LoadTrackAsync(TestData.Track("新歌"));
        release.SetResult();
        await oldLoad; // must complete quietly

        Assert.Equal("新歌", fixture.Coordinator.CurrentSelection!.Track.Title);
        Assert.Equal("新歌", fixture.Coordinator.CurrentSelection.Selected?.ProviderId);
        Assert.DoesNotContain(fixture.Published, selection => selection.Selected?.ProviderId == "旧歌");
    }

    [Fact]
    public async Task ChoiceForAnEarlierTrackIsSavedButNotShown()
    {
        var provider = new FakeProvider("netease")
        {
            Search = (t, _) => Found(TestData.Candidate("netease", t.Title, t))
        };
        using var fixture = new CoordinatorFixture(provider);
        var first = TestData.Track("第一首");
        await fixture.Coordinator.LoadTrackAsync(first);
        var firstFingerprint = fixture.Coordinator.CurrentSelection!.Fingerprint;
        var alternative = TestData.Candidate("netease", "alt", first);

        await fixture.Coordinator.LoadTrackAsync(TestData.Track("第二首"));
        await fixture.Coordinator.SelectCandidateAsync(firstFingerprint, alternative);

        Assert.Equal("第二首", fixture.Coordinator.CurrentSelection!.Selected?.ProviderId);
        Assert.Equal("alt", (await fixture.Store.GetChoiceAsync(firstFingerprint))?.ProviderId);
    }

    [Fact]
    public void LegacyFingerprintsDistinguishVersions()
    {
        var matcher = new TrackMatcher();
        var studio = TestData.Track("Song");
        var live = TestData.Track("Song (Live)");
        var otherArtist = TestData.Track("Song", "Someone Else");

        var studioFingerprints = matcher.CreateLegacyFingerprints(studio);
        Assert.Empty(studioFingerprints.Intersect(matcher.CreateLegacyFingerprints(live)));
        Assert.Empty(studioFingerprints.Intersect(matcher.CreateLegacyFingerprints(otherArtist)));
        // Covers zero and stale durations reported around a track change.
        Assert.Equal(1801, studioFingerprints.Count);
    }
}

using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

public sealed class LyricsOffsetTests
{
    private static (FakeProvider Apple, FakeProvider Kugou) Providers() =>
    (
        new FakeProvider(AppleMusicCatalogLyricsProvider.ProviderName)
        {
            Search = (track, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [TestData.Candidate(AppleMusicCatalogLyricsProvider.ProviderName, "apple-1", track)])
        },
        new FakeProvider("kugou")
        {
            Search = (track, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [TestData.Candidate("kugou", "kugou-1", track)])
        });

    [Fact]
    public async Task AppleLyricsOffsetIsAppliedAndRememberedPerVersion()
    {
        var (apple, kugou) = Providers();
        using var fixture = new CoordinatorFixture(apple, kugou);
        var track = TestData.Track();
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(AppleMusicCatalogLyricsProvider.ProviderName,
            fixture.Coordinator.CurrentSelection!.Selected?.Provider);

        for (var step = 0; step < 3; step++)
        {
            await fixture.Coordinator.AdjustPlaybackOffsetAsync(TimeSpan.FromMilliseconds(100));
        }

        // Exactly +0.3 s (no floating-point drift), applied to the lyric clock.
        Assert.Equal(TimeSpan.FromMilliseconds(300), fixture.Coordinator.CurrentSelection!.PlaybackOffset);
        Assert.Equal(TimeSpan.FromMilliseconds(300), fixture.Coordinator.GetLyricsPosition());

        // Remembered when the track plays again.
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(TimeSpan.FromMilliseconds(300), fixture.Coordinator.CurrentSelection!.PlaybackOffset);

        // Another lyric version of the same track does not inherit it.
        var fingerprint = fixture.Coordinator.CurrentSelection.Fingerprint;
        var kugouVersion = fixture.Coordinator.CurrentSelection.Candidates
            .Single(candidate => candidate.Provider == "kugou");
        await fixture.Coordinator.SelectCandidateAsync(fingerprint, kugouVersion);
        Assert.Equal(TimeSpan.Zero, fixture.Coordinator.CurrentSelection!.PlaybackOffset);
    }

    [Fact]
    public async Task OlderPerSongOffsetStillAppliesToNonAppleVersionsOnly()
    {
        var (apple, kugou) = Providers();
        using var fixture = new CoordinatorFixture(apple, kugou);
        var track = TestData.Track();
        var fingerprint = new TrackMatcher().CreateFingerprint(track);
        await fixture.Store.SavePlaybackOffsetAsync(fingerprint, TimeSpan.FromMilliseconds(500));

        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(TimeSpan.Zero, fixture.Coordinator.CurrentSelection!.PlaybackOffset);

        var kugouVersion = fixture.Coordinator.CurrentSelection.Candidates
            .Single(candidate => candidate.Provider == "kugou");
        await fixture.Coordinator.SelectCandidateAsync(fingerprint, kugouVersion);
        Assert.Equal(TimeSpan.FromMilliseconds(500), fixture.Coordinator.CurrentSelection!.PlaybackOffset);

        // Resetting stores an explicit zero, which overrides the older value.
        await fixture.Coordinator.ResetPlaybackOffsetAsync();
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal("kugou", fixture.Coordinator.CurrentSelection!.Selected?.Provider);
        Assert.Equal(TimeSpan.Zero, fixture.Coordinator.CurrentSelection.PlaybackOffset);
    }

    [Fact]
    public async Task OffsetIsClampedToFiveSeconds()
    {
        var (apple, kugou) = Providers();
        using var fixture = new CoordinatorFixture(apple, kugou);
        await fixture.Coordinator.LoadTrackAsync(TestData.Track());

        await fixture.Coordinator.AdjustPlaybackOffsetAsync(TimeSpan.FromSeconds(-8));

        Assert.Equal(TimeSpan.FromSeconds(-5), fixture.Coordinator.CurrentSelection!.PlaybackOffset);
    }
}

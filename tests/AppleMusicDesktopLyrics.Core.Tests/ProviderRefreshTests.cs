using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>Searching every source again from the lyrics source picker.</summary>
public sealed class ProviderRefreshTests
{
    [Fact]
    public async Task RematchFindsNewVersionsWithoutReplacingTheLyrics()
    {
        var track = TestData.Track("Song", "Artist");
        var provider = new FakeProvider("lrclib")
        {
            Search = (t, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [TestData.Candidate("lrclib", "1", t)])
        };
        using var fixture = new CoordinatorFixture(provider);
        await fixture.Coordinator.LoadTrackAsync(track);
        provider.Search = (t, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
            [TestData.Candidate("lrclib", "1", t), TestData.Candidate("lrclib", "2", t)]);
        int publishedBefore;
        lock (fixture.Published)
        {
            publishedBefore = fixture.Published.Count;
        }

        var result = await fixture.Coordinator.RefreshFromProvidersAsync(announce: false);

        Assert.Equal(ProviderRefreshResult.Complete, result);
        Assert.Equal(2, fixture.Coordinator.CurrentSelection!.Candidates.Count);
        lock (fixture.Published)
        {
            // Only the result: no "searching" notice in place of the lyrics.
            Assert.Single(fixture.Published.Skip(publishedBefore));
            Assert.Null(fixture.Published[^1].StatusMessage);
        }
    }

    [Fact]
    public async Task RematchKeepsTheRememberedVersion()
    {
        var track = TestData.Track("Song", "Artist");
        var first = TestData.Candidate("lrclib", "1", track);
        var second = TestData.Candidate("lrclib", "2", track);
        var provider = new FakeProvider("lrclib")
        {
            Search = (_, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>([first, second])
        };
        using var fixture = new CoordinatorFixture(provider);
        await fixture.Coordinator.LoadTrackAsync(track);
        var chosen = fixture.Coordinator.CurrentSelection!.Selected!.ProviderId == "1" ? second : first;
        await fixture.Coordinator.SelectCandidateAsync(
            fixture.Coordinator.CurrentSelection!.Fingerprint, chosen);

        await fixture.Coordinator.RefreshFromProvidersAsync(announce: false);

        Assert.True(fixture.Coordinator.CurrentSelection!.IsRememberedChoice);
        Assert.Equal(chosen.ProviderId, fixture.Coordinator.CurrentSelection.Selected!.ProviderId);
    }

    [Fact]
    public async Task UnreachableSourcesKeepThePreviousResult()
    {
        var track = TestData.Track("Song", "Artist");
        var provider = new FakeProvider("lrclib")
        {
            Search = (t, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [TestData.Candidate("lrclib", "1", t)])
        };
        using var fixture = new CoordinatorFixture(provider);
        await fixture.Coordinator.LoadTrackAsync(track);
        var before = fixture.Coordinator.CurrentSelection;
        provider.Search = (_, _) => throw new HttpRequestException("offline");

        var result = await fixture.Coordinator.RefreshFromProvidersAsync(announce: false);

        Assert.Equal(ProviderRefreshResult.Failed, result);
        Assert.Same(before, fixture.Coordinator.CurrentSelection);
    }
}

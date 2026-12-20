using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>Lyrics saved from sources that are no longer searched.</summary>
public sealed class FormerSourcesTests
{
    private const string FormerSignature = "v4|lrclib|qqmusic|netease|musixmatch";

    [Fact]
    public void OnlyTheseSourcesAreSearched()
    {
        using var providers = new LyricsProviderAggregator();
        Assert.Equal(["applemusic", "amll", "lrclib", "kugou"], providers.ProviderNames);
    }

    [Theory]
    [InlineData("netease")]
    [InlineData("musixmatch")]
    [InlineData("qqmusic")]
    public async Task WhatWasSavedStaysUsable(string former)
    {
        var track = TestData.Track();
        var saved = TestData.Candidate(former, "1", track);
        var current = new FakeProvider("lrclib");
        using var fixture = new CoordinatorFixture(current);
        var fingerprint = new TrackMatcher().CreateFingerprint(track);
        await fixture.Store.SaveAutomaticMatchAsync(fingerprint, [saved], saved, FormerSignature);

        // Shown at once, and the search with the present sources finds nothing else.
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(1, current.SearchCount);
        Assert.Equal(former, fixture.Coordinator.CurrentSelection!.Selected?.Provider);
        // With its proper name, not the internal one.
        Assert.NotEqual(former, fixture.Coordinator.CurrentSelection.Selected!.ProviderDisplayName);
        Assert.NotEmpty(fixture.Coordinator.CurrentSelection.Lines);

        // That result is final, as with any other song.
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(1, current.SearchCount);

        // Searching again does not throw away what could not be found again.
        Assert.Equal(ProviderRefreshResult.Complete, await fixture.Coordinator.RefreshFromProvidersAsync());
        Assert.Equal(former, fixture.Coordinator.CurrentSelection.Selected?.Provider);

        // Others can be chosen, and the saved ones again.
        var other = TestData.Candidate("lrclib", "2", track);
        current.Search = (_, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>([other]);
        await fixture.Coordinator.RefreshFromProvidersAsync();
        Assert.Equal(2, fixture.Coordinator.CurrentSelection.Candidates.Count);
        await fixture.Coordinator.SelectCandidateAsync(fingerprint, other);
        await fixture.Coordinator.SelectCandidateAsync(fingerprint, saved);
        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(former, fixture.Coordinator.CurrentSelection.Selected?.Provider);
        Assert.True(fixture.Coordinator.CurrentSelection.IsRememberedChoice);
    }

    [Fact]
    public async Task TheTokenOfTheFormerSourceIsDeleted()
    {
        var folder = Directory.CreateTempSubdirectory("amdl-former-").FullName;
        try
        {
            var token = Path.Combine(folder, "musixmatch-token.json");
            await File.WriteAllTextAsync(token, "{}");
            var store = new LyricsPreferenceStore(Path.Combine(folder, "lyrics.db"));
            await store.InitializeAsync();
            Assert.False(File.Exists(token));
            // And nothing is wrong when there is none.
            await store.InitializeAsync();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }
}

using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

public sealed class LyricsParsingTests
{
    private readonly LrcParser _parser = new();

    [Fact]
    public void PositiveOffsetMakesLyricsAppearSooner()
    {
        var lines = _parser.ParseSynced("[offset:500]\n[00:10.00]歌词");
        Assert.Equal(TimeSpan.FromMilliseconds(9500), lines.Single().Start);
    }

    [Fact]
    public void LinesSharingATimestampKeepSourceOrder()
    {
        var lines = _parser.ParseSynced("[00:05.00]Zeta original\n[00:05.00]Alpha translation");
        Assert.Equal(["Zeta original", "Alpha translation"], lines.Select(line => line.Text));
    }

    [Fact]
    public void UntimedTextInTheSyncedFieldIsShownAsPlainLyrics()
    {
        var track = TestData.Track();
        var candidate = TestData.Candidate("kugou", "1", track, synced: "第一句\n第二句");

        Assert.False(candidate.IsSynced);
        Assert.Equal(["第一句", "第二句"], _parser.Parse(candidate).Select(line => line.Text));
    }

    [Fact]
    public void TimedLrcAndTtmlCountAsSynced()
    {
        var track = TestData.Track();
        Assert.True(TestData.Candidate("netease", "1", track).IsSynced);
        Assert.True(TestData.Candidate("applemusic", "2", track,
            synced: """<tt><body><p begin="1.0">a</p></body></tt>""").IsSynced);
    }
}

public sealed class LyricsDownloadsTests
{
    private static Task<LyricsCandidate?> Succeed(string id) =>
        Task.FromResult<LyricsCandidate?>(TestData.Candidate("qqmusic", id, TestData.Track()));

    [Fact]
    public async Task OneFailedDownloadKeepsTheOthers()
    {
        var results = await LyricsDownloads.CollectCandidatesAsync(
            [Succeed("1"), Task.FromException<LyricsCandidate?>(new HttpRequestException()),
             Task.FromCanceled<LyricsCandidate?>(new CancellationToken(true)), Succeed("2")],
            CancellationToken.None);

        Assert.Equal(["1", "2"], results.Select(candidate => candidate.ProviderId));
    }

    [Fact]
    public async Task AllDownloadsFailingReportsTheProviderAsFailed()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => LyricsDownloads.CollectCandidatesAsync(
            [Task.FromException<LyricsCandidate?>(new HttpRequestException()),
             Task.FromException<LyricsCandidate?>(new HttpRequestException())],
            CancellationToken.None));
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LyricsDownloads.CollectCandidatesAsync([Succeed("1")], cancellation.Token));
    }

    [Fact]
    public async Task UnresponsiveProviderDoesNotHoldBackTheOthers()
    {
        var never = new TaskCompletionSource<IReadOnlyList<LyricsCandidate>>();
        var track = TestData.Track();
        using var aggregator = new LyricsProviderAggregator(
        [
            new FakeProvider("fast")
            {
                Search = (t, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                    [TestData.Candidate("fast", "1", t)])
            },
            new FakeProvider("hung") { Search = (_, _) => never.Task }
        ])
        {
            SearchDeadline = TimeSpan.FromMilliseconds(200)
        };

        var started = System.Diagnostics.Stopwatch.StartNew();
        var result = await aggregator.SearchWithStatusAsync(track);

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal("1", Assert.Single(result.Candidates).ProviderId);
        Assert.Equal(["hung"], result.FailedProviders);
    }

    [Fact]
    public async Task ProviderFailureIsReportedSeparatelyFromNoResults()
    {
        using var aggregator = new LyricsProviderAggregator(
        [
            new FakeProvider("ok"),
            new FakeProvider("down")
            {
                Search = (_, _) => Task.FromException<IReadOnlyList<LyricsCandidate>>(
                    new TaskCanceledException("HttpClient timeout"))
            }
        ]);

        var result = await aggregator.SearchWithStatusAsync(TestData.Track());

        Assert.False(result.IsComplete);
        Assert.Equal(["down"], result.FailedProviders);
    }
}

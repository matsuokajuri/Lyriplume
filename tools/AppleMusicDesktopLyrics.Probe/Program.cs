using System.Text;
using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Services;
using AppleMusicDesktopLyrics.Core.Models;
using Microsoft.Data.Sqlite;

Console.OutputEncoding = Encoding.UTF8;

using var coordinator = new LyricsCoordinator();
await coordinator.InitializeAsync();
var selection = coordinator.CurrentSelection;

if (selection is null)
{
    Console.Error.WriteLine("没有检测到 Apple Music 媒体会话。请先播放一首歌。");
    Environment.ExitCode = 2;
    return;
}

if (args.Contains("--verify-preference-store", StringComparer.OrdinalIgnoreCase))
{
    var candidate = selection.Candidates.FirstOrDefault()
        ?? throw new InvalidOperationException("没有候选歌词，无法验证选择记忆。");
    var temporaryDatabase = Path.Combine(
        Path.GetTempPath(),
        $"AppleMusicDesktopLyrics-{Guid.NewGuid():N}.db");
    try
    {
        var store = new LyricsPreferenceStore(temporaryDatabase);
        await store.InitializeAsync();
        var fingerprint = new TrackMatcher().CreateFingerprint(selection.Track);
        await store.SaveAutomaticMatchAsync(
            fingerprint,
            selection.Candidates,
            candidate);
        var restoredAutomaticChoice = await store.GetAutomaticChoiceAsync(fingerprint);
        var restoredAutomaticCandidates = await store.GetAutomaticCandidatesAsync(fingerprint);
        await store.SaveChoiceAsync(fingerprint, candidate);
        var restoredChoice = await store.GetChoiceAsync(fingerprint);
        var restoredCandidate = await store.GetCachedCandidateAsync(
            candidate.Provider,
            candidate.ProviderId);
        var testOffset = TimeSpan.FromMilliseconds(1500);
        await store.SavePlaybackOffsetAsync(fingerprint, testOffset);
        var restoredOffset = await store.GetPlaybackOffsetAsync(fingerprint);
        if (restoredAutomaticChoice?.ProviderId != candidate.ProviderId
            || restoredAutomaticCandidates.Count != selection.Candidates.Count
            || restoredAutomaticCandidates.FirstOrDefault()?.ProviderId
                != selection.Candidates.FirstOrDefault()?.ProviderId
            || restoredChoice?.ProviderId != candidate.ProviderId
            || restoredCandidate?.ProviderId != candidate.ProviderId
            || restoredOffset != testOffset)
        {
            throw new InvalidOperationException("SQLite 选择或时间偏移记忆往返验证失败。");
        }

        Console.Error.WriteLine("PREFERENCE_STORE_OK");
    }
    finally
    {
        SqliteConnection.ClearAllPools();
        File.Delete(temporaryDatabase);
        File.Delete(temporaryDatabase + "-shm");
        File.Delete(temporaryDatabase + "-wal");
    }
}

var firstLine = selection.Lines
    .Select(line => line.Text.Trim())
    .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));

var result = new
{
    track = new
    {
        selection.Track.Title,
        selection.Track.Artist,
        selection.Track.Album,
        durationSeconds = Math.Round(selection.Track.Duration.TotalSeconds, 3)
    },
    candidateCount = selection.Candidates.Count,
    sourceCounts = selection.Candidates
        .GroupBy(candidate => candidate.Provider)
        .ToDictionary(group => group.Key, group => group.Count()),
    selected = selection.Selected is null
        ? null
        : new
        {
            selection.Selected.Provider,
            selection.Selected.ProviderId,
            selection.Selected.TrackName,
            selection.Selected.ArtistName,
            selection.Selected.AlbumName,
            selection.Selected.DurationSeconds,
            selection.Selected.Score,
            selection.Selected.IsSynced
        },
    remembered = selection.IsRememberedChoice,
    defaultPlaybackOffsetSeconds = coordinator.DefaultPlaybackOffset.TotalSeconds,
    manualPlaybackOffsetSeconds = selection.PlaybackOffset.TotalSeconds,
    firstLine,
    status = selection.StatusMessage
};

Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions
{
    WriteIndented = true
}));

if (args.Contains("--smoke-providers", StringComparer.OrdinalIgnoreCase))
{
    var smokeTrack = new TrackMetadata(
        "Hello",
        "Adele",
        "25",
        TimeSpan.FromSeconds(295),
        "provider-smoke-test");
    ILyricsProvider[] smokeProviders =
    [
        new LrclibLyricsProvider(),
        new QqMusicLyricsProvider(),
        new KugouLyricsProvider(),
        new NeteaseLyricsProvider(),
        new MusixmatchLyricsProvider()
    ];
    try
    {
        var smokeTasks = smokeProviders.Select(async provider => new
        {
            provider.Name,
            Count = (await provider.SearchAsync(smokeTrack)).Count
        });
        var smokeResults = await Task.WhenAll(smokeTasks);
        Console.Error.WriteLine(
            "PROVIDER_SMOKE=" + JsonSerializer.Serialize(smokeResults));
        if (smokeResults.Any(item => item.Count == 0))
        {
            Environment.ExitCode = 4;
        }
    }
    finally
    {
        foreach (var provider in smokeProviders)
        {
            provider.Dispose();
        }
    }
}

if (selection.Selected is null || string.IsNullOrWhiteSpace(firstLine))
{
    Environment.ExitCode = 3;
}

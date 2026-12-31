using Lyriplume.Core.Models;
using Lyriplume.Core.Services;

namespace Lyriplume.Core.Tests;

internal static class TestData
{
    public static TrackMetadata Track(string title = "测试歌曲", string artist = "测试歌手") =>
        new(title, artist, "测试专辑", TimeSpan.FromSeconds(200), "AppleInc.AppleMusicWin_test!App");

    public static LyricsCandidate Candidate(
        string provider,
        string id,
        TrackMetadata track,
        string synced = "[00:01.00]第一句\n[00:04.00]第二句") =>
        new(provider, id, track.Title, track.Artist, track.Album,
            track.Duration.TotalSeconds, false, null, synced);
}

/// <summary>A provider whose search result or failure is set by the test.</summary>
internal sealed class FakeProvider(string name) : ILyricsProvider
{
    public string Name { get; } = name;
    public Func<TrackMetadata, CancellationToken, Task<IReadOnlyList<LyricsCandidate>>> Search { get; set; } =
        (_, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>([]);
    public int SearchCount { get; private set; }

    public Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default)
    {
        SearchCount++;
        return Search(track, cancellationToken);
    }

    public Func<string, Task<LyricsCandidate?>> GetById { get; set; } =
        _ => Task.FromResult<LyricsCandidate?>(null);
    public int GetByIdCount { get; private set; }

    public Task<LyricsCandidate?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        GetByIdCount++;
        return GetById(id);
    }

    public void Dispose()
    {
    }
}

internal sealed class NoNativeLyrics : INativeLyricsCandidateSource
{
    public bool IsAvailable => false;

    public Task<NativeLyricsSnapshot?> ReadAsync(
        TrackMetadata expectedTrack,
        long trackGeneration,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<NativeLyricsSnapshot?>(null);

    public void Dispose()
    {
    }
}

/// <summary>A coordinator over fake providers and a throw-away database.</summary>
internal sealed class CoordinatorFixture : IDisposable
{
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(), $"lyriplume-tests-{Guid.NewGuid():N}.db");

    public CoordinatorFixture(params FakeProvider[] providers)
        : this(null, providers)
    {
    }

    /// <param name="confirmDuration">Stands in for the playback source, which
    /// knows a track's duration only some time after its title.</param>
    public CoordinatorFixture(
        Func<TrackMetadata, TrackMetadata>? confirmDuration,
        params FakeProvider[] providers)
    {
        Store = new LyricsPreferenceStore(_databasePath);
        Store.InitializeAsync().GetAwaiter().GetResult();
        Providers = new LyricsProviderAggregator(providers);
        Coordinator = new LyricsCoordinator(
            providers: Providers,
            store: Store,
            nativeLyrics: new NoNativeLyrics())
        {
            DurationResolver = confirmDuration is null
                ? null
                : (track, _) => Task.FromResult(confirmDuration(track)),
            CompletionDelay = TimeSpan.Zero,
            CompletionInterval = TimeSpan.Zero,
            CompletionPause = TimeSpan.Zero
        };
        Coordinator.SelectionChanged += (_, selection) =>
        {
            lock (Published)
            {
                Published.Add(selection);
            }
        };
    }

    /// <summary>Closes the connections kept for a database, so that it can be deleted. Only
    /// those: other tests run at the same time.</summary>
    public static void ReleaseDatabase(string path)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate
            }.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
    }

    public LyricsPreferenceStore Store { get; }
    public LyricsProviderAggregator Providers { get; }
    public LyricsCoordinator Coordinator { get; }
    public List<LyricsSelection> Published { get; } = [];

    public void Dispose()
    {
        Coordinator.Dispose();
        ReleaseDatabase(_databasePath);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                File.Delete(_databasePath + suffix);
            }
            catch (IOException)
            {
            }
        }
    }
}

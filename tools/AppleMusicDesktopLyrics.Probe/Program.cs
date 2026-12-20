using System.Text;
using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Services;
using AppleMusicDesktopLyrics.Core.Models;
using Microsoft.Data.Sqlite;

Console.OutputEncoding = Encoding.UTF8;

if (args.Contains("--watch-playback-clock", StringComparer.OrdinalIgnoreCase))
{
    var watchFlagIndex = Array.FindIndex(args, argument =>
        string.Equals(argument, "--watch-playback-clock", StringComparison.OrdinalIgnoreCase));
    if (watchFlagIndex + 2 >= args.Length
        || !double.TryParse(args[watchFlagIndex + 1], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var watchSeconds))
    {
        throw new ArgumentException("--watch-playback-clock requires <seconds> <log path>.");
    }

    await PlaybackClockWatch.RunAsync(TimeSpan.FromSeconds(watchSeconds), args[watchFlagIndex + 2]);
    return;
}

if (args.Contains("--replay-clock-phase", StringComparer.OrdinalIgnoreCase))
{
    var replayFlagIndex = Array.FindIndex(args, argument =>
        string.Equals(argument, "--replay-clock-phase", StringComparison.OrdinalIgnoreCase));
    if (replayFlagIndex + 1 >= args.Length)
    {
        throw new ArgumentException("--replay-clock-phase requires a log path.");
    }

    DateTimeOffset? before = null;
    var beforeFlagIndex = Array.FindIndex(args, argument =>
        string.Equals(argument, "--before", StringComparison.OrdinalIgnoreCase));
    if (beforeFlagIndex >= 0)
    {
        if (beforeFlagIndex + 1 >= args.Length)
        {
            throw new ArgumentException("--before requires an ISO timestamp.");
        }

        before = DateTimeOffset.Parse(
            args[beforeFlagIndex + 1],
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None);
    }

    ClockPhaseReplay.Run(args[replayFlagIndex + 1], before);
    return;
}

if (args.Contains("--verify-cached-apple-ttml", StringComparer.OrdinalIgnoreCase))
{
    var databasePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AppleMusicDesktopLyrics",
        "lyrics.db");
    using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly");
    connection.Open();
    using var command = connection.CreateCommand();
    command.CommandText =
        """
        SELECT CAST(matches.provider_id AS TEXT), cache.synced_lyrics
        FROM track_matches AS matches
        INNER JOIN lyrics_cache AS cache
            ON cache.provider = matches.provider
           AND cache.provider_id = matches.provider_id
        WHERE matches.provider = 'applemusic'
          AND matches.is_selected = 1
          AND cache.synced_lyrics IS NOT NULL
        ORDER BY matches.matched_at DESC
        LIMIT 1;
        """;
    using var reader = command.ExecuteReader();
    if (!reader.Read())
    {
        throw new InvalidOperationException("缓存中没有已选中的 Apple 同步歌词。");
    }

    var providerId = reader.GetString(0);
    var cachedLines = new LrcParser().ParseSynced(reader.GetString(1));
    if (cachedLines.Count == 0 || cachedLines[^1].Start < TimeSpan.FromMinutes(1))
    {
        throw new InvalidOperationException("Apple 缓存歌词未能解析到一分钟以后。");
    }

    Console.WriteLine(JsonSerializer.Serialize(new
    {
        providerId,
        lineCount = cachedLines.Count,
        lastStartSeconds = cachedLines[^1].Start.TotalSeconds,
        lastEndSeconds = cachedLines[^1].End?.TotalSeconds
    }));
    return;
}

using var coordinator = new LyricsCoordinator();
await coordinator.InitializeAsync();
var selection = coordinator.CurrentSelection;

if (selection is null)
{
    Console.Error.WriteLine("没有检测到 Apple Music 媒体会话。请先播放一首歌。");
    Environment.ExitCode = 2;
    return;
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
    firstLine,
    status = selection.StatusMessage?.ToString()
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

using System.Text;
using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Services;
using AppleMusicDesktopLyrics.Core.Models;
using Microsoft.Data.Sqlite;

Console.OutputEncoding = Encoding.UTF8;

if (args.Contains("--compare-apple-lyrics", StringComparer.OrdinalIgnoreCase))
{
    await AppleLyricsVariantComparison.RunAsync();
    return;
}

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

if (args.Contains("--verify-clock-phase", StringComparer.OrdinalIgnoreCase))
{
    ClockPhaseVerification.Run();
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

if (args.Contains("--verify-ttml-clock", StringComparer.OrdinalIgnoreCase))
{
    const string clockTtml = """
        <tt xmlns="http://www.w3.org/ns/ttml">
          <body><div>
            <p begin="59.500" end="1:00.000">before minute</p>
            <p begin="1:00.250" end="1:02.000">one minute</p>
            <p begin="01:02.750" end="01:03.000">compact clock</p>
            <p begin="00:01:03.125" end="00:01:04.000">full clock</p>
          </div></body>
        </tt>
        """;
    var parsedLines = new LrcParser().ParseSynced(clockTtml);
    TimeSpan[] expectedStarts =
    [
        TimeSpan.FromSeconds(59.5),
        TimeSpan.FromSeconds(60.25),
        TimeSpan.FromSeconds(62.75),
        TimeSpan.FromSeconds(63.125)
    ];
    if (parsedLines.Count != expectedStarts.Length
        || !parsedLines.Select(line => line.Start).SequenceEqual(expectedStarts)
        || parsedLines[0].End != TimeSpan.FromSeconds(60))
    {
        throw new InvalidOperationException(
            "Apple TTML 分钟时钟格式解析验证失败。实际时间：" +
            string.Join(", ", parsedLines.Select(line => line.Start.TotalSeconds)));
    }

    Console.WriteLine("TTML_CLOCK_OK " +
        string.Join(", ", parsedLines.Select(line => line.Start.TotalSeconds)));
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

if (args.Contains("--verify-stable-track-cache", StringComparer.OrdinalIgnoreCase))
{
    var matcher = new TrackMatcher();
    var currentTrack = new TrackMetadata(
        "僕らなら",
        "ラブリーサマーちゃん",
        "LSC",
        TimeSpan.FromSeconds(375.866),
        "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App");
    var stableFingerprint = matcher.CreateFingerprint(currentTrack);
    var zeroDurationFingerprint = matcher.CreateFingerprint(
        currentTrack with { Duration = TimeSpan.Zero });
    var staleDurationFingerprint = matcher.CreateFingerprint(
        currentTrack with { Duration = TimeSpan.FromSeconds(240) });
    if (stableFingerprint != zeroDurationFingerprint
        || stableFingerprint != staleDurationFingerprint)
    {
        throw new InvalidOperationException("歌曲指纹仍会随播放时长变化。");
    }

    var candidate = new LyricsCandidate(
        "netease",
        "stable-cache-test",
        currentTrack.Title,
        currentTrack.Artist,
        currentTrack.Album,
        currentTrack.Duration.TotalSeconds,
        false,
        "第一句\n第二句",
        "[00:01.00]第一句\n[00:04.00]第二句");
    var temporaryDatabase = Path.Combine(
        Path.GetTempPath(),
        $"AppleMusicDesktopLyrics-stable-cache-{Guid.NewGuid():N}.db");
    // A fingerprint in the pre-v2 format (2-second duration bucket), recorded
    // while Apple Music still reported the previous track's 240-second duration.
    var legacyFingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        Encoding.UTF8.GetBytes(
            $"{matcher.NormalizeTitle(currentTrack.Title)}\0" +
            $"{matcher.NormalizeArtist(currentTrack.Artist)}\0\0240")));
    try
    {
        var store = new LyricsPreferenceStore(temporaryDatabase);
        var providers = new LyricsProviderAggregator();
        await store.InitializeAsync();
        await store.SaveAutomaticMatchAsync(
            legacyFingerprint,
            [candidate],
            candidate,
            providers.ProviderSignature);
        await store.SaveChoiceAsync(legacyFingerprint, candidate);
        await store.SavePlaybackOffsetAsync(
            legacyFingerprint,
            TimeSpan.FromMilliseconds(500));

        var legacyFingerprints = await store.FindLegacyFingerprintsAsync(
            matcher.CreateLegacyFingerprints(currentTrack));
        if (!legacyFingerprints.Contains(legacyFingerprint, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("未能按歌曲元数据找到旧版缓存指纹。");
        }

        // Another version (or another song whose candidates share the name)
        // must not inherit this track's choice, matches or offset.
        var liveVersion = currentTrack with { Title = currentTrack.Title + " (Live)" };
        if ((await store.FindLegacyFingerprintsAsync(
                matcher.CreateLegacyFingerprints(liveVersion))).Count != 0)
        {
            throw new InvalidOperationException("Live 版本错误地继承了录音室版的旧版缓存。");
        }

        using (var migrationCoordinator = new LyricsCoordinator(
                   providers: providers,
                   store: store,
                   matcher: matcher))
        {
            var migrationMethod = typeof(LyricsCoordinator).GetMethod(
                "TryMigrateLegacyPreferencesAsync",
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("未找到旧版缓存迁移入口。");
            var migrationTask = migrationMethod.Invoke(
                migrationCoordinator,
                [currentTrack, stableFingerprint, CancellationToken.None]) as Task<bool>
                ?? throw new InvalidOperationException("旧版缓存迁移入口返回类型异常。");
            if (!await migrationTask)
            {
                throw new InvalidOperationException("旧版缓存迁移没有写入任何数据。");
            }
        }

        var migratedAutomaticChoice = await store.GetAutomaticChoiceAsync(stableFingerprint);
        var migratedManualChoice = await store.GetChoiceAsync(stableFingerprint);
        var migratedOffset = await store.GetPlaybackOffsetAsync(stableFingerprint);
        if (migratedAutomaticChoice?.ProviderId != candidate.ProviderId
            || migratedManualChoice?.ProviderId != candidate.ProviderId
            || migratedOffset != TimeSpan.FromMilliseconds(500))
        {
            throw new InvalidOperationException("旧版自动匹配、用户选择或时间偏移迁移不完整。");
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            stableFingerprint,
            durationInvariant = true,
            legacyFingerprintFound = true,
            automaticChoiceMigrated = true,
            manualChoiceMigrated = true,
            playbackOffsetMigrated = true
        }));
    }
    finally
    {
        SqliteConnection.ClearAllPools();
        File.Delete(temporaryDatabase);
        File.Delete(temporaryDatabase + "-shm");
        File.Delete(temporaryDatabase + "-wal");
    }

    return;
}

if (args.Contains("--verify-furigana", StringComparer.OrdinalIgnoreCase))
{
    var service = new JapaneseFuriganaService();
    const string sample = "割り切る人は黙った";
    var segments = service.CreateSegments(sample);
    var reconstructed = string.Concat(segments.Select(segment => segment.Text));
    var kanaOnly = service.CreateSegments("きみのなは");
    var celebration = service.CreateSegments("お祝い");
    LyricLine[] mislabeledJapaneseLines =
    [
        new(
            TimeSpan.Zero,
            "静かな朝の駅前で 新しい傘を買う",
            LanguageTag: "en"),
        new(
            TimeSpan.FromSeconds(4),
            "図書館へ歩いて 午後の予定は未定",
            LanguageTag: "en")
    ];
    var mislabeledProfile = new LyricsLanguageService().Analyze(mislabeledJapaneseLines);
    var genuineEnglishProfile = new LyricsLanguageService().Analyze(
    [
        new LyricLine(
            TimeSpan.Zero,
            "I will always be with you",
            LanguageTag: "en")
    ]);
    var hasKatakanaReading = segments
        .Where(segment => segment.Reading is not null)
        .SelectMany(segment => segment.Reading!.EnumerateRunes())
        .Any(rune => rune.Value is >= 0x30a1 and <= 0x30f6);
    if (reconstructed != sample
        || !segments.Any(segment => segment is { Text: "割", Reading: "わ" })
        || !segments.Any(segment => segment is { Text: "切", Reading: "き" })
        || !segments.Any(segment => segment is { Text: "黙", Reading: "だま" })
        || segments.Any(segment => segment.Text.Contains("割り切る", StringComparison.Ordinal)
            && segment.HasReading)
        || segments.Any(segment => segment.Text.Contains("黙っ", StringComparison.Ordinal)
            && segment.HasReading)
        || !celebration.Any(segment => segment is { Text: "祝", Reading: "いわ" })
        || hasKatakanaReading
        || kanaOnly.Any(segment => segment.HasReading)
        || mislabeledProfile.OverallLanguage != LyricsLanguage.Japanese
        || mislabeledProfile.LineLanguages.Any(language => language != LyricsLanguage.Japanese)
        || genuineEnglishProfile.OverallLanguage != LyricsLanguage.English)
    {
        throw new InvalidOperationException("日语振假名生成验证失败。");
    }

    Console.WriteLine(JsonSerializer.Serialize(new
    {
        sample,
        reconstructed,
        segments = segments.Select(segment => new
        {
            segment.Text,
            segment.Reading
        }),
        celebration = celebration.Select(segment => new
        {
            segment.Text,
            segment.Reading
        }),
        mislabeledEnglishTagResolvedAs = mislabeledProfile.OverallLanguage,
        genuineEnglishResolvedAs = genuineEnglishProfile.OverallLanguage
    }, new JsonSerializerOptions { WriteIndented = true }));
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
        if (restoredAutomaticChoice?.ProviderId != candidate.ProviderId
            || restoredAutomaticCandidates.Count != selection.Candidates.Count
            || restoredAutomaticCandidates.FirstOrDefault()?.ProviderId
                != selection.Candidates.FirstOrDefault()?.ProviderId
            || restoredChoice?.ProviderId != candidate.ProviderId
            || restoredCandidate?.ProviderId != candidate.ProviderId)
        {
            throw new InvalidOperationException("SQLite 歌词选择记忆往返验证失败。");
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

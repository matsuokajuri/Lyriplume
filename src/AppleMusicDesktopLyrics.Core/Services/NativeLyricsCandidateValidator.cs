using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed partial class NativeLyricsCandidateValidator
{
    public const int AcceptanceScore = 80;
    public static readonly TimeSpan MaximumDurationDifference = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ObservationClockTolerance = TimeSpan.FromMilliseconds(250);

    private readonly TrackMatcher _matcher;
    private readonly LrcParser _parser;

    public NativeLyricsCandidateValidator(
        TrackMatcher? matcher = null,
        LrcParser? parser = null)
    {
        _matcher = matcher ?? new TrackMatcher();
        _parser = parser ?? new LrcParser();
    }

    public NativeLyricsValidationResult ValidateStablePair(
        TrackMetadata track,
        string fingerprint,
        DateTimeOffset trackChangedAt,
        TimeSpan playbackPosition,
        NativeLyricsSnapshot first,
        NativeLyricsSnapshot second,
        string? previousAcceptedHash,
        string? previousAcceptedFingerprint)
    {
        var firstHash = ComputeHash(first.SyncedLyrics);
        var secondHash = ComputeHash(second.SyncedLyrics);
        if (firstHash.Length == 0 || !string.Equals(
                firstHash,
                secondHash,
                StringComparison.Ordinal))
        {
            return NativeLyricsValidationResult.Reject(
                "两次读取到的歌词内容不一致",
                secondHash);
        }

        if (!HaveStableIdentity(first, second))
        {
            return NativeLyricsValidationResult.Reject(
                "两次读取到的曲目标识不一致",
                secondHash);
        }

        var earliestFreshObservation = trackChangedAt - ObservationClockTolerance;
        if (first.ObservedAt < earliestFreshObservation
            || second.ObservedAt < earliestFreshObservation)
        {
            return NativeLyricsValidationResult.Reject(
                "候选歌词早于本次切歌事件",
                secondHash);
        }

        if (!string.Equals(fingerprint, previousAcceptedFingerprint, StringComparison.Ordinal)
            && string.Equals(secondHash, previousAcceptedHash, StringComparison.Ordinal))
        {
            return NativeLyricsValidationResult.Reject(
                "候选歌词仍是上一首歌的缓存",
                secondHash);
        }

        var providerId = FirstNonEmpty(
            second.LyricsContentId,
            second.NowPlayingContentId,
            secondHash);
        var candidate = new LyricsCandidate(
            "apple-native",
            providerId,
            second.TrackTitle,
            second.ArtistName,
            second.AlbumName,
            second.DurationSeconds,
            false,
            null,
            second.SyncedLyrics);
        var lines = _parser.Parse(candidate);
        if (lines.Count == 0)
        {
            return NativeLyricsValidationResult.Reject(
                "候选歌词没有可用的时间轴",
                secondHash);
        }

        var timelineEnd = lines.Max(line => line.End ?? line.Start);
        if (track.Duration > TimeSpan.Zero
            && (timelineEnd - track.Duration).Duration() > MaximumDurationDifference)
        {
            return NativeLyricsValidationResult.Reject(
                "歌词时间轴与歌曲时长不一致",
                secondHash);
        }

        var score = 20;
        if (HaveExactContentId(second))
        {
            score += 100;
        }

        if (second.IsLinkedToCurrentNowPlayingItem)
        {
            score += 80;
        }

        if (HaveStrongMetadataMatch(track, second))
        {
            score += 50;
        }

        if (CurrentLineMatches(lines, playbackPosition, second.CurrentLine))
        {
            score += 30;
        }

        if (score < AcceptanceScore)
        {
            return new NativeLyricsValidationResult(
                false,
                score,
                secondHash,
                null,
                [],
                "候选歌词缺少足够的当前曲目关联证据");
        }

        return new NativeLyricsValidationResult(
            true,
            score,
            secondHash,
            candidate with { Score = score },
            lines,
            null);
    }

    private bool HaveStrongMetadataMatch(
        TrackMetadata track,
        NativeLyricsSnapshot snapshot)
    {
        if (!string.Equals(
                _matcher.NormalizeTitle(track.Title),
                _matcher.NormalizeTitle(snapshot.TrackTitle),
                StringComparison.Ordinal)
            || !string.Equals(
                _matcher.NormalizeArtist(track.Artist),
                _matcher.NormalizeArtist(snapshot.ArtistName),
                StringComparison.Ordinal)
            || !string.Equals(
                Normalize(snapshot.AlbumName),
                Normalize(track.Album),
                StringComparison.Ordinal))
        {
            return false;
        }

        return track.Duration > TimeSpan.Zero
            && snapshot.DurationSeconds > 0
            && Math.Abs(track.Duration.TotalSeconds - snapshot.DurationSeconds)
                <= MaximumDurationDifference.TotalSeconds;
    }

    private bool CurrentLineMatches(
        IReadOnlyList<LyricLine> lines,
        TimeSpan playbackPosition,
        string? exposedCurrentLine)
    {
        if (string.IsNullOrWhiteSpace(exposedCurrentLine))
        {
            return false;
        }

        var currentIndex = _parser.FindCurrentLine(lines, playbackPosition);
        if (currentIndex < 0)
        {
            return false;
        }

        var expected = NormalizeLyric(exposedCurrentLine);
        if (expected.Length == 0)
        {
            return false;
        }

        return Enumerable.Range(Math.Max(0, currentIndex - 1), 3)
            .Where(index => index < lines.Count)
            .Any(index => string.Equals(
                NormalizeLyric(lines[index].Text),
                expected,
                StringComparison.Ordinal));
    }

    private static bool HaveExactContentId(NativeLyricsSnapshot snapshot) =>
        !string.IsNullOrWhiteSpace(snapshot.LyricsContentId)
        && !string.IsNullOrWhiteSpace(snapshot.NowPlayingContentId)
        && string.Equals(
            snapshot.LyricsContentId,
            snapshot.NowPlayingContentId,
            StringComparison.Ordinal);

    private static bool HaveStableIdentity(
        NativeLyricsSnapshot first,
        NativeLyricsSnapshot second) =>
        string.Equals(first.LyricsContentId, second.LyricsContentId, StringComparison.Ordinal)
        && string.Equals(first.NowPlayingContentId, second.NowPlayingContentId, StringComparison.Ordinal)
        && string.Equals(Normalize(first.TrackTitle), Normalize(second.TrackTitle), StringComparison.Ordinal)
        && string.Equals(Normalize(first.ArtistName), Normalize(second.ArtistName), StringComparison.Ordinal);

    private static string ComputeHash(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return string.Empty;
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.First(value => !string.IsNullOrWhiteSpace(value))!;

    private static string Normalize(string value) =>
        CollapseWhitespaceRegex().Replace(value.Trim().ToLowerInvariant(), " ");

    private static string NormalizeLyric(string value) =>
        NonWordRegex().Replace(Normalize(value), string.Empty);

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseWhitespaceRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWordRegex();
}

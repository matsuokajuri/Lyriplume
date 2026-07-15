namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record NativeLyricsSnapshot(
    DateTimeOffset ObservedAt,
    string TrackTitle,
    string ArtistName,
    string AlbumName,
    double DurationSeconds,
    string SyncedLyrics,
    string? LyricsContentId = null,
    string? NowPlayingContentId = null,
    bool IsLinkedToCurrentNowPlayingItem = false,
    string? CurrentLine = null);

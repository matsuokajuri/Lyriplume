namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record LyricsCandidate(
    string Provider,
    string ProviderId,
    string TrackName,
    string ArtistName,
    string AlbumName,
    double DurationSeconds,
    bool Instrumental,
    string? PlainLyrics,
    string? SyncedLyrics,
    double Score = 0)
{
    public bool IsSynced => !string.IsNullOrWhiteSpace(SyncedLyrics);

    public string ProviderDisplayName => Provider switch
    {
        "lrclib" => "LRCLIB",
        "qqmusic" => "QQ音乐",
        "kugou" => "酷狗音乐",
        "netease" => "网易云音乐",
        "musixmatch" => "Musixmatch",
        "applemusic" => "Apple Music",
        "apple-native" => "Apple Music",
        _ => Provider
    };

    public string DisplayName =>
        $"[{ProviderDisplayName}] {TrackName} — {ArtistName} · {DurationSeconds / 60:0}:{DurationSeconds % 60:00}" +
        (IsSynced ? " · 同步" : " · 静态");
}

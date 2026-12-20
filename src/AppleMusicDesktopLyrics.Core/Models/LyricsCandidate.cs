using AppleMusicDesktopLyrics.Core.Localization;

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
    private static readonly System.Text.RegularExpressions.Regex LrcTimestampPattern =
        new(@"\[\d{1,3}:\d{2}", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// True only when the synced text actually carries timing. Some providers
    /// put untimed text in the synced field; it must not rank as synced.
    /// </summary>
    public bool IsSynced =>
        !string.IsNullOrWhiteSpace(SyncedLyrics)
        && (LrcTimestampPattern.IsMatch(SyncedLyrics)
            || SyncedLyrics.Contains("begin=", StringComparison.Ordinal));

    /// <summary>Whether the lyrics say when each word is sung, not only each line.</summary>
    public bool IsWordTimed =>
        SyncedLyrics?.Contains("itunes:timing=\"Word\"", StringComparison.Ordinal) == true;

    public string ProviderDisplayName => Provider switch
    {
        "amll" => "AMLL TTML DB",
        "lrclib" => "LRCLIB",
        "kugou" => UiText.Get("source.kugou"),
        "applemusic" => "Apple Music",
        "apple-native" => "Apple Music",
        // No longer searched; lyrics saved from them are still shown.
        "netease" => UiText.Get("source.netease"),
        "qqmusic" => UiText.Get("source.qqmusic"),
        "musixmatch" => "Musixmatch",
        _ => Provider
    };

    /// <summary>How closely the lyrics can follow the song.</summary>
    public string TimingDisplayName => UiText.Get(!IsSynced
        ? "source.timing.none"
        : IsWordTimed
            ? "source.timing.word"
            : "source.timing.line");

    /// <summary>Empty when the source does not say.</summary>
    public string DurationText => DurationSeconds <= 0
        ? string.Empty
        : $"{(int)Math.Round(DurationSeconds) / 60}:{(int)Math.Round(DurationSeconds) % 60:00}";
}

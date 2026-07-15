namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record LyricsSelection(
    TrackMetadata Track,
    string Fingerprint,
    IReadOnlyList<LyricsCandidate> Candidates,
    LyricsCandidate? Selected,
    IReadOnlyList<LyricLine> Lines,
    bool IsRememberedChoice,
    string? StatusMessage = null,
    TimeSpan PlaybackOffset = default);

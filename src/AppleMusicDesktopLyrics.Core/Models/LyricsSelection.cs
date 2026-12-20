using AppleMusicDesktopLyrics.Core.Localization;

namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record LyricsSelection(
    TrackMetadata Track,
    string Fingerprint,
    IReadOnlyList<LyricsCandidate> Candidates,
    LyricsCandidate? Selected,
    IReadOnlyList<LyricLine> Lines,
    bool IsRememberedChoice,
    UiMessage? StatusMessage = null,
    TimeSpan PlaybackOffset = default);

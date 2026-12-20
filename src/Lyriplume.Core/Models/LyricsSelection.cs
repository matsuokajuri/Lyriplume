using Lyriplume.Core.Localization;

namespace Lyriplume.Core.Models;

public sealed record LyricsSelection(
    TrackMetadata Track,
    string Fingerprint,
    IReadOnlyList<LyricsCandidate> Candidates,
    LyricsCandidate? Selected,
    IReadOnlyList<LyricLine> Lines,
    bool IsRememberedChoice,
    UiMessage? StatusMessage = null,
    TimeSpan PlaybackOffset = default);

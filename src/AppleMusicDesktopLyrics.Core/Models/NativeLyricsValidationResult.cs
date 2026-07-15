namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record NativeLyricsValidationResult(
    bool Accepted,
    int Score,
    string ContentHash,
    LyricsCandidate? Candidate,
    IReadOnlyList<LyricLine> Lines,
    string? RejectionReason)
{
    public static NativeLyricsValidationResult Reject(
        string reason,
        string contentHash = "") =>
        new(false, 0, contentHash, null, [], reason);
}

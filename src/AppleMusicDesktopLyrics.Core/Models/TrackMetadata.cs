namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record TrackMetadata(
    string Title,
    string Artist,
    string Album,
    TimeSpan Duration,
    string SourceAppId)
{
    /// <summary>
    /// Typed by the user instead of reported by Apple Music: blank fields are
    /// unknown and must not count against a result.
    /// </summary>
    public bool IsCustomQuery { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(Artist)
        ? Title
        : $"{Title} — {Artist}";
}

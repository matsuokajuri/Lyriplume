namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record TrackMetadata(
    string Title,
    string Artist,
    string Album,
    TimeSpan Duration,
    string SourceAppId)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Artist)
        ? Title
        : $"{Title} — {Artist}";
}

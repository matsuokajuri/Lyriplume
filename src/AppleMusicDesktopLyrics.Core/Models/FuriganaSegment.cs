namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record FuriganaSegment(string Text, string? Reading)
{
    public bool HasReading => !string.IsNullOrWhiteSpace(Reading);
}

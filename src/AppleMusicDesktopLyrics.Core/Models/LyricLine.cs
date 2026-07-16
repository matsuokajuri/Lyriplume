namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record LyricLine(
    TimeSpan Start,
    string Text,
    TimeSpan? End = null,
    string? LanguageTag = null);

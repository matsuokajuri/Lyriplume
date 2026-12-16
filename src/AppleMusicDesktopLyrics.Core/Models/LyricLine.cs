namespace AppleMusicDesktopLyrics.Core.Models;

/// <param name="Words">Per-word timing when the source provides it (Apple
/// Music word-timed lyrics); otherwise null.</param>
public sealed record LyricLine(
    TimeSpan Start,
    string Text,
    TimeSpan? End = null,
    string? LanguageTag = null,
    IReadOnlyList<LyricWord>? Words = null);

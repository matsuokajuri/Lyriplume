namespace AppleMusicDesktopLyrics.Core.Models;

/// <param name="Words">Per-word timing when the source provides it (Apple
/// Music word-timed lyrics); otherwise null.</param>
/// <param name="Readings">How a Japanese line is sung, when the source says so:
/// one entry per word, or one for the whole line.</param>
/// <param name="Singer">Apple Music's id of who sings the line ("v1", "v2",
/// "v1000" for everyone); otherwise null.</param>
public sealed record LyricLine(
    TimeSpan Start,
    string Text,
    TimeSpan? End = null,
    string? LanguageTag = null,
    IReadOnlyList<LyricWord>? Words = null,
    IReadOnlyList<LyricReading>? Readings = null,
    string? Singer = null);

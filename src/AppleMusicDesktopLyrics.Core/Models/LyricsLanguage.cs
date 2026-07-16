namespace AppleMusicDesktopLyrics.Core.Models;

public enum LyricsLanguage
{
    Unknown,
    ChineseSimplified,
    ChineseTraditional,
    Japanese,
    English,
    Korean
}

public enum ChineseLyricsConversionMode
{
    Unchanged,
    Simplified,
    Traditional
}

public sealed record LyricsLanguageProfile(
    LyricsLanguage OverallLanguage,
    IReadOnlyList<LyricsLanguage> LineLanguages);

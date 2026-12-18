namespace AppleMusicDesktopLyrics.Core.Models;

/// <summary>
/// How a piece of a Japanese lyric line is sung, in Latin letters, as published
/// by Apple Music. <see cref="TextStart"/> and <see cref="TextLength"/> index
/// into <see cref="LyricLine.Text"/>.
/// </summary>
public sealed record LyricReading(int TextStart, int TextLength, string Romaji);

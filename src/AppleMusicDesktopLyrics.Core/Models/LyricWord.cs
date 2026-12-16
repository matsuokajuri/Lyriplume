namespace AppleMusicDesktopLyrics.Core.Models;

/// <summary>
/// A timed piece of a lyric line (a word, or one or two CJK characters), as in
/// Apple Music's word-timed TTML. <see cref="TextStart"/> and
/// <see cref="TextLength"/> index into <see cref="LyricLine.Text"/>.
/// </summary>
public sealed record LyricWord(
    TimeSpan Start,
    TimeSpan End,
    int TextStart,
    int TextLength,
    bool IsBackground = false);

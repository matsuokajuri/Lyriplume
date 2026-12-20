using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>A run of a line's text that moves as one, with the words sung in it.</summary>
public sealed record WordPiece(int TextStart, int TextEnd, IReadOnlyList<int> WordIndices);

/// <summary>
/// Motion of sung words: a word rises a little while it is sung and stays risen
/// for the rest of the line; it swells while sung and relaxes once it ends. The light
/// on it comes and goes more slowly, so that on quick words it passes from one to the
/// next instead of flashing.
/// </summary>
public static class WordMotion
{
    /// <summary>How long a word's swell takes to fade after the word ends.</summary>
    public static readonly TimeSpan Release = TimeSpan.FromSeconds(0.35);

    /// <summary>How long the light on a word takes to fade after the word ends.</summary>
    public static readonly TimeSpan Afterglow = TimeSpan.FromSeconds(0.75);

    // Very short words still rise over this long instead of jumping.
    private const double MinimumRiseSeconds = 0.25;
    private const double MinimumAttackSeconds = 0.06;
    private const double MaximumAttackSeconds = 0.18;
    private const double MinimumGlowAttackSeconds = 0.2;
    private const double MaximumGlowAttackSeconds = 0.8;
    // Words of one piece sung this close together swell as one.
    private static readonly TimeSpan JoinedGap = TimeSpan.FromSeconds(0.05);

    /// <returns>0 before the word starts, rising to 1 as it is sung; stays 1.</returns>
    public static double Rise(TimeSpan start, TimeSpan end, TimeSpan position)
    {
        if (position <= start)
        {
            return 0;
        }

        var duration = Math.Max((end - start).TotalSeconds, MinimumRiseSeconds);
        return SmoothStep((position - start).TotalSeconds / duration);
    }

    /// <returns>0 at rest. While the word is sung it swells to 0.55 (short
    /// words) up to 1 (words held for a second or more), then fades.</returns>
    public static double Emphasis(TimeSpan start, TimeSpan end, TimeSpan position)
    {
        if (position < start)
        {
            return 0;
        }

        var duration = Math.Max((end - start).TotalSeconds, 0.001);
        var attack = Math.Clamp(duration * 0.5, MinimumAttackSeconds, MaximumAttackSeconds);
        var amplitude = 0.55 + 0.45 * SmoothStep((duration - 0.2) / 0.8);
        var sung = (position < end ? position : end) - start;
        var level = amplitude * SmoothStep(sung.TotalSeconds / attack);
        if (position < end)
        {
            return level;
        }

        return level * (1 - SmoothStep((position - end).TotalSeconds / Release.TotalSeconds));
    }

    /// <summary>The light on a word held for more than a second.</summary>
    public const double BrightestGlow = 0.6;

    /// <returns>0 at rest. The light grows while the word is sung, to 0.35 (short
    /// words) up to <see cref="BrightestGlow"/>, then fades.</returns>
    public static double Glow(TimeSpan start, TimeSpan end, TimeSpan position)
    {
        if (position <= start)
        {
            return 0;
        }

        var duration = (end - start).TotalSeconds;
        var attack = Math.Clamp(duration * 0.75, MinimumGlowAttackSeconds, MaximumGlowAttackSeconds);
        var amplitude = 0.35 + (BrightestGlow - 0.35) * SmoothStep((duration - 0.25) / 1.0);
        return amplitude
            * SmoothStep((position - start).TotalSeconds / attack)
            * (1 - SmoothStep((position - end).TotalSeconds / Afterglow.TotalSeconds));
    }

    /// <summary>Rise, swell and light of a piece: it rises over the span of its words
    /// and swells and glows while they are sung, once for words that follow each other
    /// directly rather than once per word.</summary>
    public static (double Rise, double Emphasis, double Glow) Evaluate(
        IReadOnlyList<LyricWord> words,
        WordPiece piece,
        TimeSpan position)
    {
        if (piece.WordIndices.Count == 0)
        {
            return (0, 0, 0);
        }

        // Words are stored in text order, which within a piece is sung order.
        var first = words[piece.WordIndices[0]];
        var start = first.Start;
        var end = first.End;
        var (sungStart, sungEnd) = (first.Start, first.End);
        var (emphasis, glow) = (0d, 0d);
        for (var index = 1; index < piece.WordIndices.Count; index++)
        {
            var word = words[piece.WordIndices[index]];
            start = word.Start < start ? word.Start : start;
            end = word.End > end ? word.End : end;
            if (word.Start >= sungStart && word.Start <= sungEnd + JoinedGap)
            {
                sungEnd = word.End > sungEnd ? word.End : sungEnd;
            }
            else
            {
                Add();
                (sungStart, sungEnd) = (word.Start, word.End);
            }
        }

        Add();
        return (Rise(start, end, position), emphasis, glow);

        void Add()
        {
            emphasis = Math.Max(emphasis, Emphasis(sungStart, sungEnd, position));
            glow = Math.Max(glow, Glow(sungStart, sungEnd, position));
        }
    }

    /// <summary>
    /// Splits a line's text into pieces that each move as one: one per word,
    /// with the text between words joined to the word before it. Words whose
    /// text overlaps, and words sharing an <paramref name="unbreakable"/> range
    /// (such as a furigana reading over two words), share a piece.
    /// </summary>
    public static IReadOnlyList<WordPiece> Pieces(
        IReadOnlyList<LyricWord> words,
        int textLength,
        IEnumerable<(int Start, int End)>? unbreakable = null)
    {
        var order = Enumerable.Range(0, words.Count)
            .OrderBy(index => Math.Clamp(words[index].TextStart, 0, textLength))
            .ToArray();
        var pieces = new List<(int Start, int End, List<int> Words)>();
        foreach (var index in order)
        {
            var start = Math.Clamp(words[index].TextStart, 0, textLength);
            var end = Math.Clamp(words[index].TextStart + words[index].TextLength, start, textLength);
            if (pieces.Count > 0 && (start < pieces[^1].End || end == start))
            {
                var last = pieces[^1];
                last.Words.Add(index);
                pieces[^1] = (last.Start, Math.Max(last.End, end), last.Words);
            }
            else
            {
                pieces.Add((start, end, [index]));
            }
        }

        if (pieces.Count == 0)
        {
            return [];
        }

        // Cover the whole text: leading text joins the first piece, text between
        // two words the earlier one.
        for (var index = 0; index < pieces.Count; index++)
        {
            pieces[index] = (
                index == 0 ? 0 : pieces[index].Start,
                index == pieces.Count - 1 ? textLength : pieces[index + 1].Start,
                pieces[index].Words);
        }

        foreach (var (rangeStart, rangeEnd) in unbreakable ?? [])
        {
            if (rangeEnd <= rangeStart)
            {
                continue;
            }

            var first = pieces.FindIndex(piece => piece.End > rangeStart);
            var last = pieces.FindLastIndex(piece => piece.Start < rangeEnd);
            if (first < 0 || last <= first)
            {
                continue;
            }

            var merged = pieces.Skip(first).Take(last - first + 1).SelectMany(piece => piece.Words).ToList();
            pieces[first] = (pieces[first].Start, pieces[last].End, merged);
            pieces.RemoveRange(first + 1, last - first);
        }

        return pieces
            .Select(piece => new WordPiece(piece.Start, piece.End, piece.Words.Order().ToArray()))
            .ToArray();
    }

    private static double SmoothStep(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}

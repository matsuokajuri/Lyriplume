using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Maps a playback position to how far a word-timed line has been sung, in the
/// line's horizontal layout. Within a word the fill advances linearly with time;
/// between words it rests at the end of the last sung word.
/// </summary>
public static class WordReveal
{
    // A word that starts this soon after another one goes on from it without a rest.
    private static readonly TimeSpan RestGap = TimeSpan.FromSeconds(0.05);
    // The part of a word in which the edge sharpens before a rest and softens after it.
    private const double RestingShare = 0.4;

    /// <param name="words">The line's timed words.</param>
    /// <param name="bounds">Horizontal extent of each word, in the same order.</param>
    /// <returns>The x coordinate up to which the line is sung, or null if no
    /// word has started yet.</returns>
    public static double? RevealedX(
        IReadOnlyList<LyricWord> words,
        IReadOnlyList<(double Left, double Right)> bounds,
        TimeSpan position) => Reveal(words, bounds, position)?.X;

    /// <returns>The x coordinate up to which the line is sung, and how soft the edge
    /// of the fill is there: 1 while it moves on from word to word, 0 where it rests,
    /// so that a sung word is filled completely. Null if no word has started yet.</returns>
    public static (double X, double Softness)? Reveal(
        IReadOnlyList<LyricWord> words,
        IReadOnlyList<(double Left, double Right)> bounds,
        TimeSpan position)
    {
        (double X, int Word, double Fraction)? revealed = null;
        var count = Math.Min(words.Count, bounds.Count);
        for (var index = 0; index < count; index++)
        {
            var word = words[index];
            if (position < word.Start)
            {
                continue;
            }

            var (left, right) = bounds[index];
            var fraction = position >= word.End || word.End <= word.Start
                ? 1
                : (position - word.Start) / (word.End - word.Start);
            var x = left + fraction * (right - left);

            // Background vocals can overlap the main line in time; one reveal edge
            // follows whichever has progressed furthest along the line.
            if (revealed is not { } current || x >= current.X)
            {
                revealed = (x, index, fraction);
            }
        }

        return revealed is { } found ? (found.X, Softness(words, found.Word, found.Fraction)) : null;
    }

    private static double Softness(IReadOnlyList<LyricWord> words, int index, double fraction)
    {
        var word = words[index];
        var goesOn = words.Any(other => other.End > word.End && other.Start <= word.End + RestGap);
        var comesFromAnother = words.Any(other => other.Start < word.Start && other.End >= word.Start - RestGap);
        return Math.Min(
            comesFromAnother ? 1 : SmoothStep(fraction / RestingShare),
            goesOn ? 1 : SmoothStep((1 - fraction) / RestingShare));
    }

    private static double SmoothStep(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>The time after which the whole line is sung.</summary>
    public static TimeSpan End(IReadOnlyList<LyricWord> words) =>
        words.Count == 0 ? TimeSpan.Zero : words.Max(word => word.End);
}

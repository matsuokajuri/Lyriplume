using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Maps a playback position to how far a word-timed line has been sung, in the
/// line's horizontal layout. Within a word the fill advances linearly with time;
/// between words it rests at the end of the last sung word.
/// </summary>
public static class WordReveal
{
    /// <param name="words">The line's timed words.</param>
    /// <param name="bounds">Horizontal extent of each word, in the same order.</param>
    /// <returns>The x coordinate up to which the line is sung, or null if no
    /// word has started yet.</returns>
    public static double? RevealedX(
        IReadOnlyList<LyricWord> words,
        IReadOnlyList<(double Left, double Right)> bounds,
        TimeSpan position)
    {
        double? revealed = null;
        var count = Math.Min(words.Count, bounds.Count);
        for (var index = 0; index < count; index++)
        {
            var word = words[index];
            if (position < word.Start)
            {
                continue;
            }

            var (left, right) = bounds[index];
            double x;
            if (position >= word.End || word.End <= word.Start)
            {
                x = right;
            }
            else
            {
                var fraction = (position - word.Start).TotalMilliseconds
                    / (word.End - word.Start).TotalMilliseconds;
                x = left + fraction * (right - left);
            }

            // Background vocals can overlap the main line in time; one reveal edge
            // follows whichever has progressed furthest along the line.
            revealed = revealed is { } current ? Math.Max(current, x) : x;
        }

        return revealed;
    }

    /// <summary>The time after which the whole line is sung.</summary>
    public static TimeSpan End(IReadOnlyList<LyricWord> words) =>
        words.Count == 0 ? TimeSpan.Zero : words.Max(word => word.End);
}

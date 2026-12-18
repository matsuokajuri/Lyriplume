using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>Search words for sources that take one free-text query.</summary>
internal static class LyricsKeywords
{
    /// <returns>Title and artist. A custom search without one of them uses the
    /// album in its place. Null when there is nothing to search for; automatic
    /// matching always needs a title.</returns>
    public static string? For(TrackMetadata track)
    {
        if (string.IsNullOrWhiteSpace(track.Title) && !track.IsCustomQuery)
        {
            return null;
        }

        var useAlbum = track.IsCustomQuery
            && (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist));
        var words = string.Join(' ', new[] { track.Title, track.Artist, useAlbum ? track.Album : null }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        return words.Length == 0 ? null : words;
    }
}

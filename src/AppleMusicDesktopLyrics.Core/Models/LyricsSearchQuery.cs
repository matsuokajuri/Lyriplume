using System.Globalization;
using System.Text.RegularExpressions;

namespace AppleMusicDesktopLyrics.Core.Models;

/// <summary>
/// Song details typed by the user to look for lyrics. Any of them can be left
/// out; what is left out does not count for or against a result.
/// </summary>
public sealed partial record LyricsSearchQuery
{
    public LyricsSearchQuery(string? title, string? artist, string? album, TimeSpan? duration)
    {
        Title = title?.Trim() ?? string.Empty;
        Artist = artist?.Trim() ?? string.Empty;
        Album = album?.Trim() ?? string.Empty;
        Duration = duration is { } value && value > TimeSpan.Zero ? value : null;
    }

    public string Title { get; }
    public string Artist { get; }
    public string Album { get; }
    public TimeSpan? Duration { get; }

    public bool HasText => Title.Length > 0 || Artist.Length > 0 || Album.Length > 0;
    public bool IsEmpty => !HasText && Duration is null;

    /// <summary>
    /// The search as track details. No source can search by duration alone, so
    /// in that case the title and artist of the playing track are searched.
    /// </summary>
    public TrackMetadata ToSearchTrack(TrackMetadata playing) => new(
        HasText ? Title : playing.Title,
        HasText ? Artist : playing.Artist,
        Album,
        Duration ?? TimeSpan.Zero,
        playing.SourceAppId)
    {
        IsCustomQuery = true
    };

    /// <summary>
    /// Reads a duration such as "3:45", "1:02:03", "225" (seconds) or "3分45秒".
    /// Blank text is valid and means no duration.
    /// </summary>
    public static bool TryParseDuration(string? text, out TimeSpan? duration)
    {
        duration = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        // Form KC turns full-width digits and colons into ASCII ones.
        var match = DurationRegex().Match(
            text.Normalize(System.Text.NormalizationForm.FormKC).Trim());
        if (!match.Success)
        {
            return false;
        }

        int Part(string name) => match.Groups[name] is { Success: true } group
            ? int.Parse(group.Value, CultureInfo.InvariantCulture)
            : 0;
        var (hours, minutes, seconds) = (Part("h"), Part("m"), Part("s"));
        // "3:75" is a typing mistake; "225" seconds or "75:10" are not.
        if ((match.Groups["m"].Success && seconds >= 60)
            || (match.Groups["h"].Success && minutes >= 60))
        {
            return false;
        }

        var value = new TimeSpan(hours, minutes, seconds);
        if (value <= TimeSpan.Zero)
        {
            return false;
        }

        duration = value;
        return true;
    }

    [GeneratedRegex(
        @"^(?:(?:(?<h>[0-9]{1,2})\s*:\s*)?(?<m>[0-9]{1,3})\s*:\s*(?<s>[0-9]{1,2})|(?<s>[0-9]{1,5})\s*秒?|(?<m>[0-9]{1,3})\s*分(?:\s*(?<s>[0-9]{1,2})\s*秒?)?)$")]
    private static partial Regex DurationRegex();
}

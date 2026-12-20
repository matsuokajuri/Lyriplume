using System.Text;
using System.Text.RegularExpressions;
using OpenccNetLib;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Whether two ways of writing a title or an artist mean the same. Stricter than
/// the similarity of <see cref="TrackMatcher"/>: for sources that do not say how
/// long their song is, so that nothing else would tell "Love" from "Love Story" or
/// the live version from the one on the album.
/// </summary>
internal static partial class SongNames
{
    private static readonly Opencc ToSimplified = new(OpenccConfig.T2S);

    /// <param name="Name">Letters and digits only, without additions in brackets.</param>
    /// <param name="Version">What the title says about the version ("live").</param>
    internal readonly record struct Title(string Name, string Version);

    public static Title ParseTitle(string? title)
    {
        var text = Normalize(title);
        var version = new StringBuilder();

        string KeepVersion(Match match)
        {
            var addition = match.Groups["text"].Value;
            if (RemasterPattern().IsMatch(addition))
            {
                return " "; // Sounds better, but is sung at the same times.
            }

            if (VersionPattern().IsMatch(addition))
            {
                version.Append(LettersOf(addition));
                return " ";
            }

            // "(feat. …)", "(Theme from …)", a translated title; after a dash it
            // can also be part of the name.
            return match.Groups["dash"].Success ? match.Value : " ";
        }

        var name = LettersOf(FeaturingPattern().Replace(
            DashPattern().Replace(BracketPattern().Replace(text, KeepVersion), KeepVersion), " "));
        return name.Length == 0
            ? new Title(LettersOf(text) is { Length: > 0 } letters ? letters : text, string.Empty)
            : new Title(name, version.ToString());
    }

    public static bool IsSameTitle(string? left, string? right)
    {
        var title = ParseTitle(left);
        return title.Name.Length > 0 && title == ParseTitle(right);
    }

    /// <summary>The artists named in a text, one by one and all together.</summary>
    public static IReadOnlySet<string> ParseArtists(params IEnumerable<string?> artists)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var artist in artists)
        {
            var text = Normalize(artist);
            result.Add(LettersOf(text));
            foreach (var part in ArtistSeparatorPattern().Split(text))
            {
                result.Add(LettersOf(part));
            }
        }

        result.Remove(string.Empty);
        return result;
    }

    /// <summary>Whether one of the artists is named on both sides.</summary>
    public static bool ShareArtist(IReadOnlySet<string> left, IReadOnlySet<string> right) =>
        left.Overlaps(right)
        || left.Any(one => right.Any(other => IsPartOf(one, other) || IsPartOf(other, one)));

    public static bool IsSameArtist(string? left, string? right) =>
        ShareArtist(ParseArtists(left), ParseArtists(right));

    /// <summary>For names with additions: "王菲" in "王菲 faye wong". Short Latin names
    /// are part of too many others.</summary>
    private static bool IsPartOf(string part, string whole) =>
        part.Length >= (part[0] >= '\u2E80' ? 2 : 5) && whole.Contains(part, StringComparison.Ordinal);

    private static string Normalize(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : ToSimplified.Convert(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant()).Trim();

    private static string LettersOf(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit));

    [GeneratedRegex(@"[\(\[【](?<text>[^\)\]】]*)[\)\]】]")]
    private static partial Regex BracketPattern();

    [GeneratedRegex(@"(?<dash>\s[-–—]\s)(?<text>.+)$")]
    private static partial Regex DashPattern();

    [GeneratedRegex(@"\b(?:feat(?:uring)?|ft)\b\.?\s.*$")]
    private static partial Regex FeaturingPattern();

    [GeneratedRegex(@"\bremaster(?:ed)?\b|重制|リマスター")]
    private static partial Regex RemasterPattern();

    [GeneratedRegex(
        @"\b(?:live|acoustic|instrumental|karaoke|demo|edit|extended|sped up|slowed|(?:re)?mix|ver|version|cover|piano|orchestral|unplugged|tv size|english|japanese|korean|chinese|mandarin|cantonese)\b" +
        "|版|现场|現場|伴奏|纯音乐|翻唱|加速|慢速|国语|粤语|ライブ|バージョン|ヴァージョン|ミックス")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"[,&、/;×+\(\)\[\]【】]|\s(?:x|and|with|vs\.?|feat\.?|ft\.?|featuring)\s")]
    private static partial Regex ArtistSeparatorPattern();
}

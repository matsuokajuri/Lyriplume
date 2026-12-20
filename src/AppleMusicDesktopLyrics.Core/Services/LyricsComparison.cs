using System.Text;
using System.Xml;
using System.Xml.Linq;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>What two lyrics of the same song say about each other.</summary>
internal static class LyricsComparison
{
    private const int MinimumLines = 4;
    private const double AgreeingShare = 0.75;
    private static readonly TimeSpan LineTolerance = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan OffsetTolerance = TimeSpan.FromSeconds(0.4);

    private static readonly XNamespace Ttml = "http://www.w3.org/ns/ttml";
    private static readonly XNamespace AppleLyrics = "http://music.apple.com/lyric-ttml-internal";

    /// <summary>
    /// Whether the lines of both start at the same times, so that they are for the
    /// same recording. One may divide the text into more lines than the other.
    /// </summary>
    public static bool HaveSameTiming(IReadOnlyList<LyricLine> left, IReadOnlyList<LyricLine> right)
    {
        var (fewer, more) = left.Count <= right.Count ? (left, right) : (right, left);
        if (fewer.Count < MinimumLines)
        {
            return false;
        }

        var differences = fewer
            .Select(line => more.Select(other => other.Start - line.Start).MinBy(difference => difference.Duration()))
            .Order()
            .ToArray();
        // A small offset of all lines is a matter of how they were timed.
        var offset = differences[differences.Length / 2];
        return offset.Duration() <= OffsetTolerance
            && differences.Count(difference => (difference - offset).Duration() <= LineTolerance)
                >= differences.Length * AgreeingShare;
    }

    /// <summary>
    /// Adds to other lyrics how Apple says their Japanese is sung, which only Apple
    /// knows, in the form Apple uses. Lines with the same text get it; where the
    /// other lyrics join lines, also several at once.
    /// </summary>
    /// <returns>The lyrics, unchanged when there is nothing to add.</returns>
    public static string CopyPronunciation(string appleTtml, string ttml)
    {
        if (!AppleMusicCatalogLyricsProvider.HasPronunciation(appleTtml)
            || AppleMusicCatalogLyricsProvider.HasPronunciation(ttml))
        {
            return ttml;
        }

        try
        {
            var sung = ReadPronunciation(XDocument.Parse(appleTtml, LoadOptions.PreserveWhitespace));
            var document = XDocument.Parse(ttml, LoadOptions.PreserveWhitespace);
            var result = new XElement(Ttml + "transliteration", new XAttribute(XNamespace.Xml + "lang", "ja-Latn"));
            foreach (var line in Lines(document))
            {
                if (KeyOf(line) is { Length: > 0 } key
                    && LettersOf(LrcParser.ReadText(line)) is { Length: > 0 } letters
                    && sung.TryGetValue(letters, out var romaji))
                {
                    result.Add(new XElement(Ttml + "text", new XAttribute("for", key), romaji));
                }
            }

            var head = document.Root?.Elements().FirstOrDefault(element => element.Name.LocalName == "head");
            if (head is null || !result.HasElements)
            {
                return ttml;
            }

            head.Add(new XElement(Ttml + "metadata", result));
            return document.ToString(SaveOptions.DisableFormatting);
        }
        catch (XmlException)
        {
            return ttml;
        }
    }

    private static Dictionary<string, string> ReadPronunciation(XDocument apple)
    {
        var byKey = LrcParser.FindJapanesePronunciations(apple);
        var lines = Lines(apple)
            .Select(line => (
                Letters: LettersOf(LrcParser.ReadText(line)),
                Romaji: KeyOf(line) is { } key && byKey.TryGetValue(key, out var sung)
                    ? LrcParser.ReadText(sung)
                    : string.Empty))
            .ToArray();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        // A line of its own counts before the same letters put together from several.
        for (var count = 1; count <= 3; count++)
        {
            for (var index = 0; index + count <= lines.Length; index++)
            {
                var joined = lines[index..(index + count)];
                if (joined.All(line => line.Letters.Length > 0 && line.Romaji.Length > 0))
                {
                    result.TryAdd(
                        string.Concat(joined.Select(line => line.Letters)),
                        string.Join(' ', joined.Select(line => line.Romaji)));
                }
            }
        }

        return result;
    }

    private static IEnumerable<XElement> Lines(XDocument document) =>
        document.Descendants().Where(element => element.Name.LocalName == "p");

    private static string? KeyOf(XElement line) => line.Attribute(AppleLyrics + "key")?.Value;

    private static string LettersOf(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit)).ToLowerInvariant();
}

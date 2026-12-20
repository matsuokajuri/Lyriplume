using System.Text.RegularExpressions;
using System.Xml.Linq;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed partial class LrcParser
{
    public IReadOnlyList<LyricLine> Parse(LyricsCandidate candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate.SyncedLyrics))
        {
            var synced = ParseSynced(candidate.SyncedLyrics);
            if (synced.Count > 0 || LooksLikeTtml(candidate.SyncedLyrics))
            {
                return synced;
            }

            // Untimed text published as "synced": show it as plain lyrics
            // instead of an empty overlay.
        }

        var plainText = string.IsNullOrWhiteSpace(candidate.PlainLyrics)
            ? candidate.SyncedLyrics
            : candidate.PlainLyrics;
        if (string.IsNullOrWhiteSpace(plainText))
        {
            return [];
        }

        var plainLines = plainText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select((text, index) => new LyricLine(
                TimeSpan.FromSeconds(index * 5),
                text.Trim()))
            .Where(line => line.Text.Length != 0)
            .ToArray();
        return AssignEstimatedEndTimes(plainLines);
    }

    public IReadOnlyList<LyricLine> ParseSynced(string lrc)
    {
        if (LooksLikeTtml(lrc))
        {
            return ParseTtml(lrc);
        }

        var lines = new List<LyricLine>();
        var offsetMatch = OffsetRegex().Match(lrc);
        var embeddedOffset = offsetMatch.Success
            && int.TryParse(offsetMatch.Groups["milliseconds"].Value, out var offsetMilliseconds)
                ? TimeSpan.FromMilliseconds(offsetMilliseconds)
                : TimeSpan.Zero;
        foreach (var rawLine in lrc.Split(['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var matches = TimestampRegex().Matches(rawLine);
            if (matches.Count == 0)
            {
                continue;
            }

            var text = TimestampRegex().Replace(rawLine, string.Empty).Trim();
            foreach (Match match in matches)
            {
                var minutes = int.Parse(match.Groups["minutes"].Value);
                var seconds = int.Parse(match.Groups["seconds"].Value);
                var fractionText = match.Groups["fraction"].Value;
                var milliseconds = fractionText.Length switch
                {
                    0 => 0,
                    1 => int.Parse(fractionText) * 100,
                    2 => int.Parse(fractionText) * 10,
                    _ => int.Parse(fractionText[..Math.Min(3, fractionText.Length)])
                };
                // LRC convention: a positive [offset:] makes lyrics appear sooner.
                var start = new TimeSpan(0, 0, minutes, seconds, milliseconds)
                    - embeddedOffset;
                lines.Add(new LyricLine(
                    start < TimeSpan.Zero ? TimeSpan.Zero : start,
                    text));
            }
        }

        // OrderBy is stable: lines sharing a timestamp (e.g. original and
        // translation) keep the order the source gave them.
        var orderedLines = lines
            .OrderBy(line => line.Start)
            .ToArray();
        return AssignEstimatedEndTimes(orderedLines);
    }

    public IReadOnlyList<LyricLine> ParseTtml(string ttml)
    {
        try
        {
            var document = XDocument.Parse(ttml, LoadOptions.PreserveWhitespace);
            var pronunciations = FindJapanesePronunciations(document);
            var lines = document.Descendants()
                .Where(element => element.Name.LocalName == "p")
                .Select(element => ParseTtmlLine(element, pronunciations))
                .Where(line => line is not null)
                .Cast<LyricLine>()
                .OrderBy(line => line.Start)
                .ThenBy(line => line.Text, StringComparer.Ordinal)
                .ToArray();
            return AssignEstimatedEndTimes(lines);
        }
        catch (Exception exception) when (exception is System.Xml.XmlException
            or FormatException
            or OverflowException)
        {
            return [];
        }
    }

    /// <summary>
    /// Apple Music's romanisation of Japanese lyrics, by line key. Other
    /// languages (pinyin, jyutping) are not used.
    /// </summary>
    internal static IReadOnlyDictionary<string, XElement> FindJapanesePronunciations(XDocument document)
    {
        var result = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var lines = document.Descendants()
            .Where(element => element.Name.LocalName == "transliteration"
                && element.Attributes().Any(attribute => attribute.Name.LocalName == "lang"
                    && attribute.Value.StartsWith("ja-Latn", StringComparison.OrdinalIgnoreCase)))
            .Take(1)
            .Elements();
        foreach (var line in lines)
        {
            if (line.Attribute("for")?.Value is { Length: > 0 } key)
            {
                result.TryAdd(key, line);
            }
        }

        return result;
    }

    private static IReadOnlyList<LyricReading>? ReadPronunciation(
        XElement line,
        string text,
        IReadOnlyList<LyricWord>? words,
        IReadOnlyDictionary<string, XElement> pronunciations)
    {
        if (pronunciations.Count == 0
            || line.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "key")?.Value
                is not { } key
            || !pronunciations.TryGetValue(key, out var pronunciation))
        {
            return null;
        }

        var (romaji, parts) = BuildTtmlLineText(pronunciation);
        if (romaji.Length == 0)
        {
            return null;
        }

        // Timed in the same parts as the text: each part has its own reading.
        if (words is not null && parts is not null && words.Count == parts.Count
            && words.Zip(parts).All(pair => pair.First.Start == pair.Second.Start))
        {
            return words
                .Zip(parts, (word, part) => new LyricReading(
                    word.TextStart,
                    word.TextLength,
                    romaji.Substring(part.TextStart, part.TextLength)))
                .ToArray();
        }

        return [new LyricReading(0, text.Length, romaji)];
    }

    /// <summary>The text of a line or of its romanisation.</summary>
    internal static string ReadText(XElement line) => BuildTtmlLineText(line).Text;

    private static LyricLine? ParseTtmlLine(
        XElement element,
        IReadOnlyDictionary<string, XElement> pronunciations)
    {
        var beginText = element.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "begin")?.Value;
        if (!TryParseTtmlTime(beginText, out var start))
        {
            return null;
        }

        var (text, words) = BuildTtmlLineText(element);
        if (text.Length == 0)
        {
            return null;
        }

        TimeSpan? end = null;
        var endText = element.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "end")?.Value;
        if (TryParseTtmlTime(endText, out var parsedEnd) && parsedEnd > start)
        {
            end = parsedEnd;
        }
        else
        {
            var durationText = element.Attributes()
                .FirstOrDefault(attribute => attribute.Name.LocalName == "dur")?.Value;
            if (TryParseTtmlTime(durationText, out var duration) && duration > TimeSpan.Zero)
            {
                end = start + duration;
            }
        }

        var languageTag = element
            .AncestorsAndSelf()
            .SelectMany(candidate => candidate.Attributes())
            .FirstOrDefault(attribute => attribute.Name.LocalName == "lang")
            ?.Value;

        var singer = element.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "agent")?.Value;
        return new LyricLine(
            start, text, end, languageTag, words,
            ReadPronunciation(element, text, words, pronunciations),
            string.IsNullOrWhiteSpace(singer) ? null : singer);
    }

    /// <summary>
    /// Builds the line text exactly as before (all text, whitespace runs collapsed
    /// to one space, trimmed) while recording where each timed span's characters
    /// land, so word-timed TTML yields per-word timing on the same text.
    /// </summary>
    private static (string Text, IReadOnlyList<LyricWord>? Words) BuildTtmlLineText(XElement line)
    {
        var builder = new System.Text.StringBuilder();
        var pendingSpace = false;
        var ranges = new Dictionary<XElement, (int Start, int End)>();
        var order = new List<XElement>();
        foreach (var node in line.DescendantNodes().OfType<XText>())
        {
            // Other sources put translation and romanisation inside the line.
            if (node.Ancestors().TakeWhile(element => element != line).Any(element =>
                element.Attributes().Any(attribute => attribute.Name.LocalName == "role"
                    && attribute.Value is "x-translation" or "x-roman")))
            {
                continue;
            }

            var span = node.Parent?.AncestorsAndSelf()
                .TakeWhile(element => element != line)
                .FirstOrDefault(element => element.Name.LocalName == "span"
                    && element.Attributes().Any(attribute => attribute.Name.LocalName == "begin"));
            foreach (var character in node.Value)
            {
                if (char.IsWhiteSpace(character))
                {
                    pendingSpace = true;
                    continue;
                }

                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                pendingSpace = false;
                var index = builder.Length;
                builder.Append(character);
                if (span is null)
                {
                    continue;
                }

                if (ranges.TryGetValue(span, out var range))
                {
                    ranges[span] = (range.Start, index + 1);
                }
                else
                {
                    ranges[span] = (index, index + 1);
                    order.Add(span);
                }
            }
        }

        var words = new List<LyricWord>(order.Count);
        foreach (var span in order)
        {
            var beginText = span.Attributes().First(attribute => attribute.Name.LocalName == "begin").Value;
            var endText = span.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "end")?.Value;
            if (!TryParseTtmlTime(beginText, out var begin)
                || !TryParseTtmlTime(endText, out var end)
                || end < begin)
            {
                // Without both times a span cannot be filled progressively.
                return (builder.ToString(), null);
            }

            var (textStart, textEnd) = ranges[span];
            var isBackground = span.AncestorsAndSelf()
                .TakeWhile(element => element != line)
                .Any(element => element.Attributes().Any(attribute =>
                    attribute.Name.LocalName == "role" && attribute.Value == "x-bg"));
            words.Add(new LyricWord(begin, end, textStart, textEnd - textStart, isBackground));
        }

        return (builder.ToString(), words.Count == 0 ? null : words);
    }

    private static bool TryParseTtmlTime(string? value, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        if (text.EndsWith("ms", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(
                text[..^2],
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var milliseconds))
        {
            return TryCreateTimeSpanFromSeconds(milliseconds / 1000d, out result);
        }

        if (text.EndsWith("s", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(
                text[..^1],
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var seconds))
        {
            return TryCreateTimeSpanFromSeconds(seconds, out result);
        }

        // Apple line-timed TTML commonly represents seconds as a bare decimal,
        // for example begin="22.914", rather than using the TTML "s" suffix.
        if (!text.Contains(':')
            && double.TryParse(
                text,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var bareSeconds))
        {
            return TryCreateTimeSpanFromSeconds(bareSeconds, out result);
        }

        // Apple switches to a compact minutes:seconds clock once the timestamp
        // reaches one minute (for example "1:08.049"). TimeSpan.TryParse does
        // not define that two-part value as minutes:seconds, so parse TTML clock
        // time explicitly. Three-part values are hours:minutes:seconds.
        var clockParts = text.Split(':');
        if (clockParts.Length is not (2 or 3)
            || !double.TryParse(
                clockParts[^1],
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var clockSeconds)
            || !int.TryParse(
                clockParts[^2],
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var clockMinutes)
            || clockMinutes < 0
            || clockSeconds < 0
            || clockSeconds >= 60)
        {
            return false;
        }

        var totalSeconds = (clockMinutes * 60d) + clockSeconds;
        if (clockParts.Length == 3)
        {
            if (!int.TryParse(
                    clockParts[0],
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var clockHours)
                || clockHours < 0
                || clockMinutes >= 60)
            {
                return false;
            }

            totalSeconds += clockHours * 3600d;
        }

        return TryCreateTimeSpanFromSeconds(totalSeconds, out result);
    }

    private static bool TryCreateTimeSpanFromSeconds(double seconds, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (!double.IsFinite(seconds)
            || seconds < 0
            || seconds > TimeSpan.MaxValue.TotalSeconds)
        {
            return false;
        }

        result = TimeSpan.FromSeconds(seconds);
        return true;
    }

    private static bool LooksLikeTtml(string value) =>
        value.AsSpan().TrimStart().StartsWith("<", StringComparison.Ordinal)
        && (value.Contains("<tt", StringComparison.OrdinalIgnoreCase)
            || value.Contains(":tt", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<LyricLine> AssignEstimatedEndTimes(
        IReadOnlyList<LyricLine> lines)
    {
        var result = new LyricLine[lines.Count];
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.End > line.Start)
            {
                // Given by the source. It can lie after the start of the next
                // line, when two voices overlap.
                result[index] = line;
                continue;
            }

            var estimatedEnd = line.Start + EstimateLineDuration(line.Text);
            var nextStart = lines
                .Skip(index + 1)
                .FirstOrDefault(candidate => candidate.Start > line.Start)?.Start;
            if (nextStart is not null && estimatedEnd > nextStart.Value)
            {
                estimatedEnd = nextStart.Value;
            }

            result[index] = line with { End = estimatedEnd };
        }

        return result;
    }

    private static TimeSpan EstimateLineDuration(string text)
    {
        var cjkCharacters = text.Count(IsCjkCharacter);
        var latinWords = LatinWordRegex().Matches(text).Count;
        var seconds = 1.4 + cjkCharacters * 0.28 + latinWords * 0.55;
        return TimeSpan.FromSeconds(Math.Clamp(seconds, 1.8, 8));
    }

    private static bool IsCjkCharacter(char character) =>
        character is >= '\u2E80' and <= '\u9FFF'
        or >= '\u3040' and <= '\u30FF'
        or >= '\uAC00' and <= '\uD7AF';

    public int FindCurrentLine(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        if (lines.Count == 0)
        {
            return -1;
        }

        var low = 0;
        var high = lines.Count - 1;
        var answer = -1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (lines[middle].Start <= position)
            {
                answer = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return answer;
    }

    [GeneratedRegex(
        @"\[(?<minutes>\d{1,3}):(?<seconds>\d{2})(?:[\.:](?<fraction>\d{1,3}))?\]")]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"(?im)^\[offset:(?<milliseconds>[+-]?\d+)\]\s*$")]
    private static partial Regex OffsetRegex();

    [GeneratedRegex(@"[A-Za-z0-9]+")]
    private static partial Regex LatinWordRegex();

}

using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed partial class LrcParser
{
    public IReadOnlyList<LyricLine> Parse(LyricsCandidate candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate.SyncedLyrics))
        {
            return ParseSynced(candidate.SyncedLyrics);
        }

        if (string.IsNullOrWhiteSpace(candidate.PlainLyrics))
        {
            return [];
        }

        var plainLines = candidate.PlainLyrics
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
                var start = new TimeSpan(0, 0, minutes, seconds, milliseconds)
                    + embeddedOffset;
                lines.Add(new LyricLine(
                    start < TimeSpan.Zero ? TimeSpan.Zero : start,
                    text));
            }
        }

        var orderedLines = lines
            .OrderBy(line => line.Start)
            .ThenBy(line => line.Text, StringComparer.Ordinal)
            .ToArray();
        return AssignEstimatedEndTimes(orderedLines);
    }

    private static IReadOnlyList<LyricLine> AssignEstimatedEndTimes(
        IReadOnlyList<LyricLine> lines)
    {
        var result = new LyricLine[lines.Count];
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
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

using System.Collections.Concurrent;
using System.Text;
using AppleMusicDesktopLyrics.Core.Models;
using Lucene.Net.Analysis.Ja;
using Lucene.Net.Analysis.Ja.TokenAttributes;
using Lucene.Net.Analysis.TokenAttributes;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Builds word-level Japanese ruby annotations from Kuromoji readings. Results
/// are display-only and cached by source line; the original lyric is untouched.
/// </summary>
public sealed class JapaneseFuriganaService
{
    private const int MaximumCacheEntries = 2048;
    private readonly ConcurrentDictionary<string, IReadOnlyList<FuriganaSegment>> _cache =
        new(StringComparer.Ordinal);

    public IReadOnlyList<FuriganaSegment> CreateSegments(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        if (_cache.TryGetValue(text, out var cached))
        {
            return cached;
        }

        var segments = Analyze(text);
        if (_cache.Count >= MaximumCacheEntries)
        {
            _cache.Clear();
        }

        _cache.TryAdd(text, segments);
        return segments;
    }

    private static IReadOnlyList<FuriganaSegment> Analyze(string text)
    {
        try
        {
            using var reader = new StringReader(text);
            using var tokenizer = new JapaneseTokenizer(
                reader,
                null,
                false,
                JapaneseTokenizerMode.NORMAL);
            var offsets = tokenizer.AddAttribute<IOffsetAttribute>();
            var readings = tokenizer.AddAttribute<IReadingAttribute>();
            var segments = new List<FuriganaSegment>();
            var cursor = 0;

            tokenizer.Reset();
            while (tokenizer.IncrementToken())
            {
                var start = Math.Clamp(offsets.StartOffset, cursor, text.Length);
                var end = Math.Clamp(offsets.EndOffset, start, text.Length);
                if (start > cursor)
                {
                    Append(segments, text[cursor..start], null);
                }

                if (end <= start)
                {
                    continue;
                }

                var surface = text[start..end];
                var reading = readings.GetReading();
                if (ContainsIdeograph(surface) && !string.IsNullOrWhiteSpace(reading))
                {
                    AppendAligned(
                        segments,
                        surface,
                        KatakanaToHiragana(reading));
                }
                else
                {
                    Append(segments, surface, null);
                }
                cursor = Math.Max(cursor, end);
            }

            tokenizer.End();
            if (cursor < text.Length)
            {
                Append(segments, text[cursor..], null);
            }

            return segments.Count == 0
                ? [new FuriganaSegment(text, null)]
                : segments.ToArray();
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or IOException
                or InvalidOperationException)
        {
            return [new FuriganaSegment(text, null)];
        }
    }

    private static void AppendAligned(
        List<FuriganaSegment> segments,
        string surface,
        string reading)
    {
        var runs = SplitSurfaceRuns(surface);
        var assignments = new string?[runs.Count];
        if (!TryAlignRuns(
                runs,
                reading,
                0,
                0,
                assignments,
                []))
        {
            Append(segments, surface, reading);
            return;
        }

        for (var index = 0; index < runs.Count; index++)
        {
            Append(
                segments,
                runs[index].Text,
                runs[index].Kind == SurfaceRunKind.Ideograph
                    ? assignments[index]
                    : null);
        }
    }

    private static bool TryAlignRuns(
        IReadOnlyList<SurfaceRun> runs,
        string reading,
        int runIndex,
        int readingIndex,
        string?[] assignments,
        HashSet<(int RunIndex, int ReadingIndex)> failures)
    {
        if (runIndex == runs.Count)
        {
            return readingIndex == reading.Length;
        }

        var state = (runIndex, readingIndex);
        if (failures.Contains(state))
        {
            return false;
        }

        var run = runs[runIndex];
        if (run.Kind == SurfaceRunKind.Other)
        {
            if (TryAlignRuns(
                    runs,
                    reading,
                    runIndex + 1,
                    readingIndex,
                    assignments,
                    failures))
            {
                return true;
            }
        }
        else if (run.Kind == SurfaceRunKind.Kana)
        {
            var kana = KatakanaToHiragana(run.Text);
            if (reading.AsSpan(readingIndex).StartsWith(
                    kana.AsSpan(),
                    StringComparison.Ordinal)
                && TryAlignRuns(
                    runs,
                    reading,
                    runIndex + 1,
                    readingIndex + kana.Length,
                    assignments,
                    failures))
            {
                return true;
            }
        }
        else
        {
            var minimumRemaining = GetMinimumReadingLength(runs, runIndex + 1);
            var maximumLength = reading.Length - readingIndex - minimumRemaining;
            for (var length = 1; length <= maximumLength; length++)
            {
                assignments[runIndex] = reading.Substring(readingIndex, length);
                if (TryAlignRuns(
                        runs,
                        reading,
                        runIndex + 1,
                        readingIndex + length,
                        assignments,
                        failures))
                {
                    return true;
                }
            }

            assignments[runIndex] = null;
        }

        failures.Add(state);
        return false;
    }

    private static int GetMinimumReadingLength(
        IReadOnlyList<SurfaceRun> runs,
        int startIndex)
    {
        var length = 0;
        for (var index = startIndex; index < runs.Count; index++)
        {
            length += runs[index].Kind switch
            {
                SurfaceRunKind.Ideograph => 1,
                SurfaceRunKind.Kana => KatakanaToHiragana(runs[index].Text).Length,
                _ => 0
            };
        }

        return length;
    }

    private static IReadOnlyList<SurfaceRun> SplitSurfaceRuns(string surface)
    {
        var runs = new List<SurfaceRun>();
        var currentText = new StringBuilder();
        SurfaceRunKind? currentKind = null;
        foreach (var rune in surface.EnumerateRunes())
        {
            var kind = IsIdeograph(rune.Value)
                ? SurfaceRunKind.Ideograph
                : IsKana(rune.Value)
                    ? SurfaceRunKind.Kana
                    : SurfaceRunKind.Other;
            if (currentKind is not null && currentKind != kind)
            {
                runs.Add(new SurfaceRun(currentText.ToString(), currentKind.Value));
                currentText.Clear();
            }

            currentKind = kind;
            currentText.Append(rune.ToString());
        }

        if (currentKind is not null)
        {
            runs.Add(new SurfaceRun(currentText.ToString(), currentKind.Value));
        }

        return runs;
    }

    private static void Append(
        List<FuriganaSegment> segments,
        string text,
        string? reading)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(reading)
            && segments.Count > 0
            && !segments[^1].HasReading)
        {
            segments[^1] = segments[^1] with { Text = segments[^1].Text + text };
            return;
        }

        segments.Add(new FuriganaSegment(text, reading));
    }

    private static bool ContainsIdeograph(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsIdeograph(rune.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIdeograph(int value) =>
        value == 0x3005
        || value is >= 0x3400 and <= 0x4dbf
        || value is >= 0x4e00 and <= 0x9fff
        || value is >= 0xf900 and <= 0xfaff
        || value is >= 0x20000 and <= 0x323af;

    private static bool IsKana(int value) =>
        value is >= 0x3040 and <= 0x30ff
            or >= 0x31f0 and <= 0x31ff
            or >= 0xff66 and <= 0xff9d;

    private static string KatakanaToHiragana(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            var codePoint = rune.Value;
            if (codePoint is >= 0x30a1 and <= 0x30f6)
            {
                result.Append(char.ConvertFromUtf32(codePoint - 0x60));
            }
            else
            {
                result.Append(rune.ToString());
            }
        }

        return result.ToString();
    }

    private enum SurfaceRunKind
    {
        Ideograph,
        Kana,
        Other
    }

    private sealed record SurfaceRun(string Text, SurfaceRunKind Kind);
}

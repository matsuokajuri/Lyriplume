using System.Collections.Concurrent;
using System.Text;
using AppleMusicDesktopLyrics.Core.Models;
using Lucene.Net.Analysis.Ja;
using Lucene.Net.Analysis.Ja.TokenAttributes;
using Lucene.Net.Analysis.TokenAttributes;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Builds Japanese ruby annotations. Where the lyrics come with their sung
/// pronunciation, that is used; otherwise the readings are Kuromoji's, which
/// cannot know how a word is sung. Results are display-only and cached by source
/// line; the original lyric is untouched.
/// </summary>
public sealed class JapaneseFuriganaService
{
    private const int MaximumCacheEntries = 2048;
    // Words whose reading belongs to the whole word, not to its single kanji.
    // Apple Music sometimes times their kanji separately (二 "futa", 人 "ri").
    private static readonly string[] IndivisibleWords =
        ("今日 明日 昨日 一昨日 昨夜 今年 今朝 大人 一人 二人 上手 下手 時計 部屋 田舎 風邪 何処 此処 其処 彼処 何時 何故 "
        + "貴方 貴女 彼方 流石 黄昏 煙草 浴衣 眩暈 眼鏡 土産 名残 日和 紅葉 梅雨 七夕 吹雪 雪崩 五月雨 陽炎 蜻蛉 向日葵 秋桜 "
        + "蒲公英 玩具 悪戯 微笑 欠伸 欠片 息吹 海原 迷子 真面目 真っ赤 真っ青 裸足 素人 玄人 二十歳 二十日 相応 為替 "
        + "芝生 竹刀 太刀 心地 意気地 所為 台詞 硝子").Split(' ');

    // Words the dictionary often reads differently from how they are sung, from
    // comparing it with Apple Music's pronunciation of 120 songs. A reading after
    // the colon limits the entry to that dictionary reading. Readings of several
    // dictionary words together come first.
    private static readonly (string Surface, string? Instead, string Reading)[] SungReadings =
    [
        ("一人", null, "ひとり"), ("二人", null, "ふたり"), ("一杯", null, "いっぱい"),
        ("一番星", null, "いちばんぼし"), ("七色", null, "なないろ"), ("宝物", null, "たからもの"),
        ("君", "くん", "きみ"), ("風", "ふう", "かぜ"), ("他", "た", "ほか"), ("今", "こん", "いま"),
        ("色", "しょく", "いろ"), ("音", "おん", "おと"), ("身体", "しんたい", "からだ"),
        ("頬", "ほお", "ほほ"), ("傍", "はた", "そば"), ("台詞", "だいし", "せりふ")
    ];

    // The same for the kanji of inflected words: surface, reading, sung reading.
    private static readonly (string Surface, string Instead, string Reading)[] SungStems =
    [
        ("歪", "いが", "ゆが"), ("気付", "きつ", "きづ"), ("正", "まさ", "ただ")
    ];

    private readonly ConcurrentDictionary<string, IReadOnlyList<FuriganaSegment>> _cache =
        new(StringComparer.Ordinal);

    /// <param name="text">The line as displayed.</param>
    /// <param name="readings">How the line is sung, indexing into
    /// <paramref name="text"/>.</param>
    public IReadOnlyList<FuriganaSegment> CreateSegments(
        string text,
        IReadOnlyList<LyricReading>? readings = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var key = readings is { Count: > 0 }
            ? $"{text}\0{string.Join('\0', readings.Select(reading => $"{reading.TextStart}:{reading.Romaji}"))}"
            : text;
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var segments = readings is { Count: > 0 } && ContainsIdeograph(text)
            ? ApplyReadings(text, readings)
            : Analyze(text);
        if (_cache.Count >= MaximumCacheEntries)
        {
            _cache.Clear();
        }

        _cache.TryAdd(key, segments);
        return segments;
    }

    private static IReadOnlyList<FuriganaSegment> ApplyReadings(
        string text,
        IReadOnlyList<LyricReading> readings)
    {
        var dictionarySegments = Analyze(text);
        var dictionary = FindKanjiRuns(text, dictionarySegments);
        var runs = new List<KanjiRun>();
        var covered = new bool[text.Length];
        foreach (var (start, end, romaji) in JoinDividedWords(text, readings))
        {
            if (JapaneseReadingAligner.Align(text, start, end, romaji, dictionary) is not { } aligned)
            {
                continue;
            }

            runs.AddRange(aligned);
            covered.AsSpan(start, end - start).Fill(true);
        }

        if (!covered.Contains(true))
        {
            return dictionarySegments;
        }

        // Kanji whose sung reading is missing or does not fit keep the
        // dictionary's.
        runs.AddRange(dictionary.Where(run => run.Reading is not null
            && !covered.AsSpan(run.Start, run.Length).Contains(true)));
        var segments = new List<FuriganaSegment>();
        var cursor = 0;
        foreach (var run in runs.OrderBy(run => run.Start))
        {
            Append(segments, text[cursor..run.Start], null);
            Append(segments, text.Substring(run.Start, run.Length), run.Reading);
            cursor = run.End;
        }

        Append(segments, text[cursor..], null);
        return segments.ToArray();
    }

    /// <summary>The kanji of the text, divided into words by the dictionary.</summary>
    private static List<KanjiRun> FindKanjiRuns(
        string text,
        IReadOnlyList<FuriganaSegment> segments)
    {
        var runs = new List<KanjiRun>();
        var start = 0;
        foreach (var segment in segments)
        {
            var end = start + segment.Text.Length;
            var onlyKanji = segment.Text.EnumerateRunes().All(rune => IsIdeograph(rune.Value));
            if (segment.HasReading && onlyKanji)
            {
                runs.Add(new KanjiRun(start, segment.Text.Length, segment.Reading));
            }
            else
            {
                // Unknown to the dictionary, or not divisible by it.
                var runStart = -1;
                for (var index = start; index <= end; index++)
                {
                    var isKanji = index < end && (IsIdeograph(text[index]) || char.IsSurrogate(text[index]));
                    if (isKanji && runStart < 0)
                    {
                        runStart = index;
                    }
                    else if (!isKanji && runStart >= 0)
                    {
                        runs.Add(new KanjiRun(runStart, index - runStart, null));
                        runStart = -1;
                    }
                }
            }

            start = end;
        }

        return runs;
    }

    private static List<(int Start, int End, string Romaji)> JoinDividedWords(
        string text,
        IReadOnlyList<LyricReading> readings)
    {
        var result = new List<(int Start, int End, string Romaji)>();
        foreach (var reading in readings.OrderBy(reading => reading.TextStart))
        {
            var start = Math.Clamp(reading.TextStart, 0, text.Length);
            var end = Math.Clamp(reading.TextStart + reading.TextLength, start, text.Length);
            if (start == end)
            {
                continue;
            }

            var romaji = reading.Romaji;
            if (result.Count > 0
                && start == result[^1].End
                && IsIdeograph(text[start - 1]) && IsIdeograph(text[start])
                && RomajiConverter.StartsWithDoubledConsonant(romaji))
            {
                result[^1] = result[^1] with { Romaji = result[^1].Romaji + "っ" };
                romaji = romaji[1..];
            }

            if (result.Count > 0
                && start >= result[^1].End
                && (RomajiConverter.EndsInsideSyllable(result[^1].Romaji)
                    && ContainsIdeograph(text[result[^1].Start..end])
                    || IsInsideIndivisibleWord(text, start)))
            {
                result[^1] = (result[^1].Start, end, result[^1].Romaji + romaji);
            }
            else
            {
                result.Add((start, end, romaji));
            }
        }

        return result;
    }

    private static bool IsInsideIndivisibleWord(string text, int position)
    {
        foreach (var word in IndivisibleWords)
        {
            for (var offset = 1; offset < word.Length; offset++)
            {
                if (position >= offset
                    && string.CompareOrdinal(text, position - offset, word, 0, word.Length) == 0)
                {
                    return true;
                }
            }
        }

        return false;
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
            var tokens = new List<(int Start, int End, string? Reading)>();
            var cursor = 0;

            tokenizer.Reset();
            while (tokenizer.IncrementToken())
            {
                var start = Math.Clamp(offsets.StartOffset, cursor, text.Length);
                var end = Math.Clamp(offsets.EndOffset, start, text.Length);
                if (start > cursor)
                {
                    tokens.Add((cursor, start, null));
                }

                if (end <= start)
                {
                    continue;
                }

                var reading = readings.GetReading();
                tokens.Add((start, end,
                    ContainsIdeograph(text[start..end]) && !string.IsNullOrWhiteSpace(reading)
                        ? KatakanaToHiragana(reading)
                        : null));
                cursor = Math.Max(cursor, end);
            }

            tokenizer.End();
            var segments = new List<FuriganaSegment>();
            for (var index = 0; index < tokens.Count;)
            {
                var (count, reading) = FindSungReading(text, tokens, index);
                var surface = text[tokens[index].Start..tokens[index + count - 1].End];
                if (reading is null)
                {
                    Append(segments, surface, null);
                }
                else
                {
                    AppendAligned(segments, surface, reading);
                }

                index += count;
            }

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

    private static (int Count, string? Reading) FindSungReading(
        string text,
        List<(int Start, int End, string? Reading)> tokens,
        int index)
    {
        var token = tokens[index];
        foreach (var (surface, instead, reading) in SungReadings)
        {
            if (string.CompareOrdinal(text, token.Start, surface, 0, surface.Length) != 0)
            {
                continue;
            }

            var end = token.Start + surface.Length;
            var last = index;
            while (last < tokens.Count && tokens[last].End < end)
            {
                last++;
            }

            if (last < tokens.Count && tokens[last].End == end
                && (instead is null || (last == index && token.Reading == instead)))
            {
                return (last - index + 1, reading);
            }
        }

        if (token.Reading is { } known)
        {
            foreach (var (surface, instead, reading) in SungStems)
            {
                if (string.CompareOrdinal(text, token.Start, surface, 0, surface.Length) == 0
                    && known.StartsWith(instead, StringComparison.Ordinal))
                {
                    return (1, reading + known[instead.Length..]);
                }
            }

            // 星々 (ほしぼし): a repetition the dictionary does not know as a word.
            if (token.End - token.Start == 1
                && index + 1 < tokens.Count
                && tokens[index + 1].End - tokens[index + 1].Start == 1
                && text[tokens[index + 1].Start] == '々')
            {
                return (2, known + Voiced(known[0]) + known[1..]);
            }
        }

        return (1, token.Reading);
    }

    private static char Voiced(char kana) =>
        "かきくけこさしすせそたちつてと".Contains(kana)
            ? (char)(kana + 1)
            : "はひふへほ".Contains(kana)
                ? (char)(kana + 1)
                : kana;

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

    internal static bool IsIdeograph(int value) =>
        value == 0x3005
        // Radicals that some lyrics contain instead of the kanji (⻑, ⾒).
        || value is >= 0x2e80 and <= 0x2fdf
        || value is >= 0x3400 and <= 0x4dbf
        || value is >= 0x4e00 and <= 0x9fff
        || value is >= 0xf900 and <= 0xfaff
        || value is >= 0x20000 and <= 0x323af;

    internal static bool IsKana(int value) =>
        value is >= 0x3040 and <= 0x30ff
            or >= 0x31f0 and <= 0x31ff
            or >= 0xff66 and <= 0xff9d;

    internal static char ToHiragana(char value) =>
        value is >= '\u30a1' and <= '\u30f6' ? (char)(value - 0x60) : value;

    internal static string KatakanaToHiragana(string value)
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

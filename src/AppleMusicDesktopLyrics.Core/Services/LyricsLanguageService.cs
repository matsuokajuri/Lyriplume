using System.Globalization;
using System.Text;
using AppleMusicDesktopLyrics.Core.Models;
using OpenccNetLib;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Detects the writing language of a lyric document and its individual lines.
/// Han-only lines inherit the document language so Japanese lyrics keep Japanese
/// glyph variants even when one line contains no kana.
/// </summary>
public sealed class LyricsLanguageService
{
    private readonly Opencc _toSimplified = new(OpenccConfig.T2S);
    private readonly Opencc _toTraditional = new(OpenccConfig.S2T);

    public LyricsLanguageProfile Analyze(IReadOnlyList<LyricLine> lines)
    {
        if (lines.Count == 0)
        {
            return new LyricsLanguageProfile(LyricsLanguage.Unknown, []);
        }

        var overall = DetectOverallLanguage(lines);
        var lineLanguages = lines
            .Select(line => DetectLineLanguage(line, overall))
            .ToArray();
        return new LyricsLanguageProfile(overall, lineLanguages);
    }

    public string ConvertForDisplay(
        string text,
        LyricsLanguage language,
        ChineseLyricsConversionMode mode)
    {
        if (!IsChinese(language) || mode == ChineseLyricsConversionMode.Unchanged)
        {
            return text;
        }

        return mode == ChineseLyricsConversionMode.Simplified
            ? _toSimplified.Convert(text)
            : _toTraditional.Convert(text);
    }

    public static LyricsLanguage ResolveDisplayLanguage(
        LyricsLanguage detectedLanguage,
        ChineseLyricsConversionMode mode)
    {
        if (!IsChinese(detectedLanguage))
        {
            return detectedLanguage;
        }

        return mode switch
        {
            ChineseLyricsConversionMode.Simplified => LyricsLanguage.ChineseSimplified,
            ChineseLyricsConversionMode.Traditional => LyricsLanguage.ChineseTraditional,
            _ => detectedLanguage
        };
    }

    public static bool IsChinese(LyricsLanguage language) =>
        language is LyricsLanguage.ChineseSimplified or LyricsLanguage.ChineseTraditional;

    private static LyricsLanguage DetectOverallLanguage(IReadOnlyList<LyricLine> lines)
    {
        var combined = string.Join('\n', lines.Select(line => line.Text));
        var signals = TextSignals.From(combined);
        // Kana and Hangul are stronger evidence than provider language tags.
        // Some Apple Music TTML documents label Japanese text as English.
        if (signals.Kana >= 2 && signals.Kana * 6 >= signals.Han)
        {
            return LyricsLanguage.Japanese;
        }

        if (signals.Hangul >= 2 && signals.Hangul * 4 >= signals.Han)
        {
            return LyricsLanguage.Korean;
        }

        var explicitLanguages = lines
            .Select(line => FromLanguageTag(line.LanguageTag))
            .Where(language => language != LyricsLanguage.Unknown)
            .GroupBy(language => language)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .ToArray();
        if (explicitLanguages.Length > 0)
        {
            return explicitLanguages[0];
        }

        if (signals.Han > 0)
        {
            return DetectChineseScript(combined, LyricsLanguage.ChineseSimplified);
        }

        return signals.Latin > 0 ? LyricsLanguage.English : LyricsLanguage.Unknown;
    }

    private static LyricsLanguage DetectLineLanguage(
        LyricLine line,
        LyricsLanguage overallLanguage)
    {
        var tagged = FromLanguageTag(line.LanguageTag);
        var signals = TextSignals.From(line.Text);
        if (signals.Kana > 0)
        {
            return LyricsLanguage.Japanese;
        }

        if (signals.Hangul > 0)
        {
            return LyricsLanguage.Korean;
        }

        if (signals.Han > 0)
        {
            var contextualLanguage = tagged != LyricsLanguage.Unknown
                ? tagged
                : overallLanguage;
            if (contextualLanguage is LyricsLanguage.Japanese or LyricsLanguage.Korean)
            {
                return contextualLanguage;
            }

            var chineseFallback = IsChinese(contextualLanguage)
                ? contextualLanguage
                : LyricsLanguage.ChineseSimplified;
            return DetectChineseScript(line.Text, chineseFallback);
        }

        if (signals.Latin > 0)
        {
            return LyricsLanguage.English;
        }

        return tagged != LyricsLanguage.Unknown ? tagged : overallLanguage;
    }

    private static LyricsLanguage DetectChineseScript(
        string text,
        LyricsLanguage fallback)
    {
        return Opencc.ZhoCheck(text) switch
        {
            1 => LyricsLanguage.ChineseTraditional,
            2 => LyricsLanguage.ChineseSimplified,
            _ => fallback
        };
    }

    private static LyricsLanguage FromLanguageTag(string? languageTag)
    {
        if (string.IsNullOrWhiteSpace(languageTag))
        {
            return LyricsLanguage.Unknown;
        }

        var tag = languageTag.Trim().Replace('_', '-').ToLowerInvariant();
        if (tag == "ja" || tag.StartsWith("ja-", StringComparison.Ordinal))
        {
            return LyricsLanguage.Japanese;
        }

        if (tag == "ko" || tag.StartsWith("ko-", StringComparison.Ordinal))
        {
            return LyricsLanguage.Korean;
        }

        if (tag == "en" || tag.StartsWith("en-", StringComparison.Ordinal))
        {
            return LyricsLanguage.English;
        }

        if (tag == "zh" || tag.StartsWith("zh-", StringComparison.Ordinal))
        {
            return tag.Contains("hant", StringComparison.Ordinal)
                || tag.Contains("-tw", StringComparison.Ordinal)
                || tag.Contains("-hk", StringComparison.Ordinal)
                || tag.Contains("-mo", StringComparison.Ordinal)
                    ? LyricsLanguage.ChineseTraditional
                    : LyricsLanguage.ChineseSimplified;
        }

        return LyricsLanguage.Unknown;
    }

    private readonly record struct TextSignals(int Han, int Kana, int Hangul, int Latin)
    {
        public static TextSignals From(string text)
        {
            var han = 0;
            var kana = 0;
            var hangul = 0;
            var latin = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                var value = rune.Value;
                if (IsKana(value))
                {
                    kana++;
                }
                else if (IsHangul(value))
                {
                    hangul++;
                }
                else if (IsHan(value))
                {
                    han++;
                }
                else if (IsLatin(value) && IsLetter(Rune.GetUnicodeCategory(rune)))
                {
                    latin++;
                }
            }

            return new TextSignals(han, kana, hangul, latin);
        }

        private static bool IsKana(int value) =>
            value is >= 0x3040 and <= 0x30ff
                or >= 0x31f0 and <= 0x31ff
                or >= 0xff66 and <= 0xff9d;

        private static bool IsHangul(int value) =>
            value is >= 0x1100 and <= 0x11ff
                or >= 0x3130 and <= 0x318f
                or >= 0xa960 and <= 0xa97f
                or >= 0xac00 and <= 0xd7af
                or >= 0xd7b0 and <= 0xd7ff;

        private static bool IsHan(int value) =>
            value is >= 0x3400 and <= 0x4dbf
                or >= 0x4e00 and <= 0x9fff
                or >= 0xf900 and <= 0xfaff
                or >= 0x20000 and <= 0x323af;

        private static bool IsLatin(int value) =>
            value is >= 0x0041 and <= 0x007a
                or >= 0x00c0 and <= 0x024f
                or >= 0x1e00 and <= 0x1eff;

        private static bool IsLetter(UnicodeCategory category) => category is
            UnicodeCategory.UppercaseLetter
            or UnicodeCategory.LowercaseLetter
            or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter
            or UnicodeCategory.OtherLetter;
    }
}

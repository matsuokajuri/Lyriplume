using System.Text;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Turns Apple Music's Japanese romanisation back into hiragana. It spells kana
/// one by one (しょうばい is "shoubai", なんおく is "nan'oku"), so this is exact
/// except for kana that sound alike: ぢ/じ, づ/ず, and the particles は, へ, を.
/// </summary>
internal static class RomajiConverter
{
    private static readonly Dictionary<string, string> Syllables = CreateSyllables();

    /// <returns>The kana, and for each kana whether a new word starts there and
    /// where it was in the romaji. Letters that spell no kana (English words) are
    /// kept as they are.</returns>
    public static (string Kana, bool[] StartsWord, int[] Source) ToHiragana(string romaji)
    {
        var kana = new StringBuilder(romaji.Length);
        var startsWord = new List<bool>(romaji.Length);
        var source = new List<int>(romaji.Length);
        var text = romaji.ToLowerInvariant();
        var atWordStart = true;

        void Add(string value, int position)
        {
            foreach (var character in value)
            {
                kana.Append(character);
                source.Add(position);
                startsWord.Add(atWordStart);
                atWordStart = false;
            }
        }

        for (var index = 0; index < text.Length;)
        {
            var character = text[index];
            if (character == '\'')
            {
                index++; // Separates ん from a vowel: "nan'oku".
                continue;
            }

            if (!char.IsLetterOrDigit(character) && character != 'ー')
            {
                atWordStart = true;
                index++;
                continue;
            }

            if (character == 'm' && index + 1 < text.Length && "bmp".Contains(text[index + 1]))
            {
                Add("ん", index); // "shimbun"
                index++;
                continue;
            }

            if (IsDoubledConsonant(text, index))
            {
                Add("っ", index);
                index++;
                continue;
            }

            var matched = false;
            for (var length = Math.Min(4, text.Length - index); length > 0 && !matched; length--)
            {
                if (Syllables.TryGetValue(text.Substring(index, length), out var syllable))
                {
                    Add(syllable, index);
                    index += length;
                    matched = true;
                }
            }

            if (!matched)
            {
                Add(JapaneseFuriganaService.ToHiragana(character).ToString(), index);
                index++;
            }
        }

        return (kana.ToString(), startsWord.ToArray(), source.ToArray());
    }

    /// <summary>
    /// True when the romaji stops in the middle of a syllable ("issh", "is"), as
    /// happens where a word is cut into separately timed parts.
    /// </summary>
    public static bool EndsInsideSyllable(string romaji)
    {
        var trimmed = romaji.TrimEnd();
        return trimmed.Length > 0
            && char.ToLowerInvariant(trimmed[^1]) is >= 'a' and <= 'z' and var last
            && !"aiueon".Contains(last);
    }

    /// <summary>
    /// True for a part such as "kkai" in 百 "hya" 回 "kkai", whose っ belongs to
    /// the part before it.
    /// </summary>
    public static bool StartsWithDoubledConsonant(string romaji) =>
        IsDoubledConsonant(romaji.ToLowerInvariant(), 0);

    private static bool IsDoubledConsonant(string text, int index)
    {
        if (index + 1 >= text.Length)
        {
            return false;
        }

        var (current, next) = (text[index], text[index + 1]);
        return current is >= 'a' and <= 'z'
            && !"aiueon".Contains(current)
            && (current == next
                || (current == 't' && next == 'c')); // "matcha"
    }

    private static Dictionary<string, string> CreateSyllables()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Row(string consonant, string kana)
        {
            var values = kana.Split(' ');
            for (var index = 0; index < values.Length; index++)
            {
                if (values[index] != "-")
                {
                    map[consonant + "aiueo"[index]] = values[index];
                }
            }
        }

        Row("", "あ い う え お");
        Row("k", "か き く け こ");
        Row("g", "が ぎ ぐ げ ご");
        Row("s", "さ し す せ そ");
        Row("z", "ざ じ ず ぜ ぞ");
        Row("t", "た てぃ とぅ て と");
        Row("d", "だ でぃ どぅ で ど");
        Row("n", "な に ぬ ね の");
        Row("h", "は ひ ふ へ ほ");
        Row("b", "ば び ぶ べ ぼ");
        Row("p", "ぱ ぴ ぷ ぺ ぽ");
        Row("m", "ま み む め も");
        Row("y", "や - ゆ いぇ よ");
        Row("r", "ら り る れ ろ");
        Row("w", "わ うぃ - うぇ を");
        Row("f", "ふぁ ふぃ ふ ふぇ ふぉ");
        Row("v", "ゔぁ ゔぃ ゔ ゔぇ ゔぉ");
        Row("j", "じゃ じ じゅ じぇ じょ");
        Row("sh", "しゃ し しゅ しぇ しょ");
        Row("ch", "ちゃ ち ちゅ ちぇ ちょ");
        Row("ts", "つぁ つぃ つ つぇ つぉ");
        Row("kw", "くぁ くぃ - くぇ くぉ");
        Row("gw", "ぐぁ ぐぃ - ぐぇ ぐぉ");
        foreach (var (consonant, kana) in new[]
        {
            ("ky", "き"), ("gy", "ぎ"), ("ny", "に"), ("hy", "ひ"), ("by", "び"), ("py", "ぴ"),
            ("my", "み"), ("ry", "り"), ("ty", "て"), ("dy", "で"), ("fy", "ふ"), ("vy", "ゔ")
        })
        {
            Row(consonant, $"{kana}ゃ - {kana}ゅ {kana}ぇ {kana}ょ");
        }

        foreach (var (letter, kana) in new[]
        {
            ("ā", "ああ"), ("ī", "いい"), ("ū", "うう"), ("ē", "えい"), ("ō", "おう")
        })
        {
            map[letter] = kana;
        }

        map["n"] = "ん";
        map["dzu"] = "づ";
        map["dji"] = "ぢ";
        return map;
    }
}

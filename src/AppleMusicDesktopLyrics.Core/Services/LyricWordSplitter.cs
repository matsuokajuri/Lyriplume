using System.Globalization;
using System.Text;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Apple Music often times several Chinese, Japanese or Korean characters as one
/// word. For display these are split into single characters that share the word's
/// time evenly. The times inside such a word are estimates; its start and end
/// stay exact. Words in other scripts are left whole.
/// </summary>
public static class LyricWordSplitter
{
    // Letters of a Latin word inside a mixed word that take about as long to
    // sing as one character.
    private const int LettersPerCharacter = 3;

    public static IReadOnlyList<LyricWord> Split(string text, IReadOnlyList<LyricWord> words)
    {
        List<LyricWord>? result = null;
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            var parts = SplitText(text, word);
            if (parts.Count < 2 || word.End <= word.Start)
            {
                result?.Add(word);
                continue;
            }

            result ??= [.. words.Take(index)];
            var total = parts.Sum(part => part.Weight);
            var elapsed = 0;
            var start = word.Start;
            foreach (var part in parts)
            {
                elapsed += part.Weight;
                var end = word.Start + (word.End - word.Start) * ((double)elapsed / total);
                result.Add(word with
                {
                    Start = start,
                    End = elapsed == total ? word.End : end,
                    TextStart = part.Start,
                    TextLength = part.Length
                });
                start = end;
            }
        }

        return result ?? words;
    }

    private static List<(int Start, int Length, int Weight)> SplitText(string text, LyricWord word)
    {
        var parts = new List<(int Start, int Length, int Weight)>();
        var wordEnd = Math.Min(text.Length, word.TextStart + word.TextLength);
        var letters = 0;
        var hasCharacters = false;
        for (var position = Math.Max(0, word.TextStart); position < wordEnd;)
        {
            var length = Math.Min(
                StringInfo.GetNextTextElementLength(text, position), wordEnd - position);
            var kind = Classify(Rune.TryGetRuneAt(text, position, out var rune) ? rune : Rune.ReplacementChar);
            hasCharacters |= kind == CharacterKind.Character;
            var continuesLetters = kind == CharacterKind.Letter && letters > 0;
            letters = kind == CharacterKind.Letter ? letters + 1 : 0;
            if (parts.Count > 0
                && (continuesLetters || kind is CharacterKind.Attached or CharacterKind.Prolonged))
            {
                var last = parts[^1];
                var weight = kind == CharacterKind.Prolonged
                    || (continuesLetters && letters % LettersPerCharacter == 1)
                        ? 1
                        : 0;
                parts[^1] = (last.Start, last.Length + length, last.Weight + weight);
            }
            else if (parts.Count == 1 && parts[0].Weight == 0)
            {
                // Opening punctuation joins the character after it.
                parts[0] = (parts[0].Start, parts[0].Length + length, 1);
            }
            else
            {
                parts.Add((position, length, kind == CharacterKind.Attached ? 0 : 1));
            }

            position += length;
        }

        return hasCharacters ? parts : [];
    }

    private enum CharacterKind
    {
        // Sung on its own: a Chinese character, a kana or a Hangul syllable.
        Character,
        // Lengthens the character before it.
        Prolonged,
        // Takes no time of its own: small kana, punctuation, spaces.
        Attached,
        // Part of a word that moves as a whole.
        Letter
    }

    private static CharacterKind Classify(Rune rune)
    {
        var value = rune.Value;
        if (value is 0x30FC or 0xFF70 or 0x301C or 0xFF5E)
        {
            return CharacterKind.Prolonged;
        }

        // ぁぃぅぇぉゃゅょゎ, their katakana and half-width forms. The small tsu is
        // a beat of its own.
        if ("ぁぃぅぇぉゃゅょゎァィゥェォャュョヮｧｨｩｪｫｬｭｮ".Contains((char)Math.Min(value, 0xFFFF)))
        {
            return CharacterKind.Attached;
        }

        if (value is 0x3005 or 0x3006 or 0x3007 // 々〆〇
            or (>= 0x3041 and <= 0x3096) or (>= 0x30A1 and <= 0x30FA) // kana
            or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9D)
            or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) // Han
            or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x3FFFF)
            or (>= 0xAC00 and <= 0xD7A3)) // Hangul syllables
        {
            return CharacterKind.Character;
        }

        return Rune.IsLetterOrDigit(rune) ? CharacterKind.Letter : CharacterKind.Attached;
    }
}

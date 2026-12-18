namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// A run of kanji as the dictionary sees it: the kanji of one word, without
/// kana endings, and their dictionary reading when it has one.
/// </summary>
internal sealed record KanjiRun(int Start, int Length, string? Reading)
{
    public int End => Start + Length;
}

/// <summary>
/// Distributes the kana of a sung phrase over the kanji of its text. The kana in
/// the text are fixed points; what remains between them belongs to the kanji.
/// Dictionary word boundaries and readings decide how a stretch of several kanji
/// words is divided, but never override what is sung.
/// </summary>
internal static class JapaneseReadingAligner
{
    private const double Impossible = double.PositiveInfinity;
    private const double MismatchCost = 4;
    private const int MaximumJoinedRuns = 4;

    /// <returns>The kanji with their readings, or null when the kana do not fit
    /// the text (they belong to another line, or were not transcribed).</returns>
    public static IReadOnlyList<KanjiRun>? Align(
        string text,
        int start,
        int end,
        string romaji,
        IReadOnlyList<KanjiRun> dictionary)
    {
        romaji = romaji.Normalize(System.Text.NormalizationForm.FormKC);
        var (kana, startsWord, source) = RomajiConverter.ToHiragana(romaji);
        if (kana.Length == 0 || kana.EnumerateRunes().Any(rune => JapaneseFuriganaService.IsIdeograph(rune.Value)))
        {
            return null;
        }

        return new Search(text, start, end, kana, startsWord, dictionary).Run()?
            .Select(found => new KanjiRun(
                found.Run.Start,
                found.Run.Length,
                // A kanji word sung in another language: 旋律 (melody).
                found.Run.Reading!.Any(char.IsAsciiLetter)
                    ? SourceText(romaji, source, found.Kana, found.Run.Reading!.Length)
                    : found.Run.Reading))
            .ToArray();
    }

    private static string SourceText(string romaji, int[] source, int kana, int length)
    {
        var end = kana + length < source.Length ? source[kana + length] : romaji.Length;
        return romaji[source[kana]..end].Trim();
    }

    private sealed class Search
    {
        private readonly string _text;
        private readonly int _start;
        private readonly int _end;
        private readonly string _kana;
        private readonly bool[] _startsWord;
        private readonly KanjiRun?[] _runAt;
        private readonly double[,] _cost;
        private readonly (int Text, int Kana, KanjiRun? Run)[,] _next;

        public Search(
            string text,
            int start,
            int end,
            string kana,
            bool[] startsWord,
            IReadOnlyList<KanjiRun> dictionary)
        {
            _text = text;
            _start = start;
            _end = end;
            _kana = kana;
            _startsWord = startsWord;
            _runAt = new KanjiRun?[end - start];
            foreach (var run in dictionary)
            {
                // A range can cut a dictionary word; its reading is then unknown.
                var from = Math.Max(run.Start, start);
                var to = Math.Min(run.End, end);
                if (from < to)
                {
                    _runAt[from - start] = from == run.Start && to == run.End
                        ? run
                        : new KanjiRun(from, to - from, null);
                }
            }

            _cost = new double[end - start + 1, kana.Length + 1];
            _next = new (int, int, KanjiRun?)[end - start + 1, kana.Length + 1];
        }

        public IReadOnlyList<(KanjiRun Run, int Kana)>? Run()
        {
            var length = _end - _start;
            for (var position = length; position >= 0; position--)
            {
                for (var kana = _kana.Length; kana >= 0; kana--)
                {
                    if (position == length && kana == _kana.Length)
                    {
                        continue;
                    }

                    _cost[position, kana] = Impossible;
                    Explore(position, kana);
                }
            }

            var result = new List<(KanjiRun Run, int Kana)>();
            var fixedCharacters = 0;
            var mismatches = 0;
            for (var (position, kana) = (0, 0); position < length || kana < _kana.Length;)
            {
                var (nextPosition, nextKana, run) = _next[position, kana];
                if (double.IsPositiveInfinity(_cost[position, kana]))
                {
                    return null;
                }

                if (run is not null)
                {
                    result.Add((run, kana));
                }
                else
                {
                    var step = _cost[position, kana] - _cost[nextPosition, nextKana];
                    mismatches += step >= MismatchCost ? 1 : 0;
                    fixedCharacters += nextPosition - position;
                }

                (position, kana) = (nextPosition, nextKana);
            }

            // A few differences are typing errors or sung variations; more mean
            // that this is not the pronunciation of this text.
            return mismatches > Math.Max(1, fixedCharacters * 0.15)
                || (mismatches > 0 && fixedCharacters < 3)
                || result.Any(found => found.Run.Reading!.Length > found.Run.Length * 4 + 2)
                    ? null
                    : result;
        }

        private void Explore(int position, int kana)
        {
            if (kana < _kana.Length)
            {
                // Sung but not written.
                Consider(position, kana, position, kana + 1, MismatchCost, null);
            }

            if (position == _end - _start)
            {
                return;
            }

            var index = _start + position;
            if (_runAt[position] is { } first)
            {
                ExploreKanji(position, kana, first);
                return;
            }

            var character = JapaneseFuriganaService.ToHiragana(_text[index]);
            if (JapaneseFuriganaService.IsKana(character) && character != '・')
            {
                ExploreKana(position, kana, character);
            }
            else if (_text[index] is '(' or '（' && ParenthesisedKana(index) is { } close)
            {
                // 明日(みらい): the reading is written out; it is sung once.
                Consider(position, kana, close - _start, kana, 0.3, null);
                Consider(position, kana, position + 1, kana, 0, null);
            }
            else if (char.IsLetterOrDigit(_text[index]))
            {
                ExploreWord(position, kana, index);
            }
            else
            {
                Consider(position, kana, position + 1, kana, 0, null);
            }
        }

        private void ExploreKana(int position, int kana, char character)
        {
            if (kana < _kana.Length)
            {
                Consider(position, kana, position + 1, kana + 1,
                    KanaCost(character, _kana[kana], kana > 0 ? _kana[kana - 1] : '\0'), null);
            }

            // A small っ at the end of a phrase or a prolonged sound mark is
            // often left out of the romanisation.
            Consider(position, kana, position + 1, kana,
                character is 'っ' or 'ー' or '〜' ? 0.5 : MismatchCost, null);
        }

        private void ExploreWord(int position, int kana, int index)
        {
            // Words in Latin letters are repeated as they are.
            var isNumber = char.IsDigit(_text[index]);
            var wordEnd = index + 1;
            while (wordEnd < _end && _runAt[wordEnd - _start] is null
                && (isNumber
                    ? char.IsDigit(_text[wordEnd])
                    : (char.IsLetter(_text[wordEnd]) && !JapaneseFuriganaService.IsKana(_text[wordEnd])
                        && !JapaneseFuriganaService.IsIdeograph(_text[wordEnd])) || _text[wordEnd] == '\''))
            {
                wordEnd++;
            }

            var word = RomajiConverter.ToHiragana(_text[index..wordEnd]).Kana;
            if (string.CompareOrdinal(_kana, kana, word, 0, word.Length) == 0)
            {
                Consider(position, kana, wordEnd - _start, kana + word.Length, 0, null);
            }

            // Numbers and abbreviations can also be spelt out.
            for (var length = 0; length <= Math.Min(8, _kana.Length - kana); length++)
            {
                Consider(position, kana, wordEnd - _start, kana + length,
                    (isNumber ? 1 : 2) + length * 0.1, null);
            }

            // 1人 (ひとり): the reading belongs to the number and the kanji.
            if (isNumber && wordEnd < _end && _runAt[wordEnd - _start] is { } counted)
            {
                for (var length = 1; length <= Math.Min(8, _kana.Length - kana); length++)
                {
                    Consider(position, kana, counted.End - _start, kana + length, 1.4,
                        new KanjiRun(index, counted.End - index, _kana.Substring(kana, length)));
                }
            }
        }

        private void ExploreKanji(int position, int kana, KanjiRun first)
        {
            var end = first.End;
            for (var joined = 1; joined <= MaximumJoinedRuns; joined++)
            {
                var start = first.Start;
                var count = end - start;
                for (var length = 1; length <= Math.Min(_kana.Length - kana, count * 4 + 4); length++)
                {
                    var sung = _kana.Substring(kana, length);
                    // Joining words is for readings that cannot be divided, such
                    // as 二人 (ふたり), so it has to be worth more than it costs.
                    var cost = KanjiCost(joined == 1 ? first.Reading : null, sung, count)
                        + (joined - 1) * 1.3;
                    for (var inside = kana + 1; inside < kana + length; inside++)
                    {
                        cost += _startsWord[inside] ? 0.8 : 0;
                    }

                    var reading = first.Reading is { } spelt && joined == 1 && SoundsLike(spelt, sung)
                        ? spelt
                        : sung;
                    Consider(position, kana, end - _start, kana + length, cost,
                        new KanjiRun(start, count, reading));
                }

                if (end >= _end || _runAt[end - _start] is not { } next)
                {
                    break;
                }

                end = next.End;
            }
        }

        private static double KanjiCost(string? dictionary, string sung, int count)
        {
            if (dictionary is not null && SoundsLike(dictionary, sung))
            {
                return 0;
            }

            var cost = 0.6 + Math.Max(0, sung.Length - count * 3) * 0.5;
            if (dictionary is not null)
            {
                cost += 0.6 * Distance(dictionary, sung) / Math.Max(dictionary.Length, sung.Length);
            }

            // No kanji reading starts with these.
            return sung[0] is 'っ' or 'ん' or 'ー' or 'ゃ' or 'ゅ' or 'ょ' ? cost + 2 : cost;
        }

        private void Consider(int position, int kana, int nextPosition, int nextKana, double cost, KanjiRun? run)
        {
            var total = cost + _cost[nextPosition, nextKana];
            if (total < _cost[position, kana])
            {
                _cost[position, kana] = total;
                _next[position, kana] = (nextPosition, nextKana, run);
            }
        }

        private int? ParenthesisedKana(int open)
        {
            for (var index = open + 1; index < _end; index++)
            {
                if (_text[index] is ')' or '）')
                {
                    return index > open + 1 ? index + 1 : null;
                }

                if (!JapaneseFuriganaService.IsKana(_text[index]))
                {
                    return null;
                }
            }

            return null;
        }
    }

    private static double KanaCost(char written, char sung, char before)
    {
        var (left, right) = (Sound(written), Sound(sung));
        if (left == right)
        {
            return 0;
        }

        // Particles, prolonged vowels and small vowels.
        if ((written == 'は' && sung == 'わ') || (written == 'へ' && sung == 'え')
            || (written is 'ー' or '〜' && before != '\0' && Vowel(before) == Vowel(sung) && IsVowel(sung)))
        {
            return 0;
        }

        return IsVowel(left) && IsVowel(right) && (Large(left) == Large(right)
            || (Large(left), Large(right)) is ('う', 'お') or ('お', 'う') or ('い', 'え') or ('え', 'い'))
                ? 0.3
                : MismatchCost;
    }

    internal static bool SoundsLike(string left, string right) =>
        left.Length == right.Length
        && (left.Zip(right).All(pair => Sound(pair.First) == Sound(pair.Second))
            || string.Equals(MergeSyllabicN(left), MergeSyllabicN(right), StringComparison.Ordinal));

    // しんや is romanised "shinya", the same as しにゃ.
    private static string MergeSyllabicN(string kana) => string.Concat(kana.Select(Sound))
        .Replace("んや", "にゃ", StringComparison.Ordinal)
        .Replace("んゆ", "にゅ", StringComparison.Ordinal)
        .Replace("んよ", "にょ", StringComparison.Ordinal);

    private static char Sound(char kana) => kana switch
    {
        'ぢ' => 'じ',
        'づ' => 'ず',
        'を' => 'お',
        _ => kana
    };

    private static char Large(char kana) => kana switch
    {
        'ぁ' => 'あ',
        'ぃ' => 'い',
        'ぅ' => 'う',
        'ぇ' => 'え',
        'ぉ' => 'お',
        _ => kana
    };

    private static bool IsVowel(char kana) => "あいうえおぁぃぅぇぉ".Contains(kana);

    private static char Vowel(char kana)
    {
        foreach (var row in (ReadOnlySpan<string>)
        [
            "あぁかがさざただなはばぱまやゃらわ",
            "いぃきぎしじちぢにひびぴみり",
            "うぅくぐすずつづぬふぶぷむゆゅるゔ",
            "えぇけげせぜてでねへべぺめれ",
            "おぉこごそぞとどのほぼぽもよょろを"
        ])
        {
            if (row.Contains(kana))
            {
                return row[0];
            }
        }

        return kana;
    }

    private static int Distance(string left, string right)
    {
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        foreach (var (character, row) in left.Select((character, row) => (character, row)))
        {
            var current = new int[right.Length + 1];
            current[0] = row + 1;
            for (var column = 1; column <= right.Length; column++)
            {
                current[column] = Math.Min(
                    Math.Min(current[column - 1], previous[column]) + 1,
                    previous[column - 1] + (Sound(character) == Sound(right[column - 1]) ? 0 : 1));
            }

            previous = current;
        }

        return previous[right.Length];
    }
}

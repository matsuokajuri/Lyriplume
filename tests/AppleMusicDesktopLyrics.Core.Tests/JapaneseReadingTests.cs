using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>
/// Furigana from Apple Music's pronunciation. The lines are made up; the
/// romanisation follows the conventions of real responses.
/// </summary>
public sealed class JapaneseReadingTests
{
    private readonly JapaneseFuriganaService _service = new();
    private readonly LrcParser _parser = new();

    [Theory]
    [InlineData("shoubai", "しょうばい")]
    [InlineData("nan'oku", "なんおく")]
    [InlineData("zecchou", "ぜっちょう")]
    [InlineData("matcha", "まっちゃ")]
    [InlineData("konna", "こんな")]
    [InlineData("tsudzuku", "つづく")]
    [InlineData("kimi o", "きみお")]
    [InlineData("paatii", "ぱあてぃい")]
    public void RomanisationTurnsBackIntoKana(string romaji, string kana) =>
        Assert.Equal(kana, RomajiConverter.ToHiragana(romaji).Kana);

    [Theory]
    // Sung differently from the dictionary.
    [InlineData("時間を止めて", "toki o tomete", "時間=とき 止=と")]
    [InlineData("二人の明日へ", "futari no asu e", "二人=ふたり 明日=あす")]
    [InlineData("身体は冷えた", "karada wa hieta", "身体=からだ 冷=ひ")]
    // Neighbouring kanji words are divided where the dictionary divides them.
    [InlineData("君泣く夜", "kimi naku yoru", "君=きみ 泣=な 夜=よる")]
    // ぢ and づ sound like じ and ず; the dictionary knows the spelling.
    [InlineData("道が続く", "michi ga tsuzuku", "道=みち 続=つづ")]
    [InlineData("深夜", "shinya", "深夜=しんや")]
    // Numbers, katakana with a prolonged vowel, a written-out reading, English.
    [InlineData("1人のメロディー", "hitori no merodii", "1人=ひとり")]
    [InlineData("明日(みらい)へ", "mirai e", "明日=みらい")]
    [InlineData("旋律が響く", "melody ga hibiku", "旋律=melody 響=ひび")]
    [InlineData("LOVE歌う", "LOVE utau", "歌=うた")]
    public void KanjiGetTheReadingThatIsSung(string text, string romaji, string expected) =>
        Assert.Equal(expected, Ruby(text, new LyricReading(0, text.Length, romaji)));

    [Fact]
    public void SeparatelyTimedKanjiGetTheirOwnReadings()
    {
        // 夜 "yo" 空 "zora", but 二人 stays one word although it is timed in two.
        Assert.Equal("夜=よ 空=ぞら", Ruby("夜空",
            new LyricReading(0, 1, "yo"), new LyricReading(1, 1, "zora")));
        Assert.Equal("二人=ふたり", Ruby("二人",
            new LyricReading(0, 1, "futa"), new LyricReading(1, 1, "ri")));
        // A syllable cut in two, and a doubled consonant given to the next part.
        Assert.Equal("一緒=いっしょ", Ruby("一緒に",
            new LyricReading(0, 1, "issh"), new LyricReading(1, 1, "o"), new LyricReading(2, 1, "ni")));
        Assert.Equal("百=ひゃっ 回=かい", Ruby("百回",
            new LyricReading(0, 1, "hya"), new LyricReading(1, 1, "kkai")));
    }

    [Theory]
    [InlineData("shiroi yuki ga furu")] // another line's
    [InlineData("静かな海を見ていた")] // not transcribed
    public void PronunciationThatDoesNotFitIsIgnored(string romaji)
    {
        const string text = "静かな海を見ていた";
        Assert.Equal(_service.CreateSegments(text),
            _service.CreateSegments(text, [new LyricReading(0, text.Length, romaji)]));
    }

    [Theory]
    [InlineData("一人で歩く", "一人=ひとり 歩=ある")]
    [InlineData("君が好き", "君=きみ 好=す")]
    [InlineData("星々", "星々=ほしぼし")]
    public void WithoutPronunciationCommonMisreadingsAreCorrected(string text, string expected) =>
        Assert.Equal(expected, Ruby(text));

    [Fact]
    public void ParserAttachesPronunciationToWordsAndLines()
    {
        var word = _parser.ParseSynced(Ttml("Word",
            """<p begin="1.0" end="3.0" itunes:key="L1"><span begin="1.0" end="2.0">夜空</span><span begin="2.0" end="3.0">に</span></p>""",
            """<text for="L1"><span begin="1.0" end="2.0" xmlns="http://www.w3.org/ns/ttml">yozora</span> <span begin="2.0" end="3.0" xmlns="http://www.w3.org/ns/ttml">ni</span></text>""")).Single();
        Assert.Equal([new LyricReading(0, 2, "yozora"), new LyricReading(2, 1, "ni")], word.Readings);

        var line = _parser.ParseSynced(Ttml("Line",
            """<p begin="1.0" end="3.0" itunes:key="L1">夜空に</p>""",
            """<text for="L1">yozora ni</text>""")).Single();
        Assert.Equal([new LyricReading(0, 3, "yozora ni")], line.Readings);

        // Pinyin and the like say nothing about furigana.
        var chinese = _parser.ParseSynced(Ttml("Line",
            """<p begin="1.0" end="3.0" itunes:key="L1">星空</p>""",
            """<text for="L1">xing kong</text>""").Replace("ja-Latn", "zh-Latn-pinyin")).Single();
        Assert.Null(chinese.Readings);
    }

    [Fact]
    public void LineTimedLyricsWithPronunciationArePreferred()
    {
        var plain = Ttml("Line", """<p begin="1.0" end="3.0" itunes:key="L1">夜空に</p>""", "");
        var spoken = Ttml("Line",
            """<p begin="1.0" end="3.0" itunes:key="L1">夜空に</p>""", """<text for="L1">yozora ni</text>""");
        plain = plain.Replace("""<transliteration xml:lang="ja-Latn"></transliteration>""", "");

        Assert.Same(spoken, AppleMusicCatalogLyricsProvider.ChooseTtml(plain, spoken));
        Assert.Same(plain, AppleMusicCatalogLyricsProvider.ChooseTtml(plain, plain.Replace("夜", "朝")));
    }

    [Fact]
    public async Task CachedLyricsWithoutPronunciationAreCompletedOnce()
    {
        const string body = """<p begin="1.0" end="3.0" itunes:key="L1"><span begin="1.0" end="2.0">夜空</span><span begin="2.0" end="3.0">に</span></p>""";
        var track = TestData.Track("夜空に", "Test Artist");
        var cached = TestData.Candidate(AppleMusicCatalogLyricsProvider.ProviderName, "42", track,
            Ttml("Word", body, "").Replace("""<transliteration xml:lang="ja-Latn"></transliteration>""", ""));
        var complete = cached with
        {
            SyncedLyrics = Ttml("Word", body, """<text for="L1">yozora ni</text>""")
        };
        var apple = new FakeProvider(AppleMusicCatalogLyricsProvider.ProviderName)
        {
            GetById = _ => Task.FromResult<LyricsCandidate?>(complete)
        };
        using var fixture = new CoordinatorFixture(apple);
        await fixture.Store.SaveAutomaticMatchAsync(
            new TrackMatcher().CreateFingerprint(track), [cached], cached, fixture.Providers.ProviderSignature);
        // Checked for word timing by an earlier version, not for pronunciation.
        await fixture.Store.MarkAppleWordTimingCheckedAsync(["42"]);

        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.NotNull(fixture.Coordinator.CurrentSelection!.Lines[0].Readings);

        await fixture.Coordinator.LoadTrackAsync(track);
        Assert.Equal(1, apple.GetByIdCount);
        Assert.NotNull(fixture.Coordinator.CurrentSelection!.Lines[0].Readings);
    }

    private string Ruby(string text, params LyricReading[] readings)
    {
        var segments = _service.CreateSegments(text, readings);
        Assert.Equal(text, string.Concat(segments.Select(segment => segment.Text)));
        return string.Join(' ', segments
            .Where(segment => segment.HasReading)
            .Select(segment => $"{segment.Text}={segment.Reading}"));
    }

    private static string Ttml(string timing, string lines, string pronunciation) =>
        $"""<tt xmlns="http://www.w3.org/ns/ttml" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" itunes:timing="{timing}" xml:lang="ja"><head><metadata><iTunesMetadata xmlns="http://music.apple.com/lyric-ttml-internal"><transliterations><transliteration xml:lang="ja-Latn">{pronunciation}</transliteration></transliterations></iTunesMetadata></metadata></head><body><div>{lines}</div></body></tt>""";
}

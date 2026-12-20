using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;

namespace Lyriplume.Core.Tests;

/// <summary>The AMLL TTML DB: its list of songs, searched on this computer, and the
/// form of its lyrics.</summary>
public sealed class AmllLyricsTests : IDisposable
{
    private const string Lyrics =
        """
        <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" xmlns:amll="http://www.example.com/ns/amll"><head><metadata xmlns=""><ttm:agent type="person" xml:id="v1"/><ttm:agent type="other" xml:id="v2"/><amll:meta key="musicName" value="Test Song"/><amll:meta key="musicName" value="测试歌曲"/><amll:meta key="artists" value="测试歌手"/><amll:meta key="artists" value="Second Singer"/><amll:meta key="album" value="Single"/><amll:meta key="album" value="测试专辑"/></metadata></head><body dur="01:40.000"><div xmlns="" begin="00:10.000" end="01:40.000"><p begin="00:10.000" end="00:12.000" ttm:agent="v1" itunes:key="L1"><span begin="00:10.000" end="00:11.000">一</span><span begin="00:11.000" end="00:12.000">二</span><span ttm:role="x-translation" xml:lang="zh-CN">翻译</span><span ttm:role="x-roman">yi er</span></p><p begin="01:30.000" end="01:40.000" ttm:agent="v2" itunes:key="L2"><span begin="01:30.000" end="01:32.000">three </span><span begin="01:32.000" end="01:35.000">four</span><span ttm:role="x-bg" begin="01:35.000" end="01:40.000"><span begin="01:35.000" end="01:40.000">(five)</span><span ttm:role="x-translation" xml:lang="zh-CN">五</span></span></p></div></body></tt>
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("lyriplume-amll-").FullName;
    private readonly FakeRepository _repository = new();
    private readonly FakeClock _clock = new();

    private string ListPath => Path.Combine(_folder, "amll-songs.jsonl");

    private AmllLyricsProvider CreateProvider() =>
        new(new HttpClient(_repository, disposeHandler: false), ListPath, _clock);

    [Fact]
    public async Task ASongIsFoundInTheList()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["Test Song", "测试歌曲"], ["测试歌手", "Second Singer"], ["测试专辑"]);
        _repository.Add("100-1-bbbbbbbb.ttml", ["Another Song"], ["测试歌手"], []);
        using var provider = CreateProvider();

        var found = Assert.Single(await provider.SearchAsync(TestData.Track()));
        Assert.Equal(("amll", "100-1-aaaaaaaa.ttml"), (found.Provider, found.ProviderId));
        // Under the name it is played with, though it has several.
        Assert.Equal(("测试歌曲", "测试专辑"), (found.TrackName, found.AlbumName));
        Assert.Equal("AMLL TTML DB", found.ProviderDisplayName);
        Assert.True(found.IsSynced);
        Assert.True(found.IsWordTimed);
        Assert.Equal(string.Empty, found.DurationText);

        // Only the list and these lyrics: the song itself is told to nobody.
        Assert.Equal(
            ["/metadata/raw-lyrics-index.jsonl", "/raw-lyrics/100-1-aaaaaaaa.ttml"],
            _repository.Requests);

        var again = await provider.GetByIdAsync(found.ProviderId);
        Assert.Equal(found.SyncedLyrics, again!.SyncedLyrics);
        Assert.Null(await provider.GetByIdAsync("100-1-gone.ttml"));
        _repository.Requests.Clear();
        Assert.Null(await provider.GetByIdAsync("../README.md"));
        Assert.Empty(_repository.Requests);
    }

    [Fact]
    public async Task TranslationAndRomanisationAreNotPartOfTheLine()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], []);
        using var provider = CreateProvider();
        var lines = new LrcParser().Parse(Assert.Single(await provider.SearchAsync(TestData.Track())));

        Assert.Equal(["一二", "three four(five)"], lines.Select(line => line.Text));
        Assert.Equal(["v1", "v2"], lines.Select(line => line.Singer));
        Assert.Equal(
            [(10, 11, 0, 1, false), (11, 12, 1, 1, false)],
            lines[0].Words!.Select(Describe));
        Assert.Equal(
            [(90, 92, 0, 5, false), (92, 95, 6, 4, false), (95, 100, 10, 6, true)],
            lines[1].Words!.Select(Describe));

        static (double, double, int, int, bool) Describe(LyricWord word) =>
            (word.Start.TotalSeconds, word.End.TotalSeconds, word.TextStart, word.TextLength, word.IsBackground);
    }

    [Theory]
    [InlineData("晴天", "晴天", true)]
    [InlineData("後來", "后来", true)]
    [InlineData("Ｓｏｎｇ！", "song", true)]
    [InlineData("Song (feat. Someone)", "Song", true)]
    [InlineData("Song feat. Someone", "Song", true)]
    [InlineData("歌 feat.誰か", "歌", true)]
    [InlineData("Ftx", "F", false)]
    [InlineData("歌 (電影《片》主題曲)", "歌", true)]
    [InlineData("Song (2011 Remaster)", "Song", true)]
    [InlineData("Song - Remastered 2011", "Song", true)]
    [InlineData("Song (Live)", "Song - Live", true)]
    [InlineData("Song (Taylor's Version)", "Song [Taylor's Version]", true)]
    [InlineData("(Song)", "Song", true)]
    [InlineData("Love", "Love Story", false)]
    [InlineData("Song (Live)", "Song", false)]
    [InlineData("Song (Japanese Ver.)", "Song", false)]
    [InlineData("歌 (日文版)", "歌", false)]
    [InlineData("Song - Remix", "Song", false)]
    [InlineData("Song - Part Two", "Song", false)]
    [InlineData("", "", false)]
    public void TitlesAreComparedByNameAndVersion(string left, string right, bool same)
    {
        Assert.Equal(same, SongNames.IsSameTitle(left, right));
        Assert.Equal(same, SongNames.IsSameTitle(right, left));
    }

    [Theory]
    [InlineData("周杰倫", "周杰伦", true)]
    [InlineData("王菲", "王菲 Faye Wong", true)]
    [InlineData("A & B", "B", true)]
    [InlineData("Alpha feat. Beta", "Beta", true)]
    [InlineData("IU", "SHIUN", false)]
    [InlineData("歌手甲", "歌手乙", false)]
    [InlineData("", "歌手", false)]
    public void ArtistsAreSharedOrNot(string left, string right, bool same) =>
        Assert.Equal(same, SongNames.IsSameArtist(left, right));

    [Fact]
    public async Task OtherVersionsAndOtherArtistsAreNotTaken()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["测试歌曲 (Live)"], ["测试歌手"], []);
        _repository.Add("100-1-bbbbbbbb.ttml", ["测试歌曲"], ["另一位"], []);
        using var provider = CreateProvider();
        Assert.Empty(await provider.SearchAsync(TestData.Track()));

        // The same names, but still sung after this song has ended.
        _repository.Add("100-1-cccccccc.ttml", ["测试歌曲"], ["测试歌手"], []);
        _clock.Now += TimeSpan.FromDays(2);
        using var later = CreateProvider();
        await later.SearchAsync(TestData.Track());
        await WaitUntilAsync(() => File.GetLastWriteTimeUtc(ListPath) == _clock.Now.UtcDateTime);
        using var updated = CreateProvider();
        Assert.Single(await updated.SearchAsync(TestData.Track()));
        Assert.Empty(await updated.SearchAsync(TestData.Track() with { Duration = TimeSpan.FromSeconds(90) }));
        // Not known yet.
        Assert.Single(await updated.SearchAsync(TestData.Track() with { Duration = TimeSpan.Zero }));
    }

    [Fact]
    public async Task TheLatestCorrectionIsTakenAndTheAlbumComesFirst()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], ["测试专辑"]);
        _repository.Add("300-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], ["测试专辑"]);
        _repository.Add("200-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], ["测试专辑"]);
        _repository.Add("400-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], ["精选"]);
        using var provider = CreateProvider();
        Assert.Equal(
            ["300-1-aaaaaaaa.ttml", "400-1-aaaaaaaa.ttml"],
            (await provider.SearchAsync(TestData.Track())).Select(candidate => candidate.ProviderId));
    }

    [Fact]
    public async Task ACustomSearchNeedsOnlyTheFieldsFilledIn()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["长长的歌名 (Live)"], ["测试歌手"], ["测试专辑"]);
        using var provider = CreateProvider();
        Task<IReadOnlyList<LyricsCandidate>> Search(string title, string artist, string album) =>
            provider.SearchAsync(new TrackMetadata(title, artist, album, TimeSpan.Zero, "") { IsCustomQuery = true });

        Assert.Single(await Search("歌名", "", ""));
        Assert.Single(await Search("", "测试歌手", ""));
        Assert.Single(await Search("", "", "测试专辑"));
        Assert.Empty(await Search("歌名", "另一位", ""));
        Assert.Empty(await Search("", "", ""));
    }

    [Fact]
    public async Task TheListIsKeptAndUpdatedOnceADay()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], []);
        using (var provider = CreateProvider())
        {
            await provider.SearchAsync(TestData.Track());
            await provider.SearchAsync(TestData.Track());
        }

        Assert.Equal(1, _repository.ListRequests);

        // Started again on the same day, even without a connection.
        _clock.Now += TimeSpan.FromHours(20);
        using (var provider = CreateProvider())
        {
            Assert.Single(await provider.SearchAsync(TestData.Track()));
        }

        Assert.Equal(1, _repository.ListRequests);

        // The next day it is asked for again, and has not changed.
        _clock.Now += TimeSpan.FromHours(20);
        using (var provider = CreateProvider())
        {
            Assert.Single(await provider.SearchAsync(TestData.Track()));
            await _repository.ListRequestedAsync(2);
            await WaitUntilAsync(() => File.GetLastWriteTimeUtc(ListPath) == _clock.Now.UtcDateTime);
            Assert.Equal(HttpStatusCode.NotModified, _repository.LastListStatus);
            await provider.SearchAsync(TestData.Track());
        }

        Assert.Equal(2, _repository.ListRequests);
    }

    [Fact]
    public async Task WithoutAConnectionTheSavedListIsUsed()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], []);
        _repository.ListFails = true;
        using (var provider = CreateProvider())
        {
            // Reported as failed, not as "no lyrics", and not tried with every song.
            await Assert.ThrowsAsync<HttpRequestException>(() => provider.SearchAsync(TestData.Track()));
            await Assert.ThrowsAsync<HttpRequestException>(() => provider.SearchAsync(TestData.Track()));
            Assert.Equal(1, _repository.ListRequests);

            _repository.ListFails = false;
            _clock.Now += TimeSpan.FromMinutes(11);
            Assert.Single(await provider.SearchAsync(TestData.Track()));
        }

        _repository.ListFails = true;
        _clock.Now += TimeSpan.FromDays(30);
        using (var provider = CreateProvider())
        {
            Assert.Single(await provider.SearchAsync(TestData.Track()));
            await _repository.ListRequestedAsync(3);
            Assert.Single(await provider.SearchAsync(TestData.Track()));
        }
    }

    [Fact]
    public async Task ADamagedListIsDownloadedAgain()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], []);
        _repository.ExtraLines = "{\"broken\n{\"metadata\": 5, \"rawLyricFile\": \"1.ttml\"}\n[]\n";
        await File.WriteAllTextAsync(ListPath, "#\"tag\"\nnonsense");
        using var provider = CreateProvider();
        Assert.Single(await provider.SearchAsync(TestData.Track()));
        Assert.Equal(1, _repository.ListRequests);
    }

    [Fact]
    public void WordTimedLyricsOfTheSongComeAfterApplesAndBeforeOthers()
    {
        var matcher = new TrackMatcher();
        var track = TestData.Track("後來", "歌手");
        var lrclib = TestData.Candidate("lrclib", "1", track);
        var apple = TestData.Candidate("applemusic", "2", track);
        var amll = new LyricsCandidate("amll", "3.ttml", "后来", "歌手, Singer", "", 0, false, null, Lyrics.Replace(
            "<tt ", "<tt itunes:timing=\"Word\" "));

        LyricsCandidate Best(TrackMetadata played, params LyricsCandidate[] candidates) =>
            matcher.ChooseAutomatically(matcher.Rank(played, candidates))!;
        Assert.Equal("applemusic", Best(track, lrclib, amll, apple).Provider);
        Assert.Equal("amll", Best(track, lrclib, amll).Provider);
        // Not for another version, another song, or without the times of the words.
        Assert.Equal("lrclib", Best(track with { Title = "後來 (Live)" }, lrclib, amll).Provider);
        Assert.Equal("lrclib", Best(track, lrclib, amll with { TrackName = "后来的事" }).Provider);
        Assert.Equal("lrclib", Best(track, lrclib, amll with { SyncedLyrics = Lyrics }).Provider);
    }

    [Fact]
    public void WhereAppleOnlyTimesLinesWordTimedLyricsWithTheSameLinesComeFirst()
    {
        var matcher = new TrackMatcher();
        var track = TestData.Track();
        LyricsCandidate Best(params LyricsCandidate[] candidates) =>
            matcher.ChooseAutomatically(matcher.Rank(track, candidates))!;

        var apple = Timed("applemusic", track, false, 10, 14, 19, 23, 30, 36);
        var lrclib = TestData.Candidate("lrclib", "1", track);
        Assert.Equal("amll", Best(lrclib, apple, Timed("amll", track, true, 10.1, 14.1, 19.2, 23, 30.1, 36.1)).Provider);
        // Some lines divided, one timed differently.
        Assert.Equal("amll", Best(apple, Timed("amll", track, true, 10, 12, 14, 19, 21, 24, 30, 36)).Provider);
        // Another recording: elsewhere, or everything later.
        Assert.Equal("applemusic", Best(apple, Timed("amll", track, true, 11, 16, 20, 25, 32, 39)).Provider);
        Assert.Equal("applemusic", Best(apple, Timed("amll", track, true, 10.6, 14.6, 19.6, 23.6, 30.6, 36.6)).Provider);
        // Too little to tell.
        Assert.Equal("applemusic", Best(Timed("applemusic", track, false, 10, 14), Timed("amll", track, true, 10, 14)).Provider);
        // Nothing to gain: Apple has the words, or the others do not.
        Assert.Equal("applemusic", Best(
            Timed("applemusic", track, true, 10, 14, 19, 23), Timed("amll", track, true, 10, 14, 19, 23)).Provider);
        Assert.Equal("applemusic", Best(apple, Timed("amll", track, false, 10, 14, 19, 23, 30, 36)).Provider);
        // Another version by its title, whatever the times.
        Assert.Equal("applemusic", Best(
            apple, Timed("amll", track, true, 10, 14, 19, 23, 30, 36) with { TrackName = track.Title + " (Live)" }).Provider);
    }

    [Fact]
    public async Task ApplesPronunciationGoesWithThem()
    {
        const string body =
            """
            <body><div><p begin="1.0" end="2.0" itunes:key="L1">時間だよ</p><p begin="3.0" end="4.0" itunes:key="L2">空、</p><p begin="5.0" end="6.0" itunes:key="L3">見た</p><p begin="7.0" end="8.0" itunes:key="L4">終わり</p></div></body></tt>
            """;
        const string root =
            """<tt xmlns="http://www.w3.org/ns/ttml" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" itunes:timing="TIMING">""";
        const string sung =
            """
            <head><metadata><iTunesMetadata xmlns="http://music.apple.com/lyric-ttml-internal"><transliterations><transliteration xml:lang="ja-Latn"><text for="L1">toki da yo</text><text for="L2">sora</text><text for="L3">mita</text></transliteration></transliterations></iTunesMetadata></metadata></head>
            """;
        var track = TestData.Track();
        var apple = TestData.Candidate("applemusic", "1", track, root.Replace("TIMING", "Line") + sung + body);
        var other = TestData.Candidate("amll", "1-1.ttml", track,
            root.Replace("TIMING", "Word") + """
            <head><metadata/></head><body><div><p begin="1.0" end="2.0" itunes:key="L1"><span begin="1.0" end="1.5">時間</span><span begin="1.5" end="2.0">だよ!</span></p><p begin="3.0" end="6.0" itunes:key="L2"><span begin="3.0" end="4.0">空 </span><span begin="5.0" end="6.0">見た</span></p><p begin="7.0" end="8.0" itunes:key="L3"><span begin="7.0" end="7.5">終</span><span begin="7.5" end="8.0">わり</span></p></div></body></tt>
            """);
        using var fixture = new CoordinatorFixture(
            new FakeProvider("applemusic") { Search = (_, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>([apple]) },
            new FakeProvider("amll") { Search = (_, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>([other]) });
        await fixture.Coordinator.LoadTrackAsync(track);

        var words = fixture.Coordinator.CurrentSelection!.Candidates.Single(candidate => candidate.Provider == "amll");
        var lines = new LrcParser().Parse(words);
        Assert.Equal(["時間だよ!", "空 見た", "終わり"], lines.Select(line => line.Text));
        Assert.Equal(["toki da yo", "sora mita", null], lines.Select(line => line.Readings?.Single().Romaji));
        Assert.All(lines, line => Assert.Equal(2, line.Words!.Count));
        Assert.Equal("とき", new JapaneseFuriganaService()
            .CreateSegments(lines[0].Text, lines[0].Readings).First(segment => segment.HasReading).Reading);

        // Kept with the song, and not added twice.
        await fixture.Coordinator.LoadTrackAsync(track);
        await fixture.Coordinator.RefreshFromProvidersAsync();
        Assert.Equal(words.SyncedLyrics, fixture.Coordinator.CurrentSelection.Candidates
            .Single(candidate => candidate.Provider == "amll").SyncedLyrics);
        Assert.Equal(words.SyncedLyrics, LyricsComparison.CopyPronunciation(apple.SyncedLyrics!, words.SyncedLyrics!));
        // Nothing to give, or not readable.
        Assert.Equal("<tt", LyricsComparison.CopyPronunciation(apple.SyncedLyrics!, "<tt"));
        Assert.Equal(other.SyncedLyrics, LyricsComparison.CopyPronunciation(other.SyncedLyrics!, other.SyncedLyrics!));
    }

    [Fact]
    public async Task ItsOwnRomanisationIsNotUsedForFurigana()
    {
        _repository.Add("100-1-aaaaaaaa.ttml", ["测试歌曲"], ["测试歌手"], []);
        _repository.ExtraHead = "<transliteration xml:lang=\"ja-Latn\"><text for=\"L1\">wrong</text></transliteration>";
        using var provider = CreateProvider();
        var found = Assert.Single(await provider.SearchAsync(TestData.Track()));
        Assert.False(AppleMusicCatalogLyricsProvider.HasPronunciation(found.SyncedLyrics));
        Assert.All(new LrcParser().Parse(found), line => Assert.Null(line.Readings));
    }

    /// <summary>Lyrics with a line of two words at each of the given seconds.</summary>
    private static LyricsCandidate Timed(string provider, TrackMetadata track, bool words, params double[] starts)
    {
        var lines = starts.Select(start => words
            ? FormattableString.Invariant(
                $"<p begin=\"{start}\" end=\"{start + 2}\"><span begin=\"{start}\" end=\"{start + 1}\">一</span><span begin=\"{start + 1}\" end=\"{start + 2}\">二</span></p>")
            : FormattableString.Invariant($"<p begin=\"{start}\" end=\"{start + 2}\">一二</p>"));
        return TestData.Candidate(provider, provider, track,
            "<tt xmlns:itunes=\"http://music.apple.com/lyric-ttml-internal\" itunes:timing=\""
            + (words ? "Word" : "Line") + $"\"><body>{string.Concat(lines)}</body></tt>");
    }

    public void Dispose()
    {
        _repository.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeRepository : HttpMessageHandler
    {
        private readonly List<string> _entries = [];
        private int _listRequests;

        public List<string> Requests { get; } = [];
        public int ListRequests => Volatile.Read(ref _listRequests);
        public HttpStatusCode LastListStatus { get; private set; }
        public bool ListFails { get; set; }
        public string ExtraLines { get; set; } = string.Empty;
        public string ExtraHead { get; set; } = string.Empty;

        public void Add(string file, string[] titles, string[] artists, string[] albums) =>
            _entries.Add(JsonSerializer.Serialize(new
            {
                metadata = new object[]
                {
                    new object[] { "musicName", titles },
                    new object[] { "artists", artists },
                    new object[] { "album", albums }
                },
                rawLyricFile = file
            }));

        public Task ListRequestedAsync(int times) => WaitUntilAsync(() => ListRequests >= times);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            const string root = "/amll-dev/amll-ttml-db/main";
            Assert.Equal("raw.githubusercontent.com", request.RequestUri!.Host);
            Assert.StartsWith(root, request.RequestUri.AbsolutePath);
            var path = request.RequestUri.AbsolutePath[root.Length..];
            lock (Requests)
            {
                Requests.Add(path);
            }

            return Task.FromResult(path.EndsWith(".jsonl", StringComparison.Ordinal)
                ? AnswerList(request)
                : _entries.Any(entry => entry.Contains(path.Split('/')[^1], StringComparison.Ordinal))
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Lyrics.Replace("</metadata>", ExtraHead + "</metadata>")) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private HttpResponseMessage AnswerList(HttpRequestMessage request)
        {
            Interlocked.Increment(ref _listRequests);
            if (ListFails)
            {
                throw new HttpRequestException("No connection.");
            }

            var tag = new EntityTagHeaderValue($"\"{_entries.Count}\"");
            LastListStatus = request.Headers.IfNoneMatch.Contains(tag)
                ? HttpStatusCode.NotModified
                : HttpStatusCode.OK;
            var response = new HttpResponseMessage(LastListStatus)
            {
                Content = new StringContent(LastListStatus == HttpStatusCode.OK
                    ? ExtraLines + string.Join('\n', _entries)
                    : string.Empty)
            };
            response.Headers.ETag = tag;
            return response;
        }
    }
}

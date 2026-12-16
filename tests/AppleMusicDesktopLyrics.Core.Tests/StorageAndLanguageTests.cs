using System.Security.Cryptography;
using System.Text;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

public sealed class TtmlClockTests
{
    [Fact]
    public void AppleTtmlClockFormatsAreParsed()
    {
        const string clockTtml = """
            <tt xmlns="http://www.w3.org/ns/ttml">
              <body><div>
                <p begin="59.500" end="1:00.000">before minute</p>
                <p begin="1:00.250" end="1:02.000">one minute</p>
                <p begin="01:02.750" end="01:03.000">compact clock</p>
                <p begin="00:01:03.125" end="00:01:04.000">full clock</p>
              </div></body>
            </tt>
            """;

        var lines = new LrcParser().ParseSynced(clockTtml);

        Assert.Equal(
            [59.5, 60.25, 62.75, 63.125],
            lines.Select(line => line.Start.TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(60), lines[0].End);
    }
}

public sealed class PreferenceStoreTests
{
    private static readonly TrackMetadata Track = new(
        "僕らなら",
        "ラブリーサマーちゃん",
        "LSC",
        TimeSpan.FromSeconds(375.866),
        "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App");

    private static readonly LyricsCandidate Candidate = new(
        "netease",
        "stable-cache-test",
        Track.Title,
        Track.Artist,
        Track.Album,
        Track.Duration.TotalSeconds,
        false,
        "第一句\n第二句",
        "[00:01.00]第一句\n[00:04.00]第二句");

    [Fact]
    public void FingerprintDoesNotDependOnReportedDuration()
    {
        var matcher = new TrackMatcher();
        var fingerprint = matcher.CreateFingerprint(Track);

        Assert.Equal(fingerprint, matcher.CreateFingerprint(Track with { Duration = TimeSpan.Zero }));
        Assert.Equal(fingerprint, matcher.CreateFingerprint(Track with { Duration = TimeSpan.FromSeconds(240) }));
    }

    [Fact]
    public async Task LegacyChoiceMatchAndOffsetAreMigratedToTheStableFingerprint()
    {
        var matcher = new TrackMatcher();
        // Pre-v2 format: a 2-second duration bucket, here recorded while Apple
        // Music still reported the previous track's 240-second duration.
        var legacyFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{matcher.NormalizeTitle(Track.Title)}\0{matcher.NormalizeArtist(Track.Artist)}\0\0240")));
        using var fixture = new CoordinatorFixture();
        await fixture.Store.SaveAutomaticMatchAsync(
            legacyFingerprint, [Candidate], Candidate, fixture.Providers.ProviderSignature);
        await fixture.Store.SaveChoiceAsync(legacyFingerprint, Candidate);
        await fixture.Store.SavePlaybackOffsetAsync(legacyFingerprint, TimeSpan.FromMilliseconds(500));

        Assert.Contains(legacyFingerprint,
            await fixture.Store.FindLegacyFingerprintsAsync(matcher.CreateLegacyFingerprints(Track)));
        // Another version must not inherit this track's data.
        Assert.Empty(await fixture.Store.FindLegacyFingerprintsAsync(
            matcher.CreateLegacyFingerprints(Track with { Title = Track.Title + " (Live)" })));

        var stableFingerprint = matcher.CreateFingerprint(Track);
        Assert.True(await fixture.Coordinator.TryMigrateLegacyPreferencesAsync(
            Track, stableFingerprint, CancellationToken.None));

        Assert.Equal(Candidate.ProviderId, (await fixture.Store.GetAutomaticChoiceAsync(stableFingerprint))?.ProviderId);
        Assert.Equal(Candidate.ProviderId, (await fixture.Store.GetChoiceAsync(stableFingerprint))?.ProviderId);
        Assert.Equal(TimeSpan.FromMilliseconds(500), await fixture.Store.GetPlaybackOffsetAsync(stableFingerprint));
    }

    [Fact]
    public async Task ChoicesAndRankingsRoundTrip()
    {
        var matcher = new TrackMatcher();
        var fingerprint = matcher.CreateFingerprint(Track);
        var second = Candidate with { Provider = "qqmusic", ProviderId = "2" };
        using var fixture = new CoordinatorFixture();

        await fixture.Store.SaveAutomaticMatchAsync(fingerprint, [Candidate, second], Candidate);
        await fixture.Store.SaveChoiceAsync(fingerprint, second);

        Assert.Equal(Candidate.ProviderId, (await fixture.Store.GetAutomaticChoiceAsync(fingerprint))?.ProviderId);
        Assert.Equal(
            [Candidate.ProviderId, second.ProviderId],
            (await fixture.Store.GetAutomaticCandidatesAsync(fingerprint)).Select(candidate => candidate.ProviderId));
        Assert.Equal(second.ProviderId, (await fixture.Store.GetChoiceAsync(fingerprint))?.ProviderId);
        Assert.Equal(
            second.SyncedLyrics,
            (await fixture.Store.GetCachedCandidateAsync(second.Provider, second.ProviderId))?.SyncedLyrics);
    }
}

public sealed class JapaneseLyricsTests
{
    [Fact]
    public void FuriganaCoversKanjiOnlyWithHiraganaReadings()
    {
        var service = new JapaneseFuriganaService();
        const string sample = "割り切る人は黙った";
        var segments = service.CreateSegments(sample);

        Assert.Equal(sample, string.Concat(segments.Select(segment => segment.Text)));
        Assert.Contains(segments, segment => segment is { Text: "割", Reading: "わ" });
        Assert.Contains(segments, segment => segment is { Text: "切", Reading: "き" });
        Assert.Contains(segments, segment => segment is { Text: "黙", Reading: "だま" });
        Assert.DoesNotContain(segments, segment =>
            segment.Text.Contains("割り切る", StringComparison.Ordinal) && segment.HasReading);
        Assert.DoesNotContain(segments, segment =>
            segment.Text.Contains("黙っ", StringComparison.Ordinal) && segment.HasReading);
        Assert.DoesNotContain(
            segments.Where(segment => segment.Reading is not null)
                .SelectMany(segment => segment.Reading!.EnumerateRunes()),
            rune => rune.Value is >= 0x30a1 and <= 0x30f6);
        Assert.Contains(service.CreateSegments("お祝い"), segment => segment is { Text: "祝", Reading: "いわ" });
        Assert.DoesNotContain(service.CreateSegments("きみのなは"), segment => segment.HasReading);
    }

    [Fact]
    public void JapaneseTextMislabeledAsEnglishIsDetectedAsJapanese()
    {
        var languages = new LyricsLanguageService();
        var mislabeled = languages.Analyze(
        [
            new LyricLine(TimeSpan.Zero, "静かな朝の駅前で 新しい傘を買う", LanguageTag: "en"),
            new LyricLine(TimeSpan.FromSeconds(4), "図書館へ歩いて 午後の予定は未定", LanguageTag: "en")
        ]);
        var english = languages.Analyze(
        [
            new LyricLine(TimeSpan.Zero, "I will always be with you", LanguageTag: "en")
        ]);

        Assert.Equal(LyricsLanguage.Japanese, mislabeled.OverallLanguage);
        Assert.All(mislabeled.LineLanguages, language => Assert.Equal(LyricsLanguage.Japanese, language));
        Assert.Equal(LyricsLanguage.English, english.OverallLanguage);
    }
}

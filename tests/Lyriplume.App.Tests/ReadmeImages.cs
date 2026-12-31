using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lyriplume.App.Controls;
using Lyriplume.Core.Models;
using Lyriplume.Core.Tests;

namespace Lyriplume.App.Tests;

/// <summary>
/// Draws the windows for the pictures of the README, with made-up songs. Does
/// nothing unless LYRIPLUME_IMAGES names a folder; scripts/Build-ReadmeImages.py sets it and
/// turns the result into docs/images.
/// </summary>
public sealed class ReadmeImages
{
    private static readonly string? Folder = Environment.GetEnvironmentVariable("LYRIPLUME_IMAGES");

    private static readonly LyricsAppearanceSettings Appearance = new()
    {
        FuriganaEnabled = true,
        UiLanguage = "zh-Hans"
    };

    [Fact]
    public Task WordByWord() => DrawAsync("zh-Hans", async () =>
    {
        // Two voices at the end; their words are timed like Apple's.
        var lyrics = Ttml(
            Line(1.0, "v1", "kyou no uta ga", ("今日", .7), ("の", .3), ("歌", .6), ("が", .5)),
            Line(3.6, "v1", "gamen ni fuwari ukabu",
                ("画面", .7), ("に", .3), ("ふわり", .8), ("浮かぶ", .9)),
            Line(6.8, "v1", null, ("Every ", .4), ("word ", .5), ("lights ", .5), ("up ", .4), ("in ", .3), ("time", .9)),
            Line(10.4, "v1", "tsukue no ue de kasanaru koe",
                ("机", .6), ("の", .3), ("上", .5), ("で", .4), ("重なる", .9), ("声", 1.5)),
            Line(12.8, "v2", null, ("I ", .3), ("sing ", .5), ("along ", .7), ("with ", .4), ("you", 1.1)));
        using var overlay = new Overlay(appearance: Appearance);
        overlay.Window.Show();
        await overlay.PlayAsync(Song, lyrics);
        await Ui.UntilAsync(() => overlay.Viewport.LineCount > 4, "the lyrics are shown");
        overlay.Seek(.4, isPlaying: true);
        var watch = Stopwatch.StartNew();
        for (var frame = 0; watch.Elapsed.TotalSeconds < 15.4; frame++)
        {
            var at = watch.ElapsedMilliseconds;
            SaveOverlay(overlay, $"word-{at:00000}", 760);
            await Task.Delay((int)Math.Max(1, at + 50 - watch.ElapsedMilliseconds));
        }
    });

    [Fact]
    public Task Overlays() => DrawAsync("en", async () =>
    {
        using var overlay = new Overlay(appearance: Appearance);
        overlay.Window.Show();
        await overlay.PlayAsync(Song, Ttml(
            Line(1, "v1", "kyou no uta ga", ("今日", .7), ("の", .3), ("歌", .6), ("が", .5)),
            Line(4, "v1", "gamen ni fuwari ukabu", ("画面", .7), ("に", .3), ("ふわり", .8), ("浮かぶ", .9))));
        overlay.Seek(2.2);
        await Ui.UntilAsync(() => overlay.Viewport.LineCount > 2, "the lyrics are shown");
        overlay.Window.Find<Border>("Toolbar").Opacity = 1;
        overlay.Window.Find<Border>("HoverBackground").Opacity = 1;
        await Task.Delay(900);
        SaveOverlay(overlay, "toolbar", overlay.Window.Find<Border>("HoverBackground").ActualWidth + 8);
    });

    [Fact]
    public Task Vertical() => DrawAsync("en", async () =>
    {
        using var overlay = new Overlay(appearance: Appearance with { Vertical = true });
        overlay.Window.Show();
        await overlay.PlayAsync(Song, Ttml(
            Line(1, "v1", "gamen ni fuwari ukabu", ("画面", .7), ("に", .3), ("ふわり", .8), ("浮かぶ", .9)),
            Line(4, "v1", "tsukue no ue de kasanaru koe",
                ("机", .6), ("の", .3), ("上", .5), ("で", .4), ("重なる", .9), ("声", 1.5))));
        overlay.Seek(2.6);
        await Ui.UntilAsync(() => overlay.Viewport.LineCount > 2, "the lyrics are shown");
        await Task.Delay(900);
        var content = (FrameworkElement)overlay.Window.Content;
        Save(content, "vertical", new Rect(0, content.ActualHeight / 2 - 200, content.ActualWidth, 400));
    });

    [Fact]
    public Task DefaultFonts() => DrawAsync("zh-Hans", async () =>
    {
        foreach (var (name, text) in new[]
        {
            ("zh-Hans", "歌词浮在桌面上"), ("zh-Hant", "歌詞浮在桌面上"), ("ja", "画面にふわり浮かぶ"),
            ("ko", "화면에 떠오르는 노래"), ("en", "Every word lights up")
        })
        {
            using var overlay = new Overlay(appearance: Appearance);
            overlay.Window.Show();
            overlay.Seek(2);
            await overlay.PlayAsync(Song, $"[00:01.00]{text}\n[00:05.00]{text}");
            await Ui.UntilAsync(() => overlay.Viewport.LineCount > 2, "the lyrics are shown");
            await Task.Delay(500);
            SaveOverlay(overlay, $"font-{name}", 760);
        }
    });

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public Task Windows(string language) => DrawAsync(language, async () =>
    {
        var providers = new[] { "applemusic", "lrclib", "kugou" }.Select((name, index) => new FakeProvider(name)
        {
            Search = (track, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [TestData.Candidate(
                    name, $"{index}", track with { Duration = track.Duration + TimeSpan.FromSeconds(index) }, Verses)])
        });
        using var fixture = new CoordinatorFixture(providers.ToArray());
        await fixture.Coordinator.LoadTrackAsync(Song);
        fixture.Coordinator.Playback.CurrentTrack = Song;
        fixture.Coordinator.Playback.ApplyTimelineSnapshot(
            TimeSpan.FromSeconds(9), DateTimeOffset.UtcNow, isPlaying: false, force: true, Stopwatch.GetTimestamp(), TimeSpan.Zero);

        var settings = new SettingsWindow(Appearance with { UiLanguage = language });
        settings.UpdateAppleMusicAccess(AppleMusicAccess.Active);
        settings.UpdateLyricsVisible(true);
        settings.UpdateCurrentSong(fixture.Coordinator.CurrentSelection);
        var preset = LyricsPreset.Of("Demo", Appearance, null);
        settings.UpdatePresets([preset, preset with { Name = "Demo 2" }], preset);
        var pages = settings.Find<Sidebar>("Pages");
        // The page for the README early, while the preview is still at its first line.
        foreach (var page in Enumerable.Range(0, 8))
        {
            pages.SelectedIndex = page;
            await SaveAsync(settings, page == 1 ? $"settings-{language}" : $"settings-{page}-{language}", close: page == 7);
        }

        var sources = new CandidateWindow(fixture.Coordinator, fixture.Coordinator.CurrentSelection!);
        await SaveAsync(sources, $"sources-{language}");
        await SaveAsync(new AppleMusicAuthorizationWindow(hasStoredToken: false), $"authorization-{language}");
        await SaveAsync(new TrayMenuWindow(
            new TrayMenuPlace(0, 0, -6000, -6000, -4000, -4000), new TrayMenuState(true, false, Song.Title, Song.Artist)), $"tray-{language}");
    });

    private const string Verses = """
        [00:01.00]今日の歌が
        [00:04.00]画面にふわり浮かぶ
        [00:08.00]Every word lights up in time
        [00:12.00]机の上で重なる声
        [00:16.00]I sing along with you
        [00:20.00]窓の外はもう夜で
        [00:24.00]音だけが部屋に残る
        [00:28.00]Line after line, it follows
        [00:32.00]次の行が待っている
        """;

    private static readonly TrackMetadata Song = TestData.Track("浮かぶ歌", "Desktop Lyrics") with { Album = "Demo" };

    private static Task DrawAsync(string language, Func<Task> draw) => string.IsNullOrEmpty(Folder)
        ? Task.CompletedTask
        : Ui.RunAsync(async () =>
        {
            InterfaceLanguage.Apply(language);
            try
            {
                await draw();
            }
            finally
            {
                InterfaceLanguage.Apply("zh-Hans");
            }
        });

    private static async Task SaveAsync(Window window, string name, bool close = true)
    {
        Ui.Offscreen(window).Show();
        // The opening animation.
        await Task.Delay(600);
        Save((FrameworkElement)window.Content, name);
        if (close)
        {
            window.Close();
        }
    }

    // The middle of the window, which is as wide as the screen.
    private static void SaveOverlay(Overlay overlay, string name, double width)
    {
        var content = (FrameworkElement)overlay.Window.Content;
        Save(content, name, new Rect((content.ActualWidth - width) / 2, 0, width, content.ActualHeight));
    }

    private static void Save(FrameworkElement element, string name) =>
        Save(element, name, new Rect(element.RenderSize));

    private static void Save(FrameworkElement element, string name, Rect part)
    {
        const double scale = 1.5;
        var bitmap = new RenderTargetBitmap(
            (int)(part.Width * scale), (int)(part.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        // A brush, so that the place of the element in its window does not matter.
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(
                new VisualBrush(element) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = part },
                null, new Rect(part.Size));
        }

        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Folder!, name + ".png"));
        encoder.Save(file);
    }

    private static (string Line, string? Reading) Line(
        double start, string voice, string? reading, params (string Text, double Seconds)[] words)
    {
        var at = start;
        var spans = words.Select(word =>
        {
            var text = word.Text.TrimEnd();
            var span = $"""<span begin="{Number(at)}" end="{Number(at += word.Seconds)}">{text}</span>""";
            return span + word.Text[text.Length..];
        }).ToArray();
        return ($"""<p begin="{Number(start)}" end="{Number(at)}" ttm:agent="{voice}" itunes:key="KEY">{string.Concat(spans)}</p>""", reading);
    }

    private static string Ttml(params (string Line, string? Reading)[] lines) =>
        """<tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata" xmlns:itunes="http://music.apple.com/lyric-ttml-internal" itunes:timing="Word" xml:lang="ja"><head><metadata><ttm:agent type="person" xml:id="v1"/><ttm:agent type="person" xml:id="v2"/><iTunesMetadata xmlns="http://music.apple.com/lyric-ttml-internal"><transliterations><transliteration xml:lang="ja-Latn">"""
        + string.Concat(lines.Select((line, index) =>
            line.Reading is null ? "" : $"""<text for="L{index}">{line.Reading}</text>"""))
        + "</transliteration></transliterations></iTunesMetadata></metadata></head><body><div>"
        + string.Concat(lines.Select((line, index) => line.Line.Replace("KEY", $"L{index}")))
        + "</div></body></tt>";

    private static string Number(double seconds) => seconds.ToString("0.000", CultureInfo.InvariantCulture);
}

using System.Windows;
using System.Windows.Controls;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;
using AppleMusicDesktopLyrics.Core.Tests;
using static AppleMusicDesktopLyrics.App.RetainedLyricsControl;

namespace AppleMusicDesktopLyrics.App.Tests;

/// <summary>The overlay window, with stand-ins for Apple Music and the system.</summary>
public sealed class MainWindowTests
{
    private const string Lyrics = "[00:01.00]第一句\n[00:04.00]第二句\n[00:07.00]第三句";

    [Fact]
    public Task TheLineOfThePlaybackPositionIsShown() => RunAsync(async overlay =>
    {
        overlay.Seek(5);
        await overlay.PlayAsync(Lyrics);
        var viewport = overlay.Viewport;
        // ♪ before the first line, the lines, and dots until the song ends.
        await Ui.UntilAsync(() => viewport.LineCount == 5, "the lyrics are shown");
        await Ui.UntilAsync(
            () => viewport.GetLineState(2).Placement == LinePlacement.Top, "the second line is current");
        Assert.Equal("第二句", viewport.GetLineState(2).Highlight.Text);
        Assert.Equal(LinePlacement.Preview, viewport.GetLineState(3).Placement);

        overlay.Seek(8);
        await Ui.UntilAsync(
            () => viewport.GetLineState(3).Placement == LinePlacement.Top, "the third line is current");
    });

    [Fact]
    public Task WithoutLyricsTheSourcesCanStillBeOpened() => RunAsync(async overlay =>
    {
        Assert.Contains("播放一首歌", overlay.Viewport.GetLineState(0).Highlight.Text);
        await overlay.PlayAsync(null);
        await Ui.UntilAsync(
            () => overlay.Viewport.GetLineState(0).Highlight.Text.Contains("自定义匹配"), "the notice is shown");
        Assert.True(overlay.Window.Find<Button>("ChooseButton").IsEnabled);
    });

    [Fact]
    public Task FuriganaCanBeSwitchedOnTheOverlay() => RunAsync(async overlay =>
    {
        overlay.Seek(2);
        await overlay.PlayAsync("[00:01.00]夜空に光る\n[00:04.00]かなの歌");
        var button = overlay.Window.Find<Button>("FuriganaButton");
        await Ui.UntilAsync(() => button.IsEnabled, "the Japanese lyrics are shown");
        var height = overlay.Window.Height;
        Assert.Null(overlay.Viewport.GetLineState(1).Highlight.FuriganaSegments);

        Ui.Click(button);
        Assert.Contains(overlay.Viewport.GetLineState(1).Highlight.FuriganaSegments!, segment => segment.HasReading);
        Assert.True(overlay.Window.Height > height);
        Assert.True(overlay.AppearanceStore.Load().FuriganaEnabled);
    });

    [Fact]
    public Task StartedWithWindowsItStaysHiddenUntilMusicPlays() => RunAsync(async overlay =>
    {
        Assert.False(overlay.Window.IsVisible);
        Assert.Equal(1, overlay.Window.Opacity);
        overlay.Seek(5);
        await overlay.PlayAsync(Lyrics);
        await Ui.UntilAsync(() => overlay.Window.IsVisible, "the overlay is shown");
        await Ui.UntilAsync(
            () => overlay.Viewport.LineCount == 5
                && overlay.Viewport.GetLineState(2).Placement == LinePlacement.Top,
            "the lyrics follow the playback");
    }, startInBackground: true);

    [Fact]
    public Task ItReturnsToTheSavedPlace() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        AssertPlace(window, Screen.Left + 100, Screen.Top + 600);

        window.Hide();
        window.BringToFront();
        await Ui.SettleAsync();
        AssertPlace(window, Screen.Left + 100, Screen.Top + 600);
    }, placement: new OverlayPlacement(Screen.Left + 100, Screen.Top + 600));

    [Fact]
    public Task AGrowingOverlayKeepsItsBottomEdge() => RunAsync(async overlay =>
    {
        var bottom = overlay.Window.Top + overlay.Window.ActualHeight;
        Assert.Equal(Screen.Bottom - 38, bottom, 1);
        await overlay.PlayAsync("[00:01.00]夜空に光る");
        var button = overlay.Window.Find<Button>("FuriganaButton");
        await Ui.UntilAsync(() => button.IsEnabled, "the Japanese lyrics are shown");
        Ui.Click(button);
        await Ui.SettleAsync();
        Assert.Equal(bottom, overlay.Window.Top + overlay.Window.ActualHeight, 1);
    });

    [Fact]
    public Task TheRealServicesCanBeCreated() => Ui.RunAsync(() =>
    {
        // Not connected: nothing of the user's is read or written.
        var services = OverlayServices.CreateDefault();
        Assert.True(services.UsesSystemUi);
        Assert.NotNull(services.Coordinator.AppleMusic);
        services.Coordinator.Dispose();
    });

    private static void AssertPlace(Window window, double left, double bottom)
    {
        Assert.Equal(left, window.Left, 1);
        Assert.Equal(bottom, window.Top + window.ActualHeight, 1);
    }

    private static readonly ScreenArea Screen = new(-9000, -9000, -7000, -8000);

    private static Task RunAsync(
        Func<Overlay, Task> test,
        bool startInBackground = false,
        OverlayPlacement? placement = null) => Ui.RunAsync(async () =>
    {
        using var overlay = new Overlay(startInBackground, placement);
        overlay.Window.Show();
        await Ui.SettleAsync();
        await test(overlay);
    });

    private sealed class Overlay : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("amdl-overlay-").FullName;
        private readonly CoordinatorFixture _fixture;
        private readonly FakeProvider _provider = new("lrclib");

        public Overlay(bool startInBackground, OverlayPlacement? placement)
        {
            _fixture = new CoordinatorFixture(_provider);
            AppearanceStore = new LyricsAppearanceSettingsStore(Path.Combine(_folder, "appearance.json"));
            var placements = new OverlayPlacementStore(Path.Combine(_folder, "placement.json"));
            placements.Save(placement);
            Window = new MainWindow(startInBackground, new OverlayServices
            {
                Coordinator = _fixture.Coordinator,
                TokenStore = new AppleMusicMediaUserTokenStore(Path.Combine(_folder, "auth.bin")),
                AppearanceStore = AppearanceStore,
                PlacementStore = placements,
                Autostart = new AutostartRegistration(
                    "Test", @"Software\AppleMusicDesktopLyrics.Tests\Run", @"Software\AppleMusicDesktopLyrics.Tests\Approved"),
                ConnectAsync = () => Task.CompletedTask,
                // A screen of its own, far from the real ones.
                GetScreens = _ => new ScreenLayout([Screen], Screen),
                UsesSystemUi = false
            })
            {
                ShowActivated = false
            };
        }

        public MainWindow Window { get; }
        public LyricsAppearanceSettingsStore AppearanceStore { get; }
        public RetainedLyricsControl Viewport => Window.Find<RetainedLyricsControl>("LyricsViewport");

        /// <summary>Paused at a position, as far as the playback clock knows.</summary>
        public void Seek(double seconds) => _fixture.Coordinator.Playback.ApplyTimelineSnapshot(
            TimeSpan.FromSeconds(seconds),
            DateTimeOffset.UtcNow,
            isPlaying: false,
            force: true,
            System.Diagnostics.Stopwatch.GetTimestamp(),
            TimeSpan.Zero);

        public Task PlayAsync(string? lyrics)
        {
            var track = TestData.Track();
            _provider.Search = (found, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                lyrics is null ? [] : [TestData.Candidate("lrclib", "1", found, lyrics)]);
            _fixture.Coordinator.Playback.CurrentTrack = track;
            return _fixture.Coordinator.LoadTrackAsync(track);
        }

        public void Dispose()
        {
            Window.DisposeResources();
            Window.Hide();
            _fixture.Dispose();
            Directory.Delete(_folder, recursive: true);
        }
    }
}

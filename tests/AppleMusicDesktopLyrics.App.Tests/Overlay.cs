using System.Windows;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;
using AppleMusicDesktopLyrics.Core.Tests;

namespace AppleMusicDesktopLyrics.App.Tests;

/// <summary>The overlay window, with stand-ins for Apple Music and the system.</summary>
internal sealed class Overlay : IDisposable
{
    /// <summary>A screen of its own, far from the real ones.</summary>
    public static readonly ScreenArea Screen = new(-9000, -9000, -7000, -8000);

    private readonly string _folder = Directory.CreateTempSubdirectory("amdl-overlay-").FullName;
    private readonly CoordinatorFixture _fixture;
    private readonly FakeProvider _provider = new("lrclib");

    public Overlay(
        bool startInBackground = false,
        OverlayPlacement? placement = null,
        LyricsAppearanceSettings? appearance = null)
    {
        _fixture = new CoordinatorFixture(_provider);
        AppearanceStore = new LyricsAppearanceSettingsStore(Path.Combine(_folder, "appearance.json"));
        if (appearance is not null)
        {
            AppearanceStore.Save(appearance);
        }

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
            GetScreens = _ => new ScreenLayout([Screen], Screen),
            PrepareWindow = window =>
            {
                window.Owner = null;
                Ui.Offscreen(window);
            },
            UsesSystemUi = false
        })
        {
            ShowActivated = false,
            TransientMessageDuration = TimeSpan.FromMilliseconds(100)
        };
    }

    public MainWindow Window { get; }
    public LyricsCoordinator Coordinator => _fixture.Coordinator;
    public LyricsAppearanceSettingsStore AppearanceStore { get; }
    public RetainedLyricsControl Viewport => Window.Find<RetainedLyricsControl>("LyricsViewport");

    /// <summary>At a position and paused, as far as the playback clock knows.</summary>
    public void Seek(double seconds, bool isPlaying = false) => _fixture.Coordinator.Playback.ApplyTimelineSnapshot(
        TimeSpan.FromSeconds(seconds),
        DateTimeOffset.UtcNow,
        isPlaying,
        force: true,
        System.Diagnostics.Stopwatch.GetTimestamp(),
        TimeSpan.Zero);

    public Task PlayAsync(string? lyrics) => PlayAsync(TestData.Track(), lyrics);

    public Task PlayAsync(TrackMetadata track, string? lyrics)
    {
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

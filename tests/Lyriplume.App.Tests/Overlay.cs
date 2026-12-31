using System.Windows;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;
using Lyriplume.Core.Tests;

namespace Lyriplume.App.Tests;

/// <summary>The overlay window, with stand-ins for Apple Music and the system.</summary>
internal sealed class Overlay : IDisposable
{
    /// <summary>A screen of its own, far from the real ones. It is no larger than those
    /// together: Windows does not make a window larger than that.</summary>
    public static readonly ScreenArea Screen = new(-9000, -9000, -7000, -8100);

    private readonly string _autostartKey = $@"Software\Lyriplume.Tests.{Guid.NewGuid():N}";
    private readonly string _folder = Directory.CreateTempSubdirectory("lyriplume-overlay-").FullName;
    private readonly CoordinatorFixture _fixture;
    private readonly FakeProvider _provider = new("lrclib");

    public Overlay(
        bool startInBackground = false,
        OverlayPlacement? placement = null,
        LyricsAppearanceSettings? appearance = null,
        bool isAppleMusicOpen = false,
        bool usesScene = false)
    {
        AppleMusic.IsRunning = isAppleMusicOpen;
        Autostart = new AutostartRegistration("Test", $@"{_autostartKey}\Run", $@"{_autostartKey}\Approved");
        _fixture = new CoordinatorFixture(_provider);
        AppearanceStore = new LyricsAppearanceSettingsStore(Path.Combine(_folder, "appearance.json"));
        if (appearance is not null)
        {
            AppearanceStore.Save(appearance);
        }

        var placements = new OverlayPlacementStore(Path.Combine(_folder, "placement.json"));
        placements.Save(placement);
        VerticalPlacements = new OverlayPlacementStore(Path.Combine(_folder, "placement-vertical.json"));
        Window = new MainWindow(startInBackground, new OverlayServices
        {
            Coordinator = _fixture.Coordinator,
            TokenStore = new AppleMusicMediaUserTokenStore(Path.Combine(_folder, "auth.bin")),
            AppearanceStore = AppearanceStore,
            PlacementStore = placements,
            VerticalPlacementStore = VerticalPlacements,
            Autostart = Autostart,
            PresetStore = new LyricsPresetStore(Path.Combine(_folder, "presets.json")),
            AppleMusicWatcher = AppleMusic,
            ConnectAsync = () => Task.CompletedTask,
            GetScreens = _ => new ScreenLayout([new OverlayScreen(Screen, Screen)], Screen),
            PrepareWindow = window => Ui.Offscreen(window),
            UsesSystemUi = false,
            UsesScene = usesScene
        })
        {
            ShowActivated = false,
            TransientMessageDuration = TimeSpan.FromMilliseconds(100)
        };
    }

    public MainWindow Window { get; }
    public FakeAppleMusic AppleMusic { get; } = new();
    public AutostartRegistration Autostart { get; }
    public LyricsCoordinator Coordinator => _fixture.Coordinator;
    public LyricsAppearanceSettingsStore AppearanceStore { get; }
    public OverlayPlacementStore VerticalPlacements { get; }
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
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_autostartKey, throwOnMissingSubKey: false);
    }
}

internal sealed class FakeAppleMusic : IAppleMusicWatcher
{
    public event Action? Opened;
    public event Action? Closed;

    public bool IsRunning { get; set; }
    public bool IsWatched { get; private set; }

    public void Start() => IsWatched = true;
    public void Stop() => IsWatched = false;
    public void Dispose() => Stop();

    public void Check()
    {
    }

    public void Open()
    {
        Assert.True(IsWatched);
        IsRunning = true;
        Opened?.Invoke();
    }

    public void Close()
    {
        Assert.True(IsWatched);
        IsRunning = false;
        Closed?.Invoke();
    }
}

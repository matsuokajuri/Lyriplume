using System.Windows;
using System.Windows.Media;
using Lyriplume.Core.Services;
using Screen = System.Windows.Forms.Screen;

namespace Lyriplume.App;

internal sealed record ScreenLayout(IReadOnlyList<OverlayScreen> Screens, ScreenArea PrimaryWorkArea)
{
    /// <summary>For vertical lyrics, see <see cref="OverlayPlacement"/>.</summary>
    public ScreenLayout Turned => new(Screens.Select(screen => screen.Turned).ToArray(), PrimaryWorkArea.Turned);

    public static ScreenLayout OfSystem(Window window)
    {
        // The process is system DPI aware, so one factor converts every screen.
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var workArea = SystemParameters.WorkArea;
        return new ScreenLayout(
            Screen.AllScreens
                .Select(screen => new OverlayScreen(Convert(screen.Bounds), Convert(screen.WorkingArea)))
                .ToArray(),
            new ScreenArea(workArea.Left, workArea.Top, workArea.Right, workArea.Bottom));

        ScreenArea Convert(System.Drawing.Rectangle area) => new(
            area.Left / scale, area.Top / scale, area.Right / scale, area.Bottom / scale);
    }
}

/// <summary>
/// What the overlay works with outside its own window. UI tests pass stand-ins, so
/// that they touch neither the user's data nor the running system.
/// </summary>
internal sealed class OverlayServices
{
    public required LyricsCoordinator Coordinator { get; init; }
    public required AppleMusicMediaUserTokenStore TokenStore { get; init; }
    public required LyricsAppearanceSettingsStore AppearanceStore { get; init; }
    public required OverlayPlacementStore PlacementStore { get; init; }

    /// <summary>Vertical lyrics have a place of their own.</summary>
    public required OverlayPlacementStore VerticalPlacementStore { get; init; }
    public required AutostartRegistration Autostart { get; init; }
    public required LyricsPresetStore PresetStore { get; init; }
    public required IAppleMusicWatcher AppleMusicWatcher { get; init; }

    /// <summary>Connects to Apple Music and loads the playing track.</summary>
    public required Func<Task> ConnectAsync { get; init; }

    /// <summary>The screens, in the coordinates of the given window.</summary>
    public required Func<Window, ScreenLayout> GetScreens { get; init; }

    /// <summary>Called before a window is opened from the overlay.</summary>
    public Action<Window> PrepareWindow { get; init; } = _ => { };

    /// <summary>Whether to add the tray icon and register the global hotkey.</summary>
    public bool UsesSystemUi { get; init; } = true;

    /// <summary>Whether Windows draws and moves the lyrics, if it can, instead of WPF.</summary>
    public bool UsesScene { get; init; } = true;

    public static OverlayServices CreateDefault()
    {
        var coordinator = new LyricsCoordinator(
            new AppleMusicPlaybackSource(
                new AppleMusicProgressPositionObserver(),
                new AppleMusicAudioActivityObserver()));
        return new OverlayServices
        {
            Coordinator = coordinator,
            TokenStore = new AppleMusicMediaUserTokenStore(),
            AppearanceStore = new LyricsAppearanceSettingsStore(),
            PlacementStore = new OverlayPlacementStore(),
            VerticalPlacementStore = new OverlayPlacementStore(UserData.PathOf("placement-vertical.json")),
            Autostart = new AutostartRegistration(),
            PresetStore = new LyricsPresetStore(),
            AppleMusicWatcher = new AppleMusicWatcher(),
            ConnectAsync = coordinator.InitializeAsync,
            GetScreens = ScreenLayout.OfSystem,
            // To find out whether a fault on some computer comes from it.
            UsesScene = Environment.GetEnvironmentVariable("LYRIPLUME_RENDERER") != "wpf"
        };
    }
}

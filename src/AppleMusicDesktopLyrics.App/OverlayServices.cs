using System.Windows;
using System.Windows.Media;
using AppleMusicDesktopLyrics.Core.Services;
using Screen = System.Windows.Forms.Screen;

namespace AppleMusicDesktopLyrics.App;

internal sealed record ScreenLayout(IReadOnlyList<ScreenArea> Screens, ScreenArea PrimaryWorkArea)
{
    public static ScreenLayout OfSystem(Window window)
    {
        // The process is system DPI aware, so one factor converts every screen.
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var workArea = SystemParameters.WorkArea;
        return new ScreenLayout(
            Screen.AllScreens
                .Select(screen => new ScreenArea(
                    screen.Bounds.Left / scale,
                    screen.Bounds.Top / scale,
                    screen.Bounds.Right / scale,
                    screen.Bounds.Bottom / scale))
                .ToArray(),
            new ScreenArea(workArea.Left, workArea.Top, workArea.Right, workArea.Bottom));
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
    public required AutostartRegistration Autostart { get; init; }

    /// <summary>Connects to Apple Music and loads the playing track.</summary>
    public required Func<Task> ConnectAsync { get; init; }

    /// <summary>The screens, in the coordinates of the given window.</summary>
    public required Func<Window, ScreenLayout> GetScreens { get; init; }

    /// <summary>Called before a window is opened from the overlay.</summary>
    public Action<Window> PrepareWindow { get; init; } = _ => { };

    /// <summary>Whether to add the tray icon and register the global hotkey.</summary>
    public bool UsesSystemUi { get; init; } = true;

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
            Autostart = new AutostartRegistration(),
            ConnectAsync = coordinator.InitializeAsync,
            GetScreens = ScreenLayout.OfSystem
        };
    }
}

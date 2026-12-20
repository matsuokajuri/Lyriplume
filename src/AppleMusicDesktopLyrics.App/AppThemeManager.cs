using Microsoft.Win32;
using System.Windows.Media;

namespace AppleMusicDesktopLyrics.App;

internal static class AppThemeManager
{
    private const string PersonalizeRegistryPath =
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static ApplicationThemeMode _mode;
    private static bool _initialized;
    private static bool? _appliedLightTheme;

    public static bool IsLight => _appliedLightTheme == true;

    /// <summary>Raised on the UI thread after the colors have changed.</summary>
    public static event Action? Changed;

    public static void Initialize(ApplicationThemeMode mode)
    {
        if (!_initialized)
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _initialized = true;
        }

        SetMode(mode);
    }

    public static void SetMode(ApplicationThemeMode mode)
    {
        _mode = Enum.IsDefined(typeof(ApplicationThemeMode), mode)
            ? mode
            : ApplicationThemeMode.System;
        ApplyCurrentTheme();
    }

    private static void OnUserPreferenceChanged(
        object sender,
        UserPreferenceChangedEventArgs e)
    {
        // The light/dark app setting is reported as a General change; other
        // categories (mouse, keyboard, power...) cannot change the theme.
        if (_mode != ApplicationThemeMode.System
            || e.Category != UserPreferenceCategory.General
            || System.Windows.Application.Current is not { } application)
        {
            return;
        }

        application.Dispatcher.BeginInvoke(ApplyCurrentTheme);
    }

    private static void ApplyCurrentTheme()
    {
        var application = System.Windows.Application.Current;
        if (application is null)
        {
            return;
        }

        if (!application.Dispatcher.CheckAccess())
        {
            application.Dispatcher.Invoke(ApplyCurrentTheme);
            return;
        }

        var useLightTheme = _mode == ApplicationThemeMode.Light
            || _mode == ApplicationThemeMode.System && IsSystemLightTheme();
        if (_appliedLightTheme == useLightTheme)
        {
            // Every resource write invalidates resource lookups across all
            // windows; skip them when the theme did not change.
            return;
        }

        _appliedLightTheme = useLightTheme;
        foreach (var (key, dark, light) in Palette)
        {
            var brush = new SolidColorBrush(
                (System.Windows.Media.Color)
                System.Windows.Media.ColorConverter.ConvertFromString(useLightTheme ? light : dark));
            brush.Freeze();
            application.Resources[key] = brush;
        }

        Changed?.Invoke();
    }

    private static bool IsSystemLightTheme()
    {
        var value = Registry.GetValue(
            PersonalizeRegistryPath,
            "AppsUseLightTheme",
            1);
        return value is not int integer || integer != 0;
    }

    // Name, dark, light. What lies on top of something else is translucent, so that
    // it fits every surface.
    internal static readonly (string Key, string Dark, string Light)[] Palette =
    [
        ("AppleBackgroundBrush", "#FF1E1E20", "#FFF5F5F7"),
        ("AppleSidebarBrush", "#FF28282B", "#FFE9E9EC"),
        ("AppleGroupBrush", "#FF2A2A2D", "#FFFFFFFF"),
        ("AppleGroupBorderBrush", "#0AFFFFFF", "#0F000000"),
        ("AppleSeparatorBrush", "#14FFFFFF", "#14000000"),
        ("AppleTextBrush", "#FFF5F5F7", "#FF1D1D1F"),
        ("AppleSecondaryTextBrush", "#FF98989F", "#FF6E6E73"),
        // The blue of Apple Music since its new look; small text has the lighter and
        // the darker shade of it.
        ("AppleAccentBrush", "#FF0091FF", "#FF0088FF"),
        ("AppleAccentTextBrush", "#FF3DABFF", "#FF1E6EF4"),
        ("AppleAccentSoftBrush", "#2E0091FF", "#1A0088FF"),
        ("AppleWarningBrush", "#FFFF9F0A", "#FFB84600"),
        ("AppleSuccessBrush", "#FF30D158", "#FF248A3D"),
        ("AppleControlBrush", "#FF414145", "#FFEDEDF0"),
        ("AppleControlBorderBrush", "#0AFFFFFF", "#0D000000"),
        ("AppleHoverBrush", "#14FFFFFF", "#0D000000"),
        ("ApplePressedBrush", "#24FFFFFF", "#1F000000"),
        ("AppleSelectionBrush", "#1FFFFFFF", "#14000000"),
        ("AppleFieldBrush", "#FF1B1B1D", "#FFFFFFFF"),
        ("AppleFieldBorderBrush", "#24FFFFFF", "#29000000"),
        ("AppleTrackBrush", "#FF4A4A4F", "#FFD8D8DC"),
        ("AppleBadgeBrush", "#1AFFFFFF", "#0F000000"),
        ("AppleScrollThumbBrush", "#FF8E8E93", "#FF8E8E93"),
        ("ApplePopupBrush", "#FF2F2F33", "#FFFFFFFF"),
        ("ApplePopupBorderBrush", "#24FFFFFF", "#1F000000"),
        ("AppleOverlayBarBrush", "#F02C2C2F", "#F5FFFFFF"),
        ("AppleOverlayBarBorderBrush", "#29FFFFFF", "#1F000000"),
        ("AppleOverlayTextBrush", "#FFF5F5F7", "#FF1D1D1F"),
        ("AppleOverlayHoverBrush", "#24FFFFFF", "#12000000"),
        ("AppleOverlayPressedBrush", "#3DFFFFFF", "#24000000"),
    ];
}

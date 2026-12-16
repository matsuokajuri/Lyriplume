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
            // windows; skip the 34 writes when the theme did not change.
            return;
        }

        _appliedLightTheme = useLightTheme;
        var colors = useLightTheme ? LightColors : DarkColors;
        foreach (var (key, value) in colors)
        {
            var brush = new SolidColorBrush(
                (System.Windows.Media.Color)
                System.Windows.Media.ColorConverter.ConvertFromString(value));
            brush.Freeze();
            application.Resources[key] = brush;
        }
    }

    private static bool IsSystemLightTheme()
    {
        var value = Registry.GetValue(
            PersonalizeRegistryPath,
            "AppsUseLightTheme",
            1);
        return value is not int integer || integer != 0;
    }

    private static readonly IReadOnlyDictionary<string, string> DarkColors =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AppleBackgroundBrush"] = "#FF202020",
            ["AppleSurfaceBrush"] = "#FF2D2D2D",
            ["AppleSurfaceHoverBrush"] = "#FF383838",
            ["AppleBorderBrush"] = "#FF454545",
            ["AppleTextBrush"] = "#FFF5F5F7",
            ["AppleSecondaryTextBrush"] = "#FFA8A8AD",
            ["AppleCardBorderBrush"] = "#18000000",
            ["AppleControlBrush"] = "#FF1F1F1F",
            ["AppleControlHoverBrush"] = "#FF292929",
            ["ApplePopupBrush"] = "#FF282828",
            ["AppleSecondaryButtonBrush"] = "#FF3A3A3C",
            ["AppleSecondaryButtonHoverBrush"] = "#FF4A4A4D",
            ["ApplePressedBrush"] = "#FF555555",
            ["AppleControlBorderHoverBrush"] = "#FF606064",
            ["AppleItemHoverBrush"] = "#FF3A3A3A",
            ["AppleSelectionBrush"] = "#FF3A3033",
            ["AppleSelectedTextBrush"] = "#FFFFFFFF",
            ["AppleSwatchBorderBrush"] = "#66FFFFFF",
            ["AppleSliderTrackBrush"] = "#FF5A5A5E",
            ["AppleScrollThumbBrush"] = "#70FFFFFF",
            ["AppleScrollThumbHoverBrush"] = "#B0FFFFFF",
            ["AppleToggleTrackBrush"] = "#FF555558",
            ["AppleToggleBorderBrush"] = "#FF89898E",
            ["AppleToolTipBrush"] = "#F22B2B2B",
            ["AppleToolTipBorderBrush"] = "#FF505050",
            ["AppleWindowBorderBrush"] = "#FF555555",
            ["AppleMenuBrush"] = "#FA282828",
            ["AppleScoreBadgeBrush"] = "#FF443238",
            ["AppleScoreTextBrush"] = "#FFFF8AA1",
            ["AppleOverlayBackgroundBrush"] = "#E6202020",
            ["AppleOverlayBorderBrush"] = "#B34D4D4D",
            ["AppleOverlayToolbarTextBrush"] = "#FFFFFFFF",
            ["AppleOverlayToolbarHoverBrush"] = "#26FFFFFF",
            ["AppleOverlayToolbarPressedBrush"] = "#42FFFFFF"
        };

    private static readonly IReadOnlyDictionary<string, string> LightColors =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AppleBackgroundBrush"] = "#FFF5F5F7",
            ["AppleSurfaceBrush"] = "#FFFFFFFF",
            ["AppleSurfaceHoverBrush"] = "#FFECECEF",
            ["AppleBorderBrush"] = "#FFD1D1D6",
            ["AppleTextBrush"] = "#FF1D1D1F",
            ["AppleSecondaryTextBrush"] = "#FF68686D",
            ["AppleCardBorderBrush"] = "#14000000",
            ["AppleControlBrush"] = "#FFFFFFFF",
            ["AppleControlHoverBrush"] = "#FFF6F6F7",
            ["ApplePopupBrush"] = "#FFFFFFFF",
            ["AppleSecondaryButtonBrush"] = "#FFE9E9EB",
            ["AppleSecondaryButtonHoverBrush"] = "#FFDDDDDF",
            ["ApplePressedBrush"] = "#FFD0D0D3",
            ["AppleControlBorderHoverBrush"] = "#FFA8A8AD",
            ["AppleItemHoverBrush"] = "#FFEFEFF1",
            ["AppleSelectionBrush"] = "#FFFDE8ED",
            ["AppleSelectedTextBrush"] = "#FF1D1D1F",
            ["AppleSwatchBorderBrush"] = "#33000000",
            ["AppleSliderTrackBrush"] = "#FFC7C7CC",
            ["AppleScrollThumbBrush"] = "#55000000",
            ["AppleScrollThumbHoverBrush"] = "#88000000",
            ["AppleToggleTrackBrush"] = "#FFD1D1D6",
            ["AppleToggleBorderBrush"] = "#FFB8B8BD",
            ["AppleToolTipBrush"] = "#F2FFFFFF",
            ["AppleToolTipBorderBrush"] = "#FFD1D1D6",
            ["AppleWindowBorderBrush"] = "#FFC8C8CC",
            ["AppleMenuBrush"] = "#FAF9F9FA",
            ["AppleScoreBadgeBrush"] = "#FFFDE8ED",
            ["AppleScoreTextBrush"] = "#FFC51F46",
            ["AppleOverlayBackgroundBrush"] = "#E6F5F5F7",
            ["AppleOverlayBorderBrush"] = "#B3C8C8CC",
            ["AppleOverlayToolbarTextBrush"] = "#FF1D1D1F",
            ["AppleOverlayToolbarHoverBrush"] = "#16000000",
            ["AppleOverlayToolbarPressedBrush"] = "#2A000000"
        };
}

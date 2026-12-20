using System.Text.Json;
using System.IO;
using AppleMusicDesktopLyrics.Core.Localization;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.App;

public enum ApplicationThemeMode
{
    System,
    Light,
    Dark
}

public sealed record LyricsAppearanceSettings
{
    public double CurrentFontSize { get; init; } = 32;
    public double NextFontSize { get; init; } = 18;
    public string CurrentColor { get; init; } = "#FFFF6F8E";
    public string NextColor { get; init; } = "#FFF8FAFC";
    public double CurrentOpacity { get; init; } = 1;
    public double NextOpacity { get; init; } = 0.78;
    public string FontFamily { get; init; } = "Microsoft YaHei UI";
    // Fonts that come with every Windows 10 and 11, with the shapes each language uses.
    public string SimplifiedChineseFontFamily { get; init; } = "";
    public string TraditionalChineseFontFamily { get; init; } = "Microsoft JhengHei UI";
    public string JapaneseFontFamily { get; init; } = "Yu Gothic";
    public string EnglishFontFamily { get; init; } = "";
    public string KoreanFontFamily { get; init; } = "Malgun Gothic";
    public ChineseLyricsConversionMode ChineseConversionMode { get; init; } =
        ChineseLyricsConversionMode.Unchanged;
    public bool FuriganaEnabled { get; init; }
    // Fill word-timed lyrics (Apple Music) progressively as they are sung.
    public bool WordByWordEnabled { get; init; } = true;

    /// <summary>Sung words rise slightly, swell and glow (with word-by-word on).</summary>
    public bool WordMotionEnabled { get; init; } = true;
    public bool StrokeEnabled { get; init; } = true;
    public double StrokeThickness { get; init; } = 1.35;
    public string StrokeColor { get; init; } = "#D64B1C2A";
    public bool ShadowEnabled { get; init; } = true;
    public ApplicationThemeMode ThemeMode { get; init; } = ApplicationThemeMode.System;

    /// <summary>The language of the interface: a tag of <see cref="UiText.Languages"/>
    /// or <see cref="UiText.FollowWindows"/>.</summary>
    public string UiLanguage { get; init; } = UiText.FollowWindows;
    public string ShowLyricsHotkey { get; init; } = GlobalHotkeyGesture.Default.CanonicalText;

    public LyricsAppearanceSettings Normalize()
    {
        var fallbackFont = NormalizeFont(FontFamily, "Microsoft YaHei UI");
        return this with
        {
            CurrentFontSize = Math.Clamp(CurrentFontSize, 18, 64),
            NextFontSize = Math.Clamp(NextFontSize, 10, 42),
            CurrentOpacity = Math.Clamp(CurrentOpacity, 0.1, 1),
            NextOpacity = Math.Clamp(NextOpacity, 0.1, 1),
            StrokeThickness = Math.Clamp(StrokeThickness, 0.25, 5),
            ThemeMode = Enum.IsDefined(typeof(ApplicationThemeMode), ThemeMode)
                ? ThemeMode
                : ApplicationThemeMode.System,
            UiLanguage = UiText.NormalizeSetting(UiLanguage),
            ChineseConversionMode = Enum.IsDefined(
                typeof(ChineseLyricsConversionMode),
                ChineseConversionMode)
                    ? ChineseConversionMode
                    : ChineseLyricsConversionMode.Unchanged,
            ShowLyricsHotkey = GlobalHotkeyGesture.NormalizeOrDefault(ShowLyricsHotkey),
            FontFamily = fallbackFont,
            SimplifiedChineseFontFamily = NormalizeFont(
                SimplifiedChineseFontFamily,
                fallbackFont),
            TraditionalChineseFontFamily = NormalizeFont(
                TraditionalChineseFontFamily,
                fallbackFont),
            JapaneseFontFamily = NormalizeFont(JapaneseFontFamily, fallbackFont),
            EnglishFontFamily = NormalizeFont(EnglishFontFamily, fallbackFont),
            KoreanFontFamily = NormalizeFont(KoreanFontFamily, fallbackFont),
            CurrentColor = NormalizeColor(CurrentColor, "#FFFF6F8E"),
            NextColor = NormalizeColor(NextColor, "#FFF8FAFC"),
            StrokeColor = NormalizeColor(StrokeColor, "#D64B1C2A")
        };
    }

    public string GetFontFamily(LyricsLanguage language) => language switch
    {
        LyricsLanguage.ChineseSimplified => SimplifiedChineseFontFamily,
        LyricsLanguage.ChineseTraditional => TraditionalChineseFontFamily,
        LyricsLanguage.Japanese => JapaneseFontFamily,
        LyricsLanguage.English => EnglishFontFamily,
        LyricsLanguage.Korean => KoreanFontFamily,
        _ => FontFamily
    };

    private static string NormalizeFont(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string NormalizeColor(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        // Only #RRGGBB or #AARRGGBB. Anything else (e.g. "#12345G") would make
        // the brush converter throw on every render and once saved, at startup.
        var color = value.Trim();
        if (color.Length == 7 && color[0] == '#' && IsHex(color.AsSpan(1)))
        {
            return "#FF" + color[1..].ToUpperInvariant();
        }

        return color.Length == 9 && color[0] == '#' && IsHex(color.AsSpan(1))
            ? color.ToUpperInvariant()
            : fallback;
    }

    private static bool IsHex(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}

public sealed class LyricsAppearanceSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _path;

    public LyricsAppearanceSettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppleMusicDesktopLyrics",
            "appearance.json");
    }

    public LyricsAppearanceSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new LyricsAppearanceSettings();
            }

            using var saved = JsonDocument.Parse(File.ReadAllText(_path));
            if (saved.Deserialize<LyricsAppearanceSettings>(JsonOptions) is not { } settings)
            {
                return new LyricsAppearanceSettings();
            }

            // Until version 1.10 the interface was in Chinese only. It stays so for
            // those who used it, whatever the language of their Windows.
            if (!saved.RootElement.TryGetProperty(nameof(LyricsAppearanceSettings.UiLanguage), out _))
            {
                settings = settings with { UiLanguage = UiText.SimplifiedChinese };
            }

            return settings.Normalize();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new LyricsAppearanceSettings();
        }
    }

    /// <summary>The width of the overlay when the user still set it (until version
    /// 1.12). Saving the settings removes it.</summary>
    public double LoadFormerOverlayWidth()
    {
        const double defaultWidth = 720;
        try
        {
            using var saved = JsonDocument.Parse(File.ReadAllText(_path));
            return saved.RootElement.TryGetProperty("OverlayWidth", out var width)
                ? width.GetDouble()
                : defaultWidth;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException
            or FormatException)
        {
            return defaultWidth;
        }
    }

    /// <summary>
    /// Writes the settings atomically (temporary file, then replace), so an
    /// interrupted write cannot leave a truncated file. Failures are reported
    /// to the caller as <c>false</c> rather than thrown.
    /// </summary>
    public bool Save(LyricsAppearanceSettings settings)
    {
        var temporaryPath = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(settings.Normalize(), JsonOptions));
            File.Move(temporaryPath, _path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }
}

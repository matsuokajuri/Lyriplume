using System.Text.Json;
using System.IO;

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
    public bool StrokeEnabled { get; init; } = true;
    public double StrokeThickness { get; init; } = 1.35;
    public string StrokeColor { get; init; } = "#D64B1C2A";
    public bool ShadowEnabled { get; init; } = true;
    public double OverlayWidth { get; init; } = 720;
    public ApplicationThemeMode ThemeMode { get; init; } = ApplicationThemeMode.System;

    public LyricsAppearanceSettings Normalize() => this with
    {
        CurrentFontSize = Math.Clamp(CurrentFontSize, 18, 64),
        NextFontSize = Math.Clamp(NextFontSize, 10, 42),
        CurrentOpacity = Math.Clamp(CurrentOpacity, 0.1, 1),
        NextOpacity = Math.Clamp(NextOpacity, 0.1, 1),
        StrokeThickness = Math.Clamp(StrokeThickness, 0.25, 5),
        OverlayWidth = Math.Clamp(OverlayWidth, 560, 1600),
        ThemeMode = Enum.IsDefined(typeof(ApplicationThemeMode), ThemeMode)
            ? ThemeMode
            : ApplicationThemeMode.System,
        FontFamily = string.IsNullOrWhiteSpace(FontFamily)
            ? "Microsoft YaHei UI"
            : FontFamily.Trim(),
        CurrentColor = NormalizeColor(CurrentColor, "#FFFF6F8E"),
        NextColor = NormalizeColor(NextColor, "#FFF8FAFC"),
        StrokeColor = NormalizeColor(StrokeColor, "#D64B1C2A")
    };

    private static string NormalizeColor(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var color = value.Trim();
        if (color.Length == 7 && color[0] == '#')
        {
            return "#FF" + color[1..].ToUpperInvariant();
        }

        return color.Length == 9 && color[0] == '#'
            ? color.ToUpperInvariant()
            : fallback;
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

            var settings = JsonSerializer.Deserialize<LyricsAppearanceSettings>(
                File.ReadAllText(_path),
                JsonOptions);
            return (settings ?? new LyricsAppearanceSettings()).Normalize();
        }
        catch (IOException)
        {
            return new LyricsAppearanceSettings();
        }
        catch (JsonException)
        {
            return new LyricsAppearanceSettings();
        }
    }

    public void Save(LyricsAppearanceSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(
            _path,
            JsonSerializer.Serialize(settings.Normalize(), JsonOptions));
    }
}

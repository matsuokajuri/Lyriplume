using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace AppleMusicDesktopLyrics.Core.Localization;

/// <summary>
/// The texts of the interface in the language in use. Each language is a file in
/// Strings; all of them have the same keys. Raises <see cref="PropertyChanged"/> for
/// <see cref="Language"/> when another language is chosen.
/// </summary>
public sealed class UiText : INotifyPropertyChanged
{
    /// <summary>The setting that follows the display language of Windows.</summary>
    public const string FollowWindows = "system";
    public const string SimplifiedChinese = "zh-Hans";
    private const string Fallback = "en";
    private const string NameKey = "language.name";

    // These two are needed to create Current, so they come first.
    /// <summary>The languages there are texts for, as IETF tags.</summary>
    public static IReadOnlyList<string> Languages { get; } =
        [SimplifiedChinese, "zh-Hant", "en", "ja", "ko"];

    /// <summary>The display language of Windows, read before anything changes the
    /// culture of the process.</summary>
    public static CultureInfo WindowsCulture { get; } = CultureInfo.CurrentUICulture;

    private volatile Table _table;

    private UiText() => _table = Load(Resolve(FollowWindows, WindowsCulture));

    public static UiText Current { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The tag of the language in use.</summary>
    public string Language => _table.Language;

    public static string Get(string key) => Current._table.Texts.GetValueOrDefault(key, key);

    /// <summary>The name of a language in that language.</summary>
    public static string NameOf(string language) => Load(language).Texts[NameKey];

    /// <summary>A language setting that can be used: a known tag, or else
    /// <see cref="FollowWindows"/>.</summary>
    public static string NormalizeSetting(string? setting) =>
        Languages.FirstOrDefault(tag => string.Equals(tag, setting?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? FollowWindows;

    /// <summary>Switches to the language of a setting.</summary>
    public void Use(string setting)
    {
        var language = Resolve(setting, WindowsCulture);
        if (language == Language)
        {
            return;
        }

        _table = Load(language);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
    }

    internal static string Resolve(string setting, CultureInfo windows)
    {
        var normalized = NormalizeSetting(setting);
        if (normalized != FollowWindows)
        {
            return normalized;
        }

        // ja-JP > ja, zh-TW > zh-Hant, zh-CN > zh-Hans.
        for (var culture = windows; culture.Name.Length > 0; culture = culture.Parent)
        {
            if (Languages.Contains(culture.Name, StringComparer.OrdinalIgnoreCase))
            {
                return NormalizeSetting(culture.Name);
            }
        }

        return windows.TwoLetterISOLanguageName == "zh" ? SimplifiedChinese : Fallback;
    }

    internal static IReadOnlyDictionary<string, string> TextsOf(string language) => Load(language).Texts;

    private static Table Load(string language)
    {
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream($"Strings.{language}.json")
            ?? throw new InvalidOperationException($"No texts for {language}.");
        return new Table(language, JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!);
    }

    private sealed record Table(string Language, IReadOnlyDictionary<string, string> Texts);
}

using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using AppleMusicDesktopLyrics.Core.Localization;
using FontFamily = System.Windows.Media.FontFamily;

namespace AppleMusicDesktopLyrics.App.Controls;

/// <summary>A font of a list, by the name it has in the language of the interface.</summary>
public sealed class FontChoice(string source, string name)
{
    private FontFamily? _preview;

    /// <summary>The name that is stored, the same in every language.</summary>
    public string Source { get; } = source;

    public string Name { get; } = name;

    /// <summary>The font itself, for its name; the one of the interface for fonts of
    /// symbols. Only asked for what is on screen.</summary>
    public FontFamily Preview => _preview ??= HasLetters()
        ? new FontFamily(Source)
        : (FontFamily)System.Windows.Application.Current.Resources["AppleFontFamily"];

    public override string ToString() => Name;

    /// <summary>All installed fonts in the order of their names.</summary>
    public static IReadOnlyList<FontChoice> GetInstalled()
    {
        var languages = (UiText.Current.Language switch
        {
            "zh-Hans" => new[] { "zh-cn" },
            "zh-Hant" => ["zh-tw", "zh-hk"],
            "ja" => ["ja-jp"],
            "ko" => ["ko-kr"],
            _ => []
        }).Select(XmlLanguage.GetLanguage).ToArray();
        var comparer = StringComparer.Create(CultureInfo.GetCultureInfo(UiText.Current.Language), ignoreCase: true);
        return Fonts.SystemFontFamilies
            .GroupBy(family => family.Source, StringComparer.OrdinalIgnoreCase)
            .Select(group => new FontChoice(group.Key, languages
                .Select(language => group.First().FamilyNames.TryGetValue(language, out var name) ? name : null)
                .FirstOrDefault(name => name is not null) ?? group.Key))
            .OrderBy(choice => choice.Name, comparer)
            .ToArray();
    }

    private bool HasLetters() =>
        new Typeface(new FontFamily(Source), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
            .TryGetGlyphTypeface(out var glyphs)
        && !glyphs.Symbol
        && glyphs.CharacterToGlyphMap.ContainsKey('a');
}

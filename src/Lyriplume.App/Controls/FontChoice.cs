using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Lyriplume.Core.Localization;
using FontFamily = System.Windows.Media.FontFamily;

namespace Lyriplume.App.Controls;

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
        ? LyricsFonts.Create(Source)
        : (FontFamily)System.Windows.Application.Current.Resources["AppleFontFamily"];

    public override string ToString() => Name;

    /// <summary>The font that comes with the app and all installed ones, in the order of
    /// their names.</summary>
    public static IReadOnlyList<FontChoice> GetAvailable()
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
            .Select(family => family.Source)
            .Append(LyricsFonts.Included)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(source =>
            {
                var names = LyricsFonts.Create(source).FamilyNames;
                return new FontChoice(source, languages
                    .Select(language => names.TryGetValue(language, out var name) ? name : null)
                    .FirstOrDefault(name => name is not null) ?? source);
            })
            .OrderBy(choice => choice.Name, comparer)
            .ToArray();
    }

    private bool HasLetters() =>
        new Typeface(LyricsFonts.Create(Source), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
            .TryGetGlyphTypeface(out var glyphs)
        && !glyphs.Symbol
        && glyphs.CharacterToGlyphMap.ContainsKey('a');
}

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lyriplume.App.Controls;
using Lyriplume.Core.Models;
using FontFamily = System.Windows.Media.FontFamily;

namespace Lyriplume.App.Tests;

/// <summary>The font that comes with the app.</summary>
public sealed class LyricsFontsTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fonts");

    [Fact]
    public Task ItIsReadFromTheAppAndNotFromWindows() => Ui.RunAsync(() =>
    {
        Assert.True(Face(LyricsFonts.Included).TryGetGlyphTypeface(out var glyphs));
        Assert.Equal(Folder, Path.GetDirectoryName(glyphs.FontUri.LocalPath), ignoreCase: true);
        // The weight lyrics are drawn in, not made bolder by Windows.
        Assert.Equal(StyleSimulations.None, glyphs.StyleSimulations);
        // Its license goes with it.
        Assert.Contains("SIL OPEN FONT LICENSE", File.ReadAllText(Path.Combine(Folder, "LICENSE.txt")));

        // Other fonts are still those of Windows.
        Assert.True(Face("Arial").TryGetGlyphTypeface(out var arial));
        Assert.NotEqual(Folder, Path.GetDirectoryName(arial.FontUri.LocalPath), StringComparer.OrdinalIgnoreCase);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("骨", 3)]
    [InlineData("海", 2)]
    [InlineData("あ", 1)]
    public Task ItsShapesFollowTheLanguage(string text, int shapes) => Ui.RunAsync(() =>
    {
        Assert.Equal(shapes, new[] { "zh-CN", "zh-TW", "ja-JP" }.Select(language => Outline(text, language)).Distinct().Count());
        return Task.CompletedTask;
    });

    [Fact]
    public Task EveryLanguageStartsWithIt() => Ui.RunAsync(async () =>
    {
        var settings = new LyricsAppearanceSettings().Normalize();
        Assert.All(Enum.GetValues<LyricsLanguage>(), language =>
            Assert.Equal(LyricsFonts.Included, settings.GetFontFamily(language)));

        var window = Ui.Offscreen(new SettingsWindow(settings));
        window.Show();
        await Ui.SettleAsync();
        foreach (var name in new[] { "FontFamilyBox", "SimplifiedChineseFontBox", "JapaneseFontBox", "EnglishFontBox", "KoreanFontBox" })
        {
            var box = window.Find<ComboBox>(name);
            Assert.Equal(LyricsFonts.Included, ((FontChoice)box.SelectedItem).Source);
            // Once, also where it is installed in Windows.
            Assert.Single(box.Items.Cast<FontChoice>(), choice => LyricsFonts.IsIncluded(choice.Source));
        }

        window.Close();
    });

    private static Typeface Face(string font) =>
        new(LyricsFonts.Create(font), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static string Outline(string text, string language) =>
        new FormattedText(
            text, CultureInfo.GetCultureInfo(language), FlowDirection.LeftToRight,
            Face(LyricsFonts.Included), 100, Brushes.Black, 1)
            .BuildGeometry(default).GetFlattenedPathGeometry().ToString(CultureInfo.InvariantCulture);
}

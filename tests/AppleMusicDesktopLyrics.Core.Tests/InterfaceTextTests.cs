using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Localization;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>The texts of the interface, in every language.</summary>
public sealed partial class InterfaceTextTests
{
    private static readonly IReadOnlyDictionary<string, string> English = UiText.TextsOf("en");

    public static TheoryData<string> Languages => new(UiText.Languages);

    [Theory]
    [MemberData(nameof(Languages))]
    public void EveryLanguageIsComplete(string language)
    {
        var texts = UiText.TextsOf(language);
        Assert.Equal(English.Keys.Order(), texts.Keys.Order());
        Assert.All(texts, text =>
        {
            Assert.False(string.IsNullOrWhiteSpace(text.Value), text.Key);
            // {0:0.0} and the like: the same values in the same format.
            Assert.Equal(Placeholders(English[text.Key]), Placeholders(text.Value));
        });
    }

    [Theory]
    [InlineData("system", "zh-CN", "zh-Hans")]
    [InlineData("system", "zh-SG", "zh-Hans")]
    [InlineData("system", "zh-TW", "zh-Hant")]
    [InlineData("system", "zh-HK", "zh-Hant")]
    [InlineData("system", "ja-JP", "ja")]
    [InlineData("system", "ko-KR", "ko")]
    [InlineData("system", "en-GB", "en")]
    [InlineData("system", "fr-FR", "en")]
    [InlineData("system", "", "en")]
    [InlineData("ZH-hant", "ja-JP", "zh-Hant")]
    [InlineData("tlh", "ja-JP", "ja")]
    public void TheLanguageFollowsTheSettingOrWindows(string setting, string windows, string expected) =>
        Assert.Equal(expected, UiText.Resolve(setting, CultureInfo.GetCultureInfo(windows)));

    [Fact]
    public void MessagesAreWrittenInTheLanguageInUse()
    {
        var before = UiText.Current.Language;
        var changes = 0;
        void Count(object? sender, EventArgs e) => changes++;
        try
        {
            UiText.Current.Use("en");
            UiText.Current.PropertyChanged += Count;
            var note = new UiMessage("candidates.rematch.complete", 3);
            var both = new UiMessage("common.sentences", note, new UiMessage("candidates.form.ready"));
            Assert.Equal("Every source was searched again. Versions found: 3. Empty fields are ignored.", both.ToString());
            Assert.Equal("+0.3 s", new UiMessage("settings.offset.value", 0.3).ToString());

            UiText.Current.Use("zh-Hans");
            UiText.Current.Use("zh-Hans");
            Assert.Equal(1, changes);
            Assert.Equal("已重新查询全部来源，找到 3 个版本。没填的项不参与匹配。", both.ToString());
        }
        finally
        {
            UiText.Current.PropertyChanged -= Count;
            UiText.Current.Use(before);
        }
    }

    [Fact]
    public void TheSourcesUseExactlyTheTextsThereAre()
    {
        var groups = English.Keys.Select(key => key.Split('.')[0]).ToHashSet();
        var used = SourceFiles()
            .SelectMany(File.ReadLines)
            // Names of diagnostics events look alike.
            .Where(line => !line.Contains("PlaybackDiagnostics.Write("))
            .SelectMany(line => KeyPattern().Matches(line))
            .Select(match => match.Groups["key"].Value)
            .Where(key => groups.Contains(key.Split('.')[0]))
            .ToHashSet();
        Assert.Empty(used.Except(English.Keys));
        Assert.Empty(English.Keys.Except(used));
    }

    [Fact]
    public void NoTextIsWrittenIntoTheWindows()
    {
        // The furigana button shows あ in every language.
        var written = SourceFiles()
            .Where(file => file.Contains("AppleMusicDesktopLyrics.App"))
            .Where(file => file.EndsWith(".xaml"))
            .SelectMany(file => File.ReadLines(file)
                .Where(line => ChinesePattern().IsMatch(line))
                .Select(line => $"{Path.GetFileName(file)}: {line.Trim()}"));
        Assert.Empty(written);
    }

    private static IEnumerable<string> Placeholders(string text) =>
        PlaceholderPattern().Matches(text).Select(match => match.Value).Order();

    private static IEnumerable<string> SourceFiles([CallerFilePath] string path = "")
    {
        var sources = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "src"));
        return Directory.EnumerateFiles(sources, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs") || file.EndsWith(".xaml"))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
    }

    [GeneratedRegex(@"\{[0-9][^}]*\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"(?:""|local:Text )(?<key>[a-z]+(?:\.[A-Za-z]+)+)[""}]")]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"[\u4e00-\u9fff]")]
    private static partial Regex ChinesePattern();
}

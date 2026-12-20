using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Localization;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>The README in every language of the interface.</summary>
public sealed partial class ReadmeTests
{
    public static TheoryData<string> Languages => new(UiText.Languages);

    [Theory]
    [MemberData(nameof(Languages))]
    public void ItNamesButtonsAsTheInterfaceDoes(string language)
    {
        var readme = Read(language);
        var texts = UiText.TextsOf(language);
        Assert.Contains($"# {texts["app.name"]}\n", readme);
        Assert.Contains(
            $"{texts["common.settings"]} → {texts["authorization.title"]} → {texts["settings.authorization.manage"]}",
            readme);
        Assert.All(
            new[] { "common.chooseSource", "common.customSearch", "source.qqmusic" },
            key => Assert.Contains(texts[key], readme));
        Assert.All(UiText.Languages, tag => Assert.Contains(UiText.NameOf(tag), readme));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void ItsLinksLeadSomewhere(string language)
    {
        var readme = Read(language);
        var links = LinkPattern().Matches(readme).Select(match => match.Groups["to"].Value).ToArray();
        // The other languages, the pictures, the license and more.
        Assert.True(links.Length > 12);
        Assert.All(links.Where(link => !link.StartsWith("https://")), link =>
        {
            var parts = link.Split('#');
            var file = Path.Combine(Root(), parts[0]);
            Assert.True(parts[0].Length == 0 || File.Exists(file), link);
            if (parts.Length > 1)
            {
                Assert.Contains(parts[1], Anchors(parts[0].Length == 0 ? readme : File.ReadAllText(file)));
            }
        });
        Assert.Contains($"settings.{language}.webp", readme);
        Assert.Contains($"sources.{language}.webp", readme);
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void ItSaysAsMuchAsTheEnglishOne(string language)
    {
        // Without the line with the languages, where the one in use is not a link.
        static int[] Outline(string readme) =>
            [.. readme.Split('\n').Where(line => line.Length > 0 && !line.Contains(" · "))
                .Select(line => line[0] switch { '#' => 1, '-' => 2, '>' => 3, '|' => 4, '*' => 5, >= '1' and <= '9' => 6, _ => 0 })
                .Where(kind => kind > 0)];
        Assert.Equal(Outline(Read("en")), Outline(Read(language)));
    }

    private static IEnumerable<string> Anchors(string text) =>
        HeadingPattern().Matches(text.ReplaceLineEndings("\n"))
            .Select(match => match.Groups["text"].Value.Trim().ToLowerInvariant().Replace(' ', '-'));

    private static string Read(string language) => File.ReadAllText(Path.Combine(
        Root(), language == "en" ? "README.md" : $"README.{language}.md")).ReplaceLineEndings("\n");

    private static string Root([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    [GeneratedRegex(@"^#+ (?<text>.+)$", RegexOptions.Multiline)]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"(?:\]\(|src="")(?<to>[^)""]+)")]
    private static partial Regex LinkPattern();
}

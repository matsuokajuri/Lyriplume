using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

public sealed class TrackMatcherTests
{
    [Theory]
    [InlineData("Song (Live)")]
    [InlineData("Song [Remastered 2011] (Acoustic Version)")]
    [InlineData("歌（现场版）【伴奏】")]
    [InlineData("Track (Radio Edit) - Sped Up")]
    [InlineData("Plain Title")]
    [InlineData("Nested (feat. A) (LIVE at Budokan) [Demo]")]
    [InlineData("Song (Live) (Live)")]
    public void TitleNormalizationMatchesThePreviousPerKeywordResult(string title)
    {
        var matcher = new TrackMatcher();
        Assert.Equal(PreviousNormalizeTitle(title), matcher.NormalizeTitle(title));
    }

    /// <summary>
    /// The algorithm before the single compiled pattern; cache fingerprints were
    /// computed with it, so the new implementation must give the same output.
    /// </summary>
    private static string PreviousNormalizeTitle(string value)
    {
        var normalized = TrackMatcher.NormalizeText(value);
        foreach (var keyword in TrackMatcher.VersionKeywordList)
        {
            normalized = Regex.Replace(
                normalized,
                $@"[\(\[（【][^\)\]）】]*{Regex.Escape(keyword)}[^\)\]）】]*[\)\]）】]",
                " ",
                RegexOptions.IgnoreCase);
        }

        return Regex.Replace(normalized, @"\s+", " ").Trim();
    }
}

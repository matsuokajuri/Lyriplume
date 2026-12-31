using Lyriplume.Core.Services;

namespace Lyriplume.Core.Tests;

public sealed class VerticalWritingTests
{
    [Theory]
    [InlineData("歌", VerticalForm.Upright)]
    [InlineData("か", VerticalForm.Upright)]
    [InlineData("カ", VerticalForm.Upright)]
    [InlineData("노", VerticalForm.Upright)]
    [InlineData("♪", VerticalForm.Upright)]
    [InlineData("Ａ", VerticalForm.Upright)]
    [InlineData("𠮷", VerticalForm.Upright)]
    [InlineData("🎵", VerticalForm.Upright)]
    [InlineData("❤️", VerticalForm.Upright)]
    [InlineData("っ", VerticalForm.SmallKana)]
    [InlineData("ョ", VerticalForm.SmallKana)]
    [InlineData("、", VerticalForm.Comma)]
    [InlineData("。", VerticalForm.Comma)]
    [InlineData("？", VerticalForm.UprightCentered)]
    [InlineData("ー", VerticalForm.SidewaysMirrored)]
    [InlineData("〜", VerticalForm.SidewaysMirrored)]
    [InlineData("…", VerticalForm.SidewaysCentered)]
    [InlineData("「", VerticalForm.Sideways)]
    [InlineData("）", VerticalForm.Sideways)]
    [InlineData("—", VerticalForm.Sideways)]
    [InlineData("a", VerticalForm.Sideways)]
    [InlineData("é", VerticalForm.Sideways)]
    [InlineData("7", VerticalForm.Sideways)]
    [InlineData(" ", VerticalForm.Sideways)]
    [InlineData("ｶ", VerticalForm.Sideways)]
    [InlineData("\ud800", VerticalForm.Sideways)]
    public void EveryCharacterHasItsForm(string character, VerticalForm form)
    {
        Assert.Equal(form, VerticalWriting.FormOf(character, isChinese: false));
        Assert.Equal(form, VerticalWriting.FormOf(character, isChinese: true));
    }

    [Fact]
    public void OnlyChineseKeepsAColonUpright()
    {
        Assert.Equal(VerticalForm.UprightCentered, VerticalWriting.FormOf("：", isChinese: true));
        Assert.Equal(VerticalForm.Sideways, VerticalWriting.FormOf("：", isChinese: false));
    }
}

using System.Text;

namespace Lyriplume.Core.Services;

/// <summary>How a character stands in a line that runs from top to bottom.</summary>
public enum VerticalForm
{
    /// <summary>Lying on its side, as Latin letters and brackets do.</summary>
    Sideways,
    /// <summary>On its side and mirrored: the long vowel mark and the wave dash.</summary>
    SidewaysMirrored,
    /// <summary>On its side, in the middle of the line: dots that stand for an omission.</summary>
    SidewaysCentered,
    Upright,
    /// <summary>Upright, in the middle: marks that some fonts put at the left.</summary>
    UprightCentered,
    /// <summary>Upright, in the opposite corner: commas and full stops.</summary>
    Comma,
    /// <summary>Upright, a little to the upper right: small kana.</summary>
    SmallKana
}

/// <summary>
/// The forms of characters in vertical lines. Fonts have their own shapes for some, but
/// WPF does not give access to them; the usual ones are turned and moved into place.
/// Follows the Vertical_Orientation property of Unicode (UAX #50).
/// </summary>
public static class VerticalWriting
{
    private const string SmallKana = "ぁぃぅぇぉっゃゅょゎゕゖァィゥェォッャュョヮヵヶ";

    /// <param name="element">One character as the user sees it.</param>
    /// <param name="isChinese">Chinese keeps the dots of a colon above each other.</param>
    public static VerticalForm FormOf(ReadOnlySpan<char> element, bool isChinese)
    {
        if (Rune.DecodeFromUtf16(element, out var rune, out _) != System.Buffers.OperationStatus.Done)
        {
            return VerticalForm.Sideways;
        }

        // A character that is to be shown as an emoji.
        if (element.Contains('\uFE0F'))
        {
            return VerticalForm.Upright;
        }

        var value = rune.Value;
        return value switch
        {
            'ー' or '〜' or '～' => VerticalForm.SidewaysMirrored,
            '…' or '‥' => VerticalForm.SidewaysCentered,
            '、' or '。' or '，' or '．' => VerticalForm.Comma,
            '！' or '？' => VerticalForm.UprightCentered,
            '：' or '；' => isChinese ? VerticalForm.UprightCentered : VerticalForm.Sideways,
            >= 0x31F0 and <= 0x31FF => VerticalForm.SmallKana,
            _ when value <= char.MaxValue && SmallKana.Contains((char)value) => VerticalForm.SmallKana,
            _ => IsUpright(value) ? VerticalForm.Upright : VerticalForm.Sideways
        };
    }

    private static bool IsUpright(int value) => value switch
    {
        // Brackets and dashes among the CJK marks and full-width forms.
        >= 0x3008 and <= 0x3011 or >= 0x3014 and <= 0x301F or 0x3030 or 0x30A0 => false,
        0xFF08 or 0xFF09 or 0xFF0D or >= 0xFF1C and <= 0xFF1E or 0xFF3B or 0xFF3D or 0xFF3F => false,
        >= 0xFF5B and <= 0xFFDF or 0xFFE3 or >= 0xFFE8 and <= 0xFFEF => false,
        // Hangul; circled numbers; shapes, stars and notes; ideographs and kana.
        >= 0x1100 and <= 0x11FF or >= 0x2460 and <= 0x24FF or >= 0x25A0 and <= 0x2767 => true,
        >= 0x2E80 and <= 0xA4CF or >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF => true,
        >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE1F or >= 0xFE30 and <= 0xFE4F => true,
        >= 0xFF01 and <= 0xFFE7 => true,
        // Emoji, and rarer ideographs.
        >= 0x1F000 and <= 0x1FAFF or >= 0x20000 and <= 0x3FFFD => true,
        _ => false
    };
}

using System.IO;
using FontFamily = System.Windows.Media.FontFamily;

namespace Lyriplume.App;

/// <summary>
/// The fonts of the lyrics: those of Windows, and Source Han Sans, which comes with the
/// app. Its one file has the shapes of every language; which are shown follows the
/// language of the lyrics. Only the bold weight is there, the one lyrics are drawn in.
/// </summary>
internal static class LyricsFonts
{
    /// <summary>The name of the font that comes with the app, the same as where it is
    /// installed in Windows.</summary>
    public const string Included = "Source Han Sans SC";

    private static readonly Lazy<FontFamily> IncludedFamily = new(() => new FontFamily(
        new Uri(Path.Combine(AppContext.BaseDirectory, "Fonts") + Path.DirectorySeparatorChar),
        "./#" + Included));

    public static bool IsIncluded(string name) =>
        string.Equals(name, Included, StringComparison.OrdinalIgnoreCase);

    public static FontFamily Create(string name) =>
        IsIncluded(name) ? IncludedFamily.Value : new FontFamily(name);
}

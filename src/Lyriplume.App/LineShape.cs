using System.Windows.Media;
using Lyriplume.Core.Services;
using Point = System.Windows.Point;

namespace Lyriplume.App;

/// <summary>The outlines of a line's letters, laid out in the middle of the room for it.</summary>
/// <param name="Fit">How much smaller than its full size it is shown, to fit. The outlines
/// have the full size.</param>
/// <param name="WordBounds">Where each word begins and ends, as shown.</param>
/// <param name="Pieces">What moves separately. Without word timing this is the whole line.</param>
internal sealed record LineShape(
    double Fit,
    (double Left, double Right)[] WordBounds,
    IReadOnlyList<PieceShape> Pieces);

/// <param name="Piece">Null for a line without word timing.</param>
/// <param name="Ruby">The furigana over the text.</param>
/// <param name="Center">Of the text, without the furigana.</param>
internal sealed record PieceShape(WordPiece? Piece, Geometry Text, Geometry Ruby, Point Center);

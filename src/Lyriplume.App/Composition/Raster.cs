using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using PixelFormats = System.Windows.Media.PixelFormats;

namespace Lyriplume.App.Composition;

/// <param name="Place">What it shows, in the coordinates of its geometry. For several
/// pictures below each other this is that of the first.</param>
/// <param name="Density">Its pixels for one unit of those.</param>
internal sealed record Raster(byte[] Pixels, int Width, int Height, int BytesPerPixel, Rect Place, double Density);

/// <summary>Draws letters into pictures that the graphics card only has to move. The work is
/// done by the processor, once for each.</summary>
internal static class LetterRaster
{
    /// <summary>The part of an area that a picture of it covers: whole pixels.</summary>
    public static Rect PlaceOf(Rect bounds, double room, double density)
    {
        bounds.Inflate(room + 1 / density, room + 1 / density);
        return new Rect(
            bounds.X, bounds.Y, Math.Ceiling(bounds.Width * density) / density, Math.Ceiling(bounds.Height * density) / density);
    }

    /// <returns>How much of each pixel is covered, from 0 to 1.</returns>
    public static float[] Cover(Rect place, double density, Action<DrawingContext> draw)
    {
        var (width, height) = SizeOf(place, density);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new MatrixTransform(density, 0, 0, density, -place.X * density, -place.Y * density));
            draw(context);
        }

        var picture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        var pixels = new byte[width * height * 4];
        picture.CopyPixels(pixels, width * 4, 0);
        var cover = new float[width * height];
        for (var index = 0; index < cover.Length; index++)
        {
            cover[index] = pixels[index * 4 + 3] / 255f;
        }

        return cover;
    }

    public static (int Width, int Height) SizeOf(Rect place, double density) =>
        ((int)Math.Round(place.Width * density), (int)Math.Round(place.Height * density));

    public static void DrawFill(DrawingContext context, Geometry geometry) =>
        context.DrawGeometry(Brushes.White, null, geometry);

    public static Raster Mask(float[] cover, Rect place, double density)
    {
        var (width, height) = SizeOf(place, density);
        return new Raster(ToBytes(cover), width, height, 1, place, density);
    }

    /// <summary>The same picture ever more out of focus, one below the other: first as it is,
    /// at last with the full blur of <see cref="SoftFocusEffect"/>.</summary>
    /// <param name="radius">Of the blur, in pixels of the picture.</param>
    /// <param name="pixel">The size of a pixel of the screen in it.</param>
    public static Raster SofterMasks(float[] cover, Rect place, double density, int levels, double radius, double pixel)
    {
        var (width, height) = SizeOf(place, density);
        var all = new byte[cover.Length * levels];
        ToBytes(cover).CopyTo(all, 0);
        var distance = Math.Max(pixel, radius / Math.Sqrt(2 / 3d));
        var most = radius * radius / (2 * distance * distance);
        for (var level = 1; level < levels; level++)
        {
            var soft = Spread(cover, width, height, distance, (float)(most * level / (levels - 1)));
            ToBytes(soft).CopyTo(all, cover.Length * level);
        }

        return new Raster(all, width, height * levels, 1, place, density);
    }

    /// <summary>A Gaussian blur like the one of WPF.</summary>
    /// <param name="radius">In pixels of the picture.</param>
    public static float[] Blur(float[] cover, int width, double radius)
    {
        var reach = (int)Math.Round(radius);
        if (reach < 1)
        {
            return cover;
        }

        var weights = new float[reach + 1];
        var total = 0d;
        for (var distance = 0; distance <= reach; distance++)
        {
            var weight = Math.Exp(-distance * distance / (2 * (radius / 3) * (radius / 3)));
            weights[distance] = (float)weight;
            total += distance == 0 ? weight : 2 * weight;
        }

        for (var distance = 0; distance <= reach; distance++)
        {
            weights[distance] /= (float)total;
        }

        // Within the rows, and then the rows with each other: both go along the memory.
        var height = cover.Length / width;
        var across = new float[cover.Length];
        var blurred = new float[cover.Length];
        for (var y = 0; y < height; y++)
        {
            for (var distance = -Math.Min(reach, width - 1); distance <= Math.Min(reach, width - 1); distance++)
            {
                var from = Math.Max(0, -distance);
                var length = width - Math.Abs(distance);
                Add(
                    across.AsSpan(y * width + from, length),
                    cover.AsSpan(y * width + from + distance, length),
                    weights[Math.Abs(distance)]);
            }
        }

        for (var y = 0; y < height; y++)
        {
            for (var source = Math.Max(0, y - reach); source <= Math.Min(height - 1, y + reach); source++)
            {
                Add(blurred.AsSpan(y * width, width), across.AsSpan(source * width, width), weights[Math.Abs(source - y)]);
            }
        }

        return blurred;
    }

    /// <summary>Puts colored shapes over each other.</summary>
    public static Raster Paint(Rect place, double density, params ReadOnlySpan<(float[] Cover, Color Color, double Opacity)> layers)
    {
        var (width, height) = SizeOf(place, density);
        var sum = new float[width * height * 4];
        foreach (var (cover, color, opacity) in layers)
        {
            for (var index = 0; index < cover.Length; index++)
            {
                var alpha = cover[index] * (float)opacity;
                if (alpha <= 0)
                {
                    continue;
                }

                var pixel = sum.AsSpan(index * 4, 4);
                pixel[0] += (color.B / 255f - pixel[0]) * alpha;
                pixel[1] += (color.G / 255f - pixel[1]) * alpha;
                pixel[2] += (color.R / 255f - pixel[2]) * alpha;
                pixel[3] += (1 - pixel[3]) * alpha;
            }
        }

        return new Raster(ToBytes(sum), width, height, 4, place, density);
    }

    // The mean of each pixel and its neighbors, in both directions.
    private static float[] Spread(float[] cover, int width, int height, double distance, float share)
    {
        var across = new float[cover.Length];
        var spread = new float[cover.Length];
        // Neighbors between two pixels are the mean of both.
        var near = (int)distance;
        var rest = (float)(distance - near);
        for (var y = 0; y < height; y++)
        {
            var row = cover.AsSpan(y * width, width);
            var target = across.AsSpan(y * width, width);
            Add(target, row, 1 - 2 * share);
            foreach (var (step, weight) in new[] { (near, share * (1 - rest)), (near + 1, share * rest) })
            {
                if (weight > 0 && step < width)
                {
                    Add(target[step..], row[..^step], weight);
                    Add(target[..^step], row[step..], weight);
                }
            }
        }

        for (var y = 0; y < height; y++)
        {
            var target = spread.AsSpan(y * width, width);
            Add(target, across.AsSpan(y * width, width), 1 - 2 * share);
            foreach (var (step, weight) in new[] { (near, share * (1 - rest)), (near + 1, share * rest) })
            {
                if (weight > 0 && y >= step)
                {
                    Add(target, across.AsSpan((y - step) * width, width), weight);
                }

                if (weight > 0 && y + step < height)
                {
                    Add(target, across.AsSpan((y + step) * width, width), weight);
                }
            }
        }

        return spread;
    }

    private static byte[] ToBytes(float[] values)
    {
        var bytes = new byte[values.Length];
        for (var index = 0; index < values.Length; index++)
        {
            bytes[index] = (byte)(Math.Clamp(values[index], 0, 1) * 255 + 0.5f);
        }

        return bytes;
    }

    private static void Add(Span<float> target, ReadOnlySpan<float> values, float weight)
    {
        var index = 0;
        var size = Vector<float>.Count;
        for (; index <= target.Length - size; index += size)
        {
            var part = target.Slice(index, size);
            (new Vector<float>(part) + new Vector<float>(values.Slice(index, size)) * weight).CopyTo(part);
        }

        for (; index < target.Length; index++)
        {
            target[index] += values[index] * weight;
        }
    }
}

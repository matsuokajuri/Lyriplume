using System.Text.Json;

namespace AppleMusicDesktopLyrics.Core.Services;

public readonly record struct ScreenArea(double Left, double Top, double Right, double Bottom);

/// <summary>Where to show the overlay, and how wide it can be there.</summary>
public readonly record struct OverlaySpot(double Center, double Bottom, double AvailableWidth);

/// <summary>
/// Where the user put the overlay. Its size depends on the lyrics: it grows to both
/// sides from its center and upwards from its bottom edge.
/// </summary>
public sealed record OverlayPlacement(double Center, double Bottom)
{
    private const double DefaultBottomMargin = 38;
    private const double EdgeMargin = 8;
    // So much of the overlay has to be on a screen to be found and dragged.
    private const double MinimumVisibleHeight = 60;

    /// <summary>
    /// The spot to show the overlay at: the saved one while it is on one of the
    /// screens, otherwise the bottom center of the primary screen. A position on a
    /// screen that is gone stays saved for when the screen is back. Near the side of
    /// a screen the overlay moves inwards as far as its width needs.
    /// </summary>
    public static OverlaySpot Resolve(
        OverlayPlacement? saved,
        double width,
        double height,
        IEnumerable<ScreenArea> screens,
        ScreenArea primaryWorkArea)
    {
        var visibleHeight = Math.Min(MinimumVisibleHeight, height);
        foreach (var screen in screens)
        {
            if (saved is not null
                && saved.Center >= screen.Left
                && saved.Center <= screen.Right
                && saved.Bottom >= screen.Top + visibleHeight
                && saved.Bottom <= screen.Bottom + height - visibleHeight)
            {
                return Fit(saved.Center, saved.Bottom, width, screen);
            }
        }

        return Fit(
            (primaryWorkArea.Left + primaryWorkArea.Right) / 2,
            primaryWorkArea.Bottom - DefaultBottomMargin,
            width,
            primaryWorkArea);
    }

    /// <summary>The placement of an overlay that was dropped here. It stays on the
    /// nearest screen.</summary>
    public static OverlayPlacement Drop(
        double center,
        double bottom,
        double height,
        IEnumerable<ScreenArea> screens)
    {
        var middle = bottom - height / 2;
        var screen = screens.MinBy(area =>
            Math.Pow(center - Math.Clamp(center, area.Left, area.Right), 2)
            + Math.Pow(middle - Math.Clamp(middle, area.Top, area.Bottom), 2));
        var visibleHeight = Math.Min(MinimumVisibleHeight, height);
        return new OverlayPlacement(
            Math.Clamp(center, screen.Left, screen.Right),
            Math.Clamp(bottom, screen.Top + visibleHeight, screen.Bottom + height - visibleHeight));
    }

    private static OverlaySpot Fit(double center, double bottom, double width, ScreenArea screen)
    {
        var available = screen.Right - screen.Left - 2 * EdgeMargin;
        var half = Math.Min(width, available) / 2;
        return new OverlaySpot(
            Math.Clamp(center, screen.Left + EdgeMargin + half, screen.Right - EdgeMargin - half),
            bottom,
            available);
    }
}

/// <summary>Keeps the overlay's position between runs.</summary>
public sealed class OverlayPlacementStore
{
    private readonly string _path;

    public OverlayPlacementStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppleMusicDesktopLyrics",
            "placement.json");
    }

    /// <param name="formerWidth">The width of the overlay when the user still set it.
    /// Until version 1.12 the left edge was saved instead of the center.</param>
    public OverlayPlacement? Load(Func<double> formerWidth)
    {
        try
        {
            if (!File.Exists(_path)
                || JsonSerializer.Deserialize<SavedPlacement>(File.ReadAllText(_path)) is not { Bottom: { } bottom } saved)
            {
                return null;
            }

            if (saved.Center is { } center)
            {
                return new OverlayPlacement(center, bottom);
            }

            if (saved.Left is not { } left)
            {
                return null;
            }

            var placement = new OverlayPlacement(left + formerWidth() / 2, bottom);
            Save(placement);
            return placement;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            return null;
        }
    }

    /// <summary>Failing to save is not worth interrupting the user for.</summary>
    public void Save(OverlayPlacement? placement)
    {
        try
        {
            if (placement is null)
            {
                File.Delete(_path);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporaryPath = _path + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(placement));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record SavedPlacement(double? Center, double? Left, double? Bottom);
}

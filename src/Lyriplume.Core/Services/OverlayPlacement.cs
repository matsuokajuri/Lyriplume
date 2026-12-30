using System.Text.Json;

namespace Lyriplume.Core.Services;

public readonly record struct ScreenArea(double Left, double Top, double Right, double Bottom);

/// <summary>A screen, and the part of it that the taskbar leaves free.</summary>
public readonly record struct OverlayScreen(ScreenArea Bounds, ScreenArea WorkArea);

/// <summary>The heights on a screen that the overlay can be aligned with.</summary>
public enum OverlayAlignment
{
    /// <summary>Wherever it was dropped.</summary>
    None,
    Top,
    Middle,
    Bottom
}

/// <summary>Where to show the overlay, and how wide it can be there.</summary>
public readonly record struct OverlaySpot(double Center, double Bottom, double AvailableWidth);

/// <summary>
/// Where the user put the overlay. Its size depends on the lyrics: it grows to both
/// sides from its center and upwards from its bottom edge.
/// </summary>
/// <param name="Alignment">Unless it is None, the overlay stays there whatever its
/// height, and <paramref name="Bottom"/> only tells which screen it is on.</param>
public sealed record OverlayPlacement(
    double Center, double Bottom, OverlayAlignment Alignment = OverlayAlignment.None)
{
    private const double DefaultBottomMargin = 38;
    private const double EdgeMargin = 8;
    // So close to a middle line of the screen the overlay is drawn to it.
    private const double SnapDistance = 12;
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
        IReadOnlyList<OverlayScreen> screens,
        ScreenArea primaryWorkArea)
    {
        if (saved is not null && FindScreen(saved, height, screens) is { } screen)
        {
            return Fit(saved.Center, saved.BottomOn(screen, height), width, screen.Bounds);
        }

        var initial = Initial(primaryWorkArea);
        return Fit(initial.Center, initial.Bottom, width, primaryWorkArea);
    }

    /// <summary>The overlay aligned with the height of the screen it is on now. It stays
    /// where it is from left to right.</summary>
    public static OverlayPlacement Align(
        OverlayPlacement? saved,
        OverlayAlignment alignment,
        double height,
        IReadOnlyList<OverlayScreen> screens,
        ScreenArea primaryWorkArea)
    {
        var (placement, screen) = Current(saved, height, screens, primaryWorkArea);
        var aligned = placement with { Alignment = alignment };
        return aligned with { Bottom = aligned.BottomOn(screen, height) };
    }

    /// <summary>The overlay in the middle between the sides of its screen, at the height
    /// where it is.</summary>
    public static OverlayPlacement CenterHorizontally(
        OverlayPlacement? saved,
        double height,
        IReadOnlyList<OverlayScreen> screens,
        ScreenArea primaryWorkArea)
    {
        var (placement, screen) = Current(saved, height, screens, primaryWorkArea);
        return placement with { Center = (screen.WorkArea.Left + screen.WorkArea.Right) / 2 };
    }

    /// <summary>This placement on the middle lines of its screen, if it is close to them.
    /// They are the ones that the overlay can also be put on from the settings.</summary>
    public OverlayPlacement SnapToMiddle(double height, IReadOnlyList<OverlayScreen> screens)
    {
        if (FindScreen(this, height, screens) is not { } screen)
        {
            return this;
        }

        var snapped = this;
        var center = (screen.WorkArea.Left + screen.WorkArea.Right) / 2;
        if (Math.Abs(Center - center) <= SnapDistance)
        {
            snapped = snapped with { Center = center };
        }

        var middle = this with { Alignment = OverlayAlignment.Middle };
        var bottom = middle.BottomOn(screen, height);
        return Math.Abs(Bottom - bottom) <= SnapDistance
            ? snapped with { Bottom = bottom, Alignment = OverlayAlignment.Middle }
            : snapped;
    }

    private static OverlayPlacement Initial(ScreenArea primaryWorkArea) => new(
        (primaryWorkArea.Left + primaryWorkArea.Right) / 2,
        primaryWorkArea.Bottom - DefaultBottomMargin);

    private static (OverlayPlacement Placement, OverlayScreen Screen) Current(
        OverlayPlacement? saved,
        double height,
        IReadOnlyList<OverlayScreen> screens,
        ScreenArea primaryWorkArea)
    {
        if (saved is not null && FindScreen(saved, height, screens) is { } own)
        {
            return (saved, own);
        }

        var initial = Initial(primaryWorkArea);
        return (initial, FindScreen(initial, height, screens) ?? new OverlayScreen(primaryWorkArea, primaryWorkArea));
    }

    private static OverlayScreen? FindScreen(
        OverlayPlacement placement, double height, IReadOnlyList<OverlayScreen> screens)
    {
        var visibleHeight = Math.Min(MinimumVisibleHeight, height);
        foreach (var screen in screens)
        {
            var bounds = screen.Bounds;
            if (placement.Center >= bounds.Left
                && placement.Center <= bounds.Right
                && placement.Bottom >= bounds.Top + visibleHeight
                && placement.Bottom <= bounds.Bottom + height - visibleHeight)
            {
                return screen;
            }
        }

        return null;
    }

    private double BottomOn(OverlayScreen screen, double height) => Alignment switch
    {
        OverlayAlignment.Top => screen.WorkArea.Top + EdgeMargin + height,
        OverlayAlignment.Middle => (screen.WorkArea.Top + screen.WorkArea.Bottom + height) / 2,
        OverlayAlignment.Bottom => screen.WorkArea.Bottom - EdgeMargin,
        _ => Bottom
    };

    /// <summary>The placement of an overlay that was dropped here. It stays on the
    /// nearest screen.</summary>
    public static OverlayPlacement Drop(
        double center,
        double bottom,
        double height,
        IReadOnlyList<OverlayScreen> screens)
    {
        var middle = bottom - height / 2;
        var screen = screens.Select(screen => screen.Bounds).MinBy(area =>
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
        _path = path ?? UserData.PathOf("placement.json");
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
                return new OverlayPlacement(center, bottom, saved.Alignment);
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

    private sealed record SavedPlacement(
        double? Center, double? Left, double? Bottom, OverlayAlignment Alignment = OverlayAlignment.None);
}

using System.Text.Json;

namespace AppleMusicDesktopLyrics.Core.Services;

public readonly record struct ScreenArea(double Left, double Top, double Right, double Bottom);

/// <summary>
/// Where the user put the overlay. The bottom edge is kept rather than the top:
/// the overlay's height depends on font size and furigana and grows upwards.
/// </summary>
public sealed record OverlayPlacement(double Left, double Bottom)
{
    private const double DefaultBottomMargin = 38;
    // So much of the overlay has to be on a screen to be found and dragged.
    private const double MinimumVisibleWidth = 160;
    private const double MinimumVisibleHeight = 60;

    /// <summary>
    /// The position to show the overlay at: the saved one while it is on one of
    /// the screens, otherwise the bottom centre of the primary screen. A position
    /// on a screen that is gone stays saved for when the screen is back.
    /// </summary>
    public static (double Left, double Top) Resolve(
        OverlayPlacement? saved,
        double width,
        double height,
        IEnumerable<ScreenArea> screens,
        ScreenArea primaryWorkArea)
    {
        if (saved is not null
            && double.IsFinite(saved.Left)
            && double.IsFinite(saved.Bottom)
            && screens.Any(screen => IsReachable(saved, width, height, screen)))
        {
            return (saved.Left, saved.Bottom - height);
        }

        return (
            primaryWorkArea.Left + (primaryWorkArea.Right - primaryWorkArea.Left - width) / 2,
            primaryWorkArea.Bottom - height - DefaultBottomMargin);
    }

    private static bool IsReachable(
        OverlayPlacement saved,
        double width,
        double height,
        ScreenArea screen) =>
        Math.Min(saved.Left + width, screen.Right) - Math.Max(saved.Left, screen.Left)
            >= Math.Min(MinimumVisibleWidth, width)
        && Math.Min(saved.Bottom, screen.Bottom) - Math.Max(saved.Bottom - height, screen.Top)
            >= Math.Min(MinimumVisibleHeight, height);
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

    public OverlayPlacement? Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<OverlayPlacement>(File.ReadAllText(_path))
                : null;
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
}

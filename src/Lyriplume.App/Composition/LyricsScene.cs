using System.Numerics;
using System.Windows;
using System.Windows.Interop;
using Lyriplume.Core.Services;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Color = System.Windows.Media.Color;
using Matrix = System.Windows.Media.Matrix;

namespace Lyriplume.App.Composition;

/// <summary>
/// The lyrics as the compositor of Windows shows them, over the content of a window. The
/// program draws the letters once and says how they move; the graphics card does the rest,
/// at the pace of the screen.
/// </summary>
internal sealed class LyricsScene : IDisposable
{
    private readonly DesktopWindowTarget _target;
    private readonly ContainerVisual _root;
    private readonly ContainerVisual _viewport;
    private readonly ContainerVisual _lines;
    private readonly InsetClip _clip;
    private readonly CompositionEasingFunction _linear;
    private (Rect Viewport, Rect Clip, Matrix Turn) _place;

    private LyricsScene(CompositionDevice device, nint window, double pixelsPerDip)
    {
        Device = device;
        PixelsPerDip = pixelsPerDip;
        _target = device.CreateTarget(window);
        _root = Compositor.CreateContainerVisual();
        _root.Scale = new Vector3((float)pixelsPerDip, (float)pixelsPerDip, 1);
        _viewport = Compositor.CreateContainerVisual();
        _clip = Compositor.CreateInsetClip();
        _viewport.Clip = _clip;
        _lines = Compositor.CreateContainerVisual();
        _viewport.Children.InsertAtTop(_lines);
        _root.Children.InsertAtTop(_viewport);
        _target.Root = _root;
        AtTheEnd = Compositor.CreateStepEasingFunction(1);
        _linear = Compositor.CreateLinearEasingFunction();
        // As in RetainedLyricsControl.CreateOpacityAnimation.
        Ease = Compositor.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1));
    }

    public CompositionDevice Device { get; }
    public Compositor Compositor => Device.Compositor;
    public double PixelsPerDip { get; }
    public CompositionEasingFunction Ease { get; }

    /// <summary>Keeps the former value until the time of the new one.</summary>
    public CompositionEasingFunction AtTheEnd { get; }

    public bool IsVisible
    {
        get => _root.IsVisible;
        set => _root.IsVisible = value;
    }

    /// <returns>Null where Windows cannot do it.</returns>
    public static LyricsScene? TryCreate(Window window)
    {
        CompositionDevice? device = null;
        try
        {
            device = new CompositionDevice();
            return new LyricsScene(
                device,
                new WindowInteropHelper(window).EnsureHandle(),
                System.Windows.Media.VisualTreeHelper.GetDpi(window).PixelsPerDip);
        }
        catch (Exception exception)
        {
            PlaybackDiagnostics.Write("ui.scene-error", new { type = exception.GetType().FullName, exception.Message });
            device?.Dispose();
            return null;
        }
    }

    /// <param name="viewport">Where the lyrics are in the window.</param>
    /// <param name="clip">What is seen of them, in the viewport.</param>
    /// <param name="turn">From the lines to the viewport.</param>
    public void Place(Rect viewport, Rect clip, Matrix turn)
    {
        if ((viewport, clip, turn) == _place)
        {
            return;
        }

        _place = (viewport, clip, turn);
        _viewport.Offset = new Vector3((float)viewport.X, (float)viewport.Y, 0);
        _viewport.Size = new Vector2((float)viewport.Width, (float)viewport.Height);
        _clip.LeftInset = (float)clip.Left;
        _clip.TopInset = (float)clip.Top;
        _clip.RightInset = (float)(viewport.Width - clip.Right);
        _clip.BottomInset = (float)(viewport.Height - clip.Bottom);
        _lines.TransformMatrix = new Matrix4x4(new Matrix3x2(
            (float)turn.M11, (float)turn.M12, (float)turn.M21, (float)turn.M22, (float)turn.OffsetX, (float)turn.OffsetY));
    }

    public void Add(LineScene line) => _lines.Children.InsertAtTop(line.Visual);

    public void Remove(LineScene line) => _lines.Children.Remove(line.Visual);

    public SpriteVisual CreateSprite(CompositionBrush brush, Rect place)
    {
        var sprite = Compositor.CreateSpriteVisual();
        sprite.Brush = brush;
        sprite.Offset = new Vector3((float)place.X, (float)place.Y, 0);
        sprite.Size = new Vector2((float)place.Width, (float)place.Height);
        return sprite;
    }

    public CompositionMaskBrush CreateMasked(CompositionBrush source, CompositionBrush mask)
    {
        var brush = Compositor.CreateMaskBrush();
        brush.Source = source;
        brush.Mask = mask;
        return brush;
    }

    /// <summary>From one color to another along a line, between two places.</summary>
    public CompositionLinearGradientBrush CreateGradient(Color from, Color to)
    {
        var brush = Compositor.CreateLinearGradientBrush();
        brush.MappingMode = CompositionMappingMode.Absolute;
        brush.ColorStops.Add(Compositor.CreateColorGradientStop(0, Convert(from)));
        brush.ColorStops.Add(Compositor.CreateColorGradientStop(1, Convert(to)));
        return brush;
    }

    public static Windows.UI.Color Convert(Color color) =>
        Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);

    /// <summary>Moves a value along a track that begins now.</summary>
    public void Animate(CompositionObject target, string property, Track track, Action<float> set)
    {
        if (track.CreateAnimation(Compositor, _linear) is { } animation)
        {
            using (animation)
            {
                target.StartAnimation(property, animation);
            }
        }
        else
        {
            target.StopAnimation(property);
            set((float)track.Points[0].Value);
        }
    }

    public void Dispose()
    {
        _target.Root = null;
        _target.Dispose();
        _root.Dispose();
        Device.Dispose();
    }
}

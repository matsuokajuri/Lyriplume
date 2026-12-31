using System.Numerics;
using System.Windows;
using System.Windows.Media;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;
using Windows.UI.Composition;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ContainerVisual = Windows.UI.Composition.ContainerVisual;
using Size = System.Windows.Size;
using Vector = System.Windows.Vector;

namespace Lyriplume.App.Composition;

/// <summary>The parts of a line that fade on their own.</summary>
internal enum LineLayer
{
    /// <summary>The line as the current one.</summary>
    Highlight,

    /// <summary>As the next one. Only for a line without word timing.</summary>
    Secondary,

    /// <summary>The light on its words.</summary>
    Glow,
    Dots
}

/// <summary>
/// One line in a <see cref="LyricsScene"/>. It looks and moves like the
/// <see cref="KaraokeTextControl"/>s and the <see cref="InterludeDotsControl"/> it is made
/// from, which also lay it out.
/// Only what is quick, a line that moves or fades, is an animation of Windows. While there is
/// one, Windows draws the screen anew as often as it can show it, up to several hundred times
/// a second, and that costs much more than the lyrics. The words move slowly: a few dozen
/// steps a second, all at once, look the same.
/// </summary>
internal sealed class LineScene : IDisposable
{
    // Pixels of the pictures for each one of the screen, for letters that are sharp between
    // two pixels too.
    private const double Detail = 2;
    // From here on a smaller line has pictures of its own.
    private const double SmallScale = 0.85;
    // Around a line that is drawn as a whole: outlines, shadow, letters that swell.
    private const double Room = 24;

    private readonly LyricsScene _scene;
    private readonly KaraokeTextControl _text;
    private readonly InterludeDotsControl? _dots;
    private readonly Dictionary<LineLayer, ContainerVisual> _layers = [];
    private readonly List<IDisposable> _pictures = [];
    private readonly LineShape? _shape;
    private readonly PieceScene[] _pieces = [];
    // For a line shown smaller as the next one: all of it at once.
    private ContainerVisual? _small;
    private ContainerVisual? _full;
    // Where the opacity of the words changes, if it does.
    private CompositionLinearGradientBrush? _opacity;
    private (double From, double To)? _opacityEdges;
    private ContainerVisual? _dotGroup;
    private readonly List<SpriteVisual>[] _litDots = [[], [], []];
    private InterludeState? _dotState;
    private bool _isSung;

    /// <param name="size">Of the line, with a margin at both ends of the text.</param>
    /// <param name="previewScale">The size of the next line.</param>
    public LineScene(
        LyricsScene scene,
        KaraokeTextControl text,
        KaraokeTextControl? secondary,
        InterludeDotsControl? dots,
        Size size,
        double margin,
        double previewScale)
    {
        (_scene, _text, _dots) = (scene, text, dots);
        Visual = Compositor.CreateContainerVisual();
        Visual.Size = new Vector2((float)size.Width, (float)size.Height);
        Visual.CenterPoint = new Vector3((float)size.Width / 2, (float)size.Height / 2, 0);
        try
        {
            var room = new Size(Math.Max(0, size.Width - 2 * margin), size.Height);
            _shape = text.GetShape(room);
            if (_shape is not null)
            {
                var density = Detail * scene.PixelsPerDip * Math.Max(1, previewScale);
                var smallDensity = previewScale < SmallScale ? Detail * scene.PixelsPerDip * previewScale : 0;
                if (text.HasWordTiming)
                {
                    _pieces = [.. _shape.Pieces.Select(piece => new PieceScene(Draw(piece, density, text.WordMotionEnabled)))];
                    BuildWords(margin, room, smallDensity);
                }
                else
                {
                    BuildLine(secondary, margin, density, smallDensity);
                }
            }

            if (dots is not null)
            {
                BuildDots(dots, size);
            }

            Rest();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public ContainerVisual Visual { get; }

    private Compositor Compositor => _scene.Compositor;

    /// <param name="isPreview">Whether the line is shown as the next one.</param>
    public void Place(double y, double scale, bool isPreview)
    {
        Visual.StopAnimation("Offset.Y");
        Visual.StopAnimation("Scale.X");
        Visual.StopAnimation("Scale.Y");
        Visual.Offset = new Vector3(0, (float)y, 0);
        Visual.Scale = new Vector3((float)scale, (float)scale, 1);
        ShowSmall(isPreview, 0);
    }

    /// <param name="isPreview">Whether it is the next one at the end.</param>
    public void Move(Track y, Track scale, bool isPreview)
    {
        ShowSmall(false, 0);
        _scene.Animate(Visual, "Offset.Y", y, value => Visual.Offset = new Vector3(0, value, 0));
        _scene.Animate(Visual, "Scale.X", scale, value => Visual.Scale = new Vector3(value, Visual.Scale.Y, 1));
        _scene.Animate(Visual, "Scale.Y", scale, value => Visual.Scale = new Vector3(Visual.Scale.X, value, 1));
        if (isPreview)
        {
            ShowSmall(true, scale.Points[^1].Time);
        }
    }

    /// <param name="duration">Null to change it at once.</param>
    public void Fade(LineLayer layer, double opacity, TimeSpan? duration)
    {
        if (!_layers.TryGetValue(layer, out var visual))
        {
            return;
        }

        if (duration is not { } time)
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = (float)opacity;
            return;
        }

        using var animation = Compositor.CreateScalarKeyFrameAnimation();
        animation.Duration = time;
        // From what it is now.
        animation.InsertKeyFrame(1, (float)opacity, _scene.Ease);
        visual.StartAnimation("Opacity", animation);
    }

    /// <summary>Shows nothing sung.</summary>
    public void Rest()
    {
        _isSung = false;
        foreach (var piece in _pieces)
        {
            Set(piece, new PieceState(0, 1, 0, 0, double.NegativeInfinity, 0, double.NegativeInfinity));
        }

        SetOpacity(double.NegativeInfinity, 0);
        ShowDots(new InterludeState(1, 1, 0, 0, 0));
    }

    /// <summary>Shows the whole line as sung.</summary>
    public void Complete()
    {
        _isSung = true;
        var rise = _text.WordMotionEnabled ? RiseDistance : 0;
        foreach (var piece in _pieces)
        {
            // The line is leaving. A word that still swells or glows fades with it.
            Set(piece, piece.State with { Rise = rise, Edge = double.PositiveInfinity, Feather = 0 });
        }

        SetOpacity(double.PositiveInfinity, 0);
    }

    /// <summary>Shows the line as it is at a position.</summary>
    /// <returns>Whether anything is still to change.</returns>
    public bool Reveal(TimeSpan position)
    {
        if (_dots is not null)
        {
            ShowDots(InterludeMotion.Evaluate(_dots.Start, _dots.End, position));
            return position < _dots.End;
        }

        if (_pieces.Length == 0)
        {
            return false;
        }

        if (_isSung)
        {
            // Back to a line that was over.
            Rest();
        }

        var (x, feather) = EdgeAt(position);
        SetOpacity(x, feather);
        foreach (var piece in _pieces)
        {
            Set(piece, StateAt(piece, position, x, feather));
        }

        return position < _text.MotionEnd;
    }

    public void Dispose()
    {
        Visual.Dispose();
        foreach (var picture in _pictures)
        {
            picture.Dispose();
        }
    }

    private double RiseDistance => _text.FontSize * KaraokeTextControl.RiseRatio;

    private static Color ColorOf(Brush brush) => (brush as SolidColorBrush)?.Color ?? Colors.White;

    private LetterPictures Draw(PieceShape piece, double density, bool hasFocus)
    {
        var pictures = new LetterPictures(_scene.Device, piece, _text, _shape!.Fit, density, _scene.PixelsPerDip, hasFocus);
        _pictures.Add(pictures);
        return pictures;
    }

    private ContainerVisual CreateLayer(LineLayer layer)
    {
        var visual = Compositor.CreateContainerVisual();
        visual.Opacity = 0;
        Visual.Children.InsertAtTop(visual);
        _layers[layer] = visual;
        return visual;
    }

    // In the coordinates of the shape.
    private ContainerVisual CreateContent(ContainerVisual parent, double x, double y = 0)
    {
        var content = Compositor.CreateContainerVisual();
        content.Offset = new Vector3((float)x, (float)y, 0);
        content.Scale = new Vector3((float)_shape!.Fit, (float)_shape.Fit, 1);
        parent.Children.InsertAtTop(content);
        return content;
    }

    private void BuildLine(KaraokeTextControl? secondary, double margin, double density, double smallDensity)
    {
        var pieces = _shape!.Pieces.Select(piece => Draw(piece, density, false)).ToArray();
        if (secondary is not null)
        {
            var layer = CreateLayer(LineLayer.Secondary);
            _full = CreateContent(layer, margin);
            AddLetters(_full, pieces, ColorOf(secondary.BaseBrush));
            AddSmall(layer, margin, smallDensity, ColorOf(secondary.BaseBrush));
        }

        AddLetters(CreateContent(CreateLayer(LineLayer.Highlight), margin), pieces, ColorOf(_text.BaseBrush));
    }

    private void AddSmall(ContainerVisual layer, double margin, double density, Color color, double opacity = 1)
    {
        if (density > 0)
        {
            _small = CreateContent(layer, margin);
            _small.IsVisible = opacity > 0;
            AddLetters(_small, [.. _shape!.Pieces.Select(piece => Draw(piece, density, false))], color, opacity);
        }
    }

    private void AddLetters(ContainerVisual content, LetterPictures[] pieces, Color color, double opacity = 1)
    {
        if (opacity < 1)
        {
            // Of all of it together.
            var group = Compositor.CreateContainerVisual();
            group.Opacity = (float)opacity;
            content.Children.InsertAtTop(group);
            content = group;
        }

        foreach (var pictures in pieces.Where(pictures => pictures.Shadow is not null))
        {
            content.Children.InsertAtTop(CreateShadow(pictures));
        }

        var brush = Compositor.CreateColorBrush(LyricsScene.Convert(color));
        foreach (var pictures in pieces.Where(pictures => pictures.Fill is not null))
        {
            content.Children.InsertAtTop(_scene.CreateSprite(
                _scene.CreateMasked(brush, pictures.Fill!.CreateBrush(Compositor)), pictures.Fill.Place));
            if (pictures.Stroke is { } stroke)
            {
                content.Children.InsertAtTop(CreateStroke(stroke, out _));
            }
        }
    }

    private SpriteVisual CreateStroke(Picture stroke, out CompositionSurfaceBrush mask)
    {
        mask = stroke.CreateBrush(Compositor);
        return _scene.CreateSprite(
            _scene.CreateMasked(Compositor.CreateColorBrush(LyricsScene.Convert(ColorOf(_text.StrokeBrush))), mask), stroke.Place);
    }

    private SpriteVisual CreateShadow(LetterPictures pictures)
    {
        var look = _text.Shadow!;
        var angle = look.Direction * Math.PI / 180;
        var place = pictures.Shadow!.Place;
        place.Offset(
            Math.Cos(angle) * look.ShadowDepth / _shape!.Fit, -Math.Sin(angle) * look.ShadowDepth / _shape.Fit);
        var color = look.Color;
        color.A = (byte)Math.Round(255 * look.Opacity);
        return _scene.CreateSprite(
            _scene.CreateMasked(
                Compositor.CreateColorBrush(LyricsScene.Convert(color)), pictures.Shadow.CreateBrush(Compositor)),
            place);
    }

    private void BuildWords(double margin, Size room, double smallDensity)
    {
        var layer = CreateLayer(LineLayer.Highlight);
        var sung = ColorOf(_text.BaseBrush);
        var (unsung, unsungOpacity) = _text.UnsungLook;
        _full = CreateContent(layer, margin);
        var words = _full;
        if (_text.SungOpacity < 1 || unsungOpacity < 1)
        {
            // The opacity is that of all of it together, so it is drawn as a whole first.
            layer.Children.Remove(_full);
            _full = CreateFading(margin, room, unsungOpacity, out words);
            layer.Children.InsertAtTop(_full);
        }

        AddSmall(layer, margin, smallDensity, unsung, unsungOpacity);
        var shadows = Compositor.CreateContainerVisual();
        words.Children.InsertAtTop(shadows);
        var glow = CreateContent(CreateLayer(LineLayer.Glow), margin);
        foreach (var piece in _pieces)
        {
            if (piece.Pictures.Fill is not { } fill)
            {
                continue;
            }

            if (piece.Pictures.Shadow is not null)
            {
                piece.Shadow = Add(piece, shadows);
                piece.Shadow.Children.InsertAtTop(CreateShadow(piece.Pictures));
            }

            piece.Text = Add(piece, words);
            piece.Fill = _scene.CreateGradient(sung, unsung);
            piece.FillMask = fill.CreateBrush(Compositor);
            piece.Text.Children.InsertAtTop(_scene.CreateSprite(_scene.CreateMasked(piece.Fill, piece.FillMask), fill.Place));
            if (piece.Pictures.Stroke is { } stroke)
            {
                piece.Text.Children.InsertAtTop(CreateStroke(stroke, out var mask));
                piece.StrokeMask = mask;
            }

            if (_text.WordMotionEnabled)
            {
                AddGlow(piece, glow, sung);
            }
        }

        ContainerVisual Add(PieceScene piece, ContainerVisual parent)
        {
            var visual = Compositor.CreateContainerVisual();
            var center = piece.Pictures.Shape.Center;
            visual.CenterPoint = new Vector3((float)center.X, (float)center.Y, 0);
            parent.Children.InsertAtTop(visual);
            return visual;
        }

        void AddGlow(PieceScene piece, ContainerVisual parent, Color color)
        {
            var haze = piece.Pictures.CreateHaze(color, _text.FontSize);
            _pictures.Add(haze);
            piece.Glow = Add(piece, parent);
            piece.HazeLeft = haze.Place.X;
            piece.Haze = _scene.CreateGradient(Colors.White, Color.FromArgb(0, 255, 255, 255));
            piece.Glow.Children.InsertAtTop(_scene.CreateSprite(
                _scene.CreateMasked(haze.CreateBrush(Compositor), piece.Haze), haze.Place));
            var white = WordGlow.Mix(color, WordGlow.CoreWhite);
            piece.Core = _scene.CreateGradient(
                Color.FromArgb((byte)Math.Round(255 * WordGlow.CoreOpacity), white.R, white.G, white.B),
                Color.FromArgb(0, white.R, white.G, white.B));
            piece.Glow.Children.InsertAtTop(_scene.CreateSprite(
                _scene.CreateMasked(piece.Core, piece.Pictures.Fill!.CreateBrush(Compositor)), piece.Pictures.Fill.Place));
        }
    }

    /// <summary>Shows what is put into <paramref name="content"/> with the opacity of the
    /// sung and of the other words.</summary>
    private ContainerVisual CreateFading(double margin, Size room, double unsungOpacity, out ContainerVisual content)
    {
        var detail = (float)(Detail * _scene.PixelsPerDip);
        var size = new Vector2((float)(room.Width + 2 * Room), (float)(room.Height + 2 * Room));
        var whole = Compositor.CreateContainerVisual();
        whole.Size = size * detail;
        var enlarged = Compositor.CreateContainerVisual();
        enlarged.Scale = new Vector3(detail, detail, 1);
        whole.Children.InsertAtTop(enlarged);
        content = CreateContent(enlarged, Room, Room);
        var surface = Compositor.CreateVisualSurface();
        surface.SourceVisual = whole;
        surface.SourceSize = whole.Size;
        var picture = Compositor.CreateSurfaceBrush(surface);
        picture.Stretch = CompositionStretch.Fill;
        _opacity = _scene.CreateGradient(
            Color.FromArgb((byte)Math.Round(255 * _text.SungOpacity), 0, 0, 0),
            Color.FromArgb((byte)Math.Round(255 * unsungOpacity), 0, 0, 0));
        var fading = Compositor.CreateContainerVisual();
        fading.Children.InsertAtTop(_scene.CreateSprite(
            _scene.CreateMasked(picture, _opacity), new Rect(margin - Room, -Room, size.X, size.Y)));
        return fading;
    }

    private void ShowSmall(bool isSmall, double seconds)
    {
        if (_small is null || _full is null)
        {
            return;
        }

        Show(_small, isSmall);
        Show(_full, !isSmall);

        void Show(ContainerVisual visual, bool isShown)
        {
            visual.StopAnimation("Opacity");
            if (seconds <= 0)
            {
                visual.Opacity = isShown ? 1 : 0;
                return;
            }

            using var animation = Compositor.CreateScalarKeyFrameAnimation();
            animation.Duration = TimeSpan.FromSeconds(seconds);
            animation.InsertKeyFrame(0, isShown ? 0 : 1);
            animation.InsertKeyFrame(1, isShown ? 1 : 0, _scene.AtTheEnd);
            visual.StartAnimation("Opacity", animation);
        }
    }

    // ---- Words ----

    /// <summary>Where the sung part ends in the line, and half the width of its soft edge.</summary>
    private (double X, double Feather) EdgeAt(TimeSpan position)
    {
        var (x, softness) = _shape is null || _text.Words is null
            ? (double.NegativeInfinity, 0)
            : WordReveal.Reveal(_text.Words, _shape.WordBounds, position) ?? (double.NegativeInfinity, 0);
        return (x, Math.Max(0.5, _text.RevealFeather * softness));
    }

    private PieceState StateAt(PieceScene piece, TimeSpan position, double x, double feather)
    {
        var (rise, emphasis, glow) = _text.WordMotionEnabled
            ? WordMotion.Evaluate(_text.Words!, piece.Pictures.Shape.Piece!, position)
            : (0, 0, 0);
        var fit = _shape!.Fit;
        return new PieceState(
            rise * RiseDistance,
            1 + KaraokeTextControl.SwellScale * emphasis,
            (int)Math.Round(emphasis * (LetterPictures.FocusLevels - 1)),
            glow,
            x / fit,
            feather / fit,
            WordGlow.LightEdge(piece.Pictures.Bounds, x / fit, _text.RevealFeather / fit, _text.FontSize));
    }

    // In the picture of the letters. No farther from them than it takes for one color.
    private (double From, double To) FillEdges(PieceScene piece, double edge, double feather)
    {
        var (left, right) = piece.Extent(_text.StrokeThickness);
        edge = Math.Clamp(edge, left - feather - 1, right + feather + 1) - piece.Pictures.Fill!.Place.X;
        return (edge - feather, edge + feather);
    }

    private (double From, double To) LightEdges(PieceScene piece, double edge)
    {
        var feather = _text.RevealFeather / _shape!.Fit;
        var reach = (WordGlow.FarRadius + WordGlow.FarThickness) * _text.FontSize + feather + 1;
        var bounds = piece.Pictures.Bounds;
        edge = Math.Clamp(edge, bounds.Left - reach, bounds.Right + reach) - piece.Pictures.Fill!.Place.X;
        return (edge - feather, edge + feather);
    }

    private static void SetGradient(CompositionLinearGradientBrush brush, double from, double to)
    {
        brush.StartPoint = new Vector2((float)from, 0);
        brush.EndPoint = new Vector2((float)to, 0);
    }

    private void Set(PieceScene piece, PieceState state)
    {
        var (former, isFirst) = (piece.State, piece.IsNew);
        (piece.State, piece.IsNew) = (state, false);
        if (piece.Text is null)
        {
            return;
        }

        // Changes too small to see do not cost anything. They add up until they are not.
        if (isFirst || Math.Abs(state.Rise - former.Rise) >= 0.03 || Math.Abs(state.Scale - former.Scale) >= 0.0005)
        {
            foreach (var visual in piece.Moving)
            {
                visual.Offset = new Vector3(0, (float)-state.Rise, 0);
                visual.Scale = new Vector3((float)state.Scale, (float)state.Scale, 1);
            }
        }
        else
        {
            piece.State = piece.State with { Rise = former.Rise, Scale = former.Scale };
        }

        if (isFirst || state.Focus != former.Focus)
        {
            foreach (var (mask, picture) in piece.Masks)
            {
                mask.Offset = new Vector2(0, picture.OffsetOf(state.Focus));
            }
        }

        var fill = FillEdges(piece, state.Edge, Math.Max(0.5, state.Feather));
        if (HasMoved(fill, piece.FillEdges))
        {
            piece.FillEdges = fill;
            SetGradient(piece.Fill!, fill.From, fill.To);
        }

        if (piece.Glow is not { } glow)
        {
            return;
        }

        if (isFirst || Math.Abs(state.Glow - former.Glow) >= 0.004 || (state.Glow == 0 && former.Glow > 0))
        {
            glow.Opacity = (float)state.Glow;
            glow.IsVisible = state.Glow > 0;
        }
        else
        {
            piece.State = piece.State with { Glow = former.Glow };
        }

        var light = LightEdges(piece, state.LightEdge);
        if (state.Glow > 0 && HasMoved(light, piece.LightEdges))
        {
            piece.LightEdges = light;
            SetGradient(piece.Core!, light.From, light.To);
            // The same, in the coordinates of the other picture.
            var shift = piece.Pictures.Fill!.Place.X - piece.HazeLeft;
            SetGradient(piece.Haze!, light.From + shift, light.To + shift);
        }
    }

    private static bool HasMoved((double From, double To) edges, (double From, double To)? former) =>
        former is not { } before
        || Math.Abs(edges.From - before.From) >= 0.3
        || Math.Abs(edges.To - before.To) >= 0.3;

    // ---- The opacity of the words, if the sung ones have another one ----

    private void SetOpacity(double edge, double feather)
    {
        if (_opacity is null)
        {
            return;
        }

        edge = Math.Clamp(edge, -2 * Room, Visual.Size.X + 2 * Room) + Room;
        feather = Math.Max(0.5, feather);
        var edges = (edge - feather, edge + feather);
        if (HasMoved(edges, _opacityEdges))
        {
            _opacityEdges = edges;
            SetGradient(_opacity, edges.Item1, edges.Item2);
        }
    }

    // ---- The dots of an interlude ----

    private void BuildDots(InterludeDotsControl dots, Size size)
    {
        var center = new System.Windows.Point(size.Width / 2, size.Height / 2);
        var radius = dots.FontSize * InterludeDotsControl.DiameterRatio / 2;
        var thickness = dots.Outline?.Thickness ?? 0;
        var density = Detail * _scene.PixelsPerDip;
        var group = Compositor.CreateContainerVisual();
        group.CenterPoint = new Vector3((float)center.X, (float)center.Y, 0);
        CreateLayer(LineLayer.Dots).Children.InsertAtTop(group);
        _dotGroup = group;
        // One dot is enough: they are all the same.
        var geometry = new EllipseGeometry(new System.Windows.Point(), radius, radius);
        var place = LetterRaster.PlaceOf(geometry.Bounds, thickness, density);
        var fill = Keep(Picture.Of(_scene.Device, LetterRaster.Mask(
            LetterRaster.Cover(place, density, context => LetterRaster.DrawFill(context, geometry)), place, density)));
        var stroke = thickness > 0
            ? Keep(Picture.Of(_scene.Device, LetterRaster.Mask(
                LetterRaster.Cover(place, density, context => context.DrawGeometry(
                    null, new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, thickness), geometry)), place, density)))
            : null;
        if (dots.Effect is System.Windows.Media.Effects.DropShadowEffect look)
        {
            var shadowDensity = _scene.PixelsPerDip;
            var shadowPlace = LetterRaster.PlaceOf(geometry.Bounds, thickness + look.BlurRadius, shadowDensity);
            var (width, _) = LetterRaster.SizeOf(shadowPlace, shadowDensity);
            var shadow = Keep(Picture.Of(_scene.Device, LetterRaster.Mask(
                LetterRaster.Blur(
                    LetterRaster.Cover(shadowPlace, shadowDensity, context => context.DrawGeometry(
                        System.Windows.Media.Brushes.White, dots.Outline, geometry)),
                    width,
                    look.BlurRadius * shadowDensity),
                shadowPlace,
                shadowDensity)));
            var angle = look.Direction * Math.PI / 180;
            var color = look.Color;
            color.A = (byte)Math.Round(255 * look.Opacity * dots.BaseOpacity);
            Add(shadow, color, new Vector(Math.Cos(angle) * look.ShadowDepth, -Math.Sin(angle) * look.ShadowDepth), 1);
        }

        Add(fill, ColorOf(dots.BaseBrush), default, dots.BaseOpacity);
        if (stroke is not null)
        {
            Add(stroke, ColorOf(dots.Outline!.Brush), default, dots.BaseOpacity);
        }

        foreach (var (picture, brush) in new[] { (fill, dots.HighlightBrush), (stroke, dots.Outline?.Brush) })
        {
            if (picture is not null)
            {
                var lit = Add(picture, ColorOf(brush!), default, 0);
                for (var index = 0; index < lit.Length; index++)
                {
                    _litDots[index].Add(lit[index]);
                }
            }
        }

        Picture Keep(Picture picture)
        {
            _pictures.Add(picture);
            return picture;
        }

        SpriteVisual[] Add(Picture picture, Color color, Vector offset, double opacity)
        {
            var brush = _scene.CreateMasked(
                Compositor.CreateColorBrush(LyricsScene.Convert(color)), picture.CreateBrush(Compositor));
            return [.. Enumerable.Range(-1, 3).Select(index =>
            {
                var at = picture.Place;
                at.Offset(center.X + index * dots.FontSize * InterludeDotsControl.SpacingRatio + offset.X, center.Y + offset.Y);
                var sprite = _scene.CreateSprite(brush, at);
                sprite.Opacity = (float)opacity;
                group.Children.InsertAtTop(sprite);
                return sprite;
            })];
        }
    }

    private static double[] LitOf(InterludeState state) => [state.First, state.Second, state.Third];

    private void ShowDots(InterludeState state)
    {
        if (_dotGroup is null || (_dotState is { } former && !Differs(former, state)))
        {
            return;
        }

        _dotState = state;
        _dotGroup.Scale = new Vector3((float)state.Scale, (float)state.Scale, 1);
        _dotGroup.Opacity = (float)state.Opacity;
        var lit = LitOf(state);
        for (var index = 0; index < lit.Length; index++)
        {
            foreach (var dot in _litDots[index])
            {
                dot.Opacity = (float)(lit[index] * _dots!.HighlightOpacity);
            }
        }

        // Interludes are long, and the dots move very little.
        static bool Differs(InterludeState one, InterludeState other) =>
            Math.Abs(one.Scale - other.Scale) >= 0.001
            || Math.Abs(one.Opacity - other.Opacity) >= 0.004
            || LitOf(one).Zip(LitOf(other)).Any(pair => Math.Abs(pair.First - pair.Second) >= 0.004)
            || (one != other && other.Opacity is 0 or 1 && LitOf(other).All(value => value is 0 or 1));
    }

    /// <param name="Focus">How far out of focus, as a level of the picture.</param>
    /// <param name="Edge">Where the sung part ends, in the coordinates of the shape.</param>
    /// <param name="Feather">Half the width of the soft edge there.</param>
    private readonly record struct PieceState(
        double Rise, double Scale, int Focus, double Glow, double Edge, double Feather, double LightEdge);

    private sealed class PieceScene(LetterPictures pictures)
    {
        public LetterPictures Pictures => pictures;
        public ContainerVisual? Text { get; set; }
        public ContainerVisual? Shadow { get; set; }
        public ContainerVisual? Glow { get; set; }
        public CompositionLinearGradientBrush? Fill { get; set; }
        public CompositionSurfaceBrush? FillMask { get; set; }
        public CompositionSurfaceBrush? StrokeMask { get; set; }
        public CompositionLinearGradientBrush? Haze { get; set; }
        public double HazeLeft { get; set; }
        public CompositionLinearGradientBrush? Core { get; set; }

        // What it shows.
        public bool IsNew { get; set; } = true;
        public PieceState State { get; set; }
        public (double From, double To)? FillEdges { get; set; }
        public (double From, double To)? LightEdges { get; set; }

        public IEnumerable<ContainerVisual> Moving =>
            new[] { Text, Shadow, Glow }.Where(visual => visual is not null)!;

        public IEnumerable<(CompositionSurfaceBrush Mask, Picture Picture)> Masks
        {
            get
            {
                if (pictures.Fill is { Levels: > 1 } fill && FillMask is not null)
                {
                    yield return (FillMask, fill);
                }

                if (pictures.Stroke is { Levels: > 1 } stroke && StrokeMask is not null)
                {
                    yield return (StrokeMask, stroke);
                }
            }
        }

        public (double Left, double Right) Extent(double thickness) =>
            (pictures.Bounds.Left - thickness, pictures.Bounds.Right + thickness);
    }
}

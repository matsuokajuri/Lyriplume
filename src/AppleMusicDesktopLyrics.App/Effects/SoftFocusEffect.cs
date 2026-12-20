using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AppleMusicDesktopLyrics.App;

/// <summary>
/// A very small blur that can grow from nothing without a step. The radius of WPF's own
/// blur changes in whole pixels, and does nothing at first.
/// </summary>
internal sealed class SoftFocusEffect : ShaderEffect
{
    private static readonly PixelShader Shader = LoadShader();

    private static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty(
        "Input", typeof(SoftFocusEffect), 0, SamplingMode.Bilinear);

    private static readonly DependencyProperty DistanceProperty = DependencyProperty.Register(
        "Distance", typeof(double), typeof(SoftFocusEffect), new UIPropertyMetadata(1d, PixelShaderConstantCallback(1)));

    private static readonly DependencyProperty ShareProperty = DependencyProperty.Register(
        "Share", typeof(double), typeof(SoftFocusEffect), new UIPropertyMetadata(0d, PixelShaderConstantCallback(2)));

    // What the samples can be spread at most, as they each have a third then.
    private static readonly double MostSpread = Math.Sqrt(2 / 3d);

    private readonly double _mostShare;

    /// <param name="radius">The standard deviation of the blur at its strongest, in
    /// pixels of the screen.</param>
    public SoftFocusEffect(double radius)
    {
        // Samples closer than a pixel would be the same one.
        var distance = Math.Max(1, radius / MostSpread);
        _mostShare = radius * radius / (2 * distance * distance);
        PixelShader = Shader;
        DdxUvDdyUvRegisterIndex = 0;
        SetValue(DistanceProperty, distance);
        // Room for the edges to spread into.
        PaddingLeft = PaddingTop = PaddingRight = PaddingBottom = Math.Ceiling(distance) + 1;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(DistanceProperty);
        UpdateShaderValue(ShareProperty);
    }

    /// <summary>How strong the blur is, from 0 to 1.</summary>
    public double Amount
    {
        get => (double)GetValue(ShareProperty) / _mostShare;
        set => SetValue(ShareProperty, value * _mostShare);
    }

    private static PixelShader LoadShader()
    {
        var shader = new PixelShader
        {
            UriSource = new Uri(
                "pack://application:,,,/AppleMusicDesktopLyrics.App;component/Effects/SoftFocus.ps", UriKind.Absolute)
        };
        shader.Freeze();
        return shader;
    }
}

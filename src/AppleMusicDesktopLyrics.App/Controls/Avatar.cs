using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Control = System.Windows.Controls.Control;

namespace AppleMusicDesktopLyrics.App.Controls;

/// <summary>A round picture of a person, or a figure while there is none.</summary>
public sealed class Avatar : Control
{
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture), typeof(ImageSource), typeof(Avatar), new PropertyMetadata(null, OnPictureChanged));

    public ImageSource? Picture
    {
        get => (ImageSource?)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    private static void OnPictureChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not null
            && SystemParameters.ClientAreaAnimation
            && ((Avatar)sender).GetTemplateChild("PART_Picture") is UIElement picture)
        {
            picture.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(250)) { FillBehavior = FillBehavior.Stop });
        }
    }
}

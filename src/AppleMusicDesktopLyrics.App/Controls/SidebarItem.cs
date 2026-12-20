using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Brush = System.Windows.Media.Brush;
using TabControl = System.Windows.Controls.TabControl;

namespace AppleMusicDesktopLyrics.App.Controls;

/// <summary>An entry of the sidebar with its page as content.</summary>
public sealed class SidebarItem : TabItem
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(SidebarItem));

    public static readonly DependencyProperty IconBackgroundProperty = DependencyProperty.Register(
        nameof(IconBackground), typeof(Brush), typeof(SidebarItem));

    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture), typeof(ImageSource), typeof(SidebarItem));

    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(string), typeof(SidebarItem));

    public static readonly DependencyProperty NeedsAttentionProperty = DependencyProperty.Register(
        nameof(NeedsAttention), typeof(bool), typeof(SidebarItem));

    /// <summary>A character of the icon font.</summary>
    public string? Icon
    {
        get => (string?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public Brush? IconBackground
    {
        get => (Brush?)GetValue(IconBackgroundProperty);
        set => SetValue(IconBackgroundProperty, value);
    }

    /// <summary>The picture of an account, instead of an icon.</summary>
    public ImageSource? Picture
    {
        get => (ImageSource?)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    /// <summary>A second line; an entry with one is larger.</summary>
    public string? Detail
    {
        get => (string?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    /// <summary>The second line says that something is wrong.</summary>
    public bool NeedsAttention
    {
        get => (bool)GetValue(NeedsAttentionProperty);
        set => SetValue(NeedsAttentionProperty, value);
    }
}

/// <summary>A window's entries on the left and the page of the chosen one on the
/// right. A page comes in with a short movement.</summary>
public sealed class Sidebar : TabControl
{
    protected override DependencyObject GetContainerForItemOverride() => new SidebarItem();

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (e.OriginalSource != this
            || !IsLoaded
            || !SystemParameters.ClientAreaAnimation
            || GetTemplateChild("PART_SelectedContentHost") is not UIElement page)
        {
            return;
        }

        var duration = TimeSpan.FromMilliseconds(220);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var movement = new TranslateTransform();
        page.RenderTransform = movement;
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = easing });
        movement.BeginAnimation(
            TranslateTransform.YProperty, new DoubleAnimation(8, 0, duration) { EasingFunction = easing });
    }
}

/// <summary>A page of settings: a title that stays, and what scrolls below it.</summary>
public sealed class SettingsPage : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(SettingsPage));

    public static readonly DependencyProperty IsScrolledProperty = DependencyProperty.Register(
        nameof(IsScrolled), typeof(bool), typeof(SettingsPage));

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Whether something has moved under the title, which then gets a line.</summary>
    public bool IsScrolled
    {
        get => (bool)GetValue(IsScrolledProperty);
        private set => SetValue(IsScrolledProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Scroll") is ScrollViewer scroll)
        {
            scroll.ScrollChanged += (_, _) => IsScrolled = scroll.VerticalOffset > 0;
        }
    }
}

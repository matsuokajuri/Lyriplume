using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AppleMusicDesktopLyrics.App;

internal sealed class WindowTransition
{
    private static readonly Duration OpenDuration = TimeSpan.FromMilliseconds(220);
    private static readonly Duration CloseDuration = TimeSpan.FromMilliseconds(150);

    private readonly Window _window;
    private readonly FrameworkElement _content;
    private readonly ScaleTransform _scale;
    private bool _hasLoaded;
    private bool _isClosing;
    private bool _allowClose;
    private bool? _pendingDialogResult;

    public WindowTransition(Window window, FrameworkElement content)
    {
        _window = window;
        _content = content;
        _scale = new ScaleTransform(0.965, 0.965);

        _content.Opacity = 0;
        _content.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
        _content.RenderTransform = _scale;
        _window.Loaded += OnLoaded;
        _window.Closing += OnClosing;
    }

    public void Close(bool? dialogResult = null)
    {
        if (_allowClose || _isClosing)
        {
            return;
        }

        _pendingDialogResult = dialogResult;
        if (!_hasLoaded)
        {
            CompleteClose();
            return;
        }

        BeginCloseAnimation();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hasLoaded = true;
        _content.CacheMode = new BitmapCache();

        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var opacityAnimation = new DoubleAnimation(0, 1, OpenDuration)
        {
            EasingFunction = easing
        };
        opacityAnimation.Completed += (_, _) =>
        {
            if (_isClosing)
            {
                return;
            }

            StopAnimationsAt(1, 1);
            _content.CacheMode = null;
        };

        _content.Opacity = 1;
        _scale.ScaleX = 1;
        _scale.ScaleY = 1;
        _content.BeginAnimation(UIElement.OpacityProperty, opacityAnimation);
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, CreateScaleAnimation(
            0.965,
            1,
            OpenDuration,
            easing));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, CreateScaleAnimation(
            0.965,
            1,
            OpenDuration,
            easing));
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        if (!_hasLoaded)
        {
            _allowClose = true;
            return;
        }

        e.Cancel = true;
        BeginCloseAnimation();
    }

    private void BeginCloseAnimation()
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        _content.IsHitTestVisible = false;
        _content.CacheMode = new BitmapCache();

        var easing = new CubicEase { EasingMode = EasingMode.EaseIn };
        var opacityAnimation = new DoubleAnimation(_content.Opacity, 0, CloseDuration)
        {
            EasingFunction = easing
        };
        opacityAnimation.Completed += (_, _) => CompleteClose();

        _content.BeginAnimation(UIElement.OpacityProperty, opacityAnimation);
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, CreateScaleAnimation(
            _scale.ScaleX,
            0.975,
            CloseDuration,
            easing));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, CreateScaleAnimation(
            _scale.ScaleY,
            0.975,
            CloseDuration,
            easing));
    }

    private void CompleteClose()
    {
        _allowClose = true;
        if (_pendingDialogResult.HasValue)
        {
            _window.DialogResult = _pendingDialogResult.Value;
            return;
        }

        _window.Close();
    }

    private void StopAnimationsAt(double opacity, double scale)
    {
        _content.BeginAnimation(UIElement.OpacityProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _content.Opacity = opacity;
        _scale.ScaleX = scale;
        _scale.ScaleY = scale;
    }

    private static DoubleAnimation CreateScaleAnimation(
        double from,
        double to,
        Duration duration,
        IEasingFunction easing) => new(from, to, duration)
        {
            EasingFunction = easing
        };
}

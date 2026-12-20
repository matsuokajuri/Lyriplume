using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace AppleMusicDesktopLyrics.App;

/// <summary>
/// Gives a window its own title bar while Windows keeps drawing the shadow, the
/// rounded corners and the opening animation, and lets the desktop shine through
/// behind sidebars where Windows can do that.
/// </summary>
internal static class WindowFrame
{
    private const int DarkModeAttribute = 20;
    private const int CornerAttribute = 33;
    private const int BackdropAttribute = 38;
    private const int RoundCorners = 2;
    private const int MicaBackdrop = 2;

    private static readonly System.Windows.Media.Brush DarkTint = CreateTint(0x10, 255);
    private static readonly System.Windows.Media.Brush LightTint = CreateTint(0x0A, 0);

    /// <summary>Off for pictures, which cannot contain the desktop.</summary>
    internal static bool UsesBackdrop { get; set; } = Environment.OSVersion.Version.Build >= 22621;

    public static void Apply(Window window, double captionHeight)
    {
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = captionHeight,
            CornerRadius = default,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = window.ResizeMode is ResizeMode.CanResize ? new Thickness(6) : default,
            UseAeroCaptionButtons = false
        });

        var hasBackdrop = false;
        void OnThemeChanged()
        {
            SetAttribute(window, DarkModeAttribute, AppThemeManager.IsLight ? 0 : 1);
            if (hasBackdrop)
            {
                // Sets the sidebar apart from the page next to it.
                window.Resources["AppleSidebarBrush"] = AppThemeManager.IsLight ? LightTint : DarkTint;
            }
        }

        window.SourceInitialized += (_, _) =>
        {
            // Grid-fitted letters are sharper where there are few pixels.
            TextOptions.SetTextFormattingMode(
                window,
                VisualTreeHelper.GetDpi(window).DpiScaleX < 1.25 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
            OnThemeChanged();
            SetAttribute(window, CornerAttribute, RoundCorners);
            if (UsesBackdrop
                && HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.CompositionTarget is { } target
                && SetAttribute(window, BackdropAttribute, MicaBackdrop))
            {
                target.BackgroundColor = Colors.Transparent;
                window.Background = System.Windows.Media.Brushes.Transparent;
                hasBackdrop = true;
                OnThemeChanged();
            }
        };
        // A maximized window reaches over the edges of the screen by its frame.
        window.StateChanged += (_, _) => ((FrameworkElement)window.Content).Margin =
            new Thickness(window.WindowState == WindowState.Maximized ? 8 : 0);
        AppThemeManager.Changed += OnThemeChanged;
        window.Closed += (_, _) => AppThemeManager.Changed -= OnThemeChanged;
    }

    private static System.Windows.Media.Brush CreateTint(byte alpha, byte gray)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, gray, gray, gray));
        brush.Freeze();
        return brush;
    }

    private static bool SetAttribute(Window window, int attribute, int value) =>
        new WindowInteropHelper(window).Handle is var handle and not 0
        && DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int)) == 0;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

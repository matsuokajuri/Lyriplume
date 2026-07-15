using System.Windows;
using System.Runtime.InteropServices;

namespace AppleMusicDesktopLyrics.App;

public partial class TrayMenuWindow : Window
{
    private bool _isClosing;
    private readonly int _cursorX;
    private readonly int _cursorY;
    private readonly int _workLeft;
    private readonly int _workTop;
    private readonly int _workRight;
    private readonly int _workBottom;

    public TrayMenuWindow(
        int cursorX,
        int cursorY,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom)
    {
        _cursorX = cursorX;
        _cursorY = cursorY;
        _workLeft = workLeft;
        _workTop = workTop;
        _workRight = workRight;
        _workBottom = workBottom;
        InitializeComponent();
        Loaded += (_, _) => PositionNearTray();
    }

    public event Action? SettingsRequested;
    public event Action? OpenLyricsRequested;
    public event Action? ExitRequested;

    private void PositionNearTray()
    {
        var scale = Math.Max(1, GetDpiForSystem() / 96d);
        var cursorX = _cursorX / scale;
        var cursorY = _cursorY / scale;
        var workLeft = _workLeft / scale;
        var workTop = _workTop / scale;
        var workRight = _workRight / scale;
        var workBottom = _workBottom / scale;

        Left = Math.Clamp(
            cursorX - ActualWidth + 16,
            workLeft + 4,
            workRight - ActualWidth - 4);
        var preferredTop = cursorY - ActualHeight - 8;
        if (preferredTop < workTop + 4)
        {
            preferredTop = cursorY + 8;
        }

        Top = Math.Clamp(
            preferredTop,
            workTop + 4,
            workBottom - ActualHeight - 4);
    }

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        SettingsRequested?.Invoke();
    }

    private void OpenLyricsButton_OnClick(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        OpenLyricsRequested?.Invoke();
    }

    private void ExitButton_OnClick(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        ExitRequested?.Invoke();
    }

    private void Window_OnDeactivated(object? sender, EventArgs e)
    {
        CloseMenu();
    }

    private void CloseMenu()
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        Close();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}

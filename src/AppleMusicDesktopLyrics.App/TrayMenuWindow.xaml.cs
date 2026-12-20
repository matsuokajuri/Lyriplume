using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AppleMusicDesktopLyrics.App;

/// <param name="CursorX">The place of the click and the screen it is on, in
/// pixels.</param>
public sealed record TrayMenuPlace(
    int CursorX, int CursorY, int WorkLeft, int WorkTop, int WorkRight, int WorkBottom);

/// <param name="Title">The current song, if there is one.</param>
public sealed record TrayMenuState(bool IsVisible, bool IsLocked, string? Title = null, string? Artist = null);

public partial class TrayMenuWindow : Window
{
    private readonly TrayMenuPlace _place;
    private bool _isClosing;

    public TrayMenuWindow(TrayMenuPlace place, TrayMenuState state)
    {
        _place = place;
        InitializeComponent();
        SongPanel.Visibility = state.Title is null ? Visibility.Collapsed : Visibility.Visible;
        SongTitleText.Text = state.Title;
        SongArtistText.Text = state.Artist;
        SourcesButton.Visibility = SongPanel.Visibility;
        VisibilityButton.Tag = state.IsVisible ? "\uED1A" : "\uE7B3";
        VisibilityButton.SetMessage(ContentProperty, state.IsVisible ? "overlay.hide" : "tray.open");
        LockButton.Tag = state.IsLocked ? "\uE785" : "\uE72E";
        LockButton.SetMessage(ContentProperty, state.IsLocked ? "overlay.unlock" : "overlay.lock");
        LockButton.Visibility = state.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => PositionNearTray();
    }

    public event Action? VisibilityRequested;
    public event Action? LockRequested;
    public event Action? SourcesRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    private void PositionNearTray()
    {
        var scale = Math.Max(1, GetDpiForSystem() / 96d);
        var (cursorX, cursorY) = (_place.CursorX / scale, _place.CursorY / scale);
        var (left, top) = (_place.WorkLeft / scale, _place.WorkTop / scale);
        var (right, bottom) = (_place.WorkRight / scale, _place.WorkBottom / scale);
        Left = Math.Clamp(cursorX - ActualWidth + 24, left, Math.Max(left, right - ActualWidth));
        // Above the pointer; below it when the taskbar is at the top.
        var preferredTop = cursorY - ActualHeight + 8;
        Top = Math.Clamp(
            preferredTop < top ? cursorY : preferredTop, top, Math.Max(top, bottom - ActualHeight + 10));
    }

    private void VisibilityButton_OnClick(object sender, RoutedEventArgs e) => Choose(VisibilityRequested);
    private void LockButton_OnClick(object sender, RoutedEventArgs e) => Choose(LockRequested);
    private void SourcesButton_OnClick(object sender, RoutedEventArgs e) => Choose(SourcesRequested);
    private void SettingsButton_OnClick(object sender, RoutedEventArgs e) => Choose(SettingsRequested);
    private void ExitButton_OnClick(object sender, RoutedEventArgs e) => Choose(ExitRequested);

    private void Choose(Action? action)
    {
        CloseMenu();
        action?.Invoke();
    }

    private void Window_OnDeactivated(object? sender, EventArgs e) => CloseMenu();

    private void Window_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseMenu();
        }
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

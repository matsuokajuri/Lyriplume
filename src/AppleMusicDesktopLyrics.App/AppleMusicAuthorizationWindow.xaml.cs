using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AppleMusicDesktopLyrics.App;

public partial class AppleMusicAuthorizationWindow : Window
{
    private readonly WindowTransition _transition;

    public AppleMusicAuthorizationWindow(bool hasStoredToken)
    {
        InitializeComponent();
        _transition = new WindowTransition(this, AnimatedRoot);
        StoredStatusText.SetMessage(TextBlock.TextProperty,
            hasStoredToken ? "authorization.stored" : "authorization.notStored");
    }

    public string? Token { get; private set; }
    public bool ClearRequested { get; private set; }

    private void SaveButton_OnClick(object sender, RoutedEventArgs e)
    {
        var token = TokenBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            ValidationText.SetMessage(TextBlock.TextProperty, "authorization.missing");
            TokenBox.Focus();
            return;
        }

        if (token.Length < 32)
        {
            ValidationText.SetMessage(TextBlock.TextProperty, "authorization.tooShort");
            TokenBox.Focus();
            return;
        }

        Token = token;
        _transition.Close(true);
    }

    private void ClearButton_OnClick(object sender, RoutedEventArgs e)
    {
        ClearRequested = true;
        _transition.Close(true);
    }

    private void CancelButton_OnClick(object sender, RoutedEventArgs e) =>
        _transition.Close(false);

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) =>
        _transition.Close(false);

    private void TitleBar_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OpenAppleMusicButton_OnClick(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://music.apple.com/")
        {
            UseShellExecute = true
        });
    }
}

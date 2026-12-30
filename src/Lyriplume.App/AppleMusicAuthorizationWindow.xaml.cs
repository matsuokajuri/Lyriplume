using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Lyriplume.App;

public partial class AppleMusicAuthorizationWindow : Window
{
    public AppleMusicAuthorizationWindow(bool hasStoredToken)
    {
        InitializeComponent();
        WindowFrame.Apply(this, captionHeight: 48);
        ClearButton.Visibility = hasStoredToken ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>What was entered, once the window has closed; null if cancelled.</summary>
    public string? Token { get; private set; }
    public bool ClearRequested { get; private set; }

    private void SaveButton_OnClick(object sender, RoutedEventArgs e) => Save();

    private void TokenBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Save();
        }
    }

    private void Save()
    {
        var token = TokenBox.Password.Trim();
        if (token.Length < 32)
        {
            ValidationText.SetMessage(
                TextBlock.TextProperty,
                token.Length == 0 ? "authorization.missing" : "authorization.tooShort");
            TokenBox.Focus();
            return;
        }

        Token = token;
        Close();
    }

    private void ClearButton_OnClick(object sender, RoutedEventArgs e)
    {
        ClearRequested = true;
        Close();
    }

    private void CancelButton_OnClick(object sender, RoutedEventArgs e) => Close();

    private void OpenAppleMusicButton_OnClick(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://music.apple.com/") { UseShellExecute = true });
}

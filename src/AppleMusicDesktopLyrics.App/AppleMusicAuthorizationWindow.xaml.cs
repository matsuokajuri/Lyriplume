using System.Diagnostics;
using System.Windows;

namespace AppleMusicDesktopLyrics.App;

public partial class AppleMusicAuthorizationWindow : Window
{
    public AppleMusicAuthorizationWindow(bool hasStoredToken)
    {
        InitializeComponent();
        StoredStatusText.Text = hasStoredToken
            ? "当前状态：已保存令牌；点击取消不会覆盖。"
            : "当前状态：尚未保存令牌。";
    }

    public string? Token { get; private set; }
    public bool ClearRequested { get; private set; }

    private void SaveButton_OnClick(object sender, RoutedEventArgs e)
    {
        var token = TokenBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            ValidationText.Text = "请粘贴 media-user-token。";
            TokenBox.Focus();
            return;
        }

        if (token.Length < 32)
        {
            ValidationText.Text = "令牌长度异常，请确认复制的是 media-user-token 的完整值。";
            TokenBox.Focus();
            return;
        }

        Token = token;
        DialogResult = true;
    }

    private void ClearButton_OnClick(object sender, RoutedEventArgs e)
    {
        ClearRequested = true;
        DialogResult = true;
    }

    private void CancelButton_OnClick(object sender, RoutedEventArgs e) =>
        DialogResult = false;

    private void OpenAppleMusicButton_OnClick(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://music.apple.com/")
        {
            UseShellExecute = true
        });
    }
}

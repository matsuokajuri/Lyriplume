using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace AppleMusicDesktopLyrics_WinUI;

public sealed partial class SettingsWindow : Window
{
    private bool _isLoading = true;
    private LyricsAppearanceSettings _settings;

    public SettingsWindow(LyricsAppearanceSettings settings, bool hasStoredToken)
    {
        _settings = settings.Normalize();
        InitializeComponent();
        ConfigureWindow();
        FontFamilyBox.ItemsSource = new[]
        {
            _settings.FontFamily,
            "Microsoft YaHei UI",
            "Segoe UI Variable Text",
            "Segoe UI",
            "Arial",
            "Consolas",
            "等线",
            "微软雅黑"
        }.Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
        LoadSettingsIntoControls();
        SetAuthorizationState(hasStoredToken);
        _isLoading = false;
    }

    public event Action<LyricsAppearanceSettings>? SettingsChanged;
    public event Action<TimeSpan>? OffsetAdjustmentRequested;
    public event Action? OffsetResetRequested;
    public event Action? SourcesRequested;
    public event Action? RestoreAutomaticRequested;
    public event Action? RefreshProvidersRequested;
    public event Action? ToggleLyricsRequested;
    public event Func<Task>? AuthorizationRequested;

    public void UpdatePlaybackOffset(TimeSpan offset) =>
        OffsetText.Text = $"当前 {offset.TotalSeconds:+0.0;-0.0;0.0} 秒";

    public void SetAuthorizationState(bool hasToken) =>
        AuthorizationStateText.Text = hasToken
            ? "Apple Music 令牌状态：已保存。托盘菜单仅保留设置和退出。"
            : "Apple Music 令牌状态：尚未保存。托盘菜单仅保留设置和退出。";

    public async Task<AuthorizationResult?> ShowAuthorizationDialogAsync(bool hasStoredToken)
    {
        var tokenBox = new PasswordBox
        {
            PlaceholderText = "粘贴 media-user-token",
            PasswordRevealMode = PasswordRevealMode.Peek
        };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = hasStoredToken
                ? "当前已保存令牌。保存新值会覆盖；也可以清除。"
                : "从 Apple Music 网页会话中复制完整的 media-user-token。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["AppleSecondaryTextBrush"]
        });
        content.Children.Add(tokenBox);

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Apple Music 歌词授权",
            Content = content,
            PrimaryButtonText = "保存",
            SecondaryButtonText = "清除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            return new AuthorizationResult(null, true);
        }

        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        var token = tokenBox.Password.Trim();
        if (token.Length < 32)
        {
            await ShowMessageAsync("令牌格式异常", "请粘贴完整的 media-user-token。 ");
            return null;
        }

        return new AuthorizationResult(token, false);
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "好"
        };
        await dialog.ShowAsync();
    }

    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(CustomTitleBar);
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(true, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsMaximizable = false;
        var scale = WindowUtilities.GetDpiScale(this);
        presenter.PreferredMinimumWidth = (int)Math.Round(700 * scale);
        presenter.PreferredMinimumHeight = (int)Math.Round(560 * scale);
        WindowUtilities.ResizeAndCenter(this, 820, 720);
    }

    private void LoadSettingsIntoControls()
    {
        CurrentFontSlider.Value = _settings.CurrentFontSize;
        NextFontSlider.Value = _settings.NextFontSize;
        CurrentOpacitySlider.Value = _settings.CurrentOpacity;
        NextOpacitySlider.Value = _settings.NextOpacity;
        CurrentColorBox.Text = _settings.CurrentColor;
        NextColorBox.Text = _settings.NextColor;
        StrokeColorBox.Text = _settings.StrokeColor;
        FontFamilyBox.SelectedItem = _settings.FontFamily;
        FontFamilyBox.Text = _settings.FontFamily;
        StrokeToggle.IsOn = _settings.StrokeEnabled;
        StrokeThicknessSlider.Value = _settings.StrokeThickness;
        ShadowToggle.IsOn = _settings.ShadowEnabled;
        UpdateLabelsAndPreviews();
    }

    private void AppearanceControl_OnChanged(object sender, RoutedEventArgs e) => PublishSettings();
    private void ColorBox_OnLostFocus(object sender, RoutedEventArgs e) => PublishSettings();
    private void FontFamilyBox_OnLostFocus(object sender, RoutedEventArgs e) => PublishSettings();

    private void PublishSettings()
    {
        if (_isLoading)
        {
            return;
        }

        _settings = (_settings with
        {
            CurrentFontSize = CurrentFontSlider.Value,
            NextFontSize = NextFontSlider.Value,
            CurrentColor = CurrentColorBox.Text,
            NextColor = NextColorBox.Text,
            CurrentOpacity = CurrentOpacitySlider.Value,
            NextOpacity = NextOpacitySlider.Value,
            FontFamily = string.IsNullOrWhiteSpace(FontFamilyBox.Text)
                ? _settings.FontFamily
                : FontFamilyBox.Text,
            StrokeEnabled = StrokeToggle.IsOn,
            StrokeThickness = StrokeThicknessSlider.Value,
            StrokeColor = StrokeColorBox.Text,
            ShadowEnabled = ShadowToggle.IsOn
        }).Normalize();

        _isLoading = true;
        CurrentColorBox.Text = _settings.CurrentColor;
        NextColorBox.Text = _settings.NextColor;
        StrokeColorBox.Text = _settings.StrokeColor;
        UpdateLabelsAndPreviews();
        _isLoading = false;
        SettingsChanged?.Invoke(_settings);
    }

    private void UpdateLabelsAndPreviews()
    {
        CurrentFontValue.Text = $"{_settings.CurrentFontSize:0}";
        NextFontValue.Text = $"{_settings.NextFontSize:0}";
        CurrentOpacityValue.Text = $"{_settings.CurrentOpacity:P0}";
        NextOpacityValue.Text = $"{_settings.NextOpacity:P0}";
        StrokeThicknessValue.Text = $"{_settings.StrokeThickness:0.00}";
        CurrentColorPreview.Background = new SolidColorBrush(ParseColor(_settings.CurrentColor));
        NextColorPreview.Background = new SolidColorBrush(ParseColor(_settings.NextColor));
        StrokeColorPreview.Background = new SolidColorBrush(ParseColor(_settings.StrokeColor));
        StrokeThicknessSlider.IsEnabled = _settings.StrokeEnabled;
        StrokeColorBox.IsEnabled = _settings.StrokeEnabled;
    }

    private static Color ParseColor(string value)
    {
        var hex = value.TrimStart('#');
        return Color.FromArgb(
            Convert.ToByte(hex[..2], 16),
            Convert.ToByte(hex.Substring(2, 2), 16),
            Convert.ToByte(hex.Substring(4, 2), 16),
            Convert.ToByte(hex.Substring(6, 2), 16));
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();
    private void DelayButton_OnClick(object sender, RoutedEventArgs e) =>
        OffsetAdjustmentRequested?.Invoke(TimeSpan.FromMilliseconds(-500));
    private void AdvanceButton_OnClick(object sender, RoutedEventArgs e) =>
        OffsetAdjustmentRequested?.Invoke(TimeSpan.FromMilliseconds(500));
    private void ResetOffsetButton_OnClick(object sender, RoutedEventArgs e) => OffsetResetRequested?.Invoke();
    private void OpenSourcesButton_OnClick(object sender, RoutedEventArgs e) => SourcesRequested?.Invoke();
    private void RestoreAutomaticButton_OnClick(object sender, RoutedEventArgs e) => RestoreAutomaticRequested?.Invoke();
    private void RefreshProvidersButton_OnClick(object sender, RoutedEventArgs e) => RefreshProvidersRequested?.Invoke();
    private void ToggleLyricsButton_OnClick(object sender, RoutedEventArgs e) => ToggleLyricsRequested?.Invoke();
    private async void AuthorizationButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (AuthorizationRequested is not null)
        {
            await AuthorizationRequested.Invoke();
        }
    }
}

public sealed record AuthorizationResult(string? Token, bool ClearRequested);

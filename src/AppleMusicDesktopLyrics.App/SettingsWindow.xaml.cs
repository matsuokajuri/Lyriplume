using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AppleMusicDesktopLyrics.App;

public partial class SettingsWindow : Window
{
    private bool _isLoading = true;
    private LyricsAppearanceSettings _settings;

    public SettingsWindow(LyricsAppearanceSettings settings)
    {
        _settings = settings.Normalize();
        InitializeComponent();

        FontFamilyBox.ItemsSource = Fonts.SystemFontFamilies
            .Select(font => font.Source)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        LoadSettingsIntoControls();
        _isLoading = false;
    }

    public event Action<LyricsAppearanceSettings>? SettingsChanged;
    public event Action<TimeSpan>? OffsetAdjustmentRequested;
    public event Action? OffsetResetRequested;
    public event Action? SourcesRequested;
    public event Action? RestoreAutomaticRequested;
    public event Action? RefreshProvidersRequested;
    public event Action? ToggleLyricsRequested;
    public event Action? AuthorizationRequested;

    public LyricsAppearanceSettings CurrentSettings => _settings;

    public void UpdatePlaybackOffset(TimeSpan offset) =>
        OffsetText.Text = $"当前 {offset.TotalSeconds:+0.0;-0.0;0.0} 秒";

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
        if (FontFamilyBox.SelectedItem is null)
        {
            FontFamilyBox.Text = _settings.FontFamily;
        }

        StrokeToggle.IsChecked = _settings.StrokeEnabled;
        StrokeThicknessSlider.Value = _settings.StrokeThickness;
        ShadowToggle.IsChecked = _settings.ShadowEnabled;
        UpdateColorPreviews();
    }

    private void AppearanceControl_OnChanged(object sender, RoutedEventArgs e) =>
        PublishSettings();

    private void ColorBox_OnLostFocus(object sender, RoutedEventArgs e) => PublishSettings();

    private void ColorBox_OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            PublishSettings();
            Keyboard.ClearFocus();
        }
    }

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
            FontFamily = FontFamilyBox.SelectedItem as string ?? FontFamilyBox.Text,
            StrokeEnabled = StrokeToggle.IsChecked == true,
            StrokeThickness = StrokeThicknessSlider.Value,
            StrokeColor = StrokeColorBox.Text,
            ShadowEnabled = ShadowToggle.IsChecked == true
        }).Normalize();

        _isLoading = true;
        CurrentColorBox.Text = _settings.CurrentColor;
        NextColorBox.Text = _settings.NextColor;
        StrokeColorBox.Text = _settings.StrokeColor;
        UpdateColorPreviews();
        _isLoading = false;
        SettingsChanged?.Invoke(_settings);
    }

    private void UpdateColorPreviews()
    {
        CurrentColorPreview.Background = ParseBrush(_settings.CurrentColor);
        NextColorPreview.Background = ParseBrush(_settings.NextColor);
        StrokeColorPreview.Background = ParseBrush(_settings.StrokeColor);
    }

    private static System.Windows.Media.Brush ParseBrush(string value)
    {
        try
        {
            return new SolidColorBrush((System.Windows.Media.Color)
                System.Windows.Media.ColorConverter.ConvertFromString(value));
        }
        catch (FormatException)
        {
            return System.Windows.Media.Brushes.Transparent;
        }
    }

    private void TitleBar_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();
    private void DelayButton_OnClick(object sender, RoutedEventArgs e) =>
        OffsetAdjustmentRequested?.Invoke(TimeSpan.FromMilliseconds(-500));
    private void AdvanceButton_OnClick(object sender, RoutedEventArgs e) =>
        OffsetAdjustmentRequested?.Invoke(TimeSpan.FromMilliseconds(500));
    private void ResetOffsetButton_OnClick(object sender, RoutedEventArgs e) =>
        OffsetResetRequested?.Invoke();
    private void OpenSourcesButton_OnClick(object sender, RoutedEventArgs e) =>
        SourcesRequested?.Invoke();
    private void RestoreAutomaticButton_OnClick(object sender, RoutedEventArgs e) =>
        RestoreAutomaticRequested?.Invoke();
    private void RefreshProvidersButton_OnClick(object sender, RoutedEventArgs e) =>
        RefreshProvidersRequested?.Invoke();
    private void ToggleLyricsButton_OnClick(object sender, RoutedEventArgs e) =>
        ToggleLyricsRequested?.Invoke();
    private void AuthorizationButton_OnClick(object sender, RoutedEventArgs e) =>
        AuthorizationRequested?.Invoke();
}

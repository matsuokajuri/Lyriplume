using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AppleMusicDesktopLyrics.Core.Localization;
using AppleMusicDesktopLyrics.Core.Models;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using Brushes = System.Windows.Media.Brushes;

namespace AppleMusicDesktopLyrics.App;

public partial class SettingsWindow : Window
{
    private static readonly string[] PaletteColors =
    [
        "#FFFFFFFF", "#FFD4D4D8", "#FFA1A1AA", "#FF71717A",
        "#FF3F3F46", "#FF27272A", "#FF18181B", "#FF09090B",
        "#FFFF6F8E", "#FFFA2D55", "#FFEF4444", "#FFF97316",
        "#FFF59E0B", "#FFEAB308", "#FF84CC16", "#FF22C55E",
        "#FF10B981", "#FF14B8A6", "#FF06B6D4", "#FF0EA5E9",
        "#FF3B82F6", "#FF6366F1", "#FF8B5CF6", "#FFA855F7",
        "#FFD946EF", "#FFEC4899", "#FFF8FAFC", "#FF7DD3FC",
        "#FFC4B5FD", "#FFF0ABFC", "#FFFDA4AF", "#FFD64B1C2A"
    ];

    private bool _isLoading = true;
    private bool _isCapturingHotkey;
    private LyricsAppearanceSettings _settings;
    private TextBox? _activeColorBox;

    public SettingsWindow(LyricsAppearanceSettings settings)
    {
        _settings = settings.Normalize();
        InitializeComponent();
        _ = new WindowTransition(this, AnimatedRoot);
        BuildColorPalette();

        var fontFamilies = Fonts.SystemFontFamilies
            .Select(font => font.Source)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        FontFamilyBox.ItemsSource = fontFamilies;
        SimplifiedChineseFontBox.ItemsSource = fontFamilies;
        TraditionalChineseFontBox.ItemsSource = fontFamilies;
        JapaneseFontBox.ItemsSource = fontFamilies;
        EnglishFontBox.ItemsSource = fontFamilies;
        KoreanFontBox.ItemsSource = fontFamilies;
        SetOptions(ChineseConversionBox,
            new(ChineseLyricsConversionMode.Unchanged, "settings.conversion.unchanged"),
            new(ChineseLyricsConversionMode.Simplified, "settings.conversion.simplified"),
            new(ChineseLyricsConversionMode.Traditional, "settings.conversion.traditional"));
        SetOptions(ThemeModeBox,
            new(ApplicationThemeMode.System, "settings.followWindows"),
            new(ApplicationThemeMode.Light, "settings.theme.light"),
            new(ApplicationThemeMode.Dark, "settings.theme.dark"));
        // Languages are named in themselves, whatever the one in use.
        SetOptions(UiLanguageBox,
            [new(UiText.FollowWindows, "settings.followWindows"),
                .. UiText.Languages.Select(tag => new Option(tag, null, UiText.NameOf(tag)))]);
        PropertyChangedEventManager.AddHandler(UiText.Current, OnLanguageChanged, nameof(UiText.Language));
        LoadSettingsIntoControls();
        _isLoading = false;
        Closed += (_, _) =>
        {
            if (!_isCapturingHotkey)
            {
                return;
            }

            _isCapturingHotkey = false;
            HotkeyCaptureCancelled?.Invoke();
        };
    }

    public event Action<LyricsAppearanceSettings>? SettingsChanged;
    public event Action<TimeSpan>? OffsetAdjustmentRequested;
    public event Action? OffsetResetRequested;
    public event Action? SourcesRequested;
    public event Action? RestoreAutomaticRequested;
    public event Action? RefreshProvidersRequested;
    public event Action? ToggleLyricsRequested;
    public event Action? AuthorizationRequested;
    public event Action? ResetPositionRequested;
    public event Action<bool>? AutostartChangeRequested;
    public event Action? HotkeyCaptureStarted;
    public event Action? HotkeyCaptureCancelled;
    public event Action<string>? ShowLyricsHotkeyChangeRequested;

    public void UpdatePlaybackOffset(TimeSpan offset) =>
        OffsetText.SetMessage(TextBlock.TextProperty, "settings.offset.value", offset.TotalSeconds);

    public void UpdateFuriganaEnabled(bool enabled)
    {
        _settings = _settings with { FuriganaEnabled = enabled };
        _isLoading = true;
        FuriganaToggle.IsChecked = enabled;
        _isLoading = false;
    }

    public void UpdateAutostart(bool enabled) => AutostartToggle.IsChecked = enabled;

    public void UpdateAppleMusicAuthorization(UiMessage status, bool needsAttention)
    {
        AuthorizationStatusText.SetMessage(TextBlock.TextProperty, status);
        AuthorizationStatusText.SetResourceReference(
            TextBlock.ForegroundProperty,
            needsAttention ? "AppleAccentBrush" : "AppleSecondaryTextBrush");
    }

    public void UpdateShowLyricsHotkey(string value, UiMessage? error = null)
    {
        _settings = (_settings with { ShowLyricsHotkey = value }).Normalize();
        HotkeyBox.Text = GlobalHotkeyGesture.TryParse(
            _settings.ShowLyricsHotkey,
            out var gesture)
            ? gesture.DisplayText
            : GlobalHotkeyGesture.Default.DisplayText;
        ShowHotkeyStatus(error ?? new UiMessage("hotkey.hint"), needsAttention: error is not null);
    }

    private void ShowHotkeyStatus(UiMessage status, bool needsAttention = false)
    {
        HotkeyStatusText.SetMessage(TextBlock.TextProperty, status);
        HotkeyStatusText.SetResourceReference(
            TextBlock.ForegroundProperty,
            needsAttention ? "AppleAccentBrush" : "AppleSecondaryTextBrush");
    }

    private void LoadSettingsIntoControls()
    {
        CurrentFontBox.Text = _settings.CurrentFontSize.ToString("0", CultureInfo.InvariantCulture);
        NextFontBox.Text = _settings.NextFontSize.ToString("0", CultureInfo.InvariantCulture);
        CurrentOpacitySlider.Value = _settings.CurrentOpacity;
        NextOpacitySlider.Value = _settings.NextOpacity;
        CurrentColorBox.Text = _settings.CurrentColor;
        NextColorBox.Text = _settings.NextColor;
        StrokeColorBox.Text = _settings.StrokeColor;
        SelectFont(FontFamilyBox, _settings.FontFamily);
        SelectFont(SimplifiedChineseFontBox, _settings.SimplifiedChineseFontFamily);
        SelectFont(TraditionalChineseFontBox, _settings.TraditionalChineseFontFamily);
        SelectFont(JapaneseFontBox, _settings.JapaneseFontFamily);
        SelectFont(EnglishFontBox, _settings.EnglishFontFamily);
        SelectFont(KoreanFontBox, _settings.KoreanFontFamily);
        ChineseConversionBox.SelectedValue = _settings.ChineseConversionMode;
        FuriganaToggle.IsChecked = _settings.FuriganaEnabled;
        WordByWordToggle.IsChecked = _settings.WordByWordEnabled;
        WordMotionToggle.IsChecked = _settings.WordMotionEnabled;

        StrokeToggle.IsChecked = _settings.StrokeEnabled;
        StrokeThicknessBox.Text = _settings.StrokeThickness.ToString("0.00", CultureInfo.InvariantCulture);
        ShadowToggle.IsChecked = _settings.ShadowEnabled;
        ThemeModeBox.SelectedValue = _settings.ThemeMode;
        UiLanguageBox.SelectedValue = _settings.UiLanguage;
        UpdateShowLyricsHotkey(_settings.ShowLyricsHotkey);
        UpdateColorPreviews();
    }

    private void HotkeyBox_OnGotKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        if (_isCapturingHotkey)
        {
            return;
        }

        _isCapturingHotkey = true;
        HotkeyBox.Text = UiText.Get("hotkey.press");
        ShowHotkeyStatus(new UiMessage("hotkey.requirement"));
        HotkeyCaptureStarted?.Invoke();
    }

    private void HotkeyBox_OnLostKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        if (!_isCapturingHotkey)
        {
            return;
        }

        CancelHotkeyCapture();
    }

    private void HotkeyBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            CancelHotkeyCapture();
            Keyboard.ClearFocus();
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!GlobalHotkeyGesture.TryCreate(Keyboard.Modifiers, key, out var gesture))
        {
            ShowHotkeyStatus(new UiMessage("hotkey.incomplete"), needsAttention: true);
            return;
        }

        _isCapturingHotkey = false;
        _settings = (_settings with
        {
            ShowLyricsHotkey = gesture.CanonicalText
        }).Normalize();
        HotkeyBox.Text = gesture.DisplayText;
        ShowHotkeyStatus(new UiMessage("hotkey.enabling"));
        ShowLyricsHotkeyChangeRequested?.Invoke(_settings.ShowLyricsHotkey);
        Keyboard.ClearFocus();
    }

    private void ResetHotkeyButton_OnClick(object sender, RoutedEventArgs e)
    {
        var gesture = GlobalHotkeyGesture.Default;
        _settings = (_settings with
        {
            ShowLyricsHotkey = gesture.CanonicalText
        }).Normalize();
        HotkeyBox.Text = gesture.DisplayText;
        ShowLyricsHotkeyChangeRequested?.Invoke(_settings.ShowLyricsHotkey);
    }

    private void CancelHotkeyCapture()
    {
        _isCapturingHotkey = false;
        UpdateShowLyricsHotkey(_settings.ShowLyricsHotkey);
        HotkeyCaptureCancelled?.Invoke();
    }

    private void AppearanceControl_OnChanged(object sender, RoutedEventArgs e) => PublishSettings();
    private void ColorBox_OnLostFocus(object sender, RoutedEventArgs e) => PublishSettings();
    private void NumericTextBox_OnLostFocus(object sender, RoutedEventArgs e) => PublishSettings();

    private void ColorBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            PublishSettings();
            Keyboard.ClearFocus();
        }
    }

    private void NumericTextBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            PublishSettings();
            Keyboard.ClearFocus();
        }
    }

    private void NumericTextBox_OnPreviewTextInput(object sender, TextCompositionEventArgs e) =>
        e.Handled = e.Text.Any(character => !char.IsDigit(character) && character is not '.' and not ',');

    private void CurrentFontDecrease_OnClick(object sender, RoutedEventArgs e) =>
        AdjustNumeric(CurrentFontBox, -1, 18, 64, "0", _settings.CurrentFontSize);

    private void CurrentFontIncrease_OnClick(object sender, RoutedEventArgs e) =>
        AdjustNumeric(CurrentFontBox, 1, 18, 64, "0", _settings.CurrentFontSize);

    private void NextFontDecrease_OnClick(object sender, RoutedEventArgs e) =>
        AdjustNumeric(NextFontBox, -1, 10, 42, "0", _settings.NextFontSize);

    private void NextFontIncrease_OnClick(object sender, RoutedEventArgs e) =>
        AdjustNumeric(NextFontBox, 1, 10, 42, "0", _settings.NextFontSize);

    private void StrokeThicknessDecrease_OnClick(object sender, RoutedEventArgs e) =>
        AdjustNumeric(StrokeThicknessBox, -0.25, 0.25, 5, "0.00", _settings.StrokeThickness);

    private void StrokeThicknessIncrease_OnClick(object sender, RoutedEventArgs e) =>
        AdjustNumeric(StrokeThicknessBox, 0.25, 0.25, 5, "0.00", _settings.StrokeThickness);

    private void AdjustNumeric(
        TextBox textBox,
        double delta,
        double minimum,
        double maximum,
        string format,
        double fallback)
    {
        var value = Math.Clamp(ReadNumber(textBox, fallback) + delta, minimum, maximum);
        textBox.Text = value.ToString(format, CultureInfo.InvariantCulture);
        PublishSettings();
        textBox.Focus();
        textBox.SelectAll();
    }

    private void PublishSettings()
    {
        if (_isLoading)
        {
            return;
        }

        _settings = (_settings with
        {
            CurrentFontSize = ReadNumber(CurrentFontBox, _settings.CurrentFontSize),
            NextFontSize = ReadNumber(NextFontBox, _settings.NextFontSize),
            CurrentColor = CurrentColorBox.Text,
            NextColor = NextColorBox.Text,
            CurrentOpacity = CurrentOpacitySlider.Value,
            NextOpacity = NextOpacitySlider.Value,
            FontFamily = FontFamilyBox.SelectedItem as string ?? FontFamilyBox.Text,
            SimplifiedChineseFontFamily = ReadFont(
                SimplifiedChineseFontBox,
                _settings.SimplifiedChineseFontFamily),
            TraditionalChineseFontFamily = ReadFont(
                TraditionalChineseFontBox,
                _settings.TraditionalChineseFontFamily),
            JapaneseFontFamily = ReadFont(JapaneseFontBox, _settings.JapaneseFontFamily),
            EnglishFontFamily = ReadFont(EnglishFontBox, _settings.EnglishFontFamily),
            KoreanFontFamily = ReadFont(KoreanFontBox, _settings.KoreanFontFamily),
            ChineseConversionMode = ChineseConversionBox.SelectedValue
                is ChineseLyricsConversionMode conversionMode
                    ? conversionMode
                    : _settings.ChineseConversionMode,
            FuriganaEnabled = FuriganaToggle.IsChecked == true,
            WordByWordEnabled = WordByWordToggle.IsChecked == true,
            WordMotionEnabled = WordMotionToggle.IsChecked == true,
            StrokeEnabled = StrokeToggle.IsChecked == true,
            StrokeThickness = ReadNumber(StrokeThicknessBox, _settings.StrokeThickness),
            StrokeColor = StrokeColorBox.Text,
            ShadowEnabled = ShadowToggle.IsChecked == true,
            ThemeMode = ThemeModeBox.SelectedValue is ApplicationThemeMode themeMode
                ? themeMode
                : _settings.ThemeMode,
            UiLanguage = UiLanguageBox.SelectedValue as string ?? _settings.UiLanguage
        }).Normalize();

        _isLoading = true;
        CurrentFontBox.Text = _settings.CurrentFontSize.ToString("0", CultureInfo.InvariantCulture);
        NextFontBox.Text = _settings.NextFontSize.ToString("0", CultureInfo.InvariantCulture);
        StrokeThicknessBox.Text = _settings.StrokeThickness.ToString("0.00", CultureInfo.InvariantCulture);
        CurrentColorBox.Text = _settings.CurrentColor;
        NextColorBox.Text = _settings.NextColor;
        StrokeColorBox.Text = _settings.StrokeColor;
        UpdateColorPreviews();
        _isLoading = false;
        SettingsChanged?.Invoke(_settings);
    }

    private static void SelectFont(ComboBox comboBox, string fontFamily)
    {
        comboBox.SelectedItem = fontFamily;
        if (comboBox.SelectedItem is null)
        {
            comboBox.Text = fontFamily;
        }
    }

    private static string ReadFont(ComboBox comboBox, string fallback) =>
        comboBox.SelectedItem as string
        ?? (string.IsNullOrWhiteSpace(comboBox.Text) ? fallback : comboBox.Text);

    private static double ReadNumber(TextBox textBox, double fallback)
    {
        var value = textBox.Text.Trim().Replace(',', '.');
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
            ? result
            : fallback;
    }

    private void BuildColorPalette()
    {
        foreach (var color in PaletteColors)
        {
            var button = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(2.5),
                Background = ParseBrush(color),
                Tag = color,
                ToolTip = color,
                Style = (Style)FindResource("WinUIColorSwatchButtonStyle")
            };
            button.Click += PaletteColor_OnClick;
            ColorPaletteGrid.Children.Add(button);
        }
    }

    private void CurrentColorPreview_OnClick(object sender, RoutedEventArgs e) =>
        OpenColorPicker(CurrentColorBox, CurrentColorPreview);

    private void NextColorPreview_OnClick(object sender, RoutedEventArgs e) =>
        OpenColorPicker(NextColorBox, NextColorPreview);

    private void StrokeColorPreview_OnClick(object sender, RoutedEventArgs e) =>
        OpenColorPicker(StrokeColorBox, StrokeColorPreview);

    private void OpenColorPicker(TextBox target, Button placementTarget)
    {
        _activeColorBox = target;
        ColorPickerPopup.PlacementTarget = placementTarget;
        ColorPickerPopup.IsOpen = true;
    }

    private void PaletteColor_OnClick(object sender, RoutedEventArgs e)
    {
        if (_activeColorBox is null || sender is not Button { Tag: string color })
        {
            return;
        }

        _activeColorBox.Text = color;
        ColorPickerPopup.IsOpen = false;
        PublishSettings();
    }

    private void UpdateColorPreviews()
    {
        CurrentColorPreview.Background = ParseBrush(_settings.CurrentColor);
        NextColorPreview.Background = ParseBrush(_settings.NextColor);
        StrokeColorPreview.Background = ParseBrush(_settings.StrokeColor);
    }

    private static Brush ParseBrush(string value)
    {
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }
        catch (FormatException)
        {
            return Brushes.Transparent;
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
    private void DelayLargeButton_OnClick(object sender, RoutedEventArgs e) =>
        OffsetAdjustmentRequested?.Invoke(TimeSpan.FromMilliseconds(-500));
    private void DelayButton_OnClick(object sender, RoutedEventArgs e) =>
        OffsetAdjustmentRequested?.Invoke(TimeSpan.FromMilliseconds(-100));
    private void AdvanceButton_OnClick(object sender, RoutedEventArgs e) =>
        OffsetAdjustmentRequested?.Invoke(TimeSpan.FromMilliseconds(100));
    private void AdvanceLargeButton_OnClick(object sender, RoutedEventArgs e) =>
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
    private void AutostartToggle_OnClick(object sender, RoutedEventArgs e) =>
        AutostartChangeRequested?.Invoke(AutostartToggle.IsChecked == true);
    private void ResetPositionButton_OnClick(object sender, RoutedEventArgs e) =>
        ResetPositionRequested?.Invoke();
    private void AuthorizationButton_OnClick(object sender, RoutedEventArgs e) =>
        AuthorizationRequested?.Invoke();

    private static void SetOptions(ComboBox comboBox, params Option[] options)
    {
        comboBox.ItemsSource = options;
        comboBox.DisplayMemberPath = nameof(Option.Name);
        comboBox.SelectedValuePath = nameof(Option.Value);
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (var option in new[] { ChineseConversionBox, ThemeModeBox, UiLanguageBox }
            .SelectMany(comboBox => comboBox.ItemsSource.Cast<Option>()))
        {
            option.Refresh();
        }
    }

    /// <summary>A choice of a list, with a text of the interface or a fixed name.</summary>
    private sealed class Option(object value, string? key, string? fixedName = null) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public object Value { get; } = value;
        public string Name => fixedName ?? UiText.Get(key!);

        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));

        // Read by screen readers.
        public override string ToString() => Name;
    }
}

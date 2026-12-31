using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Lyriplume.App.Controls;
using Lyriplume.Core.Localization;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Lyriplume.App;

/// <summary>Whether lyrics can be had from Apple Music.</summary>
public enum AppleMusicAccess
{
    None,
    Active,
    Expired
}

public partial class SettingsWindow : Window
{
    private bool _isLoading = true;
    private bool _isCapturingHotkey;
    private IReadOnlyList<LyricsPreset>? _presets;
    private LyricsAppearanceSettings _settings;

    public SettingsWindow(LyricsAppearanceSettings settings)
    {
        _settings = settings.Normalize();
        InitializeComponent();
        WindowFrame.Apply(this, captionHeight: 44);
        // Small screens, or a large scale.
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 24);

        SetOptions(ChineseConversionBox,
            new(ChineseLyricsConversionMode.Unchanged, "settings.conversion.unchanged"),
            new(ChineseLyricsConversionMode.Simplified, "settings.conversion.simplified"),
            new(ChineseLyricsConversionMode.Traditional, "settings.conversion.traditional"));
        SetOptions(VerticalScrollBox,
            new(VerticalScrollDirection.LeftToRight, "settings.verticalScroll.leftToRight"),
            new(VerticalScrollDirection.RightToLeft, "settings.verticalScroll.rightToLeft"));
        // Languages are named in themselves, whatever the one in use.
        SetOptions(UiLanguageBox,
            [new(UiText.FollowWindows, "settings.followWindows"),
                .. UiText.Languages.Select(tag => new Option(tag, null, UiText.NameOf(tag)))]);
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        VersionText.SetMessage(TextBlock.TextProperty, "about.version", version ?? string.Empty);
        PropertyChangedEventManager.AddHandler(UiText.Current, OnLanguageChanged, nameof(UiText.Language));
        LoadSettingsIntoControls();
        UpdateShowLyricsHotkey(_settings.ShowLyricsHotkey);
        UpdateCurrentSong(null);
        UpdateProfile(null);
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
    public event Action? CenterRequested;
    public event Action<OverlayAlignment>? AlignmentRequested;
    public event Action<string>? PresetSaveRequested;
    public event Action<LyricsPreset>? PresetApplyRequested;
    public event Action<LyricsPreset>? PresetDeleteRequested;
    public event Action<bool>? AutostartChangeRequested;
    public event Action? HotkeyCaptureStarted;
    public event Action? HotkeyCaptureCancelled;
    public event Action<string>? ShowLyricsHotkeyChangeRequested;

    private ComboBox[] FontBoxes =>
    [
        FontFamilyBox, SimplifiedChineseFontBox, TraditionalChineseFontBox, JapaneseFontBox, EnglishFontBox, KoreanFontBox
    ];

    /// <summary>Shows the song whose lyrics are on the desktop, or that there is
    /// none.</summary>
    public void UpdateCurrentSong(LyricsSelection? selection)
    {
        SongPanel.IsEnabled = selection is not null;
        SongPanel.Opacity = selection is null ? 0.4 : 1;
        if (selection is null)
        {
            SongTitleText.SetMessage(TextBlock.TextProperty, "settings.song.none");
            SongDetailText.SetMessage(TextBlock.TextProperty, "settings.song.none.hint");
        }
        else
        {
            SongTitleText.Text = selection.Track.Title;
            SongDetailText.Text = selection.Track.Album is { Length: > 0 } album
                ? $"{selection.Track.Artist} — {album}"
                : selection.Track.Artist;
        }

        SongSourceRow.Hint = selection?.Selected is { } lyrics
            ? $"{lyrics.ProviderDisplayName} · {lyrics.TimingDisplayName}"
            : UiText.Get("settings.song.noLyrics");
        RestoreAutomaticButton.IsEnabled = selection?.IsRememberedChoice == true;
        UpdatePlaybackOffset(selection?.PlaybackOffset ?? TimeSpan.Zero);
    }

    public void UpdatePlaybackOffset(TimeSpan offset)
    {
        OffsetText.SetMessage(TextBlock.TextProperty, "settings.offset.value", offset.TotalSeconds);
        ResetOffsetButton.Visibility = offset == TimeSpan.Zero ? Visibility.Hidden : Visibility.Visible;
    }

    /// <summary>Shows settings that were changed elsewhere.</summary>
    public void UpdateSettings(LyricsAppearanceSettings settings)
    {
        _settings = settings.Normalize();
        _isLoading = true;
        LoadSettingsIntoControls();
        _isLoading = false;
    }

    public void UpdatePresets(IReadOnlyList<LyricsPreset> presets, LyricsPreset? inUse)
    {
        if (!ReferenceEquals(presets, _presets))
        {
            _presets = presets;
            PresetsGroup.Items.Clear();
            foreach (var preset in presets)
            {
                PresetsGroup.Items.Add(CreatePresetRow(preset));
            }

            PresetsGroup.Visibility = presets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (PresetNameBox.Text.Length == 0)
            {
                PresetNameBox.Text = SuggestPresetName();
            }
        }

        foreach (var (row, preset) in PresetsGroup.Items.Cast<SettingRow>().Zip(presets))
        {
            if (preset == inUse)
            {
                row.SetMessage(SettingRow.HintProperty, "candidates.inUse");
            }
            else
            {
                row.ClearValue(SettingRow.HintProperty);
            }
        }
    }

    private SettingRow CreatePresetRow(LyricsPreset preset)
    {
        var delete = new Button { Margin = new Thickness(0, 0, 14, 0), Style = (Style)FindResource("LinkButton") };
        delete.SetMessage(ContentProperty, "settings.presets.delete");
        var asked = false;
        delete.Click += (_, _) =>
        {
            if (asked)
            {
                PresetDeleteRequested?.Invoke(preset);
                return;
            }

            asked = true;
            delete.SetMessage(ContentProperty, "settings.presets.deleteConfirm");
        };
        delete.MouseLeave += (_, _) => TakeBack();
        delete.LostKeyboardFocus += (_, _) => TakeBack();
        var apply = new Button { Style = (Style)FindResource("PushButton") };
        apply.SetMessage(ContentProperty, "settings.presets.apply");
        apply.Click += (_, _) =>
        {
            // To be changed and saved again under this name.
            PresetNameBox.Text = preset.Name;
            PresetApplyRequested?.Invoke(preset);
        };
        return new SettingRow
        {
            Title = preset.Name,
            Content = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Children = { delete, apply }
            }
        };

        void TakeBack()
        {
            if (asked)
            {
                asked = false;
                delete.SetMessage(ContentProperty, "settings.presets.delete");
            }
        }
    }

    private string SuggestPresetName()
    {
        var used = (_presets ?? []).Select(preset => preset.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return Enumerable.Range(1, used.Count + 1)
            .Select(number => new UiMessage("settings.presets.name", number).ToString())
            .First(name => !used.Contains(name));
    }

    public void UpdateFuriganaEnabled(bool enabled)
    {
        _settings = _settings with { FuriganaEnabled = enabled };
        _isLoading = true;
        FuriganaToggle.IsChecked = enabled;
        _isLoading = false;
        ShowPreviews();
    }

    public void UpdateAutostart(bool enabled) => AutostartToggle.IsChecked = enabled;

    public void UpdateLyricsVisible(bool visible) => LyricsVisibleToggle.IsChecked = visible;

    public void UpdateAppleMusicAccess(AppleMusicAccess access)
    {
        AccountPage.SetMessage(SidebarItem.DetailProperty, access switch
        {
            AppleMusicAccess.Active => "authorization.short.active",
            AppleMusicAccess.Expired => "authorization.short.expired",
            _ => "authorization.short.none"
        });
        AuthorizationRow.SetMessage(SettingRow.HintProperty, access switch
        {
            AppleMusicAccess.Active => "authorization.status.active",
            AppleMusicAccess.Expired => "authorization.status.expired",
            _ => "authorization.status.none"
        });
        AuthorizationRow.NeedsAttention = AccountPage.NeedsAttention = access == AppleMusicAccess.Expired;
    }

    /// <summary>Shows who is signed in to Apple Music, as far as that is known.</summary>
    public void UpdateProfile(AppleMusicProfile? profile)
    {
        var hasName = !string.IsNullOrWhiteSpace(profile?.Name);
        AccountPage.Header = hasName ? profile!.Name : "Apple Music";
        AccountNameText.Text = profile?.Name;
        AccountNameText.Visibility = hasName ? Visibility.Visible : Visibility.Collapsed;
        AccountPage.Picture = AccountPicture.Picture = ReadPicture(profile?.Picture);
    }

    private static BitmapSource? ReadPicture(byte[]? file)
    {
        if (file is null)
        {
            return null;
        }

        try
        {
            var picture = BitmapFrame.Create(
                new MemoryStream(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            picture.Freeze();
            return picture;
        }
        catch (Exception exception) when (exception is NotSupportedException or IOException or ArgumentException)
        {
            return null;
        }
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
        HotkeyRow.SetMessage(SettingRow.HintProperty, status);
        HotkeyRow.NeedsAttention = needsAttention;
    }

    private void LoadSettingsIntoControls()
    {
        CurrentFontSlider.Value = _settings.CurrentFontSize;
        NextFontSlider.Value = _settings.NextFontSize;
        CurrentOpacitySlider.Value = _settings.CurrentOpacity;
        NextOpacitySlider.Value = _settings.NextOpacity;
        CurrentColorWell.Value = _settings.CurrentColor;
        NextColorWell.Value = _settings.NextColor;
        StrokeColorWell.Value = _settings.StrokeColor;
        LoadFonts();
        ChineseConversionBox.SelectedValue = _settings.ChineseConversionMode;
        FuriganaToggle.IsChecked = _settings.FuriganaEnabled;
        WordByWordToggle.IsChecked = _settings.WordByWordEnabled;
        WordMotionToggle.IsChecked = _settings.WordMotionEnabled;
        StrokeToggle.IsChecked = _settings.StrokeEnabled;
        StrokeThicknessSlider.Value = _settings.StrokeThickness;
        ShadowToggle.IsChecked = _settings.ShadowEnabled;
        ThemeModeBox.SelectedValue = _settings.ThemeMode;
        UiLanguageBox.SelectedValue = _settings.UiLanguage;
        SingleLineToggle.IsChecked = _settings.SingleLine;
        VerticalToggle.IsChecked = _settings.Vertical;
        VerticalScrollBox.SelectedValue = _settings.VerticalScroll;
        FollowAppleMusicToggle.IsChecked = _settings.FollowAppleMusic;
        SnapToMiddleToggle.IsChecked = _settings.SnapToMiddle;
        ShowPreviews();
    }

    private void LoadFonts()
    {
        var installed = FontChoice.GetAvailable();
        var chosen = new[]
        {
            _settings.FontFamily, _settings.SimplifiedChineseFontFamily, _settings.TraditionalChineseFontFamily,
            _settings.JapaneseFontFamily, _settings.EnglishFontFamily, _settings.KoreanFontFamily
        };
        foreach (var (box, font) in FontBoxes.Zip(chosen))
        {
            // One that has been removed from the computer stays as it was chosen.
            box.ItemsSource = installed.Any(choice => IsSame(choice, font))
                ? installed
                : [new FontChoice(font, font), .. installed];
            box.SelectedItem = box.Items.Cast<FontChoice>().First(choice => IsSame(choice, font));
        }

        static bool IsSame(FontChoice choice, string font) =>
            string.Equals(choice.Source, font, StringComparison.OrdinalIgnoreCase);
    }

    private void ShowPreviews()
    {
        // The words not sung yet still have the other colors of the next line.
        NextFontRow.IsEnabled = !_settings.SingleLine;
        AppearancePreview.Show(_settings);
        DisplayPreview.Show(_settings);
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
        ChangeHotkey(gesture);
        Keyboard.ClearFocus();
    }

    private void ResetHotkeyButton_OnClick(object sender, RoutedEventArgs e) =>
        ChangeHotkey(GlobalHotkeyGesture.Default);

    private void ChangeHotkey(GlobalHotkeyGesture gesture)
    {
        _settings = (_settings with { ShowLyricsHotkey = gesture.CanonicalText }).Normalize();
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
    private void ColorWell_OnValueChanged(object? sender, EventArgs e) => PublishSettings();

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
            CurrentColor = CurrentColorWell.Value,
            NextColor = NextColorWell.Value,
            CurrentOpacity = CurrentOpacitySlider.Value,
            NextOpacity = NextOpacitySlider.Value,
            FontFamily = ReadFont(FontFamilyBox, _settings.FontFamily),
            SimplifiedChineseFontFamily = ReadFont(SimplifiedChineseFontBox, _settings.SimplifiedChineseFontFamily),
            TraditionalChineseFontFamily = ReadFont(TraditionalChineseFontBox, _settings.TraditionalChineseFontFamily),
            JapaneseFontFamily = ReadFont(JapaneseFontBox, _settings.JapaneseFontFamily),
            EnglishFontFamily = ReadFont(EnglishFontBox, _settings.EnglishFontFamily),
            KoreanFontFamily = ReadFont(KoreanFontBox, _settings.KoreanFontFamily),
            ChineseConversionMode = ChineseConversionBox.SelectedValue is ChineseLyricsConversionMode conversionMode
                ? conversionMode
                : _settings.ChineseConversionMode,
            FuriganaEnabled = FuriganaToggle.IsChecked == true,
            WordByWordEnabled = WordByWordToggle.IsChecked == true,
            WordMotionEnabled = WordMotionToggle.IsChecked == true,
            StrokeEnabled = StrokeToggle.IsChecked == true,
            StrokeThickness = StrokeThicknessSlider.Value,
            StrokeColor = StrokeColorWell.Value,
            ShadowEnabled = ShadowToggle.IsChecked == true,
            SingleLine = SingleLineToggle.IsChecked == true,
            Vertical = VerticalToggle.IsChecked == true,
            VerticalScroll = VerticalScrollBox.SelectedValue is VerticalScrollDirection direction
                ? direction
                : _settings.VerticalScroll,
            FollowAppleMusic = FollowAppleMusicToggle.IsChecked == true,
            SnapToMiddle = SnapToMiddleToggle.IsChecked == true,
            ThemeMode = ThemeModeBox.SelectedValue is ApplicationThemeMode themeMode
                ? themeMode
                : _settings.ThemeMode,
            UiLanguage = UiLanguageBox.SelectedValue as string ?? _settings.UiLanguage
        }).Normalize();
        ShowPreviews();
        SettingsChanged?.Invoke(_settings);
    }

    private static string ReadFont(ComboBox comboBox, string fallback) =>
        (comboBox.SelectedItem as FontChoice)?.Source ?? fallback;

    private void MinimizeButton_OnClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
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
    private void CenterButton_OnClick(object sender, RoutedEventArgs e) =>
        CenterRequested?.Invoke();
    private void AlignmentButton_OnClick(object sender, RoutedEventArgs e) =>
        AlignmentRequested?.Invoke((OverlayAlignment)((Button)sender).Tag);
    private void SavePresetButton_OnClick(object sender, RoutedEventArgs e) => SavePreset();

    private void PresetNameBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SavePreset();
        }
    }

    private void SavePreset()
    {
        var name = PresetNameBox.Text.Trim();
        PresetNameBox.Text = name.Length > 0 ? name : SuggestPresetName();
        PresetSaveRequested?.Invoke(PresetNameBox.Text);
    }

    private void AuthorizationButton_OnClick(object sender, RoutedEventArgs e) =>
        AuthorizationRequested?.Invoke();

    private void Link_OnClick(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo((string)((Button)sender).Tag) { UseShellExecute = true });

    private static void SetOptions(ComboBox comboBox, params Option[] options)
    {
        comboBox.ItemsSource = options;
        comboBox.DisplayMemberPath = nameof(Option.Name);
        comboBox.SelectedValuePath = nameof(Option.Value);
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (var option in new[] { ChineseConversionBox, VerticalScrollBox, UiLanguageBox }
            .SelectMany(comboBox => comboBox.ItemsSource.Cast<Option>()))
        {
            option.Refresh();
        }

        var wasLoading = _isLoading;
        _isLoading = true;
        LoadFonts();
        _isLoading = wasLoading;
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

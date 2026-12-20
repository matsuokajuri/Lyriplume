using System.Windows;
using System.Windows.Controls;
using AppleMusicDesktopLyrics.Core.Localization;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;
using Microsoft.Win32;

namespace AppleMusicDesktopLyrics.App.Tests;

public sealed class SettingsWindowTests
{
    // Nothing here is a default, so a setting the window forgets shows up.
    private static readonly LyricsAppearanceSettings Changed = new LyricsAppearanceSettings
    {
        CurrentFontSize = 41,
        NextFontSize = 23,
        CurrentColor = "#FF112233",
        NextColor = "#FF445566",
        CurrentOpacity = 0.9,
        NextOpacity = 0.5,
        FontFamily = "Segoe UI",
        SimplifiedChineseFontFamily = "SimSun",
        TraditionalChineseFontFamily = "Microsoft YaHei UI",
        JapaneseFontFamily = "MS Gothic",
        EnglishFontFamily = "Arial",
        KoreanFontFamily = "Segoe UI",
        ChineseConversionMode = ChineseLyricsConversionMode.Traditional,
        FuriganaEnabled = true,
        WordByWordEnabled = false,
        WordMotionEnabled = false,
        StrokeEnabled = false,
        StrokeThickness = 2.5,
        StrokeColor = "#FF778899",
        ShadowEnabled = false,
        OverlayWidth = 900,
        ThemeMode = ApplicationThemeMode.Light,
        UiLanguage = "ko",
        ShowLyricsHotkey = "Ctrl+Shift+L"
    }.Normalize();

    [Fact]
    public void TheTestChangesEverySetting()
    {
        var defaults = new LyricsAppearanceSettings().Normalize();
        Assert.All(typeof(LyricsAppearanceSettings).GetProperties().Where(property => property.CanWrite),
            property => Assert.NotEqual(property.GetValue(defaults), property.GetValue(Changed)));
    }

    [Fact]
    public Task EverySettingIsShownAndGivenBack() => Ui.RunAsync(async () =>
    {
        var window = Ui.Offscreen(new SettingsWindow(Changed));
        var published = new List<LyricsAppearanceSettings>();
        window.SettingsChanged += published.Add;
        window.Show();
        await Ui.SettleAsync();
        Assert.Empty(published);

        Ui.Click(window.Find<CheckBox>("ShadowToggle"));
        Assert.Equal(Changed with { ShadowEnabled = true }, Assert.Single(published));
        window.Close();
    });

    [Fact]
    public Task EveryControlChangesItsSetting() => Ui.RunAsync(async () =>
    {
        var defaults = new LyricsAppearanceSettings().Normalize();
        var edited = Ui.Offscreen(new SettingsWindow(defaults));
        var wanted = Ui.Offscreen(new SettingsWindow(Changed));
        LyricsAppearanceSettings? published = null;
        edited.SettingsChanged += settings => published = settings;
        edited.Show();
        wanted.Show();
        await Ui.SettleAsync();

        // Operate every control until the window looks like the wanted one.
        foreach (var control in Controls(edited).Where(control => control.Name is not ("HotkeyBox" or "AutostartToggle")))
        {
            switch (control, wanted.FindName(control.Name))
            {
                case (TextBox box, TextBox source):
                    box.Text = source.Text;
                    break;
                case (Slider slider, Slider source):
                    slider.Value = source.Value;
                    break;
                case (ComboBox box, ComboBox source):
                    box.SelectedIndex = source.SelectedIndex;
                    break;
                case (CheckBox toggle, CheckBox source) when toggle.IsChecked != source.IsChecked:
                    Ui.Click(toggle);
                    break;
            }
        }

        // These two are not set with a control of this kind.
        Assert.Equal(
            Changed with { OverlayWidth = defaults.OverlayWidth, ShowLyricsHotkey = defaults.ShowLyricsHotkey },
            published);
        edited.Close();
        wanted.Close();
    });

    private static IEnumerable<Control> Controls(DependencyObject parent) =>
        LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>().SelectMany(child =>
            Controls(child).Concat(
                child is (TextBox or Slider or ComboBox or CheckBox) and Control { Name.Length: > 0 } control
                    ? [control]
                    : []));

    [Fact]
    public Task SwitchingWordByWordOffDisablesItsMotion() => Ui.RunAsync(async () =>
    {
        var window = Ui.Offscreen(new SettingsWindow(new LyricsAppearanceSettings()));
        window.Show();
        await Ui.SettleAsync();
        var motion = window.Find<CheckBox>("WordMotionToggle");
        Assert.True(motion.IsEnabled);
        Ui.Click(window.Find<CheckBox>("WordByWordToggle"));
        await Ui.SettleAsync();
        Assert.False(motion.IsEnabled);
        window.Close();
    });

    [Fact]
    public Task AutostartAndSignInShowTheirState() => Ui.RunAsync(() =>
    {
        var window = Ui.Offscreen(new SettingsWindow(new LyricsAppearanceSettings()));
        bool? requested = null;
        window.AutostartChangeRequested += enabled => requested = enabled;
        window.UpdateAutostart(true);
        Assert.Null(requested);
        Ui.Click(window.Find<CheckBox>("AutostartToggle"));
        Assert.False(requested);

        window.UpdateAppleMusicAuthorization(
            new UiMessage("authorization.status.active"), needsAttention: true);
        Assert.Equal(UiText.Get("authorization.status.active"), window.Find<TextBlock>("AuthorizationStatusText").Text);
        window.Close();
    });

    [Theory]
    [InlineData("", "Ctrl+Alt+D")]
    [InlineData("D", "Ctrl+Alt+J")] // US-International, Polish, Czech
    [InlineData("DJ", "Ctrl+Alt+H")] // Hungarian
    [InlineData("DJH", "Ctrl+Alt+F10")]
    public void TheDefaultShortcutDoesNotGetInTheWayOfTyping(string typed, string expected) =>
        Assert.Equal(expected, GlobalHotkeyGesture.ChooseDefault(
            gesture => typed.Contains(gesture.Key.ToString())).CanonicalText);

    [Fact]
    public void KeysThatTypeAreRecognized()
    {
        // The same on every keyboard, unlike what Ctrl+Alt does.
        Assert.True(KeyboardLayouts.Types('5'));
        Assert.False(KeyboardLayouts.Types('D', KeyboardLayouts.Control));
        Assert.False(KeyboardLayouts.Types(0x79, KeyboardLayouts.Control, KeyboardLayouts.Alt)); // F10
        Assert.False(KeyboardLayouts.Types(
            GlobalHotkeyGesture.Default.VirtualKey, KeyboardLayouts.Control, KeyboardLayouts.Alt));
    }

    [Fact]
    public void AutostartFollowsWindowsOwnSwitch()
    {
        var root = $@"Software\AppleMusicDesktopLyrics.Tests.{Guid.NewGuid():N}";
        try
        {
            var autostart = new AutostartRegistration("Test", root + @"\Run", root + @"\Approved");
            Assert.False(autostart.IsEnabled);
            autostart.SetEnabled(true);
            Assert.True(autostart.IsEnabled);
            using (var run = Registry.CurrentUser.OpenSubKey(root + @"\Run"))
            {
                Assert.Equal($"\"{Environment.ProcessPath}\" --background", run!.GetValue("Test"));
            }

            // Switched off in Task Manager, then on again here.
            using (var approved = Registry.CurrentUser.CreateSubKey(root + @"\Approved"))
            {
                approved.SetValue("Test", new byte[] { 3, 0, 0, 0 });
            }

            Assert.False(autostart.IsEnabled);
            autostart.SetEnabled(true);
            Assert.True(autostart.IsEnabled);
            autostart.SetEnabled(false);
            Assert.False(autostart.IsEnabled);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lyriplume.App.Controls;
using Lyriplume.Core.Localization;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;
using Lyriplume.Core.Tests;
using Microsoft.Win32;

namespace Lyriplume.App.Tests;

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
        StrokeEnabled = true,
        StrokeThickness = 2.5,
        StrokeColor = "#FF778899",
        ShadowEnabled = false,
        SingleLine = true,
        Vertical = true,
        VerticalScroll = VerticalScrollDirection.RightToLeft,
        FollowAppleMusic = true,
        SnapToMiddle = false,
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
        foreach (var control in Controls(edited).Where(control => control.Name is not ("HotkeyBox" or "AutostartToggle" or "LyricsVisibleToggle")))
        {
            switch (control, wanted.FindName(control.Name))
            {
                case (ColorWell well, ColorWell source):
                    well.Choose(source.Value);
                    break;
                case (Slider slider, Slider source):
                    slider.Value = source.Value;
                    break;
                case (System.Windows.Controls.Primitives.Selector list, System.Windows.Controls.Primitives.Selector source):
                    list.SelectedIndex = source.SelectedIndex;
                    break;
                case (CheckBox toggle, CheckBox source) when toggle.IsChecked != source.IsChecked:
                    Ui.Click(toggle);
                    break;
            }
        }

        // This one is not set with a control of this kind.
        Assert.Equal(
            Changed with { ShowLyricsHotkey = defaults.ShowLyricsHotkey },
            published);
        edited.Close();
        wanted.Close();
    });

    private static IEnumerable<Control> Controls(DependencyObject parent) =>
        LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>().SelectMany(child =>
            child is (TextBox or Slider or ComboBox or ListBox or CheckBox or ColorWell) and Control { Name.Length: > 0 } control
                ? [control]
                : Controls(child));

    [Fact]
    public Task SettingsChangedElsewhereAreShown() => Ui.RunAsync(() =>
    {
        var window = Ui.Offscreen(new SettingsWindow(new LyricsAppearanceSettings()));
        LyricsAppearanceSettings? published = null;
        window.SettingsChanged += settings => published = settings;
        Assert.True(window.Find<SettingRow>("NextFontRow").IsEnabled);
        window.UpdateSettings(Changed);
        Assert.Null(published);
        // There is no next line to give a size.
        Assert.False(window.Find<SettingRow>("NextFontRow").IsEnabled);
        Ui.Click(window.Find<CheckBox>("ShadowToggle"));
        Assert.Equal(Changed with { ShadowEnabled = true }, published);
        window.Close();
    });

    [Fact]
    public Task PresetsAreListed() => Ui.RunAsync(async () =>
    {
        var window = Ui.Offscreen(new SettingsWindow(new LyricsAppearanceSettings()));
        var requests = new List<string>();
        window.PresetSaveRequested += name => requests.Add("save " + name);
        window.PresetApplyRequested += preset => requests.Add("apply " + preset.Name);
        window.PresetDeleteRequested += preset => requests.Add("delete " + preset.Name);
        var group = window.Find<SettingsGroup>("PresetsGroup");
        var name = window.Find<TextBox>("PresetNameBox");
        window.UpdatePresets([], null);
        Assert.Equal(("预设 1", Visibility.Collapsed), (name.Text, group.Visibility));

        LyricsPreset[] presets = [LyricsPreset.Of("预设 1", Changed, null), LyricsPreset.Of("Wide", Changed, null)];
        window.UpdatePresets(presets, presets[1]);
        window.Find<Sidebar>("Pages").SelectedIndex = 4;
        window.Show();
        await Ui.SettleAsync();
        var rows = group.Items.Cast<SettingRow>().ToArray();
        Assert.Equal([("预设 1", null), ("Wide", "正在使用")], rows.Select(row => (row.Title, row.Hint)));
        window.UpdatePresets(presets, null);
        Assert.Same(rows[1], group.Items[1]);
        Assert.Null(rows[1].Hint);

        name.Text = " ";
        Ui.Click(window.Find<Button>("SavePresetButton"));
        var buttons = ((StackPanel)rows[1].Content).Children.OfType<Button>().ToArray();
        Ui.Click(buttons[1]);
        Assert.Equal("Wide", name.Text);
        // Deleting takes a second click.
        Ui.Click(buttons[0]);
        Assert.Equal(["save 预设 2", "apply Wide"], requests);
        Assert.Equal("确定删除？", buttons[0].Content);
        Ui.Click(buttons[0]);
        Assert.Equal("delete Wide", requests[^1]);
        window.Close();
    });

    [Fact]
    public void PresetsSurviveARestartAndABrokenFile()
    {
        var folder = Directory.CreateTempSubdirectory("lyriplume-presets-").FullName;
        try
        {
            var path = Path.Combine(folder, "presets.json");
            var store = new LyricsPresetStore(path);
            Assert.Empty(store.Presets);
            var first = LyricsPreset.Of("One", Changed, new OverlayPlacement(5, 6, OverlayAlignment.Top));
            // What concerns the whole app is not part of it.
            Assert.Equal(new LyricsAppearanceSettings().UiLanguage, first.Look.UiLanguage);
            Assert.False(first.Look.FollowAppleMusic);
            Assert.True(store.Put(first));
            Assert.True(store.Put(LyricsPreset.Of("Two", new LyricsAppearanceSettings(), null)));
            Assert.Equal(store.Presets, new LyricsPresetStore(path).Presets);

            // The same name again, in the same place.
            var changed = first with { Name = "one", Placement = null };
            store.Put(changed);
            Assert.Equal([changed, store.Presets[1]], new LyricsPresetStore(path).Presets);
            store.Remove(changed);
            Assert.Equal("Two", Assert.Single(new LyricsPresetStore(path).Presets).Name);

            File.WriteAllText(path, "[null, { \"Name\": \"No look\" }, { \"Name\": \"Odd\", \"Look\": { \"CurrentFontSize\": 900 } }]");
            Assert.Equal(64, Assert.Single(new LyricsPresetStore(path).Presets).Look.CurrentFontSize);
            File.WriteAllText(path, "{ broken");
            Assert.Empty(new LyricsPresetStore(path).Presets);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public Task WhoIsSignedInIsShown() => Ui.RunAsync(() =>
    {
        var window = Ui.Offscreen(new SettingsWindow(new LyricsAppearanceSettings()));
        var account = window.Find<SidebarItem>("AccountPage");
        Assert.Equal(("Apple Music", null), ((string)account.Header, account.Picture));

        using var file = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(
            2, 2, 96, 96, PixelFormats.Bgr32, null, new byte[16], 8)));
        encoder.Save(file);
        window.UpdateProfile(new AppleMusicProfile("Somebody", file.ToArray()));
        Assert.Equal("Somebody", account.Header);
        Assert.NotNull(account.Picture);
        Assert.NotNull(window.Find<Avatar>("AccountPicture").Picture);

        // Not a picture: the figure stays.
        window.UpdateProfile(new AppleMusicProfile("", [1, 2, 3]));
        Assert.Equal(("Apple Music", null), ((string)account.Header, account.Picture));
        window.Close();
    });

    [Fact]
    public Task TheCurrentSongIsShown() => Ui.RunAsync(() =>
    {
        var window = Ui.Offscreen(new SettingsWindow(new LyricsAppearanceSettings()));
        var panel = window.Find<StackPanel>("SongPanel");
        Assert.False(panel.IsEnabled);

        var track = TestData.Track();
        var lyrics = TestData.Candidate("kugou", "1", track);
        window.UpdateCurrentSong(new LyricsSelection(
            track, "song", [lyrics], lyrics, [], IsRememberedChoice: true, PlaybackOffset: TimeSpan.FromSeconds(0.3)));
        Assert.True(panel.IsEnabled);
        Assert.Equal(track.Title, window.Find<TextBlock>("SongTitleText").Text);
        Assert.Equal("酷狗音乐 · 逐行", window.Find<SettingRow>("SongSourceRow").Hint);
        Assert.Equal("+0.3 秒", window.Find<TextBlock>("OffsetText").Text);
        Assert.True(window.Find<Button>("RestoreAutomaticButton").IsEnabled);

        window.UpdateCurrentSong(null);
        Assert.False(panel.IsEnabled);
        Assert.Equal(UiText.Get("settings.song.none"), window.Find<TextBlock>("SongTitleText").Text);
        window.Close();
    });

    [Fact]
    public Task AnyColorCanBePicked() => Ui.RunAsync(() =>
    {
        var well = new ColorWell { Value = "#FF3B82F6" };
        var changes = 0;
        well.ValueChanged += (_, _) => changes++;
        Slider Find(string name) => (Slider)well.FindName(name);

        // Through the picker and back: the same color, and no change of its own.
        Assert.Equal(217, Find("HueSlider").Value, 0);
        Assert.Equal(0, changes);
        Find("HueSlider").Value = 0;
        Assert.Equal("#FFF63B3B", well.Value);
        Find("OpacitySlider").Value = 0.5;
        Assert.Equal("#80F63B3B", well.Value);
        Assert.Equal(2, changes);

        // Gray has no hue; the picker keeps the one it shows.
        well.Value = "#FF808080";
        Find("HueSlider").Value = 120;
        Assert.Equal("#FF808080", well.Value);
        Assert.Equal(120, Find("HueSlider").Value);
    });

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

        var row = window.Find<SettingRow>("AuthorizationRow");
        window.UpdateAppleMusicAccess(AppleMusicAccess.Active);
        Assert.Equal(UiText.Get("authorization.status.active"), row.Hint);
        Assert.False(row.NeedsAttention);
        window.UpdateAppleMusicAccess(AppleMusicAccess.Expired);
        Assert.Equal(UiText.Get("authorization.short.expired"), window.Find<SidebarItem>("AccountPage").Detail);
        Assert.True(row.NeedsAttention);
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
        var root = $@"Software\Lyriplume.Tests.{Guid.NewGuid():N}";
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

            // The program was renamed or moved. Switched off in Task Manager, it stays off.
            using (var approved = Registry.CurrentUser.CreateSubKey(root + @"\Approved"))
            using (var run = Registry.CurrentUser.CreateSubKey(root + @"\Run"))
            {
                approved.SetValue("Test", new byte[] { 3, 0, 0, 0 });
                var present = run.GetValue("Test");
                autostart.RepairPath();
                Assert.Equal(present, run.GetValue("Test"));
                run.SetValue("Test", "\"C:\\Not there\\AppleMusicDesktopLyrics.App.exe\" --background");
                autostart.RepairPath();
                Assert.Equal(present, run.GetValue("Test"));
                Assert.False(autostart.IsEnabled);

                // What starts a program that is there is left alone.
                var other = $"\"{Environment.SystemDirectory}\\notepad.exe\"";
                run.SetValue("Test", other);
                autostart.RepairPath();
                Assert.Equal(other, run.GetValue("Test"));
            }

            autostart.SetEnabled(false);
            Assert.False(autostart.IsEnabled);
            autostart.RepairPath();
            Assert.False(autostart.IsEnabled);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lyriplume.App.Controls;
using Lyriplume.Core.Localization;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;
using Lyriplume.Core.Tests;
using static Lyriplume.App.RetainedLyricsControl;
using static Lyriplume.App.Tests.Overlay;

namespace Lyriplume.App.Tests;

/// <summary>The overlay window, with stand-ins for Apple Music and the system.</summary>
public sealed class MainWindowTests
{
    private const string Lyrics = "[00:01.00]第一句\n[00:04.00]第二句\n[00:07.00]第三句";

    [Fact]
    public Task TheLineOfThePlaybackPositionIsShown() => RunAsync(async overlay =>
    {
        overlay.Seek(5);
        await overlay.PlayAsync(Lyrics);
        var viewport = overlay.Viewport;
        // ♪ before the first line, the lines, and dots until the song ends.
        await Ui.UntilAsync(() => viewport.LineCount == 5, "the lyrics are shown");
        await Ui.UntilAsync(
            () => viewport.GetLineState(2).Placement == LinePlacement.Top, "the second line is current");
        Assert.Equal("第二句", viewport.GetLineState(2).Highlight.Text);
        Assert.Equal(LinePlacement.Preview, viewport.GetLineState(3).Placement);

        overlay.Seek(8);
        await Ui.UntilAsync(
            () => viewport.GetLineState(3).Placement == LinePlacement.Top, "the third line is current");
    });

    [Fact]
    public Task WithoutLyricsTheSourcesCanStillBeOpened() => RunAsync(async overlay =>
    {
        Assert.Contains("播放一首歌", overlay.Viewport.GetLineState(0).Highlight.Text);
        await overlay.PlayAsync(null);
        await Ui.UntilAsync(
            () => overlay.Viewport.GetLineState(0).Highlight.Text.Contains("自定义匹配"), "the notice is shown");
        Assert.True(overlay.Window.Find<Button>("ChooseButton").IsEnabled);
    });

    [Fact]
    public Task FuriganaCanBeSwitchedOnTheOverlay() => RunAsync(async overlay =>
    {
        overlay.Seek(2);
        await overlay.PlayAsync("[00:01.00]夜空に光る\n[00:04.00]かなの歌");
        var button = overlay.Window.Find<Button>("FuriganaButton");
        await Ui.UntilAsync(() => button.IsEnabled, "the Japanese lyrics are shown");
        var height = overlay.Window.Height;
        Assert.Null(overlay.Viewport.GetLineState(1).Highlight.FuriganaSegments);

        Ui.Click(button);
        Assert.Contains(overlay.Viewport.GetLineState(1).Highlight.FuriganaSegments!, segment => segment.HasReading);
        Assert.True(overlay.Window.Height > height);
        Assert.True(overlay.AppearanceStore.Load().FuriganaEnabled);
    });

    [Fact]
    public Task StartedWithWindowsItStaysHiddenUntilMusicPlays() => RunAsync(async overlay =>
    {
        Assert.False(overlay.Window.IsVisible);
        Assert.Equal(1, overlay.Window.Opacity);
        overlay.Seek(5);
        await overlay.PlayAsync(Lyrics);
        await Ui.UntilAsync(() => overlay.Window.IsVisible, "the overlay is shown");
        await Ui.UntilAsync(
            () => overlay.Viewport.LineCount == 5
                && overlay.Viewport.GetLineState(2).Placement == LinePlacement.Top,
            "the lyrics follow the playback");
    }, startInBackground: true);

    [Fact]
    public Task ItReturnsToTheSavedPlace() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        AssertPlace(window, Screen.Left + 700, Screen.Top + 600);

        window.Hide();
        window.BringToFront();
        await Ui.SettleAsync();
        AssertPlace(window, Screen.Left + 700, Screen.Top + 600);
    }, placement: new OverlayPlacement(Screen.Left + 700, Screen.Top + 600));

    [Fact]
    public Task ItIsAsWideAsTheLyrics() => RunAsync(async overlay =>
    {
        var background = overlay.Window.Find<Border>("HoverBackground");
        var window = overlay.Window.Width;
        overlay.Seek(2);
        await overlay.PlayAsync($"[00:01.00]短\n[00:04.00]短\n[00:07.00]{new string('長', 30)}\n[00:10.00]短\n[00:13.00]{new string('長', 99)}");
        await Ui.UntilAsync(() => overlay.Viewport.LineCount == 7, "the lyrics are shown");
        await Ui.SettleAsync();
        // Never narrower than the buttons.
        var toolbar = overlay.Window.Find<Border>("Toolbar").ActualWidth;
        Assert.InRange(toolbar, 300, 600);
        Assert.Equal(toolbar + 36, background.ActualWidth, 1);

        overlay.Seek(8);
        var longLine = LongLine;
        await Ui.UntilAsync(() => Math.Abs(background.ActualWidth - longLine) < 1, "it has grown with the line");
        overlay.Seek(14);
        await Ui.UntilAsync(() => background.ActualWidth > longLine + 10, "it grows with the longest line");
        await Ui.UntilAsync(() => !overlay.Viewport.IsAnimating, "the lines have settled");
        Assert.InRange(background.ActualWidth, window - 20, window);
        // The window itself stays as it is.
        Assert.Equal(window, overlay.Window.Width);
        Assert.Equal(Screen.Right - Screen.Left - 16, window);
    });

    [Fact]
    public Task NearTheSideOfTheScreenItMakesRoomForTheSong() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        await overlay.PlayAsync(Lyrics);
        await Ui.UntilAsync(() => overlay.Viewport.LineCount == 5, "the lyrics are shown");
        await Ui.SettleAsync();
        var half = (window.Find<Border>("Toolbar").ActualWidth + 36) / 2;
        Drag(window)(Screen.Left - 100, Screen.Top + 200);
        window.EndDrag();
        await Ui.UntilAsync(() => Math.Abs(Center(window) - (Screen.Left + 8 + half)) < 1, "it has come back to the screen");

        // A song with a long line needs more room, the next one does not.
        await overlay.PlayAsync(TestData.Track("Long"), $"[00:01.00]{new string('長', 30)}");
        await Ui.UntilAsync(() => Math.Abs(Center(window) - (Screen.Left + 8 + LongLine / 2)) < 1, "there is room");
        await overlay.PlayAsync(TestData.Track("Short"), Lyrics);
        await Ui.UntilAsync(() => Math.Abs(Center(window) - (Screen.Left + 8 + half)) < 1, "it is back");
    });

    /// <summary>The width with a line of 30 characters.</summary>
    private static double LongLine => 30 * new LyricsAppearanceSettings().CurrentFontSize + 56;

    private static double Center(Window window) => window.Left + window.ActualWidth / 2;

    [Fact]
    public Task AGrowingOverlayKeepsItsBottomEdge() => RunAsync(async overlay =>
    {
        var bottom = overlay.Window.Top + overlay.Window.ActualHeight;
        Assert.Equal(Screen.Bottom - 38, bottom, 1d);
        await overlay.PlayAsync("[00:01.00]夜空に光る");
        var button = overlay.Window.Find<Button>("FuriganaButton");
        await Ui.UntilAsync(() => button.IsEnabled, "the Japanese lyrics are shown");
        Ui.Click(button);
        await Ui.SettleAsync();
        Assert.Equal(bottom, overlay.Window.Top + overlay.Window.ActualHeight, 1d);
    });

    [Fact]
    public Task ANoticeGoesAwayAlsoWhenNothingPlays() => RunAsync(async overlay =>
    {
        string Shown() => overlay.Viewport.GetLineState(0).Highlight.Text;
        var idle = UiText.Get("status.playSomething");
        overlay.Window.ShowTransientMessage(new UiMessage("status.tokenRejected"));
        Assert.Equal(UiText.Get("status.tokenRejected"), Shown());
        await Ui.UntilAsync(() => Shown() == idle, "the notice has gone");

        await overlay.PlayAsync(null);
        await Ui.UntilAsync(() => Shown() == UiText.Get("status.notFound"), "the result is shown");
        overlay.Window.ShowTransientMessage(new UiMessage("status.tokenRejected"));
        await Ui.UntilAsync(() => Shown() == UiText.Get("status.notFound"), "the result is shown again");
    });

    [Fact]
    public Task TheButtonsAppearUnderThePointerUnlessLocked() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        var toolbar = window.Find<Border>("Toolbar");
        void Move(RoutedEvent to) => window.Find<Grid>("OverlayRoot").RaiseEvent(
            new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = to });
        Assert.Equal(0, toolbar.Opacity);
        Move(Mouse.MouseEnterEvent);
        Assert.True(toolbar.IsHitTestVisible);
        await Ui.UntilAsync(() => toolbar.Opacity == 1, "the buttons have appeared");
        Move(Mouse.MouseLeaveEvent);
        Assert.False(toolbar.IsHitTestVisible);
        await Ui.UntilAsync(() => toolbar.Opacity == 0, "the buttons have gone");

        window.SetLocked(true);
        Move(Mouse.MouseEnterEvent);
        await Task.Delay(50);
        Assert.Equal(0, toolbar.Opacity);
        window.SetLocked(false);
        Move(Mouse.MouseEnterEvent);
        await Ui.UntilAsync(() => toolbar.Opacity == 1, "the buttons have appeared again");
    });

    [Fact]
    public Task TheOffsetIsShownAndCanBeReset() => RunAsync(async overlay =>
    {
        await overlay.PlayAsync(Lyrics);
        var offset = overlay.Window.Find<Button>("OffsetIndicator");
        await Ui.UntilAsync(() => (string)offset.Content == "0.0 秒", "the song is shown");
        Ui.Click(overlay.Window.Find<Button>("AdvanceButton"));
        await Ui.UntilAsync(() => (string)offset.Content == "+0.1 秒", "the lyrics are earlier");
        Ui.Click(offset);
        await Ui.UntilAsync(() => (string)offset.Content == "0.0 秒", "the offset is gone");
    });

    [Fact]
    public Task ChoosingALanguageChangesWhatIsOnScreen() => RunAsync(async overlay =>
    {
        try
        {
            Ui.Click(overlay.Window.Find<Button>("SettingsButton"));
            var settings = Application.Current.Windows.OfType<SettingsWindow>().Single();
            await Ui.SettleAsync();
            settings.Find<ComboBox>("UiLanguageBox").SelectedValue = "en";

            Assert.Equal("Play a song in Apple Music", overlay.Viewport.GetLineState(0).Highlight.Text);
            Assert.Equal("Previous", overlay.Window.Find<StackPanel>("ToolbarPanel").Children.OfType<Button>().First().ToolTip);
            Assert.Equal("Only for Japanese lyrics", overlay.Window.Find<Button>("FuriganaButton").ToolTip);
            Assert.Equal("Settings", settings.Title);
            Assert.StartsWith("Not set up.", settings.Find<SettingRow>("AuthorizationRow").Hint);
            Assert.Equal("0.0 s", settings.Find<TextBlock>("OffsetText").Text);
            Assert.Equal("Nothing is playing", settings.Find<TextBlock>("SongTitleText").Text);
            settings.Find<Sidebar>("Pages").SelectedIndex = 6;
            await Ui.SettleAsync();
            Assert.Equal("English", TextOf(settings.Find<ComboBox>("UiLanguageBox")));
            // The setting is written a moment after the last change.
            await Ui.UntilAsync(() => overlay.AppearanceStore.Load().UiLanguage == "en", "the choice is saved");
            settings.Close();

            // Lyrics are not touched by it.
            overlay.Seek(5);
            await overlay.PlayAsync(Lyrics);
            await Ui.UntilAsync(() => overlay.Viewport.LineCount == 5, "the lyrics are shown");
            InterfaceLanguage.Apply("ja");
            Assert.Equal("第二句", overlay.Viewport.GetLineState(2).Highlight.Text);
        }
        finally
        {
            InterfaceLanguage.Apply("zh-Hans");
        }
    });

    private static SettingsWindow OpenSettings(Overlay overlay)
    {
        Ui.Click(overlay.Window.Find<Button>("SettingsButton"));
        return Application.Current.Windows.OfType<SettingsWindow>().Single();
    }

    [Fact]
    public Task OnlyTheLyricsStayInFront() => RunAsync(async overlay =>
    {
        await overlay.PlayAsync(Lyrics);
        var settings = OpenSettings(overlay);
        Ui.Click(overlay.Window.Find<Button>("ChooseButton"));
        var sources = Application.Current.Windows.OfType<CandidateWindow>().Single();
        await Ui.SettleAsync();
        Assert.True(IsTopmost(overlay.Window));
        // Neither themselves nor through a window that owns them.
        foreach (var window in new Window[] { settings, sources })
        {
            Assert.Null(window.Owner);
            Assert.False(IsTopmost(window));
        }

        settings.WindowState = WindowState.Minimized;
        Assert.Same(settings, OpenSettings(overlay));
        Assert.Equal(WindowState.Normal, settings.WindowState);
        settings.Close();
        sources.Close();
    });

    [Fact]
    public Task TheSignInDoesNotBlockTheSettings() => RunAsync(async overlay =>
    {
        var settings = OpenSettings(overlay);
        await Ui.SettleAsync();
        void Open() => Ui.Click((Button)settings.Find<SettingRow>("AuthorizationRow").Content);
        AppleMusicAuthorizationWindow[] Dialogs() =>
            Application.Current.Windows.OfType<AppleMusicAuthorizationWindow>().ToArray();
        Open();
        var dialog = Assert.Single(Dialogs());
        // Owned: always in front of the settings, but not of other programs.
        Assert.Same(settings, dialog.Owner);
        Assert.False(IsTopmost(dialog));
        Assert.True(IsWindowEnabled(Handle(settings)));
        Open();
        Assert.Same(dialog, Assert.Single(Dialogs()));

        dialog.Close();
        Open();
        Assert.NotSame(dialog, Assert.Single(Dialogs()));
        settings.Close();
        Assert.Empty(Dialogs());
    });

    [Fact]
    public Task ItComesAndGoesWithAppleMusic() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        Assert.False(window.IsVisible);
        overlay.AppleMusic.Open();
        Assert.True(window.IsVisible);
        overlay.AppleMusic.Close();
        Assert.False(window.IsVisible);

        // Hidden by the user, it stays so until the next time.
        overlay.AppleMusic.Open();
        Ui.Click(window.Find<Button>("HideButton"));
        await overlay.PlayAsync(Lyrics);
        await Ui.UntilAsync(() => overlay.Viewport.LineCount == 5, "the lyrics are there");
        Assert.False(window.IsVisible);
        overlay.AppleMusic.Close();
        overlay.AppleMusic.Open();
        Assert.True(window.IsVisible);
    }, startInBackground: true, appearance: new LyricsAppearanceSettings { FollowAppleMusic = true });

    [Fact]
    public Task WithAppleMusicOpenAlreadyItIsShownAtOnce() => RunAsync(overlay =>
    {
        Assert.True(overlay.Window.IsVisible);
        return Task.CompletedTask;
    }, startInBackground: true, appearance: new LyricsAppearanceSettings { FollowAppleMusic = true }, isAppleMusicOpen: true);

    [Fact]
    public Task FollowingAppleMusicNeedsToStartWithWindows() => RunAsync(async overlay =>
    {
        var settings = OpenSettings(overlay);
        await Ui.SettleAsync();
        var toggle = settings.Find<CheckBox>("FollowAppleMusicToggle");
        Assert.False(overlay.Autostart.IsEnabled);
        Ui.Click(toggle);
        Assert.Equal((true, true, true), (
            overlay.AppleMusic.IsWatched, overlay.Autostart.IsEnabled, settings.Find<CheckBox>("AutostartToggle").IsChecked == true));
        Ui.Click(toggle);
        Assert.Equal((false, true), (overlay.AppleMusic.IsWatched, overlay.Autostart.IsEnabled));
        settings.Close();
    });

    [Fact]
    public Task AppleMusicIsOpenWhileItHasAWindow() => Ui.RunAsync(async () =>
    {
        // This process in place of Apple Music. Windows that are not in the taskbar, as
        // those of the other tests, do not count.
        var events = new List<string>();
        using var watcher = new AppleMusicWatcher("none")
        {
            WindowChange = TimeSpan.FromMilliseconds(200),
            FindProcesses = () => [System.Diagnostics.Process.GetCurrentProcess()]
        };
        watcher.Opened += () => events.Add("opened");
        watcher.Closed += () => events.Add("closed");
        var first = CreateWindow();
        var second = CreateWindow();
        watcher.Check();
        watcher.Start();
        Assert.False(watcher.IsRunning);
        watcher.Check();
        Assert.Empty(events);

        first.Show();
        watcher.Check();
        watcher.Check();
        Assert.Equal((true, "opened"), (watcher.IsRunning, Assert.Single(events)));
        first.WindowState = WindowState.Minimized;
        await Task.Delay(300);
        Assert.Single(events);

        // Another window in its place.
        first.Hide();
        await Task.Delay(50);
        second.Show();
        await Task.Delay(300);
        Assert.Single(events);

        second.Close();
        await Ui.UntilAsync(() => events.Count == 2, "it is closed");
        Assert.Equal(("closed", false), (events[1], watcher.IsRunning));

        // Open before it is watched.
        watcher.Stop();
        first.Show();
        watcher.Start();
        Assert.True(watcher.IsRunning);
        watcher.Stop();
        first.Close();
        await Task.Delay(300);
        Assert.Equal(2, events.Count);

        static Window CreateWindow()
        {
            var window = Ui.Offscreen(new Window { Width = 100, Height = 100 });
            window.ShowInTaskbar = true;
            return window;
        }
    });

    [Fact]
    public Task ItMovesToWhereTheSettingsSay() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        var settings = OpenSettings(overlay);
        await Ui.SettleAsync();
        async Task PlaceAsync(string button, double center, Func<double> bottom)
        {
            Ui.Click(settings.Find<Button>(button));
            await Ui.UntilAsync(
                () => Math.Abs(Center(window) - center) < 1 && Math.Abs(window.Top + window.ActualHeight - bottom()) < 1, button);
        }

        var left = Screen.Left + 700;
        await PlaceAsync("TopButton", left, () => Screen.Top + 8 + window.ActualHeight);
        // It grows downwards from there.
        Ui.Click(settings.Find<CheckBox>("SingleLineToggle"));
        await Ui.SettleAsync();
        AssertPlace(window, left, Screen.Top + 8 + window.ActualHeight);
        await PlaceAsync("CenterButton", (Screen.Left + Screen.Right) / 2, () => Screen.Top + 8 + window.ActualHeight);
        await PlaceAsync("MiddleButton", (Screen.Left + Screen.Right) / 2,
            () => (Screen.Top + Screen.Bottom + window.ActualHeight) / 2);
        await PlaceAsync("BottomButton", (Screen.Left + Screen.Right) / 2, () => Screen.Bottom - 8);
        settings.Close();
    }, placement: new OverlayPlacement(Screen.Left + 700, Screen.Top + 600));

    [Fact]
    public Task DraggedCloseToAMiddleLineItSnaps() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        var settings = OpenSettings(overlay);
        var toggle = settings.Find<CheckBox>("SnapToMiddleToggle");
        await Ui.SettleAsync();
        Assert.True(toggle.IsChecked);
        var middleX = (Screen.Left + Screen.Right) / 2;
        var middleY = (Screen.Top + Screen.Bottom) / 2;

        // Along the way as well, and it can be dragged away again.
        var move = Drag(window);
        move(middleX - 80, middleY - 90);
        await UntilAtAsync(middleX - 80, middleY - 90);
        move(middleX - 25, middleY - 90);
        await UntilAtAsync(middleX, middleY - 90);
        move(middleX - 70, middleY + 25);
        await UntilAtAsync(middleX - 70, middleY);
        move(middleX + 20, middleY - 20);
        window.EndDrag();
        await UntilAtAsync(middleX, middleY);

        // It stays in the middle with another height.
        var height = window.ActualHeight;
        Ui.Click(settings.Find<CheckBox>("SingleLineToggle"));
        await Ui.UntilAsync(() => window.ActualHeight < height, "it is lower");
        await UntilAtAsync(middleX, middleY);

        Ui.Click(toggle);
        Drag(window)(middleX + 9, middleY - 9);
        window.EndDrag();
        await Ui.SettleAsync();
        await UntilAtAsync(middleX + 9, middleY - 9);
        await Ui.UntilAsync(() => !overlay.AppearanceStore.Load().SnapToMiddle, "it is saved");
        settings.Close();

        Task UntilAtAsync(double x, double y) => Ui.UntilAsync(
            () => Math.Abs(Center(window) - x) < 1 && Math.Abs(Middle(window) - y) < 1, $"it is at {x}, {y}");
    }, placement: new OverlayPlacement(Screen.Left + 700, Screen.Top + 600));

    [Fact]
    public Task AClickLeavesItWhereItIs() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        Drag(window);
        window.EndDrag();
        // Still along the top, not only at this height.
        var height = window.ActualHeight;
        var settings = OpenSettings(overlay);
        await Ui.SettleAsync();
        Ui.Click(settings.Find<CheckBox>("SingleLineToggle"));
        await Ui.UntilAsync(() => window.ActualHeight < height, "it is lower");
        settings.Close();
        AssertPlace(window, Screen.Left + 700, Screen.Top + 8 + window.ActualHeight);
    }, placement: new OverlayPlacement(Screen.Left + 700, Screen.Top + 100, OverlayAlignment.Top));

    [Fact]
    public Task VerticalLyricsHaveAPlaceOfTheirOwn() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        var middle = (Screen.Top + Screen.Bottom) / 2;
        var settings = OpenSettings(overlay);
        var toggle = settings.Find<CheckBox>("VerticalToggle");
        await Ui.SettleAsync();
        Ui.Click(toggle);
        await Ui.SettleAsync();

        // At the right of the screen, as high as that, with the buttons next to them.
        Assert.Equal(Screen.Bottom - Screen.Top - 16, window.ActualHeight, 1d);
        Assert.InRange(window.ActualWidth, 120, 260);
        await AtAsync(() => Screen.Right - 38 - window.ActualWidth, middle);
        var toolbar = window.Find<Border>("Toolbar");
        Assert.True(toolbar.ActualHeight > 300 && toolbar.ActualWidth < 40);
        var background = window.Find<Border>("HoverBackground");
        Assert.Equal(Math.Max(toolbar.ActualHeight + 36, overlay.Viewport.ShownWidth + 56), background.ActualHeight, 1d);
        Assert.True(toolbar.TranslatePoint(new Point(), window).X
            >= overlay.Viewport.TranslatePoint(new Point(overlay.Viewport.ActualWidth, 0), window).X);

        Ui.Click(settings.Find<Button>("LeftButton"));
        await AtAsync(() => Screen.Left + 8, middle);
        Ui.Click(settings.Find<Button>("VerticalCenterButton"));
        await AtAsync(() => (Screen.Left + Screen.Right - window.ActualWidth) / 2, middle);
        Ui.Click(settings.Find<Button>("RightButton"));
        await AtAsync(() => Screen.Right - 8 - window.ActualWidth, middle);
        Assert.Equal(OverlayAlignment.Bottom, overlay.VerticalPlacements.Load(() => 0)?.Alignment);

        // Horizontal ones are still where they were.
        Ui.Click(toggle);
        await Ui.SettleAsync();
        AssertPlace(window, Screen.Left + 700, Screen.Top + 600);
        Assert.True(toolbar.ActualWidth > 300 && toolbar.ActualHeight < 40);
        Ui.Click(toggle);
        await AtAsync(() => Screen.Right - 8 - window.ActualWidth, middle);

        // A preset keeps the direction and the place that belongs to it.
        Ui.Click(settings.Find<Button>("SavePresetButton"));
        Ui.Click(settings.Find<Button>("LeftButton"));
        Ui.Click(toggle);
        await Ui.SettleAsync();
        var preset = Assert.IsType<SettingRow>(Assert.Single(settings.Find<SettingsGroup>("PresetsGroup").Items));
        Ui.Click(((StackPanel)preset.Content).Children.OfType<Button>().Last());
        await AtAsync(() => Screen.Right - 8 - window.ActualWidth, middle);
        Assert.True(toggle.IsChecked);
        settings.Close();

        Task AtAsync(Func<double> left, double y) => Ui.UntilAsync(
            () => Math.Abs(window.Left - left()) < 1 && Math.Abs(Middle(window) - y) < 1, $"it is at {left()}, {y}");
    }, placement: new OverlayPlacement(Screen.Left + 700, Screen.Top + 600));

    [Theory]
    [InlineData(VerticalScrollDirection.LeftToRight)]
    [InlineData(VerticalScrollDirection.RightToLeft)]
    public Task TheButtonsAreAtTheSideOfTheCurrentVerticalLine(VerticalScrollDirection direction) => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        var settings = OpenSettings(overlay);
        await Ui.SettleAsync();
        var (left, width) = (window.Left, window.ActualWidth);
        settings.Find<ComboBox>("VerticalScrollBox").SelectedValue = direction;
        await Ui.SettleAsync();
        settings.Close();
        Assert.Equal((left, width), (window.Left, window.ActualWidth));
        var isLeft = direction == VerticalScrollDirection.RightToLeft;
        AssertSide(window.Find<Border>("Toolbar"));

        // Locked, with the pointer in the middle of the lyrics.
        var unlock = window.Find<Button>("UnlockButton");
        var center = window.PointToScreen(new Point(window.ActualWidth / 2, window.ActualHeight / 2));
        window.CursorPosition = () => new System.Drawing.Point((int)center.X, (int)center.Y);
        window.SetLocked(true);
        await Ui.UntilAsync(() => unlock.IsVisible, "the button to unlock is there");
        window.UpdateLayout();
        AssertSide(unlock);
        // Above the lyrics on the screen there is nothing to point at.
        window.CursorPosition = () => new System.Drawing.Point((int)center.X, (int)window.PointToScreen(new Point(0, 20)).Y);
        await Ui.UntilAsync(() => !unlock.IsVisible, "it is gone");

        void AssertSide(FrameworkElement element)
        {
            var place = element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), window);
            Assert.InRange(isLeft ? place.X : window.ActualWidth - place.X, 10, 40);
            Assert.Equal(window.ActualHeight / 2, place.Y, 1d);
        }
    }, appearance: new LyricsAppearanceSettings { Vertical = true });

    [Fact]
    public Task VerticalLyricsAreDraggedAndSnapToo() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        await Ui.SettleAsync();
        var middleX = (Screen.Left + Screen.Right) / 2;
        var middleY = (Screen.Top + Screen.Bottom) / 2;
        // It starts on the middle line across.
        var move = Drag(window);
        move(middleX + 300, middleY - 150);
        await UntilAtAsync(middleX + 300, middleY - 150);
        move(middleX + 25, middleY - 150);
        await UntilAtAsync(middleX, middleY - 150);
        move(middleX + 200, middleY + 20);
        await UntilAtAsync(middleX + 200, middleY);
        move(middleX + 200, middleY + 90);
        window.EndDrag();
        await UntilAtAsync(middleX + 200, middleY + 90);
        Assert.Equal(middleY + 90, overlay.VerticalPlacements.Load(() => 0)!.Center, 1d);

        Task UntilAtAsync(double x, double y) => Ui.UntilAsync(
            () => Math.Abs(Center(window) - x) < 1 && Math.Abs(Middle(window) - y) < 1, $"it is at {x}, {y}");
    }, appearance: new LyricsAppearanceSettings { Vertical = true });

    private static double Middle(Window window) => window.Top + window.ActualHeight / 2;

    /// <summary>Takes hold of the overlay. The result moves the pointer so far that the
    /// middle of the overlay would come there.</summary>
    private static Action<double, double> Drag(MainWindow window)
    {
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
        var start = new System.Drawing.Point(500, 500);
        var pointer = start;
        var (centerX, centerY) = (Center(window), Middle(window));
        window.CursorPosition = () => pointer;
        window.StartDrag();
        return (x, y) => pointer = new System.Drawing.Point(
            start.X + (int)Math.Round((x - centerX) * scale), start.Y + (int)Math.Round((y - centerY) * scale));
    }

    [Fact]
    public Task APresetBringsBackLookAndPlace() => RunAsync(async overlay =>
    {
        var window = overlay.Window;
        var settings = OpenSettings(overlay);
        await Ui.SettleAsync();
        SettingRow Row() => Assert.IsType<SettingRow>(Assert.Single(settings.Find<SettingsGroup>("PresetsGroup").Items));
        Ui.Click(settings.Find<Button>("SavePresetButton"));
        Assert.Equal(("预设 1", "正在使用"), (Row().Title, Row().Hint));

        settings.Find<Slider>("CurrentFontSlider").Value = 50;
        Assert.Null(Row().Hint);
        settings.Find<ListBox>("ThemeModeBox").SelectedValue = ApplicationThemeMode.Dark;
        Ui.Click(settings.Find<CheckBox>("SingleLineToggle"));
        Ui.Click(settings.Find<Button>("TopButton"));
        var height = window.Height;

        Ui.Click(((StackPanel)Row().Content).Children.OfType<Button>().Last());
        await Ui.SettleAsync();
        AssertPlace(window, Screen.Left + 700, Screen.Top + 600);
        Assert.True(window.Height > height);
        Assert.Equal("正在使用", Row().Hint);
        Assert.Equal((36d, false), (
            settings.Find<Slider>("CurrentFontSlider").Value, settings.Find<CheckBox>("SingleLineToggle").IsChecked == true));
        // The theme is not part of the look of the lyrics.
        await Ui.UntilAsync(
            () => overlay.AppearanceStore.Load() is { CurrentFontSize: 36, SingleLine: false, ThemeMode: ApplicationThemeMode.Dark },
            "it is saved");
        settings.Close();
    }, placement: new OverlayPlacement(Screen.Left + 700, Screen.Top + 600));

    [Fact]
    public Task ASingleLineIsTheOneBeingSung() => RunAsync(async overlay =>
    {
        overlay.Seek(5);
        await overlay.PlayAsync(Lyrics);
        await Ui.UntilAsync(
            () => overlay.Viewport.LineCount == 5 && overlay.Viewport.GetLineState(2).Placement == LinePlacement.Top,
            "the second line is current");
        Assert.Equal(LinePlacement.None, overlay.Viewport.GetLineState(3).Placement);
    }, appearance: new LyricsAppearanceSettings { SingleLine = true });

    private static IntPtr Handle(Window window) => new System.Windows.Interop.WindowInteropHelper(window).Handle;

    private static bool IsTopmost(Window window) => (GetWindowLong(Handle(window), -20) & 8) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr window);

    [Theory]
    [InlineData(false, 16)]
    [InlineData(false, 24)]
    [InlineData(true, 16)]
    [InlineData(true, 24)]
    public Task TheTrayIconStandsOutFromTheTaskbar(bool onLight, int size) => Ui.RunAsync(() =>
    {
        using var icon = TrayIconImage.Load(onLight, new System.Drawing.Size(size, size));
        // Drawn for this size, not scaled.
        Assert.Equal(size, icon.Width);
        using var bitmap = icon.ToBitmap();
        var solid = Enumerable.Range(0, size * size).Select(index => bitmap.GetPixel(index % size, index / size))
            .Where(pixel => pixel.A > 200).ToArray();
        Assert.InRange(solid.Length, size * size / 5, size * size * 3 / 4);
        Assert.All(solid, pixel => Assert.True(onLight ? pixel.GetBrightness() < 0.2 : pixel.GetBrightness() > 0.9));
    });

    [Fact]
    public Task TheRealServicesCanBeCreated() => Ui.RunAsync(() =>
    {
        // Not connected: nothing of the user's is read or written.
        var services = OverlayServices.CreateDefault();
        Assert.True(services.UsesSystemUi);
        Assert.NotNull(services.Coordinator.AppleMusic);
        services.AppleMusicWatcher.Dispose();
        services.Coordinator.Dispose();
    });

    // What the closed list shows; the first text is the choice, the second the arrow.
    private static string TextOf(ComboBox list) => Ui.Descendants<TextBlock>(list).First().Text;

    private static void AssertPlace(Window window, double center, double bottom)
    {
        // Windows stand on whole pixels.
        Assert.Equal(center, Center(window), 1d);
        Assert.Equal(bottom, window.Top + window.ActualHeight, 1d);
    }

    private static Task RunAsync(
        Func<Overlay, Task> test,
        bool startInBackground = false,
        OverlayPlacement? placement = null,
        LyricsAppearanceSettings? appearance = null,
        bool isAppleMusicOpen = false) => Ui.RunAsync(async () =>
    {
        using var overlay = new Overlay(startInBackground, placement, appearance, isAppleMusicOpen);
        overlay.Window.Show();
        await Ui.SettleAsync();
        await test(overlay);
    });
}

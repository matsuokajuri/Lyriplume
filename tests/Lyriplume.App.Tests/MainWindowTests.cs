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
        window.Left = Screen.Left - 100 - window.Width / 2;
        window.Top = Screen.Top + 100;
        window.DropOverlay();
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
            settings.Find<Sidebar>("Pages").SelectedIndex = 5;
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
        OverlayPlacement? placement = null) => Ui.RunAsync(async () =>
    {
        using var overlay = new Overlay(startInBackground, placement);
        overlay.Window.Show();
        await Ui.SettleAsync();
        await test(overlay);
    });
}

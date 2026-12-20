using System.Windows;
using System.Windows.Controls;
using AppleMusicDesktopLyrics.Core.Localization;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;
using AppleMusicDesktopLyrics.Core.Tests;
using static AppleMusicDesktopLyrics.App.RetainedLyricsControl;
using static AppleMusicDesktopLyrics.App.Tests.Overlay;

namespace AppleMusicDesktopLyrics.App.Tests;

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
        AssertPlace(window, Screen.Left + 100, Screen.Top + 600);

        window.Hide();
        window.BringToFront();
        await Ui.SettleAsync();
        AssertPlace(window, Screen.Left + 100, Screen.Top + 600);
    }, placement: new OverlayPlacement(Screen.Left + 100, Screen.Top + 600));

    [Fact]
    public Task AGrowingOverlayKeepsItsBottomEdge() => RunAsync(async overlay =>
    {
        var bottom = overlay.Window.Top + overlay.Window.ActualHeight;
        Assert.Equal(Screen.Bottom - 38, bottom, 1);
        await overlay.PlayAsync("[00:01.00]夜空に光る");
        var button = overlay.Window.Find<Button>("FuriganaButton");
        await Ui.UntilAsync(() => button.IsEnabled, "the Japanese lyrics are shown");
        Ui.Click(button);
        await Ui.SettleAsync();
        Assert.Equal(bottom, overlay.Window.Top + overlay.Window.ActualHeight, 1);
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
            Assert.StartsWith("Not set up.", settings.Find<TextBlock>("AuthorizationStatusText").Text);
            Assert.Equal("Currently 0.0 s", settings.Find<TextBlock>("OffsetText").Text);
            await Ui.SettleAsync();
            Assert.Equal("Same as Windows", TextOf(settings.Find<ComboBox>("ThemeModeBox")));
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

    private static void AssertPlace(Window window, double left, double bottom)
    {
        Assert.Equal(left, window.Left, 1);
        Assert.Equal(bottom, window.Top + window.ActualHeight, 1);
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

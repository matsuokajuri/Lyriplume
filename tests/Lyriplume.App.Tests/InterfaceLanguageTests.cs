using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Lyriplume.App.Controls;
using Lyriplume.Core.Localization;
using Lyriplume.Core.Models;
using Lyriplume.Core.Tests;

namespace Lyriplume.App.Tests;

public sealed class InterfaceLanguageTests
{
    public static TheoryData<string> Languages => new(UiText.Languages);

    [Theory]
    [MemberData(nameof(Languages))]
    public Task TheTextsFitIntoTheWindows(string language) => RunAsync(language, async () =>
    {
        using var fixture = new CoordinatorFixture(new FakeProvider("kugou")
        {
            Search = (track, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [TestData.Candidate("kugou", "1", track)])
        });
        await fixture.Coordinator.LoadTrackAsync(TestData.Track());
        var settings = new SettingsWindow(new LyricsAppearanceSettings());
        var preset = LyricsPreset.Of("Preset", new LyricsAppearanceSettings(), null);
        settings.UpdatePresets([preset], preset);
        var sources = new CandidateWindow(fixture.Coordinator, fixture.Coordinator.CurrentSelection!);
        foreach (var window in new Window[]
            { settings, sources, new AppleMusicAuthorizationWindow(true), new TrayMenuWindow(new TrayMenuPlace(0, 0, -6000, -6000, -4000, -4000), new TrayMenuState(true, false, "Title", "Artist")) })
        {
            // Also at the smallest size the window can have.
            foreach (var size in new[] { new Size(window.Width, window.Height), new Size(window.MinWidth, window.MinHeight) })
            {
                (window.Width, window.Height) = size.Width > 0 ? (size.Width, size.Height) : (window.Width, window.Height);
                if (!window.IsVisible)
                {
                    Ui.Offscreen(window).Show();
                }

                await Ui.SettleAsync();
                AssertNothingIsCutOff(window);
                if (window == settings)
                {
                    var pages = settings.Find<Sidebar>("Pages");
                    for (pages.SelectedIndex = 0; pages.SelectedIndex < pages.Items.Count - 1; pages.SelectedIndex++)
                    {
                        await Ui.SettleAsync();
                        AssertNothingIsCutOff(window);
                    }
                }
                else if (window == sources)
                {
                    var toggle = sources.Find<Button>("CustomToggleButton");
                    Ui.Click(toggle);
                    await Ui.SettleAsync();
                    AssertNothingIsCutOff(window);
                    Ui.Click(toggle);
                }
            }

            window.Close();
        }
    });

    [Fact]
    public Task AnOpenListOfSourcesIsTranslated() => RunAsync("zh-Hans", async () =>
    {
        using var fixture = new CoordinatorFixture(new FakeProvider("kugou")
        {
            Search = (track, _) => Task.FromResult<IReadOnlyList<LyricsCandidate>>(
                [TestData.Candidate("kugou", "1", track)])
        });
        await fixture.Coordinator.LoadTrackAsync(TestData.Track());
        var window = Ui.Offscreen(new CandidateWindow(fixture.Coordinator, fixture.Coordinator.CurrentSelection!));
        window.Show();
        await Ui.SettleAsync();
        Assert.Contains(Texts(window), text => text.Contains("酷狗音乐"));

        InterfaceLanguage.Apply("en");
        await Ui.SettleAsync();
        Assert.Contains(Texts(window), text => text == "By line");
        Assert.Contains("Kugou Music", Texts(window));
        Assert.DoesNotContain(Texts(window), text => text.Contains("酷狗音乐") || text.Contains("匹配"));
        Assert.NotNull(window.Find<ListBox>("CandidateList").SelectedItem);
        window.Close();
    });

    [Fact]
    public Task TextsOfWpfItselfUseTheLanguageToo() => RunAsync("ko", async () =>
    {
        // Later work on the thread too, not only the handler that switched.
        await Ui.SettleAsync();
        Assert.Equal("ko", CultureInfo.CurrentUICulture.Name);
        Task<string> elsewhere;
        using (ExecutionContext.SuppressFlow())
        {
            elsewhere = Task.Run(() => CultureInfo.CurrentUICulture.Name);
        }

        Assert.Equal("ko", await elsewhere);
        InterfaceLanguage.Apply(UiText.FollowWindows);
        Assert.Equal(UiText.WindowsCulture.Name, CultureInfo.CurrentUICulture.Name);
    });

    [Fact]
    public void TheInterfaceStaysChineseForThoseWhoUsedItBefore()
    {
        var folder = Directory.CreateTempSubdirectory("lyriplume-language-").FullName;
        try
        {
            var store = new LyricsAppearanceSettingsStore(Path.Combine(folder, "appearance.json"));
            Assert.Equal(UiText.FollowWindows, store.Load().UiLanguage);

            File.WriteAllText(Path.Combine(folder, "appearance.json"), """{ "CurrentFontSize": 39, "CurrentFontSize": 40 }""");
            var upgraded = store.Load();
            Assert.Equal(("zh-Hans", 40), (upgraded.UiLanguage, upgraded.CurrentFontSize));

            store.Save(upgraded with { UiLanguage = UiText.FollowWindows });
            Assert.Equal(UiText.FollowWindows, store.Load().UiLanguage);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Task RunAsync(string language, Func<Task> test) => Ui.RunAsync(async () =>
    {
        InterfaceLanguage.Apply(language);
        try
        {
            await test();
        }
        finally
        {
            InterfaceLanguage.Apply("zh-Hans");
        }
    });

    private static void AssertNothingIsCutOff(Window window)
    {
        var root = (FrameworkElement)window.Content;
        var buttons = Visible<Button>(root).ToArray();
        foreach (var text in Visible<TextBlock>(root))
        {
            Assert.True(text.TextTrimming != TextTrimming.None || LayoutInformation.GetLayoutClip(text) is null,
                $"{window.GetType().Name} at {window.Width}: “{text.Text}” is cut off.");
            AssertInside(text, text.Text);
        }

        foreach (var button in buttons)
        {
            AssertInside(button, $"{button.Content}");
            foreach (var other in buttons.Where(other => other != button))
            {
                var overlap = Rect.Intersect(Bounds(button), Bounds(other));
                Assert.True(overlap.IsEmpty || overlap.Width < 1 || overlap.Height < 1,
                    $"{window.GetType().Name} at {window.Width}: “{button.Content}” and “{other.Content}” overlap.");
            }
        }

        void AssertInside(FrameworkElement element, string text)
        {
            var bounds = Bounds(element);
            Assert.True(bounds.Left >= 0 && bounds.Right <= root.ActualWidth + 0.5,
                $"{window.GetType().Name} at {window.Width}: “{text}” is outside.");
        }

        Rect Bounds(FrameworkElement element) =>
            element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
    }

    private static IEnumerable<string> Texts(Window window) => Visible<TextBlock>((Visual)window.Content)
        .Select(block => new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text);

    private static IEnumerable<T> Visible<T>(DependencyObject parent) where T : FrameworkElement =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent))
            .Select(index => VisualTreeHelper.GetChild(parent, index))
            .Where(child => child is not UIElement { IsVisible: false } and not ScrollBar)
            .SelectMany(child => Visible<T>(child).Concat(child is T match ? [match] : []));
}

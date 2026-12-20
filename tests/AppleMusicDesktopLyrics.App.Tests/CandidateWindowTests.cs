using System.Windows;
using System.Windows.Controls;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Tests;

namespace AppleMusicDesktopLyrics.App.Tests;

/// <summary>Choosing a lyrics source, re-matching and searching by hand.</summary>
public sealed class CandidateWindowTests
{
    private static readonly TrackMetadata Playing = TestData.Track("播放中", "歌手");

    [Fact]
    public Task AChosenVersionIsUsedAndRemembered() => RunAsync(
        track => [TestData.Candidate("lrclib", "1", track), TestData.Candidate("lrclib", "2", track)],
        async (window, fixture) =>
        {
            Assert.False(window.Find<Border>("CustomPanel").IsVisible);
            var list = window.Find<ListBox>("CandidateList");
            Assert.Equal(2, list.Items.Count);
            var used = Assert.IsType<CandidateRow>(list.SelectedItem);
            Assert.Equal(("1", true, true), (used.Candidate.ProviderId, used.IsInUse, used.IsBest));
            Assert.Equal(["第一句", "第二句"],
                window.Find<ItemsControl>("PreviewLines").Items.Cast<PreviewLine>().Select(line => line.Text));

            list.SelectedIndex = 1;
            await CloseByAsync(window, "使用此歌词");
            Assert.Equal("2", fixture.Coordinator.CurrentSelection!.Selected!.ProviderId);
            Assert.True(fixture.Coordinator.CurrentSelection.IsRememberedChoice);
        });

    [Fact]
    public Task RematchingAddsNewVersionsToTheOpenWindow()
    {
        var versions = 1;
        return RunAsync(
            track => Enumerable.Range(1, versions).Select(id => TestData.Candidate("lrclib", $"{id}", track)).ToArray(),
            async (window, _) =>
            {
                versions = 3;
                var button = window.Find<Button>("RematchButton");
                Ui.Click(button);
                Assert.False(button.IsEnabled);
                await Ui.UntilAsync(() => button.IsEnabled, "re-matching has finished");
                Assert.Equal(3, window.Find<ListBox>("CandidateList").Items.Count);
                Assert.Contains("找到 3 个版本", window.Find<TextBlock>("HintText").Text);
                Assert.True(window.IsVisible);
            });
    }

    [Fact]
    public Task WithoutLyricsTheSearchFormIsOpen() => RunAsync(
        track => track.IsCustomQuery ? [TestData.Candidate("lrclib", "found", track)] : [],
        async (window, fixture) =>
        {
            var search = window.Find<Button>("CustomSearchButton");
            Assert.True(window.Find<Border>("CustomPanel").IsVisible);
            Assert.False(search.IsEnabled);
            window.Find<TextBox>("CustomDurationBox").Text = "3:75";
            Assert.False(search.IsEnabled);
            Assert.Contains("3:45", window.Find<TextBlock>("CustomHintText").Text);
            window.Find<TextBox>("CustomDurationBox").Text = "";
            window.Find<TextBox>("CustomTitleBox").Text = "真正的歌名";
            Assert.True(search.IsEnabled);

            Ui.Click(search);
            var list = window.Find<ListBox>("CandidateList");
            await Ui.UntilAsync(() => list.Items.Count == 1, "the search has finished");
            Assert.Equal(0, list.SelectedIndex);
            // An update of the same song keeps the results.
            window.Refresh(fixture.Coordinator.CurrentSelection!);
            Assert.Single(list.Items);

            await CloseByAsync(window, "使用此歌词");
            Assert.Equal("found", fixture.Coordinator.CurrentSelection!.Selected!.ProviderId);
            Assert.Equal(Playing.Title, fixture.Coordinator.CurrentSelection.Track.Title);
        });

    [Fact]
    public Task AnotherSongDiscardsWhatWasTypedAndFound() => RunAsync(
        track => track.IsCustomQuery ? [TestData.Candidate("lrclib", "found", track)] : [],
        async (window, fixture) =>
        {
            window.Find<TextBox>("CustomTitleBox").Text = "歌名";
            Ui.Click(window.Find<Button>("CustomSearchButton"));
            var list = window.Find<ListBox>("CandidateList");
            await Ui.UntilAsync(() => list.Items.Count == 1, "the search has finished");

            var next = TestData.Track("下一首", "歌手");
            window.Refresh(new LyricsSelection(
                next, "another", [TestData.Candidate("lrclib", "a", next), TestData.Candidate("lrclib", "b", next)],
                null, [], false));
            Assert.Equal("", window.Find<TextBox>("CustomTitleBox").Text);
            Assert.Equal(2, list.Items.Count);
            Assert.Contains("下一首", window.Find<TextBlock>("TrackText").Text);
            window.Close();
            _ = fixture;
        });

    [Fact]
    public Task ThePreviewFollowsTheSong() => RunAsync(
        track => [TestData.Candidate("lrclib", "1", track)],
        async (window, fixture) =>
        {
            var lines = window.Find<ItemsControl>("PreviewLines").Items.Cast<PreviewLine>().ToArray();
            Assert.DoesNotContain(lines, line => line.IsCurrent);
            fixture.Coordinator.Playback.CurrentTrack = Playing;
            foreach (var (seconds, current) in new[] { (2, 0), (5, 1) })
            {
                fixture.Coordinator.Playback.ApplyTimelineSnapshot(
                    TimeSpan.FromSeconds(seconds), DateTimeOffset.UtcNow, isPlaying: false, force: true,
                    System.Diagnostics.Stopwatch.GetTimestamp(), TimeSpan.Zero);
                await Ui.UntilAsync(() => lines[current].IsCurrent, "the line is marked");
                Assert.Single(lines, line => line.IsCurrent);
            }
        });

    private static Task RunAsync(
        Func<TrackMetadata, LyricsCandidate[]> search,
        Func<CandidateWindow, CoordinatorFixture, Task> test) => Ui.RunAsync(async () =>
    {
        var provider = new FakeProvider("lrclib")
        {
            Search = async (track, _) =>
            {
                await Task.Delay(20);
                return search(track);
            }
        };
        using var fixture = new CoordinatorFixture(provider);
        await fixture.Coordinator.LoadTrackAsync(Playing);
        var window = Ui.Offscreen(new CandidateWindow(fixture.Coordinator, fixture.Coordinator.CurrentSelection!));
        window.Show();
        await Ui.SettleAsync();
        await test(window, fixture);
        window.Close();
    });

    private static async Task CloseByAsync(Window window, string caption)
    {
        var closed = false;
        window.Closed += (_, _) => closed = true;
        Ui.Click(Buttons(window).Single(button => button.Content as string == caption));
        await Ui.UntilAsync(() => closed, "the window has closed");
    }

    private static IEnumerable<Button> Buttons(DependencyObject parent) =>
        LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
            .SelectMany(child => Buttons(child).Concat(child is Button button ? [button] : []));
}

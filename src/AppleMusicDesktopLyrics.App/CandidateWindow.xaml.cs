using System.Windows;
using System.Windows.Input;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.App;

public partial class CandidateWindow : Window
{
    private readonly LyricsCoordinator _coordinator;
    private string _fingerprint = string.Empty;

    public CandidateWindow(LyricsCoordinator coordinator, LyricsSelection selection)
    {
        _coordinator = coordinator;
        InitializeComponent();
        _ = new WindowTransition(this, AnimatedRoot);
        Refresh(selection);
    }

    public void Refresh(LyricsSelection selection)
    {
        // The choice belongs to the track whose candidates are listed, even if
        // another track starts before the user confirms.
        _fingerprint = selection.Fingerprint;
        TrackText.Text = $"{selection.Track.Title} — {selection.Track.Artist}";
        CandidateList.ItemsSource = selection.Candidates;
        CandidateList.SelectedItem = selection.Selected is null
            ? null
            : selection.Candidates.FirstOrDefault(candidate =>
                candidate.Provider == selection.Selected.Provider
                && candidate.ProviderId == selection.Selected.ProviderId);
        HintText.Text = selection.IsRememberedChoice
            ? "当前使用的是你上次选择的版本；可以随时改选。"
            : "当前使用最佳匹配；手动选择后会为这首歌记住。";
    }

    private async void UseButton_OnClick(object sender, RoutedEventArgs e) =>
        await UseSelectedAsync();

    private async void CandidateList_OnMouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        await UseSelectedAsync();

    private async Task UseSelectedAsync()
    {
        if (CandidateList.SelectedItem is not LyricsCandidate candidate)
        {
            return;
        }

        await RunAndCloseAsync(() => _coordinator.SelectCandidateAsync(_fingerprint, candidate));
    }

    private async void AutomaticButton_OnClick(object sender, RoutedEventArgs e) =>
        await RunAndCloseAsync(_coordinator.ResetToAutomaticAsync);

    private async Task RunAndCloseAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            HintText.Text = $"操作失败：{exception.Message}";
            return;
        }
        catch (OperationCanceledException)
        {
            // Superseded by a track change; nothing to report.
        }

        Close();
    }

    private void TitleBar_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();
}

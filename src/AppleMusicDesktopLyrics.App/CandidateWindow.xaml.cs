using System.Windows;
using System.Windows.Input;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.App;

public partial class CandidateWindow : Window
{
    private readonly LyricsCoordinator _coordinator;

    public CandidateWindow(LyricsCoordinator coordinator, LyricsSelection selection)
    {
        _coordinator = coordinator;
        InitializeComponent();
        _ = new WindowTransition(this, AnimatedRoot);
        Refresh(selection);
    }

    public void Refresh(LyricsSelection selection)
    {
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

        await _coordinator.SelectCandidateAsync(candidate);
        Close();
    }

    private async void AutomaticButton_OnClick(object sender, RoutedEventArgs e)
    {
        await _coordinator.ResetToAutomaticAsync();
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

using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace AppleMusicDesktopLyrics_WinUI;

public sealed partial class CandidateWindow : Window
{
    private readonly LyricsCoordinator _coordinator;

    public CandidateWindow(LyricsCoordinator coordinator, LyricsSelection selection)
    {
        _coordinator = coordinator;
        InitializeComponent();
        ConfigureWindow();
        Refresh(selection);
    }

    public void Refresh(LyricsSelection selection)
    {
        TrackText.Text = $"{selection.Track.Title} — {selection.Track.Artist}";
        var candidates = selection.Candidates
            .Concat(selection.Selected is null ? [] : [selection.Selected])
            .GroupBy(candidate => (candidate.Provider, candidate.ProviderId))
            .Select(group => group.First())
            .ToArray();
        CandidateList.ItemsSource = candidates;
        CandidateList.SelectedItem = selection.Selected is null
            ? null
            : candidates.FirstOrDefault(candidate =>
                candidate.Provider == selection.Selected.Provider
                && candidate.ProviderId == selection.Selected.ProviderId);
        HintText.Text = selection.IsRememberedChoice
            ? "当前使用的是你上次选择的版本；可以随时改选。"
            : "默认选择最佳匹配；手动选择后，下次播放会直接使用。";
    }

    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(CustomTitleBar);
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(true, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsMaximizable = false;
        var scale = WindowUtilities.GetDpiScale(this);
        presenter.PreferredMinimumWidth = (int)Math.Round(560 * scale);
        presenter.PreferredMinimumHeight = (int)Math.Round(360 * scale);
        WindowUtilities.ResizeAndCenter(this, 720, 520);
    }

    private async void UseButton_OnClick(object sender, RoutedEventArgs e) => await UseSelectedAsync();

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

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();
}

using System.Windows;
using System.Windows.Input;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.App;

public partial class CandidateWindow : Window
{
    private const string RematchLabel = "重新匹配来源";
    private readonly LyricsCoordinator _coordinator;
    private string _fingerprint = string.Empty;
    // Result of the last re-match, shown with the hint until the track changes.
    private string? _rematchNote;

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
        if (!string.Equals(_fingerprint, selection.Fingerprint, StringComparison.Ordinal))
        {
            _rematchNote = null;
        }

        _fingerprint = selection.Fingerprint;
        TrackText.Text = $"{selection.Track.Title} — {selection.Track.Artist}";
        CandidateList.ItemsSource = selection.Candidates;
        CandidateList.SelectedItem = selection.Selected is null
            ? null
            : selection.Candidates.FirstOrDefault(candidate =>
                candidate.Provider == selection.Selected.Provider
                && candidate.ProviderId == selection.Selected.ProviderId);
        var hint = selection.IsRememberedChoice
            ? "当前使用的是你上次选择的版本；可以随时改选。"
            : "当前使用最佳匹配；手动选择后会为这首歌记住。";
        HintText.Text = _rematchNote is null ? hint : $"{_rematchNote}{hint}";
    }

    private async void RematchButton_OnClick(object sender, RoutedEventArgs e)
    {
        var fingerprint = _fingerprint;
        RematchButton.IsEnabled = false;
        RematchButton.Content = "正在重新匹配…";
        _rematchNote = null;
        HintText.Text = "正在重新查询全部歌词来源，歌词会照常显示。";
        ProviderRefreshResult result;
        try
        {
            // The lyrics keep playing; the button shows the progress.
            result = await _coordinator.RefreshFromProvidersAsync(announce: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            HintText.Text = $"重新匹配失败：{exception.Message}";
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            RematchButton.IsEnabled = true;
            RematchButton.Content = RematchLabel;
        }

        if (_coordinator.CurrentSelection is not { } current
            || !string.Equals(current.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return;
        }

        _rematchNote = result switch
        {
            ProviderRefreshResult.Complete =>
                $"已重新查询全部来源，找到 {current.Candidates.Count} 个版本。",
            ProviderRefreshResult.Partial =>
                $"已重新查询，部分来源暂时无法访问；找到 {current.Candidates.Count} 个版本。",
            ProviderRefreshResult.Failed => "暂时连不上歌词来源，保留原来的结果。",
            _ => null
        };
        Refresh(current);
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

using System.Windows;
using System.Windows.Input;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.App;

public partial class CandidateWindow : Window
{
    private const string RematchLabel = "重新匹配来源";
    private const double ClosedMinHeight = 420;
    private const double CustomFormHeight = 140;
    private readonly LyricsCoordinator _coordinator;
    private string _fingerprint = string.Empty;
    private TrackMetadata _track;
    private CancellationTokenSource? _customSearch;
    // The list shows the results of a custom search instead of the track's own.
    private bool _showsCustomResults;
    // Result of the last re-match, shown with the hint until the track changes.
    private string? _rematchNote;

    public CandidateWindow(LyricsCoordinator coordinator, LyricsSelection selection)
    {
        _coordinator = coordinator;
        _track = selection.Track;
        InitializeComponent();
        _ = new WindowTransition(this, AnimatedRoot);
        Closed += (_, _) => CancelCustomSearch();
        UpdateCustomForm();
        Refresh(selection);
        if (selection.Selected is null && selection.Candidates.Count == 0)
        {
            // Nothing to choose from: searching by hand is the next step.
            SetCustomPanelOpen(true);
        }
    }

    public void Refresh(LyricsSelection selection)
    {
        // The choice belongs to the track whose candidates are listed, even if
        // another track starts before the user confirms.
        if (!string.Equals(_fingerprint, selection.Fingerprint, StringComparison.Ordinal))
        {
            _rematchNote = null;
            // What was typed and found was about the previous track; using it
            // now would remember it for the wrong one.
            CancelCustomSearch();
            _showsCustomResults = false;
            CustomTitleBox.Clear();
            CustomArtistBox.Clear();
            CustomAlbumBox.Clear();
            CustomDurationBox.Clear();
        }

        _fingerprint = selection.Fingerprint;
        _track = selection.Track;
        TrackText.Text = $"{selection.Track.Title} — {selection.Track.Artist}";
        if (!_showsCustomResults && _customSearch is null)
        {
            ShowSelection(selection);
        }
    }

    private void ShowSelection(LyricsSelection selection)
    {
        CandidateList.ItemsSource = selection.Candidates;
        CandidateList.SelectedItem = selection.Selected is null
            ? null
            : selection.Candidates.FirstOrDefault(candidate =>
                candidate.Provider == selection.Selected.Provider
                && candidate.ProviderId == selection.Selected.ProviderId);
        var hint = selection switch
        {
            { Selected: null } => "这首歌还没有可用的歌词；可以用自定义匹配换个歌名或歌手再找。",
            { IsRememberedChoice: true } => "当前使用的是你上次选择的版本；可以随时改选。",
            _ => "当前使用最佳匹配；手动选择后会为这首歌记住。"
        };
        HintText.Text = _rematchNote is null ? hint : $"{_rematchNote}{hint}";
    }

    private async void RematchButton_OnClick(object sender, RoutedEventArgs e)
    {
        var fingerprint = _fingerprint;
        ShowTrackResults();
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

    private void CustomToggleButton_OnClick(object sender, RoutedEventArgs e)
    {
        var open = CustomPanel.Visibility != Visibility.Visible;
        SetCustomPanelOpen(open);
        if (!open)
        {
            ShowTrackResults();
        }
    }

    private void SetCustomPanelOpen(bool open)
    {
        if (open == (CustomPanel.Visibility == Visibility.Visible))
        {
            return;
        }

        // Grow by the height of the form, so that the list keeps its room.
        // Setting MinHeight can already change Height.
        var height = Height + (open ? CustomFormHeight : -CustomFormHeight);
        MinHeight = ClosedMinHeight + (open ? CustomFormHeight : 0);
        ResizeWithinScreen(height);
        CustomPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        CustomToggleButton.Content = open ? "关闭自定义匹配" : "自定义匹配";
        if (open)
        {
            Dispatcher.BeginInvoke(() => CustomTitleBox.Focus(),
                System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void ResizeWithinScreen(double height)
    {
        if (!IsLoaded)
        {
            Height = height;
            return;
        }

        if (WindowState != WindowState.Normal)
        {
            return;
        }

        var area = System.Windows.Forms.Screen.FromHandle(
            new System.Windows.Interop.WindowInteropHelper(this).Handle).WorkingArea;
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleY;
        var top = area.Top / scale;
        var bottom = area.Bottom / scale;
        Height = Math.Max(MinHeight, Math.Min(height, bottom - top));
        Top = Math.Max(top, Math.Min(Top, bottom - Height));
    }

    /// <summary>Leaves the custom search and lists the track's own versions.</summary>
    private void ShowTrackResults()
    {
        CancelCustomSearch();
        _showsCustomResults = false;
        if (_coordinator.CurrentSelection is { } current
            && string.Equals(current.Fingerprint, _fingerprint, StringComparison.Ordinal))
        {
            ShowSelection(current);
        }
    }

    private void CancelCustomSearch()
    {
        _customSearch?.Cancel();
        _customSearch = null;
        UpdateCustomForm();
    }

    private void CustomField_OnTextChanged(
        object sender,
        System.Windows.Controls.TextChangedEventArgs e) => UpdateCustomForm();

    private LyricsSearchQuery? ReadCustomQuery(out bool durationIsValid)
    {
        durationIsValid = LyricsSearchQuery.TryParseDuration(CustomDurationBox.Text, out var duration);
        var query = new LyricsSearchQuery(
            CustomTitleBox.Text, CustomArtistBox.Text, CustomAlbumBox.Text, duration);
        return durationIsValid && !query.IsEmpty ? query : null;
    }

    private void UpdateCustomForm()
    {
        var query = ReadCustomQuery(out var durationIsValid);
        var isSearching = _customSearch is not null;
        CustomSearchButton.IsEnabled = query is not null && !isSearching;
        CustomSearchButton.Content = isSearching ? "正在搜索…" : "搜索歌词";
        CustomHintText.Text = !durationIsValid
            ? "时长请写成 3:45，或直接写秒数（如 225）。"
            : query is null
                ? "至少填写一项；没填的项不参与匹配。"
                : query.HasText
                    ? "没填的项不参与匹配。"
                    : "只填时长时，会用当前歌曲的歌名和歌手搜索，再按时长排序。";
    }

    private void FillCurrentButton_OnClick(object sender, RoutedEventArgs e)
    {
        CustomTitleBox.Text = _track.Title;
        CustomArtistBox.Text = _track.Artist;
        CustomAlbumBox.Text = _track.Album;
        CustomDurationBox.Text = _track.Duration > TimeSpan.Zero
            ? $"{(int)_track.Duration.TotalMinutes}:{_track.Duration.Seconds:00}"
            : string.Empty;
        CustomTitleBox.Focus();
        CustomTitleBox.SelectAll();
    }

    private async void CustomPanel_OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is System.Windows.Controls.TextBox)
        {
            e.Handled = true;
            await SearchCustomAsync();
        }
    }

    private async void CustomSearchButton_OnClick(object sender, RoutedEventArgs e) =>
        await SearchCustomAsync();

    private async Task SearchCustomAsync()
    {
        if (_customSearch is not null || ReadCustomQuery(out _) is not { } query)
        {
            return;
        }

        var search = new CancellationTokenSource();
        _customSearch = search;
        UpdateCustomForm();
        HintText.Text = "正在按你填写的信息搜索全部歌词来源，歌词会照常显示。";
        LyricsSearchResult? result = null;
        string? error = null;
        try
        {
            result = await _coordinator.SearchCustomAsync(query, _track, search.Token);
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }

        if (!ReferenceEquals(_customSearch, search))
        {
            // Closed, cancelled, or another track started.
            return;
        }

        _customSearch = null;
        UpdateCustomForm();
        if (result is { Candidates.Count: > 0 })
        {
            _showsCustomResults = true;
            CandidateList.ItemsSource = result.Candidates;
            CandidateList.SelectedIndex = 0;
            CandidateList.ScrollIntoView(result.Candidates[0]);
            HintText.Text = $"按你填写的信息找到 {result.Candidates.Count} 个版本"
                + (result.IsComplete ? "" : "（部分来源暂时无法访问）")
                + "。选中后点“使用并记住”，就会用在当前这首歌上。";
            return;
        }

        ShowTrackResults();
        HintText.Text = result is null
            ? $"搜索失败：{error}"
            : result.IsComplete
                ? "没有找到符合的歌词；可以换个写法，或者少填一项再试。"
                : "没有找到符合的歌词，而且部分来源暂时无法访问；可以稍后再试。";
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

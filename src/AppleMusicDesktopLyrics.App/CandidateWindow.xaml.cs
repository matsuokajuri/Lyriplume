using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AppleMusicDesktopLyrics.Core.Localization;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.App;

public partial class CandidateWindow : Window
{
    private readonly LyricsCoordinator _coordinator;
    private string _fingerprint = string.Empty;
    private TrackMetadata _track;
    private CancellationTokenSource? _customSearch;
    // The list shows the results of a custom search instead of the track's own.
    private bool _showsCustomResults;
    // Result of the last re-match, shown with the hint until the track changes.
    private UiMessage? _rematchNote;
    // Follows the song in the lyrics being looked at.
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private PreviewLine[] _previewLines = [];

    // ScrollViewer cannot be animated itself.
    private static readonly DependencyProperty PreviewOffsetProperty = DependencyProperty.Register(
        "PreviewOffset", typeof(double), typeof(CandidateWindow), new PropertyMetadata(0.0, (window, change) =>
            ((CandidateWindow)window).PreviewScroll.ScrollToVerticalOffset((double)change.NewValue)));

    public CandidateWindow(LyricsCoordinator coordinator, LyricsSelection selection)
    {
        _coordinator = coordinator;
        _track = selection.Track;
        InitializeComponent();
        WindowFrame.Apply(this, captionHeight: 48);
        Closed += (_, _) =>
        {
            _previewTimer.Stop();
            CancelCustomSearch();
        };
        _previewTimer.Tick += (_, _) => FollowSong();
        _previewTimer.Start();
        PropertyChangedEventManager.AddHandler(UiText.Current, OnLanguageChanged, nameof(UiText.Language));
        UpdateCustomForm();
        Refresh(selection);
        if (selection.Selected is null && selection.Candidates.Count == 0)
        {
            // Nothing to choose from: searching by hand is the next step.
            SetCustomPanelOpen(true);
        }
    }

    // The names of the sources in the list are translated too.
    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) =>
        CandidateList.Items.Refresh();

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
        ListVersions(selection.Candidates, selection.Selected, marksBest: true);
        AutomaticButton.IsEnabled = selection.IsRememberedChoice;
        var hint = new UiMessage(selection switch
        {
            { Selected: null } => "candidates.hint.none",
            { IsRememberedChoice: true } => "candidates.hint.chosen",
            _ => "candidates.hint.automatic"
        });
        HintText.SetMessage(TextBlock.TextProperty, 
            _rematchNote is null ? hint : new UiMessage("common.sentences", _rematchNote, hint));
    }

    private void ListVersions(
        IReadOnlyList<LyricsCandidate> candidates, LyricsCandidate? inUse, bool marksBest)
    {
        var rows = candidates
            .Select((candidate, index) => new CandidateRow(
                candidate,
                candidate.Provider == inUse?.Provider && candidate.ProviderId == inUse.ProviderId,
                marksBest && index == 0 && candidate.IsSynced))
            .ToArray();
        CandidateList.ItemsSource = rows;
        CandidateList.SelectedItem = rows.FirstOrDefault(row => row.IsInUse);
        if (rows.Length == 0)
        {
            ShowPreview(null);
        }
    }

    private void CandidateList_OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowPreview((CandidateList.SelectedItem as CandidateRow)?.Candidate);

    private void ShowPreview(LyricsCandidate? candidate)
    {
        UseButton.IsEnabled = candidate is not null;
        _previewLines = candidate is null
            ? []
            : _coordinator.Parser.Parse(candidate)
                .Where(line => !string.IsNullOrWhiteSpace(line.Text))
                .Select(line => new PreviewLine(line.Text, candidate.IsSynced ? line.Start : TimeSpan.MaxValue))
                .ToArray();
        PreviewLines.ItemsSource = _previewLines;
        PreviewEmptyText.Visibility = _previewLines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScrollPreviewTo(0, animate: false);
        FollowSong(animate: false);
    }

    private void FollowSong(bool animate = true)
    {
        var position = _coordinator.Playback.CurrentTrack is null
            ? TimeSpan.MinValue
            : _coordinator.Playback.GetCurrentPosition();
        var current = _previewLines.LastOrDefault(line => line.Start <= position);
        if (current is null or { IsCurrent: true })
        {
            return;
        }

        foreach (var line in _previewLines)
        {
            line.IsCurrent = line == current;
        }

        // Not while it is being read or scrolled.
        if (PreviewScroll.IsMouseOver)
        {
            return;
        }

        PreviewLines.UpdateLayout();
        if (PreviewLines.ItemContainerGenerator.ContainerFromItem(current) is FrameworkElement shown)
        {
            var place = shown.TranslatePoint(new System.Windows.Point(0, shown.ActualHeight / 2), PreviewLines).Y;
            ScrollPreviewTo(place - PreviewScroll.ViewportHeight * 0.4, animate);
        }
    }

    private void ScrollPreviewTo(double offset, bool animate)
    {
        var target = Math.Clamp(offset, 0, Math.Max(0, PreviewScroll.ScrollableHeight));
        BeginAnimation(PreviewOffsetProperty, null);
        SetValue(PreviewOffsetProperty, PreviewScroll.VerticalOffset);
        if (!animate || !SystemParameters.ClientAreaAnimation)
        {
            PreviewScroll.ScrollToVerticalOffset(target);
            return;
        }

        BeginAnimation(PreviewOffsetProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(450))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        });
    }

    private async void RematchButton_OnClick(object sender, RoutedEventArgs e)
    {
        var fingerprint = _fingerprint;
        ShowTrackResults();
        RematchButton.IsEnabled = false;
        RematchButton.SetMessage(ContentProperty, "candidates.rematching");
        _rematchNote = null;
        HintText.SetMessage(TextBlock.TextProperty, "candidates.rematch.running");
        ProviderRefreshResult result;
        try
        {
            // The lyrics keep playing; the button shows the progress.
            result = await _coordinator.RefreshFromProvidersAsync(announce: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            HintText.SetMessage(TextBlock.TextProperty, "candidates.rematch.failed", exception.Message);
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            RematchButton.IsEnabled = true;
            RematchButton.SetMessage(ContentProperty, "candidates.rematch");
        }

        if (_coordinator.CurrentSelection is not { } current
            || !string.Equals(current.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return;
        }

        _rematchNote = result switch
        {
            ProviderRefreshResult.Complete =>
                new UiMessage("candidates.rematch.complete", current.Candidates.Count),
            ProviderRefreshResult.Partial =>
                new UiMessage("candidates.rematch.partial", current.Candidates.Count),
            ProviderRefreshResult.Failed => new UiMessage("candidates.rematch.unreachable"),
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

        CustomPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        CustomToggleButton.SetMessage(ContentProperty,
            open ? "candidates.customClose" : "common.customSearch");
        if (open)
        {
            Dispatcher.BeginInvoke(() => CustomTitleBox.Focus(),
                System.Windows.Threading.DispatcherPriority.Input);
        }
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
        CustomSearchButton.SetMessage(ContentProperty,
            isSearching ? "candidates.searching" : "candidates.search");
        CustomHintText.SetMessage(TextBlock.TextProperty, !durationIsValid
            ? "candidates.form.duration"
            : query is null
                ? "candidates.form.empty"
                : query.HasText
                    ? "candidates.form.ready"
                    : "candidates.form.durationOnly");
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
        HintText.SetMessage(TextBlock.TextProperty, "candidates.custom.running");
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
            ListVersions(result.Candidates, inUse: null, marksBest: false);
            CandidateList.SelectedIndex = 0;
            CandidateList.ScrollIntoView(CandidateList.SelectedItem);
            HintText.SetMessage(TextBlock.TextProperty, 
                result.IsComplete ? "candidates.custom.found" : "candidates.custom.foundPartial",
                result.Candidates.Count);
            return;
        }

        ShowTrackResults();
        HintText.SetMessage(TextBlock.TextProperty, result is null
            ? new UiMessage("candidates.custom.failed", error ?? string.Empty)
            : new UiMessage(result.IsComplete ? "candidates.custom.none" : "candidates.custom.nonePartial"));
    }

    private async void UseButton_OnClick(object sender, RoutedEventArgs e) =>
        await UseSelectedAsync();

    private async void CandidateList_OnMouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        await UseSelectedAsync();

    private async Task UseSelectedAsync()
    {
        if (CandidateList.SelectedItem is not CandidateRow { Candidate: var candidate })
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
            HintText.SetMessage(TextBlock.TextProperty, "candidates.failed", exception.Message);
            return;
        }
        catch (OperationCanceledException)
        {
            // Superseded by a track change; nothing to report.
        }

        Close();
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();
}

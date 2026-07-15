using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class LyricsCoordinator : IDisposable
{
    private readonly AppleMusicPlaybackSource _playback;
    private readonly LyricsProviderAggregator _providers;
    private readonly LyricsPreferenceStore _store;
    private readonly TrackMatcher _matcher;
    private readonly LrcParser _parser;
    private CancellationTokenSource? _trackCancellation;
    private bool _disposed;

    public LyricsCoordinator(
        AppleMusicPlaybackSource? playback = null,
        LyricsProviderAggregator? providers = null,
        LyricsPreferenceStore? store = null,
        TrackMatcher? matcher = null,
        LrcParser? parser = null)
    {
        _playback = playback ?? new AppleMusicPlaybackSource();
        _providers = providers ?? new LyricsProviderAggregator();
        _store = store ?? new LyricsPreferenceStore();
        _matcher = matcher ?? new TrackMatcher();
        _parser = parser ?? new LrcParser();
    }

    public event EventHandler<LyricsSelection>? SelectionChanged;

    public LyricsSelection? CurrentSelection { get; private set; }
    public AppleMusicPlaybackSource Playback => _playback;
    public LrcParser Parser => _parser;
    public TimeSpan DefaultPlaybackOffset => TimeSpan.FromSeconds(1);

    public TimeSpan GetLyricsPosition()
    {
        var manualOffset = CurrentSelection?.PlaybackOffset ?? TimeSpan.Zero;
        return _playback.GetCurrentPosition() + DefaultPlaybackOffset + manualOffset;
    }

    public async Task InitializeAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _store.InitializeAsync();
        _playback.TrackChanged += OnTrackChanged;
        await _playback.InitializeAsync();
        var currentTrack = await _playback.GetCurrentTrackAsync();
        if (currentTrack is not null)
        {
            await LoadTrackAsync(currentTrack);
        }
    }

    private async void OnTrackChanged(object? sender, TrackMetadata track)
    {
        try
        {
            await LoadTrackAsync(track);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task LoadTrackAsync(TrackMetadata track)
    {
        _trackCancellation?.Cancel();
        _trackCancellation?.Dispose();
        _trackCancellation = new CancellationTokenSource();
        var cancellationToken = _trackCancellation.Token;
        var fingerprint = _matcher.CreateFingerprint(track);

        Publish(new LyricsSelection(
            track,
            fingerprint,
            [],
            null,
            [],
            false,
            "正在读取已保存的歌词匹配…"));

        try
        {
            var manualChoiceTask = _store.GetChoiceAsync(fingerprint, cancellationToken);
            var automaticChoiceTask = _store.GetAutomaticChoiceAsync(
                fingerprint,
                cancellationToken);
            var automaticCandidatesTask = _store.GetAutomaticCandidatesAsync(
                fingerprint,
                cancellationToken);
            var playbackOffsetTask = _store.GetPlaybackOffsetAsync(
                fingerprint,
                cancellationToken);
            await Task.WhenAll(
                manualChoiceTask,
                automaticChoiceTask,
                automaticCandidatesTask,
                playbackOffsetTask);

            var manualChoice = await manualChoiceTask;
            var automaticChoice = await automaticChoiceTask;
            var automaticCandidates = await automaticCandidatesTask;
            var playbackOffset = await playbackOffsetTask;
            var selected = await ResolveChoiceAsync(manualChoice, cancellationToken);
            var isManualChoice = selected is not null && manualChoice is not null;
            if (selected is null)
            {
                selected = await ResolveChoiceAsync(automaticChoice, cancellationToken);
            }

            if (selected is not null)
            {
                var rankedCached = _matcher.Rank(
                    track,
                    automaticCandidates.Concat([selected])
                        .GroupBy(candidate => (candidate.Provider, candidate.ProviderId))
                        .Select(group => group.First()));
                var scoredSelection = _matcher.Score(track, selected);
                Publish(new LyricsSelection(
                    track,
                    fingerprint,
                    rankedCached,
                    scoredSelection,
                    _parser.Parse(scoredSelection),
                    isManualChoice,
                    null,
                    playbackOffset));
                return;
            }

            Publish(new LyricsSelection(
                track,
                fingerprint,
                [],
                null,
                [],
                false,
                "正在并行查询 LRCLIB、QQ音乐、酷狗音乐、网易云音乐和 Musixmatch…",
                playbackOffset));

            var searchResults = await _providers.SearchAsync(track, cancellationToken);
            var ranked = _matcher.Rank(track, searchResults);
            selected = ranked.FirstOrDefault();
            await _store.SaveAutomaticMatchAsync(
                fingerprint,
                ranked,
                selected,
                cancellationToken);
            var lines = selected is null ? [] : _parser.Parse(selected);
            Publish(new LyricsSelection(
                track,
                fingerprint,
                ranked,
                selected,
                lines,
                false,
                selected is null ? "没有找到匹配歌词" : null,
                playbackOffset));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(new LyricsSelection(
                track,
                fingerprint,
                [],
                null,
                [],
                false,
                $"歌词匹配失败：{exception.Message}"));
        }
    }

    public async Task SelectCandidateAsync(LyricsCandidate candidate)
    {
        var current = CurrentSelection;
        if (current is null)
        {
            return;
        }

        await _store.SaveChoiceAsync(current.Fingerprint, candidate);
        var scored = _matcher.Score(current.Track, candidate);
        Publish(current with
        {
            Selected = scored,
            Lines = _parser.Parse(scored),
            IsRememberedChoice = true,
            StatusMessage = null
        });
    }

    public async Task ResetToAutomaticAsync()
    {
        var current = CurrentSelection;
        if (current is null)
        {
            return;
        }

        await _store.DeleteChoiceAsync(current.Fingerprint);
        await LoadTrackAsync(current.Track);
    }

    private async Task<LyricsCandidate?> ResolveChoiceAsync(
        LyricsChoice? choice,
        CancellationToken cancellationToken)
    {
        if (choice is null)
        {
            return null;
        }

        return await _store.GetCachedCandidateAsync(
                choice.Provider,
                choice.ProviderId,
                cancellationToken)
            ?? await _providers.GetByIdAsync(
                choice.Provider,
                choice.ProviderId,
                cancellationToken);
    }

    public async Task AdjustPlaybackOffsetAsync(TimeSpan delta)
    {
        var current = CurrentSelection;
        if (current is null)
        {
            return;
        }

        var milliseconds = Math.Clamp(
            current.PlaybackOffset.TotalMilliseconds + delta.TotalMilliseconds,
            -5000,
            5000);
        var offset = TimeSpan.FromMilliseconds(milliseconds);
        await _store.SavePlaybackOffsetAsync(current.Fingerprint, offset);
        Publish(current with { PlaybackOffset = offset });
    }

    public async Task ResetPlaybackOffsetAsync()
    {
        var current = CurrentSelection;
        if (current is null)
        {
            return;
        }

        await _store.DeletePlaybackOffsetAsync(current.Fingerprint);
        Publish(current with { PlaybackOffset = TimeSpan.Zero });
    }

    private void Publish(LyricsSelection selection)
    {
        CurrentSelection = selection;
        SelectionChanged?.Invoke(this, selection);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trackCancellation?.Cancel();
        _trackCancellation?.Dispose();
        _playback.TrackChanged -= OnTrackChanged;
        _playback.Dispose();
        _providers.Dispose();
    }
}

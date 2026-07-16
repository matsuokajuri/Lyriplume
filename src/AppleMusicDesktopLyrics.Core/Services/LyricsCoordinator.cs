using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class LyricsCoordinator : IDisposable
{
    private readonly AppleMusicPlaybackSource _playback;
    private readonly LyricsProviderAggregator _providers;
    private readonly LyricsPreferenceStore _store;
    private readonly TrackMatcher _matcher;
    private readonly LrcParser _parser;
    private readonly INativeLyricsCandidateSource _nativeLyrics;
    private readonly NativeLyricsCandidateValidator _nativeValidator;
    private CancellationTokenSource? _trackCancellation;
    private long _trackGeneration;
    private string? _lastNativeLyricsHash;
    private string? _lastNativeLyricsFingerprint;
    private TimeSpan _currentPlaybackOffset;
    private bool _disposed;

    public LyricsCoordinator(
        AppleMusicPlaybackSource? playback = null,
        LyricsProviderAggregator? providers = null,
        LyricsPreferenceStore? store = null,
        TrackMatcher? matcher = null,
        LrcParser? parser = null,
        INativeLyricsCandidateSource? nativeLyrics = null,
        NativeLyricsCandidateValidator? nativeValidator = null)
    {
        _playback = playback ?? new AppleMusicPlaybackSource();
        _providers = providers ?? new LyricsProviderAggregator();
        _store = store ?? new LyricsPreferenceStore();
        _matcher = matcher ?? new TrackMatcher();
        _parser = parser ?? new LrcParser();
        _nativeLyrics = nativeLyrics ?? new NativeLyricsCandidateFileSource();
        _nativeValidator = nativeValidator
            ?? new NativeLyricsCandidateValidator(_matcher, _parser);
    }

    public event EventHandler<LyricsSelection>? SelectionChanged;

    public LyricsSelection? CurrentSelection { get; private set; }
    public AppleMusicPlaybackSource Playback => _playback;
    public LrcParser Parser => _parser;
    public TimeSpan GetLyricsPosition() =>
        _playback.GetCurrentPosition() + GetEffectivePlaybackOffset(
            CurrentSelection?.Selected);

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
        var generation = Interlocked.Increment(ref _trackGeneration);
        var trackChangedAt = DateTimeOffset.UtcNow;
        var fingerprint = _matcher.CreateFingerprint(track);
        _currentPlaybackOffset = TimeSpan.Zero;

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
            var providerSignatureTask = _store.GetAutomaticMatchProviderSignatureAsync(
                fingerprint,
                cancellationToken);
            var playbackOffsetTask = _store.GetPlaybackOffsetAsync(
                fingerprint,
                cancellationToken);
            await Task.WhenAll(
                manualChoiceTask,
                automaticChoiceTask,
                automaticCandidatesTask,
                providerSignatureTask,
                playbackOffsetTask);

            var manualChoice = await manualChoiceTask;
            var automaticChoice = await automaticChoiceTask;
            var automaticCandidates = await automaticCandidatesTask;
            var cachedProviderSignature = await providerSignatureTask;
            _currentPlaybackOffset = await playbackOffsetTask;
            if (manualChoice is null
                && automaticChoice is null
                && automaticCandidates.Count == 0
                && cachedProviderSignature is null
                && await TryMigrateLegacyPreferencesAsync(
                    track,
                    fingerprint,
                    cancellationToken))
            {
                manualChoice = await _store.GetChoiceAsync(fingerprint, cancellationToken);
                automaticChoice = await _store.GetAutomaticChoiceAsync(
                    fingerprint,
                    cancellationToken);
                automaticCandidates = await _store.GetAutomaticCandidatesAsync(
                    fingerprint,
                    cancellationToken);
                cachedProviderSignature =
                    await _store.GetAutomaticMatchProviderSignatureAsync(
                        fingerprint,
                        cancellationToken);
                _currentPlaybackOffset = await _store.GetPlaybackOffsetAsync(
                    fingerprint,
                    cancellationToken);
            }

            var selected = await ResolveChoiceAsync(manualChoice, cancellationToken);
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
                    true,
                    null));
                return;
            }

            if (_nativeLyrics.IsAvailable)
            {
                Publish(new LyricsSelection(
                    track,
                    fingerprint,
                    automaticCandidates,
                    null,
                    [],
                    false,
                    "正在验证 Apple Music 同步歌词…"));
                var nativeSelection = await TryResolveNativeLyricsAsync(
                    track,
                    fingerprint,
                    generation,
                    trackChangedAt,
                    cancellationToken);
                if (nativeSelection is not null)
                {
                    Publish(new LyricsSelection(
                        track,
                        fingerprint,
                        automaticCandidates,
                        nativeSelection.Candidate,
                        nativeSelection.Lines,
                        false,
                        null));
                    return;
                }
            }

            var providerSignatureMatches = string.Equals(
                cachedProviderSignature,
                _providers.ProviderSignature,
                StringComparison.Ordinal);
            if (providerSignatureMatches)
            {
                selected = await ResolveChoiceAsync(automaticChoice, cancellationToken);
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
                        false,
                        null));
                    return;
                }

                if (automaticChoice is null)
                {
                    Publish(new LyricsSelection(
                        track,
                        fingerprint,
                        automaticCandidates,
                        null,
                        [],
                        false,
                        "没有找到匹配歌词"));
                    return;
                }
            }

            Publish(new LyricsSelection(
                track,
                fingerprint,
                [],
                null,
                [],
                false,
                "正在搜索歌词"));

            var searchResults = await _providers.SearchAsync(track, cancellationToken);
            var ranked = _matcher.Rank(track, searchResults);
            selected = ranked.FirstOrDefault();
            await _store.SaveAutomaticMatchAsync(
                fingerprint,
                ranked,
                selected,
                _providers.ProviderSignature,
                cancellationToken);
            var lines = selected is null ? [] : _parser.Parse(selected);
            Publish(new LyricsSelection(
                track,
                fingerprint,
                ranked,
                selected,
                lines,
                false,
                selected is null ? "没有找到匹配歌词" : null));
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

    public async Task RefreshFromProvidersAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var current = CurrentSelection;
        if (current is null)
        {
            return;
        }

        _trackCancellation?.Cancel();
        _trackCancellation?.Dispose();
        _trackCancellation = new CancellationTokenSource();
        var cancellationToken = _trackCancellation.Token;
        var generation = Interlocked.Increment(ref _trackGeneration);
        var track = current.Track;
        var fingerprint = current.Fingerprint;

        Publish(current with
        {
            StatusMessage = "正在搜索歌词"
        });

        try
        {
            var manualChoice = await _store.GetChoiceAsync(
                fingerprint,
                cancellationToken);
            var manualSelection = await ResolveChoiceAsync(
                manualChoice,
                cancellationToken);
            var searchResults = await _providers.SearchAsync(track, cancellationToken);
            var ranked = _matcher.Rank(track, searchResults);
            var automaticSelection = ranked.FirstOrDefault();
            await _store.SaveAutomaticMatchAsync(
                fingerprint,
                ranked,
                automaticSelection,
                _providers.ProviderSignature,
                cancellationToken);
            if (generation != Volatile.Read(ref _trackGeneration))
            {
                return;
            }

            var candidates = manualSelection is null
                ? ranked
                : _matcher.Rank(
                    track,
                    ranked.Concat([manualSelection])
                        .GroupBy(candidate => (candidate.Provider, candidate.ProviderId))
                        .Select(group => group.First()));
            var selected = manualSelection is null
                ? automaticSelection
                : _matcher.Score(track, manualSelection);
            Publish(new LyricsSelection(
                track,
                fingerprint,
                candidates,
                selected,
                selected is null ? [] : _parser.Parse(selected),
                manualSelection is not null,
                selected is null ? "没有找到匹配歌词" : null));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(current with
            {
                StatusMessage = $"重新查询失败：{exception.Message}"
            });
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

    public async Task AdjustPlaybackOffsetAsync(TimeSpan delta)
    {
        var current = CurrentSelection;
        if (current is null)
        {
            return;
        }

        if (UsesAuthoritativeAppleTimeline(current.Selected))
        {
            return;
        }

        var milliseconds = Math.Clamp(
            (_currentPlaybackOffset + delta).TotalMilliseconds,
            -5000,
            5000);
        _currentPlaybackOffset = TimeSpan.FromMilliseconds(milliseconds);
        await _store.SavePlaybackOffsetAsync(current.Fingerprint, _currentPlaybackOffset);
        CurrentSelection = current with
        {
            PlaybackOffset = GetEffectivePlaybackOffset(current.Selected)
        };
    }

    public async Task ResetPlaybackOffsetAsync()
    {
        var current = CurrentSelection;
        if (current is null)
        {
            return;
        }

        _currentPlaybackOffset = TimeSpan.Zero;
        await _store.DeletePlaybackOffsetAsync(current.Fingerprint);
        CurrentSelection = current with { PlaybackOffset = TimeSpan.Zero };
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

    private async Task<bool> TryMigrateLegacyPreferencesAsync(
        TrackMetadata track,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var legacyFingerprints = await _store.FindLegacyFingerprintsAsync(
            track,
            _matcher,
            fingerprint,
            cancellationToken);
        if (legacyFingerprints.Count == 0)
        {
            return false;
        }

        LyricsChoice? newestManualChoice = null;
        var reusableAutomaticCandidates = new List<LyricsCandidate>();
        var migratedOffset = TimeSpan.Zero;
        foreach (var legacyFingerprint in legacyFingerprints)
        {
            var manualChoice = await _store.GetChoiceAsync(
                legacyFingerprint,
                cancellationToken);
            if (manualChoice is not null
                && (newestManualChoice is null
                    || manualChoice.SelectedAt > newestManualChoice.SelectedAt))
            {
                newestManualChoice = manualChoice;
            }

            var providerSignature =
                await _store.GetAutomaticMatchProviderSignatureAsync(
                    legacyFingerprint,
                    cancellationToken);
            if (string.Equals(
                    providerSignature,
                    _providers.ProviderSignature,
                    StringComparison.Ordinal))
            {
                reusableAutomaticCandidates.AddRange(
                    await _store.GetAutomaticCandidatesAsync(
                        legacyFingerprint,
                        cancellationToken));
            }

            if (migratedOffset == TimeSpan.Zero)
            {
                migratedOffset = await _store.GetPlaybackOffsetAsync(
                    legacyFingerprint,
                    cancellationToken);
            }
        }

        var migrated = false;
        var rankedCandidates = _matcher.Rank(
            track,
            reusableAutomaticCandidates
                .GroupBy(candidate => (candidate.Provider, candidate.ProviderId))
                .Select(group => group.First()));
        if (rankedCandidates.Count > 0)
        {
            await _store.SaveAutomaticMatchAsync(
                fingerprint,
                rankedCandidates,
                rankedCandidates[0],
                _providers.ProviderSignature,
                cancellationToken);
            migrated = true;
        }

        if (newestManualChoice is not null)
        {
            var manualCandidate = await ResolveChoiceAsync(
                newestManualChoice,
                cancellationToken);
            if (manualCandidate is not null)
            {
                await _store.SaveChoiceAsync(
                    fingerprint,
                    manualCandidate,
                    cancellationToken);
                migrated = true;
            }
        }

        if (migratedOffset != TimeSpan.Zero)
        {
            await _store.SavePlaybackOffsetAsync(
                fingerprint,
                migratedOffset,
                cancellationToken);
            migrated = true;
        }

        if (migrated)
        {
            PlaybackDiagnostics.Write("lyrics.cache-migrated", new
            {
                track.Title,
                track.Artist,
                fingerprint,
                legacyFingerprints,
                candidateCount = rankedCandidates.Count,
                manualChoiceMigrated = newestManualChoice is not null,
                offsetMilliseconds = migratedOffset.TotalMilliseconds
            });
        }

        return migrated;
    }

    private async Task<NativeLyricsValidationResult?> TryResolveNativeLyricsAsync(
        TrackMetadata track,
        string fingerprint,
        long generation,
        DateTimeOffset trackChangedAt,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        NativeLyricsSnapshot? previous = null;

        try
        {
            while (!timeout.IsCancellationRequested)
            {
                if (generation != Volatile.Read(ref _trackGeneration))
                {
                    return null;
                }

                var current = await _nativeLyrics.ReadAsync(
                    track,
                    generation,
                    timeout.Token);
                if (current is not null && previous is not null)
                {
                    var validation = _nativeValidator.ValidateStablePair(
                        track,
                        fingerprint,
                        trackChangedAt,
                        _playback.GetCurrentPosition(),
                        previous,
                        current,
                        _lastNativeLyricsHash,
                        _lastNativeLyricsFingerprint);
                    if (validation.Accepted
                        && validation.Candidate is not null
                        && generation == Volatile.Read(ref _trackGeneration))
                    {
                        _lastNativeLyricsHash = validation.ContentHash;
                        _lastNativeLyricsFingerprint = fingerprint;
                        return validation;
                    }
                }

                previous = current;
                await Task.Delay(TimeSpan.FromMilliseconds(350), timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }

        return null;
    }

    private void Publish(LyricsSelection selection)
    {
        selection = selection with
        {
            PlaybackOffset = GetEffectivePlaybackOffset(selection.Selected)
        };
        CurrentSelection = selection;
        SelectionChanged?.Invoke(this, selection);
    }

    private TimeSpan GetEffectivePlaybackOffset(LyricsCandidate? candidate) =>
        UsesAuthoritativeAppleTimeline(candidate)
            ? TimeSpan.Zero
            : _currentPlaybackOffset;

    private static bool UsesAuthoritativeAppleTimeline(LyricsCandidate? candidate) =>
        candidate is { IsSynced: true }
        && (string.Equals(
                candidate.Provider,
                AppleMusicCatalogLyricsProvider.ProviderName,
                StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                candidate.Provider,
                "apple-native",
                StringComparison.OrdinalIgnoreCase));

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
        _nativeLyrics.Dispose();
    }
}

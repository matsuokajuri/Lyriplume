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
    private const string IncompleteSearchSuffix = "|incomplete";
    private readonly object _operationGate = new();
    private CancellationTokenSource? _trackCancellation;
    private string? _operationFingerprint;
    private long _trackGeneration;
    private string? _lastNativeLyricsHash;
    private string? _lastNativeLyricsFingerprint;
    private TimeSpan _currentPlaybackOffset;
    private volatile bool _disposed;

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
        // Initialising the source raises TrackChanged for the current track. The
        // explicit load below covers that track, so subscribe afterwards instead
        // of loading (and migrating) it twice.
        await _playback.InitializeAsync();
        _playback.TrackChanged += OnTrackChanged;
        _playback.SessionEnded += OnSessionEnded;
        var currentTrack = await _playback.GetCurrentTrackAsync();
        if (currentTrack is not null)
        {
            await LoadTrackAsync(currentTrack);
        }
    }

    // Raised on thread-pool threads: nothing may escape an async void handler.
    private async void OnTrackChanged(object? sender, TrackMetadata track)
    {
        try
        {
            await LoadTrackAsync(track);
        }
        catch (Exception exception) when (!_disposed)
        {
            PlaybackDiagnostics.Write("lyrics.load-error", new
            {
                type = exception.GetType().FullName,
                exception.Message
            });
        }
        catch
        {
        }
    }

    private void OnSessionEnded(object? sender, EventArgs e)
    {
        var current = CurrentSelection;
        if (current is null || TryBeginOperation(current.Fingerprint) is not { } operation)
        {
            return;
        }

        PublishIfCurrent(operation.Generation, new LyricsSelection(
            current.Track,
            current.Fingerprint,
            [],
            null,
            [],
            false,
            "请先在 Apple Music 中播放一首歌"));
    }

    /// <summary>
    /// Starts a track operation and supersedes the previous one. The previous
    /// token is cancelled but not disposed: its operation may still be
    /// registering callbacks on it, which would throw after disposal.
    /// </summary>
    private TrackOperation BeginOperation(string fingerprint) =>
        TryBeginOperation(fingerprint, requireSameFingerprint: false)
        ?? throw new ObjectDisposedException(nameof(LyricsCoordinator));

    private TrackOperation? TryBeginOperation(
        string fingerprint,
        bool requireSameFingerprint = false)
    {
        lock (_operationGate)
        {
            if (_disposed
                || (requireSameFingerprint
                    && !string.Equals(_operationFingerprint, fingerprint, StringComparison.Ordinal)))
            {
                return null;
            }

            try
            {
                _trackCancellation?.Cancel();
            }
            catch (AggregateException)
            {
                // A cancellation callback of the superseded operation failed.
            }

            _trackCancellation = new CancellationTokenSource();
            _operationFingerprint = fingerprint;
            return new TrackOperation(
                _trackCancellation.Token,
                Interlocked.Increment(ref _trackGeneration));
        }
    }

    private bool IsCurrent(long generation) =>
        !_disposed && generation == Volatile.Read(ref _trackGeneration);

    private bool PublishIfCurrent(long generation, LyricsSelection selection)
    {
        // Never publish while holding _operationGate: subscribers marshal to the
        // UI thread synchronously, and the UI thread can start operations.
        if (!IsCurrent(generation))
        {
            return false;
        }

        Publish(selection);
        return true;
    }

    private string StoredProviderSignature(LyricsSearchResult search) =>
        search.IsComplete
            ? _providers.ProviderSignature
            : _providers.ProviderSignature + IncompleteSearchSuffix;

    private static string NoLyricsMessage(LyricsSearchResult search) =>
        search.IsComplete
            ? "没有找到匹配歌词"
            : "部分歌词源暂时无法访问，下次播放这首歌时会重新搜索";

    private static bool IsSameCandidate(LyricsCandidate left, LyricsCandidate right) =>
        string.Equals(left.Provider, right.Provider, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.ProviderId, right.ProviderId, StringComparison.Ordinal);

    public async Task LoadTrackAsync(TrackMetadata track)
    {
        var fingerprint = _matcher.CreateFingerprint(track);
        var operation = BeginOperation(fingerprint);
        var cancellationToken = operation.Token;
        var generation = operation.Generation;
        var trackChangedAt = DateTimeOffset.UtcNow;
        _currentPlaybackOffset = TimeSpan.Zero;

        PublishIfCurrent(generation, new LyricsSelection(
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
            if (!IsCurrent(generation))
            {
                return;
            }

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
                var migratedOffset = await _store.GetPlaybackOffsetAsync(
                    fingerprint,
                    cancellationToken);
                if (!IsCurrent(generation))
                {
                    return;
                }

                _currentPlaybackOffset = migratedOffset;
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
                PublishIfCurrent(generation, new LyricsSelection(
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
                PublishIfCurrent(generation, new LyricsSelection(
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
                    PublishIfCurrent(generation, new LyricsSelection(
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

            // A complete cached search is final. A search that some providers
            // failed is shown at once but searched again in the background, so a
            // network outage cannot make "no lyrics" (or worse lyrics) permanent.
            var providerSignature = _providers.ProviderSignature;
            var cacheIsComplete = string.Equals(
                cachedProviderSignature,
                providerSignature,
                StringComparison.Ordinal);
            var cacheIsIncomplete = string.Equals(
                cachedProviderSignature,
                providerSignature + IncompleteSearchSuffix,
                StringComparison.Ordinal);
            LyricsCandidate? shownCandidate = null;
            if (cacheIsComplete || cacheIsIncomplete)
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
                    PublishIfCurrent(generation, new LyricsSelection(
                        track,
                        fingerprint,
                        rankedCached,
                        scoredSelection,
                        _parser.Parse(scoredSelection),
                        false,
                        null));
                    if (cacheIsComplete)
                    {
                        return;
                    }

                    shownCandidate = scoredSelection;
                }
                else if (cacheIsComplete && automaticChoice is null)
                {
                    PublishIfCurrent(generation, new LyricsSelection(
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

            if (shownCandidate is null)
            {
                PublishIfCurrent(generation, new LyricsSelection(
                    track,
                    fingerprint,
                    [],
                    null,
                    [],
                    false,
                    "正在搜索歌词"));
            }

            var search = await _providers.SearchWithStatusAsync(track, cancellationToken);
            var ranked = _matcher.Rank(track, search.Candidates);
            selected = ranked.FirstOrDefault();
            await _store.SaveAutomaticMatchAsync(
                fingerprint,
                ranked,
                selected,
                StoredProviderSignature(search),
                cancellationToken);
            if (shownCandidate is not null
                && (selected is null || IsSameCandidate(selected, shownCandidate)))
            {
                // Keep the lyrics already on screen instead of resetting the view.
                return;
            }

            PublishIfCurrent(generation, new LyricsSelection(
                track,
                fingerprint,
                ranked,
                selected,
                selected is null ? [] : _parser.Parse(selected),
                false,
                selected is null ? NoLyricsMessage(search) : null));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Superseded by a newer track or command; that operation publishes.
        }
        catch (Exception exception)
        {
            PublishIfCurrent(generation, new LyricsSelection(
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

        var operation = BeginOperation(current.Fingerprint);
        var cancellationToken = operation.Token;
        var generation = operation.Generation;
        var track = current.Track;
        var fingerprint = current.Fingerprint;

        PublishIfCurrent(generation, current with
        {
            StatusMessage = "正在搜索歌词"
        });

        try
        {
            var search = await _providers.SearchWithStatusAsync(track, cancellationToken);
            var ranked = _matcher.Rank(track, search.Candidates);
            if (ranked.Count == 0 && !search.IsComplete)
            {
                // Nothing reachable: keep what was shown and the stored match.
                PublishIfCurrent(generation, current);
                return;
            }

            var automaticSelection = ranked.FirstOrDefault();
            await _store.SaveAutomaticMatchAsync(
                fingerprint,
                ranked,
                automaticSelection,
                StoredProviderSignature(search),
                cancellationToken);

            // Read the manual choice after searching, so that a choice made while
            // the search was running is the one shown.
            var manualChoice = await _store.GetChoiceAsync(
                fingerprint,
                cancellationToken);
            var manualSelection = await ResolveChoiceAsync(
                manualChoice,
                cancellationToken);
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
            PublishIfCurrent(generation, new LyricsSelection(
                track,
                fingerprint,
                candidates,
                selected,
                selected is null ? [] : _parser.Parse(selected),
                manualSelection is not null,
                selected is null ? NoLyricsMessage(search) : null));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            PlaybackDiagnostics.Write("lyrics.refresh-error", new
            {
                type = exception.GetType().FullName,
                exception.Message
            });
            PublishIfCurrent(generation, current);
        }
    }

    /// <summary>
    /// Remembers <paramref name="candidate"/> for the track identified by
    /// <paramref name="fingerprint"/> (the track the picker was showing). It is
    /// shown only if that track is still the current one.
    /// </summary>
    public async Task SelectCandidateAsync(string fingerprint, LyricsCandidate candidate)
    {
        // Supersede an in-flight search for the same track, so that it cannot
        // publish its automatic result over this choice. A newer track's load
        // is left alone.
        var operation = TryBeginOperation(fingerprint, requireSameFingerprint: true);
        await _store.SaveChoiceAsync(fingerprint, candidate);
        var current = CurrentSelection;
        if (operation is not { } started
            || current is null
            || !string.Equals(current.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return;
        }

        var scored = _matcher.Score(current.Track, candidate);
        PublishIfCurrent(started.Generation, current with
        {
            Selected = scored,
            Lines = _parser.Parse(scored),
            IsRememberedChoice = true,
            StatusMessage = null
        });
    }

    public Task SelectCandidateAsync(LyricsCandidate candidate) =>
        CurrentSelection is { } current
            ? SelectCandidateAsync(current.Fingerprint, candidate)
            : Task.CompletedTask;

    public async Task ResetToAutomaticAsync()
    {
        var current = CurrentSelection;
        if (current is null)
        {
            return;
        }

        await _store.DeleteChoiceAsync(current.Fingerprint);
        if (!string.Equals(CurrentSelection?.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
        {
            // Another track started meanwhile; reloading the old one would replace it.
            return;
        }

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
            _matcher.CreateLegacyFingerprints(track),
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
        lock (_operationGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _trackCancellation?.Cancel();
            }
            catch (AggregateException)
            {
            }
        }

        _playback.TrackChanged -= OnTrackChanged;
        _playback.SessionEnded -= OnSessionEnded;
        _playback.Dispose();
        _providers.Dispose();
        _nativeLyrics.Dispose();
    }

    private readonly record struct TrackOperation(CancellationToken Token, long Generation);
}

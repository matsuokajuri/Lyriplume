using System.Diagnostics;
using AppleMusicDesktopLyrics.Core.Localization;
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
    // Songs checked for pronunciation, next to those checked for word timing.
    private const string PronunciationCheckSuffix = "#ja-Latn";
    private readonly object _operationGate = new();
    private CancellationTokenSource? _trackCancellation;
    private string? _operationFingerprint;
    private long _trackGeneration;
    private string? _lastNativeLyricsHash;
    private string? _lastNativeLyricsFingerprint;
    private const double MaximumOffsetMilliseconds = 5000;
    // Offsets of the track being shown, per lyric version (see LyricsOffsetTable).
    private volatile LyricsOffsetTable? _offsets;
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

    // The first timeline publications after a track change arrive within about
    // two seconds; after that the search goes on without a duration.
    private static readonly TimeSpan DurationTimeout = TimeSpan.FromSeconds(4);

    internal Func<TrackMetadata, CancellationToken, Task<TrackMetadata>>? DurationResolver { get; init; }

    // Completing cached Apple lyrics in the background: one request at a time,
    // far apart, and never close to a track change.
    internal TimeSpan CompletionDelay { get; init; } = TimeSpan.FromMinutes(1);
    internal TimeSpan CompletionInterval { get; init; } = TimeSpan.FromSeconds(20);
    internal TimeSpan CompletionPause { get; init; } = TimeSpan.FromMinutes(30);
    private const int MaximumCompletionFailures = 3;
    private readonly CancellationTokenSource _lifetime = new();
    private long _lastOperationTimestamp;

    /// <summary>The Apple Music source, whose sign-in can need attention.</summary>
    public AppleMusicCatalogLyricsProvider? AppleMusic => _providers.AppleMusic;

    public event EventHandler<LyricsSelection>? SelectionChanged;

    public LyricsSelection? CurrentSelection { get; private set; }
    public AppleMusicPlaybackSource Playback => _playback;
    public LrcParser Parser => _parser;
    public TimeSpan GetLyricsPosition() =>
        _playback.GetCurrentPosition() + (CurrentSelection?.PlaybackOffset ?? TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _store.InitializeAsync();
        // Initialising the source raises TrackChanged for the current track. The
        // explicit load below covers that track, so subscribe afterwards instead
        // of loading (and migrating) it twice.
        await _playback.InitializeAsync();
        _ = CompleteAppleLyricsAsync(_lifetime.Token);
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
            new UiMessage("status.playSomething")));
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
            Volatile.Write(ref _lastOperationTimestamp, Stopwatch.GetTimestamp());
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

    private static UiMessage NoLyricsMessage(LyricsSearchResult search) =>
        new(search.IsComplete ? "status.notFound" : "status.incomplete");

    private static bool IsSameCandidate(LyricsCandidate left, LyricsCandidate right) =>
        string.Equals(left.Provider, right.Provider, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.ProviderId, right.ProviderId, StringComparison.Ordinal);

    private static bool IsAppleCatalog(LyricsCandidate candidate) =>
        string.Equals(candidate.Provider, AppleMusicCatalogLyricsProvider.ProviderName,
            StringComparison.OrdinalIgnoreCase);

    private Task MarkAppleCandidatesCheckedAsync(
        IEnumerable<LyricsCandidate> candidates,
        CancellationToken cancellationToken)
    {
        // Fetched just now, so already with word timing and pronunciation.
        var ids = candidates.Where(IsAppleCatalog)
            .SelectMany(candidate => new[]
            {
                candidate.ProviderId,
                candidate.ProviderId + PronunciationCheckSuffix
            })
            .ToArray();
        return ids.Length == 0
            ? Task.CompletedTask
            : _store.MarkAppleWordTimingCheckedAsync(ids, cancellationToken);
    }

    /// <summary>
    /// Apple lyrics cached by earlier versions can lack word timing, or for
    /// Japanese how they are sung. Such a song is fetched once more after its
    /// cached lyrics are shown; if Apple has more for it, the cache is updated and
    /// the lyrics are re-shown. A failure here leaves the cached lyrics on screen.
    /// </summary>
    private async Task UpgradeAppleLyricsAsync(
        long generation,
        LyricsCandidate shown,
        CancellationToken cancellationToken)
    {
        if (!IsAppleCatalog(shown))
        {
            return;
        }

        var hadWordTiming = AppleMusicCatalogLyricsProvider.HasWordTiming(shown.SyncedLyrics);
        var lacksPronunciation = shown.SyncedLyrics is { } lyrics
            && !AppleMusicCatalogLyricsProvider.HasPronunciation(lyrics)
            && lyrics.Any(character => character is >= '\u3041' and <= '\u30fa');
        try
        {
            if ((hadWordTiming
                    || await _store.IsAppleWordTimingCheckedAsync(shown.ProviderId, cancellationToken))
                && (!lacksPronunciation
                    || await _store.IsAppleWordTimingCheckedAsync(
                        shown.ProviderId + PronunciationCheckSuffix, cancellationToken)))
            {
                return;
            }

            var fetched = await _providers.GetByIdAsync(
                AppleMusicCatalogLyricsProvider.ProviderName,
                shown.ProviderId,
                cancellationToken);
            if (fetched is null)
            {
                // Not reachable now (no authorization, network): try again later.
                return;
            }

            await _store.SaveCandidateAsync(fetched, cancellationToken);
            await MarkAppleCandidatesCheckedAsync([fetched], cancellationToken);
            var gained =
                (!hadWordTiming && AppleMusicCatalogLyricsProvider.HasWordTiming(fetched.SyncedLyrics))
                || (lacksPronunciation && AppleMusicCatalogLyricsProvider.HasPronunciation(fetched.SyncedLyrics));
            if (!gained
                || CurrentSelection is not { Selected: { } selected } current
                || !IsSameCandidate(selected, shown))
            {
                return;
            }

            var scored = _matcher.Score(current.Track, fetched);
            PublishIfCurrent(generation, current with
            {
                Candidates = current.Candidates
                    .Select(candidate => IsSameCandidate(candidate, scored) ? scored : candidate)
                    .ToArray(),
                Selected = scored,
                Lines = _parser.Parse(scored)
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            PlaybackDiagnostics.Write("lyrics.word-timing-upgrade-error", new
            {
                type = exception.GetType().FullName,
                exception.Message
            });
        }
    }

    /// <summary>
    /// Fetches word timing and pronunciation for cached Apple lyrics that lack the
    /// check, the latest used first, so that they are there when a song is played
    /// instead of arriving in the middle of it.
    /// </summary>
    internal async Task CompleteAppleLyricsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(CompletionDelay, cancellationToken);
            var waiting = await _store.GetUncheckedAppleLyricsAsync(
                PronunciationCheckSuffix, cancellationToken);
            var failures = 0;
            foreach (var providerId in waiting)
            {
                do
                {
                    await Task.Delay(CompletionInterval, cancellationToken);
                }
                while (Stopwatch.GetElapsedTime(Volatile.Read(ref _lastOperationTimestamp)) < CompletionInterval
                    || AppleMusic is { IsConfigured: false } or { IsAuthorizationRejected: true });

                // Played in the meantime.
                if (await _store.IsAppleWordTimingCheckedAsync(
                    providerId + PronunciationCheckSuffix, cancellationToken))
                {
                    continue;
                }

                var fetched = await _providers.GetByIdAsync(
                    AppleMusicCatalogLyricsProvider.ProviderName, providerId, cancellationToken);
                if (fetched is null)
                {
                    // Removed from the catalog, or not reachable: after several in
                    // a row, leave Apple alone for a while.
                    if (++failures >= MaximumCompletionFailures)
                    {
                        failures = 0;
                        await Task.Delay(CompletionPause, cancellationToken);
                    }

                    continue;
                }

                failures = 0;
                await _store.SaveCandidateAsync(fetched, cancellationToken);
                await MarkAppleCandidatesCheckedAsync([fetched], cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            PlaybackDiagnostics.Write("lyrics.completion-error", new
            {
                type = exception.GetType().FullName,
                exception.Message
            });
        }
    }

    /// <summary>
    /// Waits for the track's own duration, which follows the title after a track
    /// change, and passes it on with the lyrics already shown.
    /// </summary>
    private async Task<TrackMetadata> ConfirmDurationAsync(
        long generation,
        TrackMetadata track,
        CancellationToken cancellationToken)
    {
        if (track.Duration > TimeSpan.Zero)
        {
            return track;
        }

        var confirmed = DurationResolver is { } resolve
            ? await resolve(track, cancellationToken)
            : await _playback.WaitForDurationAsync(track, DurationTimeout, cancellationToken);
        if (confirmed.Duration > TimeSpan.Zero
            && IsCurrent(generation)
            && CurrentSelection is { Selected: { } selected } current
            && current.Track == track)
        {
            PublishIfCurrent(generation, current with
            {
                Track = confirmed,
                Candidates = _matcher.Rank(confirmed, current.Candidates),
                Selected = _matcher.Score(confirmed, selected)
            });
        }

        return confirmed;
    }

    /// <summary>Ranks found candidates together with earlier ones that were not
    /// found again.</summary>
    private IReadOnlyList<LyricsCandidate> RankWithCached(
        TrackMetadata track,
        LyricsSearchResult search,
        IEnumerable<LyricsCandidate> cached)
    {
        var candidates = search.Candidates
            .Concat(cached)
            .GroupBy(candidate => (candidate.Provider, candidate.ProviderId))
            .Select(group => group.First())
            .ToArray();
        // Furigana as sung also for word-timed lyrics of others.
        var sung = _matcher.Rank(track, candidates.Where(IsAppleCatalog))
            .FirstOrDefault(candidate => AppleMusicCatalogLyricsProvider.HasPronunciation(candidate.SyncedLyrics));
        return _matcher.Rank(track, sung is null ? candidates : candidates.Select(candidate =>
            candidate.IsWordTimed && !IsAppleCatalog(candidate)
                ? candidate with
                {
                    SyncedLyrics = LyricsComparison.CopyPronunciation(sung.SyncedLyrics!, candidate.SyncedLyrics!)
                }
                : candidate));
    }

    public async Task LoadTrackAsync(TrackMetadata track)
    {
        var fingerprint = _matcher.CreateFingerprint(track);
        var operation = BeginOperation(fingerprint);
        var cancellationToken = operation.Token;
        var generation = operation.Generation;
        var trackChangedAt = DateTimeOffset.UtcNow;

        PublishIfCurrent(generation, new LyricsSelection(
            track,
            fingerprint,
            [],
            null,
            [],
            false,
            new UiMessage("status.readingSaved")));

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
            var offsetsTask = _store.GetLyricsOffsetsAsync(
                fingerprint,
                cancellationToken);
            await Task.WhenAll(
                manualChoiceTask,
                automaticChoiceTask,
                automaticCandidatesTask,
                providerSignatureTask,
                offsetsTask);

            var manualChoice = await manualChoiceTask;
            var automaticChoice = await automaticChoiceTask;
            var automaticCandidates = await automaticCandidatesTask;
            var cachedProviderSignature = await providerSignatureTask;
            if (!IsCurrent(generation))
            {
                return;
            }

            _offsets = await offsetsTask;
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
                var migratedOffsets = await _store.GetLyricsOffsetsAsync(
                    fingerprint,
                    cancellationToken);
                if (!IsCurrent(generation))
                {
                    return;
                }

                _offsets = migratedOffsets;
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
                await ConfirmDurationAsync(generation, track, cancellationToken);
                await UpgradeAppleLyricsAsync(generation, scoredSelection, cancellationToken);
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
                    new UiMessage("status.verifyingNative")));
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
            // failed, or that was made by an earlier version or with other
            // sources, is shown at once but searched again in the background, so
            // a network outage cannot make "no lyrics" (or worse lyrics) permanent.
            var providerSignature = _providers.ProviderSignature;
            var cacheIsComplete = string.Equals(
                cachedProviderSignature,
                providerSignature,
                StringComparison.Ordinal);
            var cacheIsIncomplete = !cacheIsComplete && cachedProviderSignature is not null;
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
                        await ConfirmDurationAsync(generation, track, cancellationToken);
                        await UpgradeAppleLyricsAsync(generation, scoredSelection, cancellationToken);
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
                        new UiMessage("status.notFound")));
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
                    new UiMessage("status.searching")));
            }

            track = await ConfirmDurationAsync(generation, track, cancellationToken);
            var search = await _providers.SearchWithStatusAsync(track, cancellationToken);
            var ranked = RankWithCached(track, search, automaticCandidates);
            selected = _matcher.ChooseAutomatically(ranked);
            if (shownCandidate is not null && selected is null && !search.IsComplete)
            {
                // Nothing reachable: keep what is shown and stored.
                return;
            }

            await _store.SaveAutomaticMatchAsync(
                fingerprint,
                ranked,
                selected,
                StoredProviderSignature(search),
                cancellationToken);
            await MarkAppleCandidatesCheckedAsync(search.Candidates, cancellationToken);
            if (shownCandidate is not null
                && selected is not null
                && IsSameCandidate(selected, shownCandidate)
                && string.Equals(selected.SyncedLyrics, shownCandidate.SyncedLyrics,
                    StringComparison.Ordinal))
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
                new UiMessage("status.matchFailed", exception.Message)));
        }
    }

    /// <summary>
    /// Searches every lyrics source again for the current track and stores the
    /// new automatic match. A remembered manual choice stays selected.
    /// </summary>
    /// <param name="announce">Replace the lyrics with a "searching" notice while
    /// the search runs. Callers that show their own progress keep the lyrics.</param>
    public async Task<ProviderRefreshResult> RefreshFromProvidersAsync(bool announce = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var current = CurrentSelection;
        if (current is null)
        {
            return ProviderRefreshResult.Superseded;
        }

        var operation = BeginOperation(current.Fingerprint);
        var cancellationToken = operation.Token;
        var generation = operation.Generation;
        var track = current.Track;
        var fingerprint = current.Fingerprint;

        if (announce)
        {
            PublishIfCurrent(generation, current with
            {
                StatusMessage = new UiMessage("status.searching")
            });
        }

        try
        {
            track = await ConfirmDurationAsync(generation, track, cancellationToken);
            var search = await _providers.SearchWithStatusAsync(track, cancellationToken);
            // Sources that could not be reached, or are not searched any more, keep
            // what they gave last time.
            var ranked = RankWithCached(track, search, current.Candidates.Where(candidate =>
                search.FailedProviders.Contains(candidate.Provider, StringComparer.OrdinalIgnoreCase)
                || LyricsProviderAggregator.IsFormerSource(candidate.Provider)));
            if (search.Candidates.Count == 0 && !search.IsComplete)
            {
                // Nothing reachable: keep what was shown and the stored match.
                if (announce)
                {
                    PublishIfCurrent(generation, current);
                }

                return ProviderRefreshResult.Failed;
            }

            var automaticSelection = _matcher.ChooseAutomatically(ranked);
            await _store.SaveAutomaticMatchAsync(
                fingerprint,
                ranked,
                automaticSelection,
                StoredProviderSignature(search),
                cancellationToken);
            await MarkAppleCandidatesCheckedAsync(search.Candidates, cancellationToken);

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
            var published = PublishIfCurrent(generation, new LyricsSelection(
                track,
                fingerprint,
                candidates,
                selected,
                selected is null ? [] : _parser.Parse(selected),
                manualSelection is not null,
                selected is null ? NoLyricsMessage(search) : null));
            return !published
                ? ProviderRefreshResult.Superseded
                : search.IsComplete
                    ? ProviderRefreshResult.Complete
                    : ProviderRefreshResult.Partial;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ProviderRefreshResult.Superseded;
        }
        catch (Exception exception)
        {
            PlaybackDiagnostics.Write("lyrics.refresh-error", new
            {
                type = exception.GetType().FullName,
                exception.Message
            });
            if (announce)
            {
                PublishIfCurrent(generation, current);
            }

            return ProviderRefreshResult.Failed;
        }
    }

    /// <summary>
    /// Searches every lyrics source with details typed by the user, best match
    /// first. Nothing is shown or stored until one of the results is passed to
    /// <see cref="SelectCandidateAsync"/>.
    /// </summary>
    public async Task<LyricsSearchResult> SearchCustomAsync(
        LyricsSearchQuery query,
        TrackMetadata playing,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (query.IsEmpty)
        {
            throw new ArgumentException("At least one search field is required.", nameof(query));
        }

        var track = query.ToSearchTrack(playing);
        var search = await _providers.SearchWithStatusAsync(track, cancellationToken);
        return search with { Candidates = _matcher.Rank(track, search.Candidates) };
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
            // A version found by a custom search is not in the list yet.
            Candidates = current.Candidates.Any(item => IsSameCandidate(item, candidate))
                ? current.Candidates
                : _matcher.Rank(current.Track, current.Candidates.Concat([candidate])),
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
        if (!string.Equals(CurrentSelection?.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
        {
            // Another track started meanwhile; reloading the old one would replace it.
            return;
        }

        await LoadTrackAsync(current.Track);
    }

    /// <summary>
    /// Shifts the lyrics of the version being shown (positive: lyrics earlier).
    /// Remembered for this track and lyric version, Apple Music lyrics included:
    /// the playback clock follows Apple Music, but a few Apple lyric files are
    /// themselves late or early against the vocals.
    /// </summary>
    public Task AdjustPlaybackOffsetAsync(TimeSpan delta) =>
        SetPlaybackOffsetAsync(current => current + delta);

    /// <summary>Clears the offset of the version being shown.</summary>
    public Task ResetPlaybackOffsetAsync() =>
        SetPlaybackOffsetAsync(_ => TimeSpan.Zero);

    private async Task SetPlaybackOffsetAsync(Func<TimeSpan, TimeSpan> update)
    {
        var current = CurrentSelection;
        if (current?.Selected is not { } selected)
        {
            return;
        }

        // Whole 10 ms steps, so repeated 0.1 s adjustments do not accumulate
        // floating-point drift.
        var milliseconds = Math.Round(Math.Clamp(
            update(current.PlaybackOffset).TotalMilliseconds,
            -MaximumOffsetMilliseconds,
            MaximumOffsetMilliseconds) / 10) * 10;
        var offset = TimeSpan.FromMilliseconds(milliseconds);
        var offsets = _offsets is { } table
            && string.Equals(table.Fingerprint, current.Fingerprint, StringComparison.Ordinal)
                ? table
                : LyricsOffsetTable.Empty(current.Fingerprint);
        // An explicit zero is stored too: it overrides an older per-song value.
        _offsets = offsets.With(selected, offset);
        CurrentSelection = current with { PlaybackOffset = offset };
        await _store.SaveLyricsOffsetAsync(current.Fingerprint, selected, offset);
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

    internal async Task<bool> TryMigrateLegacyPreferencesAsync(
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
            PlaybackOffset = _offsets is { } offsets
                && string.Equals(offsets.Fingerprint, selection.Fingerprint, StringComparison.Ordinal)
                    ? offsets.For(selection.Selected)
                    : TimeSpan.Zero
        };
        CurrentSelection = selection;
        SelectionChanged?.Invoke(this, selection);
    }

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

        _lifetime.Cancel();
        _playback.TrackChanged -= OnTrackChanged;
        _playback.SessionEnded -= OnSessionEnded;
        _playback.Dispose();
        _providers.Dispose();
        _nativeLyrics.Dispose();
    }

    private readonly record struct TrackOperation(CancellationToken Token, long Generation);
}

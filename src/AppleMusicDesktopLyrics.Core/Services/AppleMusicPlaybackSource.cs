using System.Diagnostics;
using AppleMusicDesktopLyrics.Core.Models;
using Windows.Media.Control;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class AppleMusicPlaybackSource : IDisposable
{
    private static readonly TimeSpan DiscontinuityThreshold = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan DiscontinuityEchoWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DiscontinuityEchoTolerance = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan ReportMovementThreshold = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan PauseSettlementWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RecentAudioWindow = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ResumeAudioObservationWindow = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan PhaseCorrectionDeadband = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan PhaseCorrectionJumpThreshold = TimeSpan.FromMilliseconds(600);
    // A clock that is behind can jump forward without showing an earlier line
    // again, so only backward corrections need the long slew.
    private static readonly TimeSpan ForwardJumpThreshold = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan HalfSecond = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaximumPublicationAge = TimeSpan.FromSeconds(1);
    private const double PhaseSlewRate = 0.1;
    // Neither semaphore is disposed: callbacks can still be inside a wait or a
    // release when the source is disposed, and they own no wait handle.
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly PublishedPositionPhaseTracker _phaseTracker = new();
    private readonly object _positionGate = new();
    private readonly Queue<RecentDiscontinuityPosition> _recentDiscontinuityPositions = [];
    private readonly IPlaybackPositionObserver? _positionObserver;
    private readonly IPlaybackActivityObserver? _activityObserver;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string? _lastTrackIdentity;
    private readonly TrackDurationTracker _trackDuration = new();
    private TimeSpan _positionAnchor;
    private long _positionAnchorTimestamp;
    private bool _positionAnchorPlaying;
    private bool _hasPositionAnchor;
    private DateTimeOffset _lastTimelineUpdatedTime;
    private TimeSpan _lastReportedTimelinePosition;
    private bool _hasReportedTimelinePosition;
    private TimeSpan? _pendingDiscontinuityEchoPosition;
    private DateTimeOffset _pendingDiscontinuityEchoUpdatedTime;
    private long _lastDistinctReportTimestamp;
    private long _lastPlaybackStateTimestamp;
    private long _lastProcessedSnapshotTimestamp;
    private long _playbackEpoch;
    private string _anchorOrigin = "reported-estimate";
    private bool _audibleBeforePause;
    private bool _waitingForResumeAudio;
    private long _resumeStatusTimestamp;
    private bool _waitingForTrackAudio;
    private bool _pendingTrackAudioStart;
    private long _lastZeroResetTimestamp;
    private long _lastTrackChangeTimestamp;
    private long _trackAudioObservationTimestamp;
    private long _trackAudioWaitTimestamp;
    private long _trackAudioFallbackTimestamp;
    private TimeSpan _trackAudioFallbackPosition;
    private long _phaseTrackerEpoch = -1;
    private TimeSpan _slewRemaining;
    private long _slewStartTimestamp;
    private TimeSpan _timelineDuration;
    // True while the local position came from a whole-second report whose
    // fraction is unknown (attaching mid-track, report-based seeks).
    private bool _anchorIsCoarse;
    private volatile bool _disposed;

    public event EventHandler<TrackMetadata>? TrackChanged;

    /// <summary>Raised when the Apple Music session disappears (for example, the app exits).</summary>
    public event EventHandler? SessionEnded;

    /// <summary>The playing track. Its duration is zero for a moment after a track
    /// change, until it is known not to be the previous track's.</summary>
    public TrackMetadata? CurrentTrack { get; internal set; }

    public AppleMusicPlaybackSource(IPlaybackPositionObserver? positionObserver = null,
        IPlaybackActivityObserver? activityObserver = null)
    {
        _positionObserver = positionObserver;
        _activityObserver = activityObserver;
    }

    public bool IsPlaying
    {
        get
        {
            lock (_positionGate)
            {
                return _positionAnchorPlaying;
            }
        }
    }

    public async Task InitializeAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _manager =
            await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.SessionsChanged += OnSessionsChanged;
        _manager.CurrentSessionChanged += OnCurrentSessionChanged;
        await RefreshSessionAsync();
    }

    public async Task<TrackMetadata?> GetCurrentTrackAsync()
    {
        await RefreshSessionAsync();
        await RefreshTrackAsync(forceRaise: false);
        return CurrentTrack;
    }

    /// <summary>
    /// Waits until the duration of <paramref name="track"/> is known.
    /// </summary>
    /// <returns>The track with its duration, or unchanged when the duration does
    /// not arrive in time or another track has started.</returns>
    public async Task<TrackMetadata> WaitForDurationAsync(
        TrackMetadata track,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        while (track.Duration <= TimeSpan.Zero
            && CurrentTrack is { } current
            && current with { Duration = track.Duration } == track)
        {
            if (current.Duration > TimeSpan.Zero)
            {
                return current;
            }

            if (Stopwatch.GetElapsedTime(started) >= timeout)
            {
                break;
            }

            await Task.Delay(50, cancellationToken);
        }

        return track;
    }

    public TimeSpan GetCurrentPosition()
    {
        TimeSpan position;
        TimeSpan timelineDuration;
        lock (_positionGate)
        {
            if (!_hasPositionAnchor)
            {
                return TimeSpan.Zero;
            }

            position = GetAnchoredPosition(Stopwatch.GetTimestamp());
            timelineDuration = _timelineDuration;
        }

        if (position < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        // The timeline can carry the previous track's duration right after a track
        // change. Clamp only to the larger value so that a stale, shorter duration
        // cannot freeze the lyrics.
        var duration = TimeSpan.FromTicks(Math.Max(
            timelineDuration.Ticks, (CurrentTrack?.Duration ?? TimeSpan.Zero).Ticks));
        return duration > TimeSpan.Zero && position > duration
            ? duration
            : position;
    }

    public async Task<bool> TogglePlayPauseAsync() =>
        _session is { } session && await session.TryTogglePlayPauseAsync();

    public async Task<bool> SkipPreviousAsync() =>
        _session is { } session && await session.TrySkipPreviousAsync();

    public async Task<bool> SkipNextAsync() =>
        _session is { } session && await session.TrySkipNextAsync();

    // WinRT raises these on thread-pool threads. An exception escaping an async
    // void handler there terminates the process, so each handler is a boundary.
    private async void OnSessionsChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        SessionsChangedEventArgs args)
    {
        await RunCallbackAsync(RefreshSessionAsync, "sessions-changed");
    }

    private async void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        CurrentSessionChangedEventArgs args)
    {
        await RunCallbackAsync(RefreshSessionAsync, "current-session-changed");
    }

    private async Task RefreshSessionAsync()
    {
        if (_manager is not { } manager || _disposed)
        {
            return;
        }

        // Session-change callbacks overlap; attach/detach must not interleave.
        await _sessionGate.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            var appleSession = manager.GetSessions()
                .FirstOrDefault(session =>
                    session.SourceAppUserModelId.Contains(
                        "AppleMusic",
                        StringComparison.OrdinalIgnoreCase)
                    || session.SourceAppUserModelId.Contains(
                        "AppleInc.AppleMusicWin",
                        StringComparison.OrdinalIgnoreCase));
            if (ReferenceEquals(appleSession, _session))
            {
                return;
            }

            var hadSession = DetachSession();
            if (appleSession is null)
            {
                CurrentTrack = null;
                _lastTrackIdentity = null;
                _trackDuration.Reset();
                if (hadSession)
                {
                    SessionEnded?.Invoke(this, EventArgs.Empty);
                }

                return;
            }

            appleSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
            appleSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
            appleSession.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
            _session = appleSession;
            RefreshPositionAnchor(force: true);
        }
        finally
        {
            _sessionGate.Release();
        }

        await RefreshTrackAsync(forceRaise: true);
    }

    private async void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        MediaPropertiesChangedEventArgs args)
    {
        await RunCallbackAsync(() => RefreshTrackAsync(forceRaise: false), "media-properties-changed");
    }

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender,
        PlaybackInfoChangedEventArgs args)
    {
        RunCallback(() => RefreshPositionAnchor(force: true), "playback-info-changed");
    }

    private void OnTimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        TimelinePropertiesChangedEventArgs args)
    {
        RunCallback(() => RefreshPositionAnchor(force: false), "timeline-properties-changed");
    }

    private async Task RunCallbackAsync(Func<Task> callback, string name)
    {
        try
        {
            await callback();
        }
        catch (Exception exception) when (!_disposed)
        {
            WriteCallbackError(name, exception);
        }
        catch
        {
            // Teardown races are expected once the source is disposed.
        }
    }

    private void RunCallback(Action callback, string name)
    {
        try
        {
            callback();
        }
        catch (Exception exception) when (!_disposed)
        {
            WriteCallbackError(name, exception);
        }
        catch
        {
        }
    }

    private static void WriteCallbackError(string name, Exception exception) =>
        PlaybackDiagnostics.Write("playback.callback-error", new
        {
            callback = name,
            type = exception.GetType().FullName,
            exception.Message,
            hResult = exception.HResult
        });

    private async Task RefreshTrackAsync(bool forceRaise)
    {
        if (_session is null || _disposed)
        {
            return;
        }

        await _refreshGate.WaitAsync();
        try
        {
            // The session can be detached while this awaits. Work on one captured
            // instance and drop the result if it is no longer the attached one.
            if (_session is not { } session || _disposed)
            {
                return;
            }

            var properties = await session.TryGetMediaPropertiesAsync();
            if (!ReferenceEquals(session, _session) || _disposed || properties is null)
            {
                return;
            }

            var timeline = session.GetTimelineProperties();
            var duration = timeline.EndTime - timeline.StartTime;
            if (duration <= TimeSpan.Zero)
            {
                duration = timeline.EndTime;
            }

            var artist = properties.Artist?.Trim() ?? string.Empty;
            var album = properties.AlbumTitle?.Trim() ?? string.Empty;
            NormalizeAppleMusicArtistAndAlbum(ref artist, ref album);
            var track = new TrackMetadata(
                properties.Title?.Trim() ?? string.Empty,
                artist,
                album,
                TimeSpan.Zero,
                session.SourceAppUserModelId);
            if (string.IsNullOrWhiteSpace(track.Title))
            {
                return;
            }

            var identity =
                $"{track.Title}\0{track.Artist}\0{track.Album}";
            var identityChanged = !string.Equals(
                identity,
                _lastTrackIdentity,
                StringComparison.Ordinal);
            if (identityChanged)
            {
                _trackDuration.ChangeTrack(
                    duration, timeline.LastUpdatedTime, DateTimeOffset.UtcNow, _lastTrackIdentity is null);
            }
            else
            {
                _trackDuration.Observe(duration, timeline.LastUpdatedTime, DateTimeOffset.UtcNow);
            }

            track = track with { Duration = _trackDuration.Confirmed };
            if (identityChanged)
            {
                WriteTrackDuration("track-change", duration);
            }

            CurrentTrack = track;
            if (forceRaise || identityChanged)
            {
                var isConfirmedTrackChange =
                    _lastTrackIdentity is not null && identityChanged;
                _lastTrackIdentity = identity;
                if (isConfirmedTrackChange)
                {
                    RebasePositionForTrackChange();
                }
                else
                {
                    RefreshPositionAnchor(force: true);
                }
                TrackChanged?.Invoke(this, track);
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void WriteTrackDuration(string source, TimeSpan reported) =>
        PlaybackDiagnostics.Write("playback.track-duration", new
        {
            source,
            reportedMilliseconds = reported.TotalMilliseconds,
            confirmedMilliseconds = _trackDuration.Confirmed.TotalMilliseconds
        });

    private static void NormalizeAppleMusicArtistAndAlbum(ref string artist, ref string album)
    {
        // Apple Music for Windows currently exposes "artist — album" through
        // GSMTC's Artist field while leaving AlbumTitle empty.
        if (!string.IsNullOrWhiteSpace(album))
        {
            return;
        }

        const string separator = " — ";
        var separatorIndex = artist.IndexOf(separator, StringComparison.Ordinal);
        if (separatorIndex <= 0 || separatorIndex + separator.Length >= artist.Length)
        {
            return;
        }

        album = artist[(separatorIndex + separator.Length)..].Trim();
        artist = artist[..separatorIndex].Trim();
    }

    private void RebasePositionForTrackChange()
    {
        var session = _session;
        if (session is null)
        {
            return;
        }

        GlobalSystemMediaTransportControlsSessionTimelineProperties timeline;
        GlobalSystemMediaTransportControlsSessionPlaybackStatus playbackStatus;
        var capturedAt = Stopwatch.GetTimestamp();
        try
        {
            timeline = session.GetTimelineProperties();
            playbackStatus = session.GetPlaybackInfo().PlaybackStatus;
        }
        catch
        {
            return;
        }

        var isPlaying =
            playbackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var position = timeline.Position;
        double? observedPositionMilliseconds = null;
        if (_positionObserver?.TryGetPosition(out var observedPosition) == true)
        {
            position = observedPosition;
            observedPositionMilliseconds = observedPosition.TotalMilliseconds;
        }
        else if (isPlaying)
        {
            var elapsed = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(1))
            {
                position += elapsed;
            }
        }

        var now = Stopwatch.GetTimestamp();
        ApplyTrackRebaseSnapshot(position, timeline.Position, timeline.LastUpdatedTime,
            isPlaying, now, observedPositionMilliseconds, capturedAt);
    }

    internal void ApplyTrackRebaseSnapshot(TimeSpan position, TimeSpan rawPosition,
        DateTimeOffset timelineUpdatedTime, bool isPlaying, long now,
        double? observedPositionMilliseconds, long capturedAt)
    {
        lock (_positionGate)
        {
            // Metadata/UIA reads can overlap timeline callbacks. A track-change
            // notification does not make an older captured timeline authoritative.
            if (capturedAt < _lastProcessedSnapshotTimestamp
                || (_hasPositionAnchor && timelineUpdatedTime < _lastTimelineUpdatedTime))
            {
                BeginTrackAudioObservation(now);
                PlaybackDiagnostics.Write("playback.anchor", new
                {
                    decision = "ignore-stale-track-rebase",
                    rawPositionMilliseconds = rawPosition.TotalMilliseconds,
                    observedPositionMilliseconds,
                    timelineUpdatedTime,
                    acceptedTimelineUpdatedTime = _lastTimelineUpdatedTime
                });
                return;
            }
            if (rawPosition == TimeSpan.Zero && _hasReportedTimelinePosition
                && _lastReportedTimelinePosition > TimeSpan.Zero)
            {
                _lastZeroResetTimestamp = capturedAt;
            }
            ResetPhaseTracking();
            // Track starts are estimated from audio-session edges, not reports.
            _anchorIsCoarse = false;
            _positionAnchor = position < TimeSpan.Zero ? TimeSpan.Zero : position;
            _positionAnchorTimestamp = now;
            _positionAnchorPlaying = isPlaying;
            _hasPositionAnchor = true;
            _lastTimelineUpdatedTime = timelineUpdatedTime;
            _lastReportedTimelinePosition = rawPosition;
            _hasReportedTimelinePosition = true;
            _recentDiscontinuityPositions.Clear();
            _pendingDiscontinuityEchoPosition = null;
            _pendingDiscontinuityEchoUpdatedTime = DateTimeOffset.MinValue;
            _lastDistinctReportTimestamp = now;
            _lastPlaybackStateTimestamp = now;
            _lastProcessedSnapshotTimestamp = now;
            _playbackEpoch++;
            _anchorOrigin = "reported-estimate";
            _waitingForResumeAudio = false;
            _audibleBeforePause = false;
            BeginTrackAudioObservation(now);

            PlaybackDiagnostics.Write("playback.anchor", new
            {
                force = true,
                decision = "track-change-rebase",
                isPlaying,
                rawPositionMilliseconds = rawPosition.TotalMilliseconds,
                observedPositionMilliseconds,
                playbackEpoch = _playbackEpoch,
                anchorOrigin = _anchorOrigin,
                anchoredPositionMilliseconds = _positionAnchor.TotalMilliseconds,
                timelineUpdatedTime
            });
        }
    }

    private void BeginTrackAudioObservation(long now)
    {
        _waitingForResumeAudio = false;
        _audibleBeforePause = false;
        _waitingForTrackAudio = false;
        _pendingTrackAudioStart = false;
        // A status edge is not a new zero-position report. Only a recent actual
        // reset can associate a pre-metadata Active edge with this new track.
        _trackAudioObservationTimestamp = _lastZeroResetTimestamp > _lastTrackChangeTimestamp
            && Stopwatch.GetElapsedTime(_lastZeroResetTimestamp, now) < TimeSpan.FromSeconds(1)
                ? _lastZeroResetTimestamp : now;
        _lastTrackChangeTimestamp = now;
        // A zero-position metadata change can precede stream startup. Session
        // activity, unlike peak amplitude, also covers leading silence.
        var activity = _activityObserver?.GetSnapshot() ?? default;
        var nearStart = _hasPositionAnchor
            && _lastReportedTimelinePosition == TimeSpan.Zero
            && _positionAnchor + (_positionAnchorPlaying
                ? Stopwatch.GetElapsedTime(_positionAnchorTimestamp, now) : TimeSpan.Zero)
                < TimeSpan.FromSeconds(1)
            && activity.IsAvailable;
        _pendingTrackAudioStart = nearStart && !_positionAnchorPlaying;
        if (nearStart && _positionAnchorPlaying)
        {
            ArmTrackAudioObservation(now, activity);
        }
    }

    private void ArmTrackAudioObservation(long now, PlaybackActivitySnapshot activity)
    {
        _pendingTrackAudioStart = false;
        _waitingForTrackAudio = _lastReportedTimelinePosition == TimeSpan.Zero
            && _positionAnchor < TimeSpan.FromSeconds(1) && activity.IsAvailable
            && (!activity.IsActive || (activity.LastActiveStartedTimestamp >= _trackAudioObservationTimestamp
                && Stopwatch.GetElapsedTime(activity.LastActiveStartedTimestamp, now) < TimeSpan.FromSeconds(1)));
        _trackAudioWaitTimestamp = now;
        _trackAudioFallbackTimestamp = _positionAnchorTimestamp;
        _trackAudioFallbackPosition = _positionAnchor;
        if (_waitingForTrackAudio)
        {
            // This is the confirmed new-track boundary, before TrackChanged is
            // published. Show zero while preparing, not an unconfirmed fraction
            // which would have to run backwards when stream startup is observed.
            ResetPhaseTracking();
            _positionAnchor = TimeSpan.Zero;
            _positionAnchorTimestamp = now;
        }
    }

    private void RefreshPositionAnchor(bool force)
    {
        var session = _session;
        if (session is null)
        {
            return;
        }

        GlobalSystemMediaTransportControlsSessionTimelineProperties timeline;
        GlobalSystemMediaTransportControlsSessionPlaybackStatus playbackStatus;
        try
        {
            timeline = session.GetTimelineProperties();
            playbackStatus = session.GetPlaybackInfo().PlaybackStatus;
        }
        catch
        {
            return;
        }

        var isPlaying =
            playbackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var timelineDuration = timeline.EndTime - timeline.StartTime;
        lock (_positionGate)
        {
            _timelineDuration = timelineDuration > TimeSpan.Zero ? timelineDuration : TimeSpan.Zero;
        }

        if (_trackDuration.Observe(timelineDuration, timeline.LastUpdatedTime, DateTimeOffset.UtcNow)
            && CurrentTrack is { } current)
        {
            CurrentTrack = current with { Duration = timelineDuration };
            WriteTrackDuration("timeline", timelineDuration);
        }

        ApplyTimelineSnapshot(timeline.Position, timeline.LastUpdatedTime, isPlaying, force,
            Stopwatch.GetTimestamp(), DateTimeOffset.UtcNow - timeline.LastUpdatedTime);
    }

    // Publication timestamps describe delivery, not necessarily the instant at
    // which Apple sampled audio progress. Keep delivery and playback clocks apart.
    // This boundary also permits deterministic replay of real delayed publications.
    internal void ApplyTimelineSnapshot(TimeSpan rawPosition, DateTimeOffset timelineUpdatedTime,
        bool isPlaying, bool force, long now, TimeSpan timelineAge)
    {
        var timeline = (Position: rawPosition, LastUpdatedTime: timelineUpdatedTime);
        var reportedPosition = timeline.Position;
        if (isPlaying)
        {
            if (timelineAge > TimeSpan.Zero && timelineAge < TimeSpan.FromMinutes(1))
            {
                reportedPosition += timelineAge;
            }
        }

        var sourceProjectedPosition = reportedPosition;
        lock (_positionGate)
        {
            // Event callbacks can overlap. An older capture must not manufacture
            // a pause/resume edge after a newer snapshot has already been applied.
            if (now < _lastProcessedSnapshotTimestamp)
            {
                return;
            }
            _lastProcessedSnapshotTimestamp = now;
            var hasValidTimelineTimestamp = timelineUpdatedTime > DateTimeOffset.MinValue;
            var rawPositionRepeated = _hasReportedTimelinePosition
                && timeline.Position == _lastReportedTimelinePosition;
            if (rawPositionRepeated)
            {
                _pendingDiscontinuityEchoPosition = null;
            }
            var rawPositionDeltaMilliseconds = _hasReportedTimelinePosition
                ? (timeline.Position - _lastReportedTimelinePosition).TotalMilliseconds
                : (double?)null;
            var hasFreshTimeline = !_hasPositionAnchor
                || !hasValidTimelineTimestamp
                || timelineUpdatedTime > _lastTimelineUpdatedTime;
            var playbackStateChanged = _hasPositionAnchor
                && _positionAnchorPlaying != isPlaying;
            var attaching = !_hasPositionAnchor;
            if (attaching)
            {
                _lastPlaybackStateTimestamp = now;
                _lastDistinctReportTimestamp = now;
                _playbackEpoch++;
                // Start from the middle of the possible range instead of its
                // edge. Paused, Apple Music reports the second already reached
                // (floor). Playing, a steady report is about one second stale
                // plus its unknown fraction; very early positions may be fresh.
                if (!isPlaying && timeline.Position > TimeSpan.Zero)
                {
                    reportedPosition += HalfSecond;
                }
                else if (isPlaying && timeline.Position >= TimeSpan.FromSeconds(2))
                {
                    reportedPosition += PublishedPositionPhaseTracker.PublicationLag + HalfSecond;
                }
            }
            if (_hasPositionAnchor && !hasFreshTimeline && !playbackStateChanged)
            {
                // Reading the session does not make Apple Music publish a
                // newer timeline. Never let an old snapshot roll the local
                // monotonic clock backwards.
                PlaybackDiagnostics.Write("playback.anchor", new
                {
                    force,
                    decision = "ignore-stale",
                    isPlaying,
                    rawPositionMilliseconds = timeline.Position.TotalMilliseconds,
                    rawPositionRepeated,
                    rawPositionDeltaMilliseconds,
                    projectedPositionMilliseconds = reportedPosition.TotalMilliseconds,
                    localPositionMilliseconds = GetAnchoredPosition(now).TotalMilliseconds,
                    timelineUpdatedTime
                });
                return;
            }

            var decision = playbackStateChanged
                ? "state-change-preserve"
                : "accept";
            double? predictedPositionMilliseconds = null;
            double? correctionMilliseconds = null;
            double? observedPositionMilliseconds = null;
            long observationElapsedTicks = 0;
            if (playbackStateChanged)
            {
                // Playback-status and timeline events may arrive in either order.
                // Changing only the playing state must never discard the
                // fractional position kept by the local monotonic clock.
                reportedPosition = ApplyPlaybackStateChange(isPlaying, timeline.Position, now);
                if (isPlaying)
                {
                    decision = _waitingForResumeAudio
                        ? "resume-observe-audio-edge" : "resume-local-clock";
                }
                _lastPlaybackStateTimestamp = now;
                _lastDistinctReportTimestamp = now;
                _playbackEpoch++;
                _anchorOrigin = "preserved-local";
            }
            else if (_hasPositionAnchor && _positionAnchorPlaying && isPlaying)
            {
                var predictedPosition = GetAnchoredPosition(now);
                var correction = reportedPosition - predictedPosition;
                predictedPositionMilliseconds = predictedPosition.TotalMilliseconds;
                correctionMilliseconds = correction.TotalMilliseconds;
                var rawDelta = timeline.Position - _lastReportedTimelinePosition;
                var reportElapsed = Stopwatch.GetElapsedTime(_lastDistinctReportTimestamp, now);
                var rawDiscontinuity = _hasReportedTimelinePosition && !rawPositionRepeated
                    && (rawDelta <= -ReportMovementThreshold
                        || rawDelta > reportElapsed + DiscontinuityThreshold);
                if (!rawDiscontinuity)
                {
                    // A late but ordinarily advancing report is not a seek, even
                    // if its absolute distance from our local clock is large.
                    // UIA agrees with this same delayed stream, so neither it nor
                    // a narrow quantization fit can establish absolute phase.
                    reportedPosition = predictedPosition;
                    decision = rawPositionRepeated
                        ? "ignore-repeated-position"
                        : "preserve-local-clock";
                }
            }
            else if (_hasPositionAnchor && !isPlaying)
            {
                var pausedPosition = GetAnchoredPosition(now);
                var pausedCorrection = reportedPosition - pausedPosition;
                predictedPositionMilliseconds = pausedPosition.TotalMilliseconds;
                correctionMilliseconds = pausedCorrection.TotalMilliseconds;
                var stablePausedMovement = !rawPositionRepeated
                    && _hasReportedTimelinePosition
                    && (timeline.Position - _lastReportedTimelinePosition).Duration()
                        >= ReportMovementThreshold
                    && Stopwatch.GetElapsedTime(_lastPlaybackStateTimestamp, now)
                        >= PauseSettlementWindow;
                var materialPausedMovement = !rawPositionRepeated
                    && _hasReportedTimelinePosition
                    && (timeline.Position - _lastReportedTimelinePosition).Duration()
                        >= DiscontinuityThreshold;
                if (stablePausedMovement || materialPausedMovement)
                {
                    // Small external paused seeks (e.g. Left/Right on LCDScrubber)
                    // are real changes too. The immediate pause-edge integer echo
                    // is filtered separately, not by a blanket 1.5-second dead zone.
                    decision = "validate-paused-seek";
                }
                else
                {
                    // Apple Music quantizes Position to whole seconds. After pausing,
                    // it can publish either the same integer or the adjacent one.
                    // Preserve the fractional paused position instead of rolling it
                    // by up to one second. Material paused seeks still pass through.
                    reportedPosition = pausedPosition;
                    decision = rawPositionRepeated
                        ? "ignore-repeated-paused-position"
                        : "ignore-coarse-paused-position";
                }
            }

            if (decision is "accept" or "validate-paused-seek"
                && _hasPositionAnchor && !playbackStateChanged)
            {
                var predictedPosition = GetAnchoredPosition(now);
                var correction = reportedPosition - predictedPosition;
                predictedPositionMilliseconds ??= predictedPosition.TotalMilliseconds;
                correctionMilliseconds ??= correction.TotalMilliseconds;
                if (decision == "validate-paused-seek"
                    || correction.Duration() >= ReportMovementThreshold)
                {
                    TimeSpan? observedTarget = null;
                    var observationStarted = Stopwatch.GetTimestamp();
                    if (_positionObserver?.TryGetPosition(out var candidateTarget) == true)
                    {
                        observedTarget = candidateTarget;
                    }
                    observationElapsedTicks = Stopwatch.GetTimestamp() - observationStarted;
                    var settledPausedSeek = !isPlaying
                        && Stopwatch.GetElapsedTime(_lastPlaybackStateTimestamp, now)
                            >= PauseSettlementWindow
                        && observedTarget.HasValue;
                    if (!settledPausedSeek && ShouldIgnoreDiscontinuityEcho(
                            reportedPosition,
                            timelineUpdatedTime,
                            now))
                    {
                        PlaybackDiagnostics.Write("playback.anchor", new
                        {
                            force,
                            decision = "ignore-discontinuity-echo",
                            isPlaying,
                            hasFreshTimeline,
                            rawPositionMilliseconds = timeline.Position.TotalMilliseconds,
                            rawPositionRepeated,
                            rawPositionDeltaMilliseconds,
                            projectedPositionMilliseconds = reportedPosition.TotalMilliseconds,
                            predictedPositionMilliseconds,
                            correctionMilliseconds,
                            localPositionMilliseconds = predictedPosition.TotalMilliseconds,
                            timelineUpdatedTime
                        });
                        return;
                    }

                    if (observedTarget is { } observedPosition)
                    {
                        observedPositionMilliseconds = observedPosition.TotalMilliseconds;
                        if ((timeline.Position - observedPosition).Duration()
                            <= (isPlaying ? DiscontinuityEchoTolerance
                                : TimeSpan.FromMilliseconds(250)))
                        {
                            RememberDiscontinuityPosition(predictedPosition, now);
                            _pendingDiscontinuityEchoPosition = null;
                            decision = "accept-observed-discontinuity";
                            // The observation validates the target, not its sample
                            // time. Never add the blocking UIA query duration to it.
                            reportedPosition = observedPosition;
                        }
                        else
                        {
                            PlaybackDiagnostics.Write("playback.anchor", new
                            {
                                force,
                                decision = "ignore-observer-mismatch",
                                isPlaying,
                                hasFreshTimeline,
                                rawPositionMilliseconds = timeline.Position.TotalMilliseconds,
                                observedPositionMilliseconds,
                                rawPositionRepeated,
                                rawPositionDeltaMilliseconds,
                                projectedPositionMilliseconds = reportedPosition.TotalMilliseconds,
                                predictedPositionMilliseconds,
                                correctionMilliseconds,
                                localPositionMilliseconds = predictedPosition.TotalMilliseconds,
                                timelineUpdatedTime
                            });
                            return;
                        }
                    }
                    else
                    {
                        if (!isPlaying && _hasReportedTimelinePosition
                            && (timeline.Position - _lastReportedTimelinePosition).Duration()
                                < DiscontinuityThreshold)
                        {
                            reportedPosition = predictedPosition;
                            decision = "ambiguous-paused-change";
                        }
                        else
                        {
                            RememberDiscontinuityPosition(predictedPosition, now);
                            decision = "accept-discontinuity";
                        }
                    }
                }
            }

            if (decision is "accept-observed-discontinuity" or "accept-discontinuity")
            {
                _waitingForTrackAudio = false;
                _pendingTrackAudioStart = false;
                _playbackEpoch++;
                _anchorOrigin = "observed-seek-estimate";
                _waitingForResumeAudio = false;
            }

            // Ordinary reports only re-express the same local clock. Everything
            // else (state edges, seeks, paused changes) starts a new phase segment.
            var continuesLocalClock = decision is "preserve-local-clock"
                or "ignore-repeated-position";
            if (continuesLocalClock)
            {
                FoldAppliedSlew(now);
            }
            else
            {
                ResetPhaseTracking();
            }

            _positionAnchor = reportedPosition < TimeSpan.Zero
                ? TimeSpan.Zero
                : reportedPosition;
            _positionAnchorTimestamp = now;
            if (decision == "accept-observed-discontinuity")
            {
                _positionAnchorTimestamp += observationElapsedTicks;
            }
            _positionAnchorPlaying = isPlaying;
            _hasPositionAnchor = true;
            if (attaching || decision is "accept" or "accept-discontinuity")
            {
                _anchorIsCoarse = true;
            }
            else if (decision == "accept-observed-discontinuity")
            {
                // A paused seek lands on the slider's whole second; while
                // playing, the slider only shows the second already reached.
                _anchorIsCoarse = isPlaying;
            }
            if (hasValidTimelineTimestamp && timelineUpdatedTime > _lastTimelineUpdatedTime)
            {
                _lastTimelineUpdatedTime = timelineUpdatedTime;
            }
            if (hasFreshTimeline)
            {
                if (!rawPositionRepeated)
                {
                    _lastDistinctReportTimestamp = now;
                    if (timeline.Position == TimeSpan.Zero && _hasReportedTimelinePosition
                        && _lastReportedTimelinePosition > TimeSpan.Zero
                        && decision is "accept" or "accept-observed-discontinuity" or "accept-discontinuity")
                    {
                        _lastZeroResetTimestamp = now;
                    }
                }
                _lastReportedTimelinePosition = timeline.Position;
                _hasReportedTimelinePosition = true;
            }

            if (playbackStateChanged && isPlaying && _pendingTrackAudioStart)
            {
                ArmTrackAudioObservation(now, _activityObserver?.GetSnapshot() ?? default);
                _waitingForResumeAudio = false;
                decision = _waitingForTrackAudio ? "track-observe-stream-start" : decision;
            }

            PlaybackDiagnostics.Write("playback.anchor", new
            {
                force,
                decision,
                isPlaying,
                hasFreshTimeline,
                rawPositionMilliseconds = timeline.Position.TotalMilliseconds,
                rawPositionRepeated,
                rawPositionDeltaMilliseconds,
                projectedPositionMilliseconds = reportedPosition.TotalMilliseconds,
                sourceProjectedPositionMilliseconds = sourceProjectedPosition.TotalMilliseconds,
                predictedPositionMilliseconds,
                correctionMilliseconds,
                observedPositionMilliseconds,
                playbackEpoch = _playbackEpoch,
                anchorOrigin = _anchorOrigin,
                waitingForResumeAudio = _waitingForResumeAudio,
                anchoredPositionMilliseconds = _positionAnchor.TotalMilliseconds,
                timelineUpdatedTime
            });

            if (continuesLocalClock && isPlaying && !rawPositionRepeated
                && !_waitingForTrackAudio && !_waitingForResumeAudio)
            {
                ApplyPublishedPhase(now, timeline.Position, timelineAge);
            }
        }
    }

    /// <summary>
    /// Uses the timing pattern of steady whole-second publications to bound the
    /// real playback phase, and moves the local clock into those bounds.
    /// </summary>
    private void ApplyPublishedPhase(long now, TimeSpan rawPosition, TimeSpan timelineAge)
    {
        if (_phaseTrackerEpoch != _playbackEpoch)
        {
            _phaseTracker.Reset();
            _phaseTrackerEpoch = _playbackEpoch;
        }

        // LastUpdatedTime is Apple's publication instant; it is normally a few
        // milliseconds before our callback runs.
        var publication = timelineAge >= TimeSpan.Zero && timelineAge < MaximumPublicationAge
            ? now - ToStopwatchTicks(timelineAge)
            : now;
        _phaseTracker.Observe(publication, rawPosition);
        if (!_phaseTracker.TryGetEstimate(out var estimate))
        {
            return;
        }

        var position = GetAnchoredPosition(now);
        var pendingSlew = _slewRemaining - GetAppliedSlew(now);
        var eventualOrigin = now - ToStopwatchTicks(position + pendingSlew);
        var deadband = ToStopwatchTicks(PhaseCorrectionDeadband);
        long? targetOrigin = estimate.TightOrigin;
        var mode = "tight";
        if (targetOrigin is not null)
        {
            _anchorIsCoarse = false;
        }
        else if (_anchorIsCoarse)
        {
            // The local fraction is a guess, so the middle of the feasible
            // interval is the better estimate; re-centre as the interval
            // narrows, until a skipped integer pins the phase.
            mode = "center";
            var low = estimate.LowerOrigin
                ?? estimate.UpperOrigin - ToStopwatchTicks(TimeSpan.FromSeconds(1));
            var middle = low + (estimate.UpperOrigin - low) / 2;
            var tolerance = Math.Max(deadband, (estimate.UpperOrigin - low) / 4);
            if (Math.Abs(eventualOrigin - middle) > tolerance)
            {
                targetOrigin = middle;
            }
        }
        else
        {
            mode = "bounds";
            var lower = estimate.LowerOrigin;
            if (eventualOrigin > estimate.UpperOrigin + deadband
                || (lower is { } lowerOrigin && eventualOrigin < lowerOrigin - deadband))
            {
                // Outside the feasible interval: move to its centre rather than
                // only to the violated edge, which could be up to a second away.
                targetOrigin = lower is { } low
                    ? low + (estimate.UpperOrigin - low) / 2
                    : estimate.UpperOrigin;
            }
        }

        var correction = targetOrigin is { } target
            ? FromStopwatchTicks(eventualOrigin - target)
            : TimeSpan.Zero;
        var applyCorrection = correction.Duration() >= PhaseCorrectionDeadband;
        var action = "none";
        if (applyCorrection)
        {
            // A positive correction means the local clock is behind playback.
            _positionAnchor = position;
            _positionAnchorTimestamp = now;
            var total = pendingSlew + correction;
            if (total >= ForwardJumpThreshold || -total >= PhaseCorrectionJumpThreshold)
            {
                _positionAnchor += total;
                CancelSlew();
                action = "jump";
            }
            else
            {
                _slewRemaining = total;
                _slewStartTimestamp = now;
                action = "slew";
            }
        }

        if (PlaybackDiagnostics.Enabled)
        {
            // Errors are local minus estimated playback: positive means early.
            PlaybackDiagnostics.Write("playback.phase", new
            {
                mode,
                action,
                playbackEpoch = _playbackEpoch,
                rawPositionMilliseconds = rawPosition.TotalMilliseconds,
                sampleCount = estimate.SampleCount,
                tickExcessMilliseconds = FromStopwatchTicks(estimate.TickExcess).TotalMilliseconds,
                maximumErrorMilliseconds = FromStopwatchTicks(
                    estimate.UpperOrigin - eventualOrigin).TotalMilliseconds,
                minimumErrorMilliseconds = estimate.LowerOrigin is { } lowerBound
                    ? FromStopwatchTicks(lowerBound - eventualOrigin).TotalMilliseconds
                    : (double?)null,
                estimatedErrorMilliseconds = estimate.TightOrigin is { } tightOrigin
                    ? FromStopwatchTicks(tightOrigin - eventualOrigin).TotalMilliseconds
                    : (double?)null,
                correctionMilliseconds = applyCorrection ? correction.TotalMilliseconds : 0,
                pendingSlewMilliseconds = _slewRemaining.TotalMilliseconds
            });
        }
    }

    private TimeSpan GetAppliedSlew(long timestamp)
    {
        if (_slewRemaining == TimeSpan.Zero || timestamp <= _slewStartTimestamp)
        {
            return TimeSpan.Zero;
        }

        // Bounded rate change (0.9x-1.1x): the position stays monotonic, so a
        // correction never makes the overlay step back to an earlier line.
        var elapsed = Stopwatch.GetElapsedTime(_slewStartTimestamp, timestamp);
        var magnitude = TimeSpan.FromTicks((long)(elapsed.Ticks * PhaseSlewRate));
        if (magnitude >= _slewRemaining.Duration())
        {
            return _slewRemaining;
        }

        return _slewRemaining < TimeSpan.Zero ? -magnitude : magnitude;
    }

    private void FoldAppliedSlew(long now)
    {
        // The caller re-anchors at the current position, which already contains
        // the applied part. Continue only the part still outstanding.
        _slewRemaining -= GetAppliedSlew(now);
        _slewStartTimestamp = now;
    }

    private void CancelSlew()
    {
        _slewRemaining = TimeSpan.Zero;
        _slewStartTimestamp = 0;
    }

    private void ResetPhaseTracking()
    {
        CancelSlew();
        _phaseTracker.Reset();
        _phaseTrackerEpoch = -1;
    }

    private static long ToStopwatchTicks(TimeSpan value) =>
        (long)Math.Round(value.TotalSeconds * Stopwatch.Frequency);

    private static TimeSpan FromStopwatchTicks(long ticks) =>
        TimeSpan.FromSeconds(ticks / (double)Stopwatch.Frequency);

    private TimeSpan ApplyPlaybackStateChange(bool isPlaying, TimeSpan rawPosition, long timestamp)
    {
        // Native frame evidence shows that progress publication can stop while
        // playback continues. Resume at the status edge, preserving the fraction;
        // do not wait for, or re-anchor to, the first delayed integer update.
        var position = GetAnchoredPosition(timestamp);
        if (!isPlaying && _waitingForTrackAudio)
        {
            _waitingForTrackAudio = false;
            _positionAnchor = _trackAudioFallbackPosition;
            _positionAnchorTimestamp = _trackAudioFallbackTimestamp;
            position = GetAnchoredPosition(timestamp);
        }
        if (!isPlaying && _waitingForResumeAudio)
        {
            // A rapid pause can arrive before activity is resolved. Preserve the
            // same status-edge fallback as a timeout, rather than permanently
            // losing the whole short interval because the deadline is cancelled.
            _waitingForResumeAudio = false;
            _positionAnchorTimestamp = _resumeStatusTimestamp;
            position = GetAnchoredPosition(timestamp);
        }
        var activity = _activityObserver?.GetSnapshot() ?? default;
        if (isPlaying)
        {
            // Only use an observed silence -> sound edge when this same stream
            // was audible just before pausing. Initial attach, silent passages,
            // unavailable meters and rapid toggles keep the status-edge fallback.
            _waitingForResumeAudio = _audibleBeforePause && activity.IsAvailable
                && !activity.IsAudible;
            _resumeStatusTimestamp = timestamp;
        }
        else
        {
            _audibleBeforePause = activity.IsAvailable && activity.LastAudibleTimestamp > 0
                && Stopwatch.GetElapsedTime(activity.LastAudibleTimestamp, timestamp)
                    is var age && age >= TimeSpan.Zero && age <= RecentAudioWindow;
            _waitingForResumeAudio = false;
        }
        return position;
    }

    internal TimeSpan GetAnchoredPosition(long timestamp)
    {
        if (!_positionAnchorPlaying)
        {
            return _positionAnchor;
        }

        if (_waitingForTrackAudio)
        {
            var activity = _activityObserver?.GetSnapshot() ?? default;
            var elapsed = Stopwatch.GetElapsedTime(_trackAudioWaitTimestamp, timestamp);
            if (activity.IsAvailable && activity.IsActive
                && activity.LastActiveStartedTimestamp >= _trackAudioObservationTimestamp
                && activity.LastActiveStartedTimestamp <= timestamp
                && Stopwatch.GetElapsedTime(activity.LastActiveStartedTimestamp, timestamp)
                    >= TimeSpan.FromMilliseconds(100)
                && Stopwatch.GetElapsedTime(_trackAudioWaitTimestamp,
                    activity.LastActiveStartedTimestamp) <= TimeSpan.FromSeconds(3))
            {
                _positionAnchor = TimeSpan.Zero;
                _positionAnchorTimestamp = activity.LastActiveStartedTimestamp;
                _waitingForTrackAudio = false;
                _anchorOrigin = "track-stream-start-estimate";
                PlaybackDiagnostics.Write("playback.audio-edge", new
                {
                    decision = "track-stream-start",
                    playbackEpoch = _playbackEpoch,
                    positionMilliseconds = _positionAnchor.TotalMilliseconds,
                    observedDelayMilliseconds = Stopwatch.GetElapsedTime(
                        _trackAudioObservationTimestamp, activity.LastActiveStartedTimestamp).TotalMilliseconds
                });
            }
            else if (!activity.IsAvailable || elapsed >= TimeSpan.FromSeconds(3.1))
            {
                _positionAnchor = _trackAudioFallbackPosition;
                _positionAnchorTimestamp = _trackAudioFallbackTimestamp;
                _waitingForTrackAudio = false;
            }
            else
            {
                return _positionAnchor;
            }
        }

        if (_waitingForResumeAudio)
        {
            var activity = _activityObserver?.GetSnapshot() ?? default;
            var elapsed = Stopwatch.GetElapsedTime(_resumeStatusTimestamp, timestamp);
            if (activity.IsAvailable && activity.IsAudible
                && activity.LastAudibleStartedTimestamp >= _resumeStatusTimestamp
                && activity.LastAudibleStartedTimestamp <= timestamp)
            {
                _positionAnchorTimestamp = activity.LastAudibleStartedTimestamp;
                _waitingForResumeAudio = false;
                _anchorOrigin = "audio-resume-edge";
                PlaybackDiagnostics.Write("playback.audio-edge", new
                {
                    decision = "resume-audible-edge",
                    playbackEpoch = _playbackEpoch,
                    observedDelayMilliseconds = Stopwatch.GetElapsedTime(
                        _resumeStatusTimestamp, activity.LastAudibleStartedTimestamp).TotalMilliseconds
                });
            }
            else if (!activity.IsAvailable || elapsed >= ResumeAudioObservationWindow)
            {
                // Silence is not proof of buffering. Restore the original edge
                // (including elapsed time), rather than inventing a fixed delay
                // or waiting until a later lyric/vocal starts.
                _positionAnchorTimestamp = _resumeStatusTimestamp;
                _waitingForResumeAudio = false;
                PlaybackDiagnostics.Write("playback.audio-edge", new
                {
                    decision = "resume-audio-unavailable-or-silent",
                    playbackEpoch = _playbackEpoch
                });
            }
            else
            {
                return _positionAnchor;
            }
        }

        return _positionAnchor
            + Stopwatch.GetElapsedTime(_positionAnchorTimestamp, timestamp)
            + GetAppliedSlew(timestamp);
    }

    private bool ShouldIgnoreDiscontinuityEcho(
        TimeSpan candidate,
        DateTimeOffset timelineUpdatedTime,
        long timestamp)
    {
        PruneRecentDiscontinuityPositions(timestamp);
        var matchesRecentPosition = _recentDiscontinuityPositions.Any(position =>
            (candidate - position.Position).Duration() <= DiscontinuityEchoTolerance);
        if (!matchesRecentPosition)
        {
            _pendingDiscontinuityEchoPosition = null;
            return false;
        }

        if (_pendingDiscontinuityEchoPosition is { } pending
            && (candidate - pending).Duration() <= DiscontinuityEchoTolerance
            && timelineUpdatedTime > _pendingDiscontinuityEchoUpdatedTime)
        {
            _pendingDiscontinuityEchoPosition = null;
            return false;
        }

        _pendingDiscontinuityEchoPosition = candidate;
        _pendingDiscontinuityEchoUpdatedTime = timelineUpdatedTime;
        return true;
    }

    private void RememberDiscontinuityPosition(TimeSpan position, long timestamp)
    {
        PruneRecentDiscontinuityPositions(timestamp);
        _recentDiscontinuityPositions.Enqueue(new RecentDiscontinuityPosition(
            position,
            timestamp));
        while (_recentDiscontinuityPositions.Count > 6)
        {
            _recentDiscontinuityPositions.Dequeue();
        }
    }

    private void PruneRecentDiscontinuityPositions(long timestamp)
    {
        while (_recentDiscontinuityPositions.TryPeek(out var position)
            && Stopwatch.GetElapsedTime(position.Timestamp, timestamp)
                > DiscontinuityEchoWindow)
        {
            _recentDiscontinuityPositions.Dequeue();
        }
    }

    private void ResetPositionAnchor()
    {
        lock (_positionGate)
        {
            _positionAnchor = TimeSpan.Zero;
            _positionAnchorTimestamp = 0;
            _positionAnchorPlaying = false;
            _hasPositionAnchor = false;
            _lastTimelineUpdatedTime = DateTimeOffset.MinValue;
            _lastReportedTimelinePosition = TimeSpan.Zero;
            _hasReportedTimelinePosition = false;
            _recentDiscontinuityPositions.Clear();
            _pendingDiscontinuityEchoPosition = null;
            _pendingDiscontinuityEchoUpdatedTime = DateTimeOffset.MinValue;
            _lastDistinctReportTimestamp = 0;
            _lastPlaybackStateTimestamp = 0;
            _lastProcessedSnapshotTimestamp = 0;
            _playbackEpoch++;
            _anchorOrigin = "reported-estimate";
            _audibleBeforePause = false;
            _waitingForResumeAudio = false;
            _resumeStatusTimestamp = 0;
            _waitingForTrackAudio = false;
            _pendingTrackAudioStart = false;
            _lastZeroResetTimestamp = 0;
            _lastTrackChangeTimestamp = 0;
            _trackAudioObservationTimestamp = 0;
            _trackAudioWaitTimestamp = 0;
            _trackAudioFallbackTimestamp = 0;
            _trackAudioFallbackPosition = TimeSpan.Zero;
            _timelineDuration = TimeSpan.Zero;
            _anchorIsCoarse = false;
            ResetPhaseTracking();
        }
    }

    private bool DetachSession()
    {
        var session = Interlocked.Exchange(ref _session, null);
        if (session is null)
        {
            return false;
        }

        try
        {
            session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }
        catch
        {
            // The owning app may already be gone; the session object is dropped anyway.
        }

        ResetPositionAnchor();
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_manager is { } manager)
        {
            manager.SessionsChanged -= OnSessionsChanged;
            manager.CurrentSessionChanged -= OnCurrentSessionChanged;
        }

        DetachSession();
        (_activityObserver as IDisposable)?.Dispose();
    }

    private readonly record struct RecentDiscontinuityPosition(
        TimeSpan Position,
        long Timestamp);
}

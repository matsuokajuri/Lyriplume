using System.Diagnostics;
using AppleMusicDesktopLyrics.Core.Models;
using Windows.Media.Control;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class AppleMusicPlaybackSource : IDisposable
{
    private static readonly TimeSpan DiscontinuityThreshold = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan DiscontinuityEchoWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DiscontinuityEchoTolerance = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan PlaybackAdvanceThreshold = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan PlaybackAdvanceMaximumStep = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _positionGate = new();
    private readonly Queue<RecentDiscontinuityPosition> _recentDiscontinuityPositions = [];
    private readonly IPlaybackPositionObserver? _positionObserver;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string? _lastTrackIdentity;
    private TimeSpan _positionAnchor;
    private long _positionAnchorTimestamp;
    private bool _positionAnchorPlaying;
    private bool _hasPositionAnchor;
    private DateTimeOffset _lastTimelineUpdatedTime;
    private TimeSpan _lastReportedTimelinePosition;
    private bool _hasReportedTimelinePosition;
    private TimeSpan? _pendingDiscontinuityEchoPosition;
    private DateTimeOffset _pendingDiscontinuityEchoUpdatedTime;
    private bool _waitingForPlaybackAdvance;
    private TimeSpan _playbackAdvanceBaseline;
    private bool _disposed;

    public event EventHandler<TrackMetadata>? TrackChanged;
    public event EventHandler? PlaybackStateChanged;

    public TrackMetadata? CurrentTrack { get; private set; }

    public AppleMusicPlaybackSource(IPlaybackPositionObserver? positionObserver = null)
    {
        _positionObserver = positionObserver;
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

    public TimeSpan GetCurrentPosition()
    {
        TimeSpan position;
        lock (_positionGate)
        {
            if (!_hasPositionAnchor)
            {
                return TimeSpan.Zero;
            }

            position = GetAnchoredPosition(Stopwatch.GetTimestamp());
        }

        var duration = CurrentTrack?.Duration ?? TimeSpan.Zero;
        if (position < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return duration > TimeSpan.Zero && position > duration
            ? duration
            : position;
    }

    public async Task<bool> TogglePlayPauseAsync() =>
        _session is not null && await _session.TryTogglePlayPauseAsync();

    public async Task<bool> SkipPreviousAsync() =>
        _session is not null && await _session.TrySkipPreviousAsync();

    public async Task<bool> SkipNextAsync() =>
        _session is not null && await _session.TrySkipNextAsync();

    private async void OnSessionsChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        SessionsChangedEventArgs args)
    {
        await RefreshSessionAsync();
    }

    private async void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        CurrentSessionChangedEventArgs args)
    {
        await RefreshSessionAsync();
    }

    private async Task RefreshSessionAsync()
    {
        if (_manager is null || _disposed)
        {
            return;
        }

        var appleSession = _manager.GetSessions()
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

        DetachSession();
        _session = appleSession;
        if (_session is null)
        {
            CurrentTrack = null;
            _lastTrackIdentity = null;
            return;
        }

        _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
        _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
        _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        RefreshPositionAnchor(force: true);
        await RefreshTrackAsync(forceRaise: true);
    }

    private async void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        MediaPropertiesChangedEventArgs args)
    {
        await RefreshTrackAsync(forceRaise: false);
    }

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender,
        PlaybackInfoChangedEventArgs args)
    {
        RefreshPositionAnchor(force: true);
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnTimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        TimelinePropertiesChangedEventArgs args)
    {
        RefreshPositionAnchor(force: false);
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshTrackAsync(bool forceRaise)
    {
        if (_session is null || _disposed)
        {
            return;
        }

        await _refreshGate.WaitAsync();
        try
        {
            var properties = await _session.TryGetMediaPropertiesAsync();
            var timeline = _session.GetTimelineProperties();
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
                duration,
                _session.SourceAppUserModelId);
            if (string.IsNullOrWhiteSpace(track.Title))
            {
                return;
            }

            CurrentTrack = track;
            var identity =
                $"{track.Title}\0{track.Artist}\0{track.Album}";
            var identityChanged = !string.Equals(
                identity,
                _lastTrackIdentity,
                StringComparison.Ordinal);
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
        lock (_positionGate)
        {
            _positionAnchor = position < TimeSpan.Zero ? TimeSpan.Zero : position;
            _positionAnchorTimestamp = now;
            _positionAnchorPlaying = isPlaying;
            _hasPositionAnchor = true;
            _lastTimelineUpdatedTime = timeline.LastUpdatedTime;
            _lastReportedTimelinePosition = timeline.Position;
            _hasReportedTimelinePosition = true;
            _recentDiscontinuityPositions.Clear();
            _pendingDiscontinuityEchoPosition = null;
            _pendingDiscontinuityEchoUpdatedTime = DateTimeOffset.MinValue;
            _playbackAdvanceBaseline = _positionAnchor;
            _waitingForPlaybackAdvance = true;

            PlaybackDiagnostics.Write("playback.anchor", new
            {
                force = true,
                decision = "track-change-rebase",
                isPlaying,
                rawPositionMilliseconds = timeline.Position.TotalMilliseconds,
                observedPositionMilliseconds,
                waitingForPlaybackAdvance = true,
                playbackAdvanceBaselineMilliseconds =
                    _playbackAdvanceBaseline.TotalMilliseconds,
                anchoredPositionMilliseconds = _positionAnchor.TotalMilliseconds,
                timelineUpdatedTime = timeline.LastUpdatedTime
            });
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
        var reportedPosition = timeline.Position;
        if (isPlaying)
        {
            var elapsed = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(1))
            {
                reportedPosition += elapsed;
            }
        }

        var now = Stopwatch.GetTimestamp();
        lock (_positionGate)
        {
            var timelineUpdatedTime = timeline.LastUpdatedTime;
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
            if (playbackStateChanged)
            {
                // Playback-status and timeline events may arrive in either order.
                // Changing only the playing state must never discard the
                // fractional position kept by the local monotonic clock.
                reportedPosition = GetAnchoredPosition(now);
            }
            else if (_waitingForPlaybackAdvance && isPlaying)
            {
                var actualPosition = timeline.Position;
                if (_positionObserver?.TryGetPosition(out var observedPosition) == true)
                {
                    actualPosition = observedPosition;
                    observedPositionMilliseconds = observedPosition.TotalMilliseconds;
                }

                var advance = actualPosition - _playbackAdvanceBaseline;
                if (advance.Duration() < PlaybackAdvanceThreshold)
                {
                    // Apple Music reports Playing before audio necessarily starts
                    // moving after a track switch or seek. Hold the requested
                    // position until its own progress control actually advances.
                    reportedPosition = _playbackAdvanceBaseline;
                    decision = "wait-for-playback-advance";
                }
                else if (advance > TimeSpan.Zero
                    && advance <= PlaybackAdvanceMaximumStep)
                {
                    reportedPosition = actualPosition;
                    _waitingForPlaybackAdvance = false;
                    decision = "playback-advance-started";
                }
                else
                {
                    // A large movement while waiting is another seek or track
                    // switch, not normal playback. Adopt it but keep waiting for
                    // the first real forward tick from the new position.
                    reportedPosition = actualPosition;
                    _playbackAdvanceBaseline = actualPosition;
                    decision = "retarget-playback-advance";
                }
            }
            else if (_hasPositionAnchor && _positionAnchorPlaying && isPlaying)
            {
                var predictedPosition = GetAnchoredPosition(now);
                var correction = reportedPosition - predictedPosition;
                predictedPositionMilliseconds = predictedPosition.TotalMilliseconds;
                correctionMilliseconds = correction.TotalMilliseconds;
                if (rawPositionRepeated
                    || correction.Duration() < DiscontinuityThreshold)
                {
                    // Apple Music refreshes LastUpdatedTime several times per
                    // second while Position remains quantized to whole seconds.
                    // Keep the monotonic clock instead of snapping it back to
                    // the same integer second on every coarse update.
                    reportedPosition = predictedPosition;
                    decision = rawPositionRepeated
                        ? "ignore-repeated-position"
                        : "ignore-coarse";
                }
            }
            else if (_hasPositionAnchor && !isPlaying)
            {
                var pausedPosition = GetAnchoredPosition(now);
                var pausedCorrection = reportedPosition - pausedPosition;
                predictedPositionMilliseconds = pausedPosition.TotalMilliseconds;
                correctionMilliseconds = pausedCorrection.TotalMilliseconds;
                if (!rawPositionRepeated
                    && pausedCorrection.Duration() >= DiscontinuityThreshold)
                {
                    // A material paused movement is a seek and must continue to
                    // discontinuity validation below.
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

            if (decision == "accept" && _hasPositionAnchor && !playbackStateChanged)
            {
                var predictedPosition = GetAnchoredPosition(now);
                var correction = reportedPosition - predictedPosition;
                predictedPositionMilliseconds ??= predictedPosition.TotalMilliseconds;
                correctionMilliseconds ??= correction.TotalMilliseconds;
                if (correction.Duration() >= DiscontinuityThreshold)
                {
                    if (ShouldIgnoreDiscontinuityEcho(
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

                    if (_positionObserver?.TryGetPosition(out var observedPosition) == true)
                    {
                        observedPositionMilliseconds = observedPosition.TotalMilliseconds;
                        if ((timeline.Position - observedPosition).Duration()
                            <= DiscontinuityEchoTolerance)
                        {
                            RememberDiscontinuityPosition(predictedPosition, now);
                            _pendingDiscontinuityEchoPosition = null;
                            decision = "accept-observed-discontinuity";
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
                        RememberDiscontinuityPosition(predictedPosition, now);
                        decision = "accept-discontinuity";
                    }
                }
            }

            if (decision is "accept-observed-discontinuity" or "accept-discontinuity")
            {
                _playbackAdvanceBaseline = TimeSpan.FromMilliseconds(
                    observedPositionMilliseconds
                    ?? timeline.Position.TotalMilliseconds);
                _waitingForPlaybackAdvance = true;
            }

            _positionAnchor = reportedPosition < TimeSpan.Zero
                ? TimeSpan.Zero
                : reportedPosition;
            _positionAnchorTimestamp = now;
            _positionAnchorPlaying = isPlaying;
            _hasPositionAnchor = true;
            if (hasValidTimelineTimestamp && timelineUpdatedTime > _lastTimelineUpdatedTime)
            {
                _lastTimelineUpdatedTime = timelineUpdatedTime;
            }
            if (hasFreshTimeline)
            {
                _lastReportedTimelinePosition = timeline.Position;
                _hasReportedTimelinePosition = true;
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
                predictedPositionMilliseconds,
                correctionMilliseconds,
                observedPositionMilliseconds,
                waitingForPlaybackAdvance = _waitingForPlaybackAdvance,
                playbackAdvanceBaselineMilliseconds =
                    _playbackAdvanceBaseline.TotalMilliseconds,
                anchoredPositionMilliseconds = _positionAnchor.TotalMilliseconds,
                timelineUpdatedTime
            });
        }
    }

    private TimeSpan GetAnchoredPosition(long timestamp)
    {
        if (!_positionAnchorPlaying || _waitingForPlaybackAdvance)
        {
            return _positionAnchor;
        }

        return _positionAnchor
            + Stopwatch.GetElapsedTime(_positionAnchorTimestamp, timestamp);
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
            _waitingForPlaybackAdvance = false;
            _playbackAdvanceBaseline = TimeSpan.Zero;
        }
    }

    private void DetachSession()
    {
        if (_session is null)
        {
            return;
        }

        _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
        _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        _session = null;
        ResetPositionAnchor();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachSession();
        if (_manager is not null)
        {
            _manager.SessionsChanged -= OnSessionsChanged;
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
        }

        _refreshGate.Dispose();
    }

    private readonly record struct RecentDiscontinuityPosition(
        TimeSpan Position,
        long Timestamp);
}

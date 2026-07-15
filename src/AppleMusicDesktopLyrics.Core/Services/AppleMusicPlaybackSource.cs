using System.Diagnostics;
using AppleMusicDesktopLyrics.Core.Models;
using Windows.Media.Control;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class AppleMusicPlaybackSource : IDisposable
{
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _positionGate = new();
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
    private bool _disposed;

    public event EventHandler<TrackMetadata>? TrackChanged;
    public event EventHandler? PlaybackStateChanged;

    public TrackMetadata? CurrentTrack { get; private set; }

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
                $"{track.Title}\0{track.Artist}\0{track.Album}\0" +
                $"{Math.Round(track.Duration.TotalSeconds)}";
            if (forceRaise || !string.Equals(
                    identity,
                    _lastTrackIdentity,
                    StringComparison.Ordinal))
            {
                _lastTrackIdentity = identity;
                // Apple Music normally publishes the new timeline before its
                // media metadata. Keep that already-running zero-based anchor;
                // resetting it here would start the track clock again when the
                // delayed metadata event arrives, making lyrics permanently late.
                RefreshPositionAnchor(force: true);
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
            if (playbackStateChanged)
            {
                // Playback-status and timeline events may arrive in either order.
                // Changing only the playing state must never discard the
                // fractional position kept by the local monotonic clock.
                reportedPosition = GetAnchoredPosition(now);
            }
            else if (!force && _hasPositionAnchor && _positionAnchorPlaying && isPlaying)
            {
                var predictedPosition = GetAnchoredPosition(now);
                var correction = reportedPosition - predictedPosition;
                predictedPositionMilliseconds = predictedPosition.TotalMilliseconds;
                correctionMilliseconds = correction.TotalMilliseconds;
                if (rawPositionRepeated || Math.Abs(correction.TotalSeconds) < 1.5)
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
            else if (_hasPositionAnchor && !isPlaying && rawPositionRepeated)
            {
                // Apple Music quantizes Position to whole seconds. After pausing,
                // it can publish a fresh timestamp with the same integer Position.
                // Preserve the fractional paused position instead of rolling it
                // backwards by up to one second. A changed raw Position is still
                // accepted so seeking while paused keeps working.
                reportedPosition = GetAnchoredPosition(now);
                decision = "ignore-repeated-paused-position";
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
                anchoredPositionMilliseconds = _positionAnchor.TotalMilliseconds,
                timelineUpdatedTime
            });
        }
    }

    private TimeSpan GetAnchoredPosition(long timestamp)
    {
        if (!_positionAnchorPlaying)
        {
            return _positionAnchor;
        }

        return _positionAnchor
            + Stopwatch.GetElapsedTime(_positionAnchorTimestamp, timestamp);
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
}

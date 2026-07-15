using AppleMusicDesktopLyrics.Core.Models;
using Windows.Media.Control;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class AppleMusicPlaybackSource : IDisposable
{
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string? _lastTrackIdentity;
    private bool _disposed;

    public event EventHandler<TrackMetadata>? TrackChanged;
    public event EventHandler? PlaybackStateChanged;

    public TrackMetadata? CurrentTrack { get; private set; }

    public bool IsPlaying =>
        _session?.GetPlaybackInfo().PlaybackStatus
        == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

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
        if (_session is null)
        {
            return TimeSpan.Zero;
        }

        var timeline = _session.GetTimelineProperties();
        var position = timeline.Position;
        if (IsPlaying)
        {
            var elapsed = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(1))
            {
                position += elapsed;
            }
        }

        var duration = CurrentTrack?.Duration ?? timeline.EndTime;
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
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnTimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        TimelinePropertiesChangedEventArgs args)
    {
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

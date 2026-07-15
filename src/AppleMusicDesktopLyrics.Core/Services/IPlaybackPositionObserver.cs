namespace AppleMusicDesktopLyrics.Core.Services;

public interface IPlaybackPositionObserver
{
    bool TryGetPosition(out TimeSpan position);
}

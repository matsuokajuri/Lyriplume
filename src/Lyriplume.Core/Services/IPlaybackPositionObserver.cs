namespace Lyriplume.Core.Services;

public interface IPlaybackPositionObserver
{
    bool TryGetPosition(out TimeSpan position);
}

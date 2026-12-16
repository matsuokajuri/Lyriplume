namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>Read-only audio activity evidence; never a track-relative media clock.</summary>
public interface IPlaybackActivityObserver
{
    PlaybackActivitySnapshot GetSnapshot();
}

public readonly record struct PlaybackActivitySnapshot(
    bool IsAvailable,
    bool IsAudible,
    long LastAudibleTimestamp,
    long LastAudibleStartedTimestamp,
    bool IsActive = false,
    long LastActiveStartedTimestamp = 0);

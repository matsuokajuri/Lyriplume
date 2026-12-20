using Lyriplume.Core.Models;

namespace Lyriplume.Core.Services;

public interface INativeLyricsCandidateSource : IDisposable
{
    bool IsAvailable { get; }

    Task<NativeLyricsSnapshot?> ReadAsync(
        TrackMetadata expectedTrack,
        long trackGeneration,
        CancellationToken cancellationToken = default);
}

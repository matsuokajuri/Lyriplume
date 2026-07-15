using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public interface ILyricsProvider : IDisposable
{
    string Name { get; }

    Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default);

    Task<LyricsCandidate?> GetByIdAsync(
        string id,
        CancellationToken cancellationToken = default);
}

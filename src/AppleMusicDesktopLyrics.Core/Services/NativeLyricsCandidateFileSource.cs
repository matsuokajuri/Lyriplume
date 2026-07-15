using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class NativeLyricsCandidateFileSource : INativeLyricsCandidateSource
{
    private const long MaximumCandidateBytes = 4 * 1024 * 1024;
    private readonly string _candidatePath;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public NativeLyricsCandidateFileSource(string? candidatePath = null)
    {
        _candidatePath = candidatePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppleMusicDesktopLyrics",
            "native-lyrics-candidate.json");
    }

    public bool IsAvailable => File.Exists(_candidatePath);

    public async Task<NativeLyricsSnapshot?> ReadAsync(
        TrackMetadata expectedTrack,
        long trackGeneration,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = new FileStream(
                _candidatePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length is <= 0 or > MaximumCandidateBytes)
            {
                return null;
            }

            var snapshot = await JsonSerializer.DeserializeAsync<NativeLyricsSnapshot>(
                stream,
                _jsonOptions,
                cancellationToken);
            if (snapshot is null)
            {
                return null;
            }

            var lastWriteTime = File.GetLastWriteTimeUtc(_candidatePath);
            return snapshot with { ObservedAt = new DateTimeOffset(lastWriteTime) };
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            return null;
        }
    }

    public void Dispose()
    {
    }
}

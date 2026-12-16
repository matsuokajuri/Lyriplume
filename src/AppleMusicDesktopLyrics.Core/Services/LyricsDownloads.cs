using System.Runtime.ExceptionServices;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

internal static class LyricsDownloads
{
    /// <summary>
    /// Awaits concurrent requests and keeps every result that succeeded. One
    /// failed or timed-out request does not discard the others. Caller
    /// cancellation propagates; if every request failed, the first failure is
    /// rethrown so the provider is reported as failed rather than as empty.
    /// </summary>
    public static async Task<T[]> CollectAsync<T>(
        IEnumerable<Task<T>> requests,
        CancellationToken cancellationToken)
    {
        var started = requests.ToArray();
        try
        {
            await Task.WhenAll(started);
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            // Inspected per task below.
        }

        cancellationToken.ThrowIfCancellationRequested();
        var succeeded = started.Where(task => task.IsCompletedSuccessfully).ToArray();
        if (succeeded.Length == 0 && started.Length > 0)
        {
            if (started[0].Exception?.InnerException is { } exception)
            {
                ExceptionDispatchInfo.Throw(exception);
            }

            throw new TimeoutException("Every lyrics request timed out.");
        }

        return succeeded.Select(task => task.Result).ToArray();
    }

    public static async Task<LyricsCandidate[]> CollectCandidatesAsync(
        IEnumerable<Task<LyricsCandidate?>> downloads,
        CancellationToken cancellationToken) =>
        (await CollectAsync(downloads, cancellationToken))
            .OfType<LyricsCandidate>()
            .ToArray();
}

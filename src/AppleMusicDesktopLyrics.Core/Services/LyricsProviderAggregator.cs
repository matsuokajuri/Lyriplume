using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class LyricsProviderAggregator : IDisposable
{
    // Searched until version 2.0.
    private static readonly string[] FormerSources = ["netease", "musixmatch", "qqmusic"];

    private readonly IReadOnlyList<ILyricsProvider> _providers;

    public LyricsProviderAggregator(IEnumerable<ILyricsProvider>? providers = null)
    {
        _providers = providers?.ToArray()
            ?? [
                new AppleMusicCatalogLyricsProvider(),
                new AmllLyricsProvider(),
                new LrclibLyricsProvider(),
                new KugouLyricsProvider()
            ];
    }

    public IReadOnlyList<string> ProviderNames => _providers.Select(provider => provider.Name).ToArray();

    /// <summary>Whether lyrics are from a source that is no longer searched. What was
    /// saved from it stays usable, but cannot be found again.</summary>
    internal static bool IsFormerSource(string provider) =>
        FormerSources.Contains(provider, StringComparer.OrdinalIgnoreCase);

    /// <summary>The Apple Music source, whose sign-in can need attention.</summary>
    public AppleMusicCatalogLyricsProvider? AppleMusic =>
        _providers.OfType<AppleMusicCatalogLyricsProvider>().FirstOrDefault();

    internal TimeSpan SearchDeadline { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Identifies what a stored search was made with. Version 4: with
    /// the track's own duration instead of often the previous track's. Version 5:
    /// word-timed lyrics before those of Apple that are only timed by line.</summary>
    public string ProviderSignature => "v5|" + string.Join('|', _providers.Select(provider =>
        provider is AppleMusicCatalogLyricsProvider appleMusic
            ? $"{provider.Name}:{(appleMusic.IsConfigured ? "configured" : "disabled")}"
            : provider.Name));

    public async Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default) =>
        (await SearchWithStatusAsync(track, cancellationToken)).Candidates;

    /// <summary>
    /// Searches every provider. Provider failures (network errors, timeouts) are
    /// reported instead of being indistinguishable from "no lyrics found".
    /// </summary>
    public async Task<LyricsSearchResult> SearchWithStatusAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default)
    {
        var tasks = _providers
            .Select(provider => SearchProviderSafelyAsync(provider, track, cancellationToken))
            .ToArray();
        // Do not let one unresponsive provider hold back every lyric. Providers
        // still running at the deadline count as failed (so the result is not
        // cached as final) but are not cancelled: one-time work such as fetching
        // Apple Music's developer token completes in the background.
        await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(SearchDeadline, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        var results = tasks
            .Select((task, index) => task.IsCompletedSuccessfully
                ? task.Result
                : new ProviderSearchResult(_providers[index].Name, [], true))
            .ToArray();
        var candidates = results
            .SelectMany(result => result.Candidates)
            .GroupBy(candidate => (candidate.Provider, candidate.ProviderId))
            .Select(group => group.First())
            .ToArray();
        var failedProviders = results
            .Where(result => result.Failed)
            .Select(result => result.Provider)
            .ToArray();
        return new LyricsSearchResult(candidates, failedProviders);
    }

    public async Task<LyricsCandidate?> GetByIdAsync(
        string providerName,
        string providerId,
        CancellationToken cancellationToken = default)
    {
        var provider = _providers.FirstOrDefault(item =>
            string.Equals(item.Name, providerName, StringComparison.OrdinalIgnoreCase));
        if (provider is null)
        {
            return null;
        }

        try
        {
            return await provider.GetByIdAsync(providerId, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<ProviderSearchResult> SearchProviderSafelyAsync(
        ILyricsProvider provider,
        TrackMetadata track,
        CancellationToken cancellationToken)
    {
        try
        {
            return new ProviderSearchResult(
                provider.Name,
                await provider.SearchAsync(track, cancellationToken),
                false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Includes HttpClient timeouts, which surface as cancellation
            // without our token being cancelled.
            PlaybackDiagnostics.Write("lyrics.provider-error", new
            {
                provider = provider.Name,
                type = exception.GetType().FullName,
                exception.Message
            });
            return new ProviderSearchResult(provider.Name, [], true);
        }
    }

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }
    }

    private sealed record ProviderSearchResult(
        string Provider,
        IReadOnlyList<LyricsCandidate> Candidates,
        bool Failed);
}

public sealed record LyricsSearchResult(
    IReadOnlyList<LyricsCandidate> Candidates,
    IReadOnlyList<string> FailedProviders)
{
    public bool IsComplete => FailedProviders.Count == 0;
}

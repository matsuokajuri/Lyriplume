using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class LyricsProviderAggregator : IDisposable
{
    private readonly IReadOnlyList<ILyricsProvider> _providers;

    public LyricsProviderAggregator(IEnumerable<ILyricsProvider>? providers = null)
    {
        _providers = providers?.ToArray()
            ?? [
                new AppleMusicCatalogLyricsProvider(),
                new LrclibLyricsProvider(),
                new QqMusicLyricsProvider(),
                new KugouLyricsProvider(),
                new NeteaseLyricsProvider(),
                new MusixmatchLyricsProvider()
            ];
    }

    public IReadOnlyList<string> ProviderNames => _providers.Select(provider => provider.Name).ToArray();

    public string ProviderSignature => "v2|" + string.Join('|', _providers.Select(provider =>
        provider is AppleMusicCatalogLyricsProvider appleMusic
            ? $"{provider.Name}:{(appleMusic.IsConfigured ? "configured" : "disabled")}"
            : provider.Name));

    public async Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default)
    {
        var tasks = _providers.Select(provider =>
            SearchProviderSafelyAsync(provider, track, cancellationToken));
        var results = await Task.WhenAll(tasks);
        return results
            .SelectMany(candidates => candidates)
            .GroupBy(candidate => (candidate.Provider, candidate.ProviderId))
            .Select(group => group.First())
            .ToArray();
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

    private static async Task<IReadOnlyList<LyricsCandidate>> SearchProviderSafelyAsync(
        ILyricsProvider provider,
        TrackMetadata track,
        CancellationToken cancellationToken)
    {
        try
        {
            return await provider.SearchAsync(track, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }
    }
}

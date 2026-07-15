using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class LrclibLyricsProvider : ILyricsProvider
{
    public const string ProviderName = "lrclib";

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public string Name => ProviderName;

    public LrclibLyricsProvider(HttpClient? httpClient = null)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            BaseAddress = new Uri("https://lrclib.net"),
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "AppleMusicDesktopLyrics/0.1 (local desktop companion)");
    }

    public async Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default)
    {
        var tasks = new[]
        {
            GetExactAsync(track, cachedOnly: true, cancellationToken),
            SearchCatalogAsync(track, cancellationToken)
        };
        var results = await Task.WhenAll(tasks);
        var candidates = results
            .SelectMany(item => item)
            .GroupBy(item => item.ProviderId)
            .Select(group => group.First())
            .ToList();

        if (candidates.Count == 0)
        {
            candidates.AddRange(await GetExactAsync(
                track,
                cachedOnly: false,
                cancellationToken));
        }

        return candidates;
    }

    public async Task<LyricsCandidate?> GetByIdAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync(
            $"/api/get/{id}",
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var dto = await response.Content.ReadFromJsonAsync<LrclibRecord>(
            JsonOptions,
            cancellationToken);
        return dto is null ? null : ToCandidate(dto);
    }

    private async Task<IReadOnlyList<LyricsCandidate>> GetExactAsync(
        TrackMetadata track,
        bool cachedOnly,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(track.Title)
            || string.IsNullOrWhiteSpace(track.Artist)
            || string.IsNullOrWhiteSpace(track.Album)
            || track.Duration <= TimeSpan.Zero)
        {
            return [];
        }

        var endpoint = cachedOnly ? "/api/get-cached" : "/api/get";
        var uri =
            $"{endpoint}?track_name={Escape(track.Title)}" +
            $"&artist_name={Escape(track.Artist)}" +
            $"&album_name={Escape(track.Album)}" +
            $"&duration={Math.Round(track.Duration.TotalSeconds)}";
        try
        {
            using var response = await _httpClient.GetAsync(uri, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return [];
            }

            response.EnsureSuccessStatusCode();
            var dto = await response.Content.ReadFromJsonAsync<LrclibRecord>(
                JsonOptions,
                cancellationToken);
            return dto is null ? [] : [ToCandidate(dto)];
        }
        catch (HttpRequestException)
        {
            return [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<LyricsCandidate>> SearchCatalogAsync(
        TrackMetadata track,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(track.Title))
        {
            return [];
        }

        var uri = $"/api/search?track_name={Escape(track.Title)}";
        if (!string.IsNullOrWhiteSpace(track.Artist))
        {
            uri += $"&artist_name={Escape(track.Artist)}";
        }

        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            uri += $"&album_name={Escape(track.Album)}";
        }

        try
        {
            var records = await _httpClient.GetFromJsonAsync<LrclibRecord[]>(
                uri,
                JsonOptions,
                cancellationToken);
            return records?.Select(ToCandidate).ToArray() ?? [];
        }
        catch (HttpRequestException)
        {
            return [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static LyricsCandidate ToCandidate(LrclibRecord record) => new(
        ProviderName,
        record.Id.ToString(),
        record.TrackName ?? string.Empty,
        record.ArtistName ?? string.Empty,
        record.AlbumName ?? string.Empty,
        record.Duration,
        record.Instrumental,
        record.PlainLyrics,
        record.SyncedLyrics);

    private static string Escape(string value) =>
        Uri.EscapeDataString(value.Trim());

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed record LrclibRecord(
        long Id,
        string? TrackName,
        string? ArtistName,
        string? AlbumName,
        double Duration,
        bool Instrumental,
        string? PlainLyrics,
        string? SyncedLyrics);
}

using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class MusixmatchLyricsProvider : ILyricsProvider
{
    public const string ProviderName = "musixmatch";

    private const string AppId = "web-desktop-app-v1.0";
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private static readonly SemaphoreSlim TokenGate = new(1, 1);
    private static string? _userToken;
    private static DateTimeOffset _tokenExpiresAt;
    private static bool _tokenCacheLoaded;

    public MusixmatchLyricsProvider(HttpClient? httpClient = null)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            BaseAddress = new Uri("https://apic-desktop.musixmatch.com/ws/1.1/"),
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
    }

    public string Name => ProviderName;

    public async Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(track.Title))
        {
            return [];
        }

        try
        {
            var token = await GetUserTokenAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(token))
            {
                return [];
            }

            var uri = BuildUri("track.search", new Dictionary<string, string>
            {
                ["q_track"] = track.Title,
                ["q_artist"] = track.Artist,
                ["page_size"] = "10",
                ["page"] = "1",
                ["s_track_rating"] = "desc",
                ["usertoken"] = token
            });
            using var document = await GetJsonAsync(uri, cancellationToken);
            if (!TryGetMessageBody(document.RootElement, out var body)
                || !body.TryGetProperty("track_list", out var trackList)
                || trackList.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var tasks = trackList.EnumerateArray()
                .Select(item => item.TryGetProperty("track", out var value)
                    ? value.Clone()
                    : default)
                .Where(item => item.ValueKind == JsonValueKind.Object
                    && GetInt64(item, "has_subtitles") == 1)
                .Take(8)
                .Select(item => CreateCandidateAsync(item, token, cancellationToken));
            return (await Task.WhenAll(tasks))
                .Where(candidate => candidate is not null)
                .Cast<LyricsCandidate>()
                .ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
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

    public async Task<LyricsCandidate?> GetByIdAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        var token = await GetUserTokenAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var lrc = await DownloadLyricsAsync(id, token, cancellationToken);
        return string.IsNullOrWhiteSpace(lrc)
            ? null
            : new LyricsCandidate(
                ProviderName,
                id,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                false,
                null,
                lrc);
    }

    private async Task<LyricsCandidate?> CreateCandidateAsync(
        JsonElement track,
        string token,
        CancellationToken cancellationToken)
    {
        var id = GetString(track, "track_id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var lrc = await DownloadLyricsAsync(id, token, cancellationToken);
        if (string.IsNullOrWhiteSpace(lrc))
        {
            return null;
        }

        return new LyricsCandidate(
            ProviderName,
            id,
            GetString(track, "track_name"),
            GetString(track, "artist_name"),
            GetString(track, "album_name"),
            GetDouble(track, "track_length"),
            GetInt64(track, "instrumental") == 1,
            null,
            lrc);
    }

    private async Task<string?> DownloadLyricsAsync(
        string trackId,
        string token,
        CancellationToken cancellationToken)
    {
        var uri = BuildUri("track.subtitle.get", new Dictionary<string, string>
        {
            ["track_id"] = trackId,
            ["subtitle_format"] = "lrc",
            ["usertoken"] = token
        });
        using var document = await GetJsonAsync(uri, cancellationToken);
        if (!TryGetMessageBody(document.RootElement, out var body)
            || !body.TryGetProperty("subtitle", out var subtitle)
            || !subtitle.TryGetProperty("subtitle_body", out var subtitleBody))
        {
            return null;
        }

        return subtitleBody.GetString();
    }

    private async Task<string?> GetUserTokenAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_userToken)
            && _tokenExpiresAt > DateTimeOffset.UtcNow)
        {
            return _userToken;
        }

        await TokenGate.WaitAsync(cancellationToken);
        try
        {
            if (!_tokenCacheLoaded)
            {
                await LoadTokenCacheAsync(cancellationToken);
                _tokenCacheLoaded = true;
            }

            if (!string.IsNullOrWhiteSpace(_userToken)
                && _tokenExpiresAt > DateTimeOffset.UtcNow)
            {
                return _userToken;
            }

            using var document = await GetJsonAsync(
                BuildUri("token.get", new Dictionary<string, string>()),
                cancellationToken);
            if (!TryGetMessageBody(document.RootElement, out var body)
                || !body.TryGetProperty("user_token", out var tokenElement))
            {
                return null;
            }

            _userToken = tokenElement.GetString();
            _tokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(9);
            await SaveTokenCacheAsync(cancellationToken);
            return _userToken;
        }
        finally
        {
            TokenGate.Release();
        }
    }

    private static async Task LoadTokenCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            var path = GetTokenCachePath();
            if (!File.Exists(path))
            {
                return;
            }

            await using var stream = File.OpenRead(path);
            var entry = await JsonSerializer.DeserializeAsync<TokenCacheEntry>(
                stream,
                cancellationToken: cancellationToken);
            if (entry is not null && entry.ExpiresAt > DateTimeOffset.UtcNow)
            {
                _userToken = entry.Token;
                _tokenExpiresAt = entry.ExpiresAt;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
        }
    }

    private static async Task SaveTokenCacheAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_userToken))
        {
            return;
        }

        try
        {
            var path = GetTokenCachePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var stream = File.Create(path);
            await JsonSerializer.SerializeAsync(
                stream,
                new TokenCacheEntry(_userToken, _tokenExpiresAt),
                cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
        }
    }

    private static string GetTokenCachePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AppleMusicDesktopLyrics",
        "musixmatch-token.json");

    private async Task<JsonDocument> GetJsonAsync(
        string uri,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
    }

    private static bool TryGetMessageBody(JsonElement root, out JsonElement body)
    {
        body = default;
        if (!root.TryGetProperty("message", out var message)
            || !message.TryGetProperty("header", out var header)
            || GetInt64(header, "status_code") != 200
            || !message.TryGetProperty("body", out body))
        {
            return false;
        }

        return true;
    }

    private static string BuildUri(
        string method,
        IReadOnlyDictionary<string, string> parameters)
    {
        var allParameters = new Dictionary<string, string>(parameters)
        {
            ["app_id"] = AppId,
            ["user_language"] = "en",
            ["t"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString()
        };
        return method + "?" + string.Join('&', allParameters.Select(item =>
            $"{Uri.EscapeDataString(item.Key)}={Uri.EscapeDataString(item.Value ?? string.Empty)}"));
    }

    private static string GetString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return string.Empty;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number => value.GetRawText(),
            _ => string.Empty
        };
    }

    private static long GetInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number)
            ? number
            : 0;

    private static double GetDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetDouble(out var number)
            ? number
            : 0;

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed record TokenCacheEntry(string Token, DateTimeOffset ExpiresAt);
}

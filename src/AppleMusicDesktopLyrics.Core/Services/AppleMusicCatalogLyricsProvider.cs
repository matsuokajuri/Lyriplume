using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AppleMusicDesktopLyrics.Core.Localization;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed partial class AppleMusicCatalogLyricsProvider : ILyricsProvider
{
    public const string ProviderName = "applemusic";

    private const string MusicOrigin = "https://music.apple.com";
    private const string ApiOrigin = "https://amp-api.music.apple.com";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private const string ValidationSongId = "1450330685";
    private readonly HttpClient _httpClient;
    // For requests with the user's token.
    private readonly HttpClient _apiClient;
    private readonly bool _ownsClient;
    private readonly AppleMusicMediaUserTokenStore _tokenStore;
    private readonly TrackMatcher _matcher;
    private readonly SemaphoreSlim _developerTokenGate = new(1, 1);
    private string? _developerToken;
    private DateTimeOffset _developerTokenExpiresAt;
    private string? _storefrontTokenFingerprint;
    private StorefrontInfo? _storefront;
    private string? _rejectedTokenFingerprint;
    private (string TokenFingerprint, AppleMusicProfile Profile)? _profile;

    public AppleMusicCatalogLyricsProvider(
        HttpClient? httpClient = null,
        AppleMusicMediaUserTokenStore? tokenStore = null,
        TrackMatcher? matcher = null)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = RequestTimeout
        };
        _apiClient = httpClient ?? CreateApiClient();
        _tokenStore = tokenStore ?? new AppleMusicMediaUserTokenStore();
        _matcher = matcher ?? new TrackMatcher();
    }

    /// <summary>
    /// A client that does not follow redirects: it would send the user's token along
    /// to wherever the answer points.
    /// </summary>
    internal static HttpClient CreateApiClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = RequestTimeout };

    public string Name => ProviderName;
    public bool IsConfigured => _tokenStore.HasToken;

    /// <summary>Raised once per stored sign-in, when Apple Music no longer
    /// accepts it. Raised on any thread.</summary>
    public event EventHandler? AuthorizationRejected;

    /// <summary>True while the stored sign-in is known not to be accepted.</summary>
    public bool IsAuthorizationRejected =>
        _rejectedTokenFingerprint is { } rejected
        && _tokenStore.Load() is { Length: > 0 } token
        && string.Equals(rejected, CreateFingerprint(token), StringComparison.Ordinal);

    public async Task<bool> ValidateAuthorizationAsync(
        string mediaUserToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaUserToken);
        try
        {
            var developerToken = await GetDeveloperTokenAsync(cancellationToken);
            _ = await GetStorefrontAsync(
                developerToken,
                mediaUserToken.Trim(),
                cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or JsonException
            or FormatException
            or CryptographicException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await SearchCoreAsync(track, cancellationToken);
        }
        catch (HttpRequestException exception) when (IsAuthorizationFailure(exception))
        {
            await CheckAuthorizationAsync(cancellationToken);
            throw;
        }
    }

    private static bool IsAuthorizationFailure(HttpRequestException exception) =>
        exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    /// <summary>
    /// After a refused request: finds out whether the user's sign-in is to blame,
    /// by asking for the account's storefront with a fresh developer token.
    /// </summary>
    private async Task CheckAuthorizationAsync(CancellationToken cancellationToken)
    {
        if (_tokenStore.Load() is not { Length: > 0 } token || IsAuthorizationRejected)
        {
            return;
        }

        _developerToken = null;
        _storefront = null;
        try
        {
            var developerToken = await GetDeveloperTokenAsync(cancellationToken);
            await GetStorefrontAsync(developerToken, token, cancellationToken);
        }
        catch (HttpRequestException exception) when (IsAuthorizationFailure(exception))
        {
            _rejectedTokenFingerprint = CreateFingerprint(token);
            AuthorizationRejected?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or JsonException
            or FormatException)
        {
            // Not reachable: says nothing about the sign-in.
        }
    }

    private async Task<IReadOnlyList<LyricsCandidate>> SearchCoreAsync(
        TrackMetadata track,
        CancellationToken cancellationToken)
    {
        if (LyricsKeywords.For(track) is not { } query)
        {
            return [];
        }

        var mediaUserToken = _tokenStore.Load();
        if (string.IsNullOrWhiteSpace(mediaUserToken))
        {
            return [];
        }

        var developerToken = await GetDeveloperTokenAsync(cancellationToken);
        var storefront = await GetStorefrontAsync(
            developerToken,
            mediaUserToken,
            cancellationToken);
        var hits = await SearchCatalogAsync(
            query,
            storefront,
            developerToken,
            mediaUserToken,
            cancellationToken);
        var likelyHits = hits
            .Select(hit => new
            {
                Hit = hit,
                Candidate = _matcher.Score(track, hit.ToCandidate(null))
            })
            // The user picks from a custom search, which can name the song in
            // another language or script; leave judging those to the catalog.
            .Where(item => track.IsCustomQuery || item.Candidate.Score >= 55)
            .OrderByDescending(item => item.Candidate.Score)
            .ThenBy(item => Math.Abs(
                item.Hit.DurationSeconds - track.Duration.TotalSeconds))
            .Take(track.IsCustomQuery ? 8 : 4)
            .Select(item => item.Hit)
            .ToArray();

        var tasks = likelyHits.Select(hit => FetchLyricsAsync(
            hit,
            storefront,
            developerToken,
            mediaUserToken,
            cancellationToken));
        return await LyricsDownloads.CollectCandidatesAsync(tasks, cancellationToken);
    }

    /// <summary>
    /// The name and picture of the signed-in user, or null when they cannot be had.
    /// Asked for once per sign-in, and not written anywhere.
    /// </summary>
    public async Task<AppleMusicProfile?> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        if (_tokenStore.Load() is not { Length: > 0 } mediaUserToken)
        {
            return null;
        }

        var fingerprint = CreateFingerprint(mediaUserToken);
        if (_profile is { } known && known.TokenFingerprint == fingerprint)
        {
            return known.Profile;
        }

        try
        {
            using var document = await SendJsonAsync(
                ApiOrigin + "/v1/me/social/profile",
                await GetDeveloperTokenAsync(cancellationToken),
                mediaUserToken,
                cancellationToken);
            var attributes = document.RootElement.GetProperty("data")[0].GetProperty("attributes");
            var picture = attributes.TryGetProperty("artwork", out var artwork)
                && artwork.TryGetProperty("url", out var url)
                    ? await DownloadPictureAsync(url.GetString(), cancellationToken)
                    : null;
            var profile = new AppleMusicProfile(
                attributes.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty,
                picture);
            _profile = (fingerprint, profile);
            return profile;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Only decoration: the lyrics find out on their own when the sign-in has
            // expired.
            PlaybackDiagnostics.Write("apple.profile-error", new { type = exception.GetType().FullName });
            return null;
        }
    }

    // From Apple's server for pictures, without the user's token.
    private async Task<byte[]?> DownloadPictureAsync(string? template, CancellationToken cancellationToken)
    {
        const int size = 216;
        if (!Uri.TryCreate(
                template?.Replace("{w}", $"{size}").Replace("{h}", $"{size}").Replace("{c}", "bb"),
                UriKind.Absolute, out var address)
            || address.Scheme != Uri.UriSchemeHttps
            || !address.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        using var response = await _httpClient.GetAsync(address, cancellationToken);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadAsByteArrayAsync(cancellationToken)
            : null;
    }

    public async Task<LyricsCandidate?> GetByIdAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var mediaUserToken = _tokenStore.Load();
        if (string.IsNullOrWhiteSpace(mediaUserToken))
        {
            return null;
        }

        try
        {
            var developerToken = await GetDeveloperTokenAsync(cancellationToken);
            var storefront = await GetStorefrontAsync(
                developerToken,
                mediaUserToken,
                cancellationToken);
            return await FetchLyricsByIdAsync(
                id,
                storefront,
                developerToken,
                mediaUserToken,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or JsonException
            or FormatException
            or System.Xml.XmlException
            or CryptographicException)
        {
            if (exception is HttpRequestException refused && IsAuthorizationFailure(refused))
            {
                await CheckAuthorizationAsync(cancellationToken);
            }

            return null;
        }
    }

    private async Task<IReadOnlyList<SongHit>> SearchCatalogAsync(
        string query,
        StorefrontInfo storefront,
        string developerToken,
        string mediaUserToken,
        CancellationToken cancellationToken)
    {
        var url = ApiOrigin + "/v1/catalog/" + Uri.EscapeDataString(storefront.Id)
            + "/search?types=songs&limit=10&term=" + Uri.EscapeDataString(query)
            + "&l=" + Uri.EscapeDataString(storefront.Language);
        using var document = await SendJsonAsync(
            url,
            developerToken,
            mediaUserToken,
            cancellationToken);
        if (!document.RootElement.TryGetProperty("results", out var results)
            || !results.TryGetProperty("songs", out var songs)
            || !songs.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return data.EnumerateArray()
            .Select(TryCreateSongHit)
            .Where(hit => hit is not null)
            .Cast<SongHit>()
            .ToArray();
    }

    private async Task<LyricsCandidate?> FetchLyricsAsync(
        SongHit hit,
        StorefrontInfo storefront,
        string developerToken,
        string mediaUserToken,
        CancellationToken cancellationToken)
    {
        var fetched = await FetchSongAsync(
            hit.Id,
            storefront,
            developerToken,
            mediaUserToken,
            cancellationToken);
        if (fetched is null || string.IsNullOrWhiteSpace(fetched.Value.Ttml))
        {
            return null;
        }

        var metadata = fetched.Value.Hit ?? hit;
        return metadata.ToCandidate(fetched.Value.Ttml);
    }

    private async Task<LyricsCandidate?> FetchLyricsByIdAsync(
        string id,
        StorefrontInfo storefront,
        string developerToken,
        string mediaUserToken,
        CancellationToken cancellationToken)
    {
        var fetched = await FetchSongAsync(
            id,
            storefront,
            developerToken,
            mediaUserToken,
            cancellationToken);
        return fetched is { Hit: not null, Ttml: not null }
            ? fetched.Value.Hit.ToCandidate(fetched.Value.Ttml)
            : null;
    }

    private async Task<FetchedSong?> FetchSongAsync(
        string id,
        StorefrontInfo storefront,
        string developerToken,
        string mediaUserToken,
        CancellationToken cancellationToken)
    {
        var include = Uri.EscapeDataString("include[songs]");
        var url = ApiOrigin + "/v1/catalog/" + Uri.EscapeDataString(storefront.Id)
            + "/songs/" + Uri.EscapeDataString(id)
            + "?" + include + "=" + Uri.EscapeDataString("albums,lyrics,syllable-lyrics")
            + "&l=" + Uri.EscapeDataString(storefront.Language)
            // Adds how Japanese lyrics are sung, for furigana.
            + "&" + Uri.EscapeDataString("l[script]") + "=ja-Latn&extend=ttmlLocalizations";
        using var document = await SendJsonAsync(
            url,
            developerToken,
            mediaUserToken,
            cancellationToken);
        if (!document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array
            || data.GetArrayLength() == 0)
        {
            return null;
        }

        var song = data[0];
        var hit = TryCreateSongHit(song);
        if (!song.TryGetProperty("relationships", out var relationships))
        {
            return null;
        }

        var ttml = ChooseTtml(
            GetTtml(relationships, "lyrics"),
            GetTtml(relationships, "syllable-lyrics"));
        return ttml is null ? null : new FetchedSong(hit, ttml);
    }

    /// <summary>
    /// Prefers the word-timed variant when Apple has one. Its line timing matches
    /// the line-timed variant (checked on 22 songs: identical or within 20 ms),
    /// so word-by-word display does not change line synchronisation. Without word
    /// timing, a variant that says how the lyrics are sung is preferred.
    /// </summary>
    internal static string? ChooseTtml(string? lineTtml, string? syllableTtml)
    {
        if ((HasWordTiming(syllableTtml) || HasPronunciation(syllableTtml))
            && HasTimedLines(syllableTtml))
        {
            return syllableTtml;
        }

        if (HasTimedLines(lineTtml))
        {
            return lineTtml;
        }

        return HasTimedLines(syllableTtml) ? syllableTtml : null;
    }

    public static bool HasWordTiming(string? ttml) =>
        ttml is not null && ttml.Contains("itunes:timing=\"Word\"", StringComparison.Ordinal);

    /// <summary>Whether the lyrics include how their Japanese text is sung.</summary>
    public static bool HasPronunciation(string? ttml) =>
        ttml is not null && ttml.Contains("<transliteration xml:lang=\"ja-Latn\"", StringComparison.Ordinal);

    private static string CreateFingerprint(string mediaUserToken)
    {
        var tokenBytes = System.Text.Encoding.UTF8.GetBytes(mediaUserToken);
        try
        {
            return Convert.ToHexString(SHA256.HashData(tokenBytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tokenBytes);
        }
    }

    private async Task<StorefrontInfo> GetStorefrontAsync(
        string developerToken,
        string mediaUserToken,
        CancellationToken cancellationToken)
    {
        var tokenFingerprint = CreateFingerprint(mediaUserToken);
        if (_storefront is not null
            && string.Equals(
                _storefrontTokenFingerprint,
                tokenFingerprint,
                StringComparison.Ordinal))
        {
            return _storefront;
        }

        using var document = await SendJsonAsync(
            ApiOrigin + "/v1/me/storefront",
            developerToken,
            mediaUserToken,
            cancellationToken);
        var item = document.RootElement.GetProperty("data")[0];
        var id = item.GetProperty("id").GetString();
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new JsonException(UiText.Get("error.storefront"));
        }

        var language = "en-US";
        if (item.TryGetProperty("attributes", out var attributes)
            && attributes.TryGetProperty("defaultLanguageTag", out var languageElement)
            && !string.IsNullOrWhiteSpace(languageElement.GetString()))
        {
            language = languageElement.GetString()!;
        }

        _storefrontTokenFingerprint = tokenFingerprint;
        _storefront = new StorefrontInfo(id, language);
        return _storefront;
    }

    private async Task<string> GetDeveloperTokenAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_developerToken)
            && _developerTokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5))
        {
            return _developerToken;
        }

        await _developerTokenGate.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrWhiteSpace(_developerToken)
                && _developerTokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5))
            {
                return _developerToken;
            }

            var browseHtml = await GetStringAsync(MusicOrigin + "/us/browse", cancellationToken);
            var assetPaths = IndexAssetRegex().Matches(browseHtml)
                .Select(match => match.Groups["path"].Value)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            foreach (var assetPath in assetPaths)
            {
                var script = await GetStringAsync(
                    new Uri(new Uri(MusicOrigin), assetPath).ToString(),
                    cancellationToken);
                var candidates = JwtRegex().Matches(script)
                    .Select(match => match.Value)
                    .Distinct(StringComparer.Ordinal)
                    .Select(token => new
                    {
                        Token = token,
                        ExpiresAt = TryReadExpiration(token)
                    })
                    .Where(candidate => candidate.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5))
                    .OrderByDescending(candidate => candidate.ExpiresAt)
                    .ToArray();
                foreach (var candidate in candidates)
                {
                    if (!await IsDeveloperTokenAcceptedAsync(candidate.Token, cancellationToken))
                    {
                        continue;
                    }

                    _developerToken = candidate.Token;
                    _developerTokenExpiresAt = candidate.ExpiresAt;
                    return candidate.Token;
                }
            }

            throw new HttpRequestException(UiText.Get("error.webToken"));
        }
        finally
        {
            _developerTokenGate.Release();
        }
    }

    private async Task<bool> IsDeveloperTokenAcceptedAsync(
        string token,
        CancellationToken cancellationToken)
    {
        using var request = CreateApiRequest(
            ApiOrigin + "/v1/catalog/us/songs/" + ValidationSongId,
            token,
            null);
        using var response = await _apiClient.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    private async Task<JsonDocument> SendJsonAsync(
        string url,
        string developerToken,
        string? mediaUserToken,
        CancellationToken cancellationToken)
    {
        using var request = CreateApiRequest(url, developerToken, mediaUserToken);
        using var response = await _apiClient.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new HttpRequestException(
                UiText.Get("error.tokenInvalid"),
                null,
                response.StatusCode);
        }

        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
    }

    private HttpRequestMessage CreateApiRequest(
        string url,
        string developerToken,
        string? mediaUserToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", developerToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Referrer = new Uri(MusicOrigin + "/");
        request.Headers.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
            + "(KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("Origin", MusicOrigin);
        if (!string.IsNullOrWhiteSpace(mediaUserToken))
        {
            request.Headers.TryAddWithoutValidation("media-user-token", mediaUserToken);
        }

        return request;
    }

    private async Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
            + "(KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static SongHit? TryCreateSongHit(JsonElement song)
    {
        var id = GetString(song, "id");
        if (string.IsNullOrWhiteSpace(id)
            || !song.TryGetProperty("attributes", out var attributes))
        {
            return null;
        }

        return new SongHit(
            id,
            GetString(attributes, "name"),
            GetString(attributes, "artistName"),
            GetString(attributes, "albumName"),
            GetDouble(attributes, "durationInMillis") / 1000d);
    }

    private static string? GetTtml(JsonElement relationships, string relationshipName)
    {
        if (!relationships.TryGetProperty(relationshipName, out var relationship)
            || !relationship.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array
            || data.GetArrayLength() == 0
            || !data[0].TryGetProperty("attributes", out var attributes))
        {
            return null;
        }

        return GetString(attributes, "ttmlLocalizations") is { Length: > 0 } localized
            ? localized
            : attributes.TryGetProperty("ttml", out var ttml) ? ttml.GetString() : null;
    }

    private static bool HasTimedLines(string? ttml)
    {
        if (string.IsNullOrWhiteSpace(ttml))
        {
            return false;
        }

        var document = XDocument.Parse(ttml);
        return document.Descendants()
            .Where(element => element.Name.LocalName == "p")
            .Any(element => element.Attributes()
                .Any(attribute => attribute.Name.LocalName == "begin"
                    && !string.IsNullOrWhiteSpace(attribute.Value)));
    }

    private static DateTimeOffset TryReadExpiration(string token)
    {
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 3)
            {
                return DateTimeOffset.MinValue;
            }

            var payload = parts[1]
                .Replace('-', '+')
                .Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
            return document.RootElement.TryGetProperty("exp", out var expiration)
                && expiration.TryGetInt64(out var unixSeconds)
                    ? DateTimeOffset.FromUnixTimeSeconds(unixSeconds)
                    : DateTimeOffset.MinValue;
        }
        catch (Exception exception) when (exception is FormatException
            or JsonException
            or ArgumentOutOfRangeException)
        {
            return DateTimeOffset.MinValue;
        }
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

    private static double GetDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetDouble(out var number)
            ? number
            : 0;

    public void Dispose()
    {
        _developerTokenGate.Dispose();
        if (_ownsClient)
        {
            _httpClient.Dispose();
            _apiClient.Dispose();
        }
    }

    private sealed record StorefrontInfo(string Id, string Language);

    private sealed record SongHit(
        string Id,
        string TrackName,
        string ArtistName,
        string AlbumName,
        double DurationSeconds)
    {
        public LyricsCandidate ToCandidate(string? ttml) => new(
            ProviderName,
            Id,
            TrackName,
            ArtistName,
            AlbumName,
            DurationSeconds,
            false,
            null,
            ttml);
    }

    private readonly record struct FetchedSong(SongHit? Hit, string? Ttml);

    [GeneratedRegex("(?<path>/assets/index[^\\\"']+\\.js)", RegexOptions.IgnoreCase)]
    private static partial Regex IndexAssetRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+")]
    private static partial Regex JwtRegex();
}

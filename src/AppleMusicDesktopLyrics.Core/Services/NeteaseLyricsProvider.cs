using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class NeteaseLyricsProvider : ILyricsProvider
{
    public const string ProviderName = "netease";

    private const string EapiKey = "e82ckenh8dichen8";
    private const string AppVersion = "3.1.17";
    private const string VersionCode = "204416";
    private const string OsVersion = "Microsoft-Windows-10-Professional-build-19045-64bit";
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly string _deviceId = RandomNumberGenerator.GetHexString(52);

    public NeteaseLyricsProvider(HttpClient? httpClient = null)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36 Edg/124.0.0.0");
        _httpClient.DefaultRequestHeaders.Referrer = new Uri("https://music.163.com/");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("os", "pc");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("appver", AppVersion);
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
            var query = string.Join(' ', new[] { track.Title, track.Artist }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            using var document = await PostEapiAsync(
                "/api/cloudsearch/pc",
                new Dictionary<string, object?>
                {
                    ["s"] = query,
                    ["type"] = "1",
                    ["limit"] = 10,
                    ["offset"] = 0,
                    ["total"] = true
                },
                cancellationToken);
            if (!document.RootElement.TryGetProperty("result", out var result)
                || !result.TryGetProperty("songs", out var songs)
                || songs.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var tasks = songs.EnumerateArray()
                .Take(8)
                .Select(song => CreateCandidateAsync(song.Clone(), cancellationToken));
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
        catch (CryptographicException)
        {
            return [];
        }
    }

    public async Task<LyricsCandidate?> GetByIdAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        var lrc = await DownloadLyricsAsync(id, cancellationToken);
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
        JsonElement song,
        CancellationToken cancellationToken)
    {
        var id = GetString(song, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var lrc = await DownloadLyricsAsync(id, cancellationToken);
        if (string.IsNullOrWhiteSpace(lrc))
        {
            return null;
        }

        var artists = song.TryGetProperty("ar", out var artistList)
            && artistList.ValueKind == JsonValueKind.Array
                ? string.Join(" / ", artistList.EnumerateArray()
                    .Select(artist => GetString(artist, "name"))
                    .Where(name => !string.IsNullOrWhiteSpace(name)))
                : string.Empty;
        var album = song.TryGetProperty("al", out var albumElement)
            ? GetString(albumElement, "name")
            : string.Empty;
        return new LyricsCandidate(
            ProviderName,
            id,
            GetString(song, "name"),
            artists,
            album,
            GetDouble(song, "dt") / 1000,
            false,
            null,
            lrc);
    }

    private async Task<string?> DownloadLyricsAsync(
        string songId,
        CancellationToken cancellationToken)
    {
        using var document = await PostEapiAsync(
            "/api/song/lyric",
            new Dictionary<string, object?>
            {
                ["id"] = songId,
                ["lv"] = -1,
                ["tv"] = -1,
                ["rv"] = -1,
                ["kv"] = -1,
                ["_nmclfl"] = 1
            },
            cancellationToken);
        if (!document.RootElement.TryGetProperty("lrc", out var lrc)
            || !lrc.TryGetProperty("lyric", out var lyric))
        {
            return null;
        }

        return lyric.GetString();
    }

    private async Task<JsonDocument> PostEapiAsync(
        string apiPath,
        IReadOnlyDictionary<string, object?> data,
        CancellationToken cancellationToken)
    {
        var header = CreateEapiHeader();
        var payload = new Dictionary<string, object?>(data)
        {
            ["header"] = header
        };
        var json = JsonSerializer.Serialize(payload);
        var message = $"nobody{apiPath}use{json}md5forencrypt";
        var digest = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(message)));
        var encryptedPayload = $"{apiPath}-36cd479b6b5-{json}-36cd479b6b5-{digest}";
        var encrypted = EncryptEapi(encryptedPayload);

        var targetPath = apiPath.Replace("/api/", "/eapi/", StringComparison.Ordinal);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "https://interface.music.163.com" + targetPath)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["params"] = encrypted
            })
        };
        request.Headers.TryAddWithoutValidation(
            "Cookie",
            string.Join("; ", header.Select(item =>
                $"{Uri.EscapeDataString(item.Key)}={Uri.EscapeDataString(item.Value)}")));
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
    }

    private Dictionary<string, string> CreateEapiHeader() => new()
    {
        ["osver"] = OsVersion,
        ["deviceId"] = _deviceId,
        ["appver"] = AppVersion,
        ["versioncode"] = VersionCode,
        ["mobilename"] = string.Empty,
        ["buildver"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
        ["resolution"] = "1920x1080",
        ["__csrf"] = string.Empty,
        ["os"] = "pc",
        ["channel"] = "netease",
        ["requestId"] = $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{Random.Shared.Next(1000):0000}"
    };

    private static string EncryptEapi(string value)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.ASCII.GetBytes(EapiKey);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        return Convert.ToHexString(aes.EncryptEcb(
            Encoding.UTF8.GetBytes(value),
            PaddingMode.PKCS7));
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
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }
}

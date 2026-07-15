using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed partial class QqMusicLyricsProvider : ILyricsProvider
{
    public const string ProviderName = "qqmusic";

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly Dictionary<string, object?> _comm = new()
    {
        ["ct"] = 11,
        ["cv"] = "1003006",
        ["v"] = "1003006",
        ["os_ver"] = "15",
        ["phonetype"] = "24122RKC7C",
        ["rom"] = "Redmi/miro/miro:15/release:user/release-keys",
        ["tmeAppID"] = "qqmusiclight",
        ["nettype"] = "NETWORK_WIFI",
        ["udid"] = "0"
    };
    private bool _sessionReady;

    public QqMusicLyricsProvider(HttpClient? httpClient = null)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("okhttp/3.14.9");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", "tmeLoginType=-1;");
        _httpClient.DefaultRequestHeaders.Referrer = new Uri("https://y.qq.com/");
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
            await EnsureSessionAsync(cancellationToken);
            var query = string.Join(' ', new[] { track.Title, track.Artist }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            var data = await PostApiAsync(
                "DoSearchForQQMusicLite",
                "music.search.SearchCgiService",
                new
                {
                    search_id = $"{Random.Shared.NextInt64(18014398509481984, 90071992547409919)}",
                    remoteplace = "search.android.keyboard",
                    query,
                    search_type = 0,
                    num_per_page = 10,
                    page_num = 1,
                    highlight = 0,
                    nqc_flag = 0,
                    page_id = 1,
                    grp = 1
                },
                cancellationToken);

            if (!data.TryGetProperty("body", out var body)
                || !body.TryGetProperty("item_song", out var songs)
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
                ExtractTag(lrc, "ti"),
                ExtractTag(lrc, "ar"),
                ExtractTag(lrc, "al"),
                0,
                false,
                null,
                lrc);
    }

    private async Task<LyricsCandidate?> CreateCandidateAsync(
        JsonElement song,
        CancellationToken cancellationToken)
    {
        var mid = GetString(song, "mid");
        if (string.IsNullOrWhiteSpace(mid))
        {
            return null;
        }

        var lrc = await DownloadLyricsAsync(mid, cancellationToken);
        if (string.IsNullOrWhiteSpace(lrc))
        {
            return null;
        }

        var artists = song.TryGetProperty("singer", out var singers)
            && singers.ValueKind == JsonValueKind.Array
                ? string.Join(" / ", singers.EnumerateArray()
                    .Select(item => GetString(item, "name"))
                    .Where(name => !string.IsNullOrWhiteSpace(name)))
                : string.Empty;
        var album = song.TryGetProperty("album", out var albumElement)
            ? GetString(albumElement, "name")
            : string.Empty;
        return new LyricsCandidate(
            ProviderName,
            mid,
            GetString(song, "title") is { Length: > 0 } title
                ? title
                : GetString(song, "name"),
            artists,
            album,
            GetDouble(song, "interval"),
            false,
            null,
            lrc);
    }

    private async Task<string?> DownloadLyricsAsync(
        string songMid,
        CancellationToken cancellationToken)
    {
        var uri = "https://i.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg" +
            $"?songmid={Uri.EscapeDataString(songMid)}&g_tk=5381&format=json" +
            "&inCharset=utf8&outCharset=utf-8&nobase64=1";
        using var response = await _httpClient.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStreamAsync(cancellationToken));
        if (!document.RootElement.TryGetProperty("lyric", out var lyricElement))
        {
            return null;
        }

        var lyric = lyricElement.GetString();
        return string.IsNullOrWhiteSpace(lyric)
            ? null
            : WebUtility.HtmlDecode(lyric);
    }

    private async Task EnsureSessionAsync(CancellationToken cancellationToken)
    {
        if (_sessionReady)
        {
            return;
        }

        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            if (_sessionReady)
            {
                return;
            }

            var data = await PostApiCoreAsync(
                "GetSession",
                "music.getSession.session",
                new { caller = 0, uid = "0", vkey = 0 },
                cancellationToken);
            var session = data.GetProperty("session");
            _comm["uid"] = GetString(session, "uid");
            _comm["sid"] = GetString(session, "sid");
            _comm["userip"] = GetString(session, "userip");
            _sessionReady = true;
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task<JsonElement> PostApiAsync(
        string method,
        string module,
        object parameters,
        CancellationToken cancellationToken)
    {
        await EnsureSessionAsync(cancellationToken);
        return await PostApiCoreAsync(method, module, parameters, cancellationToken);
    }

    private async Task<JsonElement> PostApiCoreAsync(
        string method,
        string module,
        object parameters,
        CancellationToken cancellationToken)
    {
        var payload = new
        {
            comm = _comm,
            request = new { method, module, param = parameters }
        };
        using var response = await _httpClient.PostAsJsonAsync(
            "https://u.y.qq.com/cgi-bin/musicu.fcg",
            payload,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStreamAsync(cancellationToken));
        var root = document.RootElement;
        if (GetDouble(root, "code") != 0
            || !root.TryGetProperty("request", out var request)
            || GetDouble(request, "code") != 0
            || !request.TryGetProperty("data", out var data))
        {
            throw new HttpRequestException("QQ 音乐接口返回错误。");
        }

        return data.Clone();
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
        element.TryGetProperty(name, out var value)
        && value.TryGetDouble(out var number)
            ? number
            : 0;

    private static string ExtractTag(string lrc, string tag)
    {
        var match = Regex.Match(
            lrc,
            $@"(?im)^\[{Regex.Escape(tag)}:(?<value>.*?)\]\s*$",
            RegexOptions.CultureInvariant);
        return match.Success ? match.Groups["value"].Value.Trim() : string.Empty;
    }

    public void Dispose()
    {
        _sessionGate.Dispose();
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }
}

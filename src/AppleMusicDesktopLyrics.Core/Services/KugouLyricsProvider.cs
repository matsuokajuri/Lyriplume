using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class KugouLyricsProvider : ILyricsProvider
{
    public const string ProviderName = "kugou";

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public KugouLyricsProvider(HttpClient? httpClient = null)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "AppleMusicDesktopLyrics/0.2 (Windows; local desktop companion)");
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
            var keyword = string.Join(" - ", new[] { track.Artist, track.Title }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            var uri = "https://lyrics.kugou.com/search?ver=1&man=yes&client=pc" +
                $"&keyword={Uri.EscapeDataString(keyword)}" +
                $"&duration={Math.Max(0, (long)Math.Round(track.Duration.TotalMilliseconds))}&hash=";
            using var response = await _httpClient.GetAsync(uri, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStreamAsync(cancellationToken));
            if (!document.RootElement.TryGetProperty("candidates", out var candidates)
                || candidates.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var tasks = candidates.EnumerateArray()
                .Take(8)
                .Select(candidate => CreateCandidateAsync(candidate.Clone(), cancellationToken));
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
        var parts = id.Split(':', 2);
        if (parts.Length != 2)
        {
            return null;
        }

        var lrc = await DownloadLyricsAsync(parts[0], parts[1], cancellationToken);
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
        JsonElement source,
        CancellationToken cancellationToken)
    {
        var id = GetString(source, "id");
        var accessKey = GetString(source, "accesskey");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(accessKey))
        {
            return null;
        }

        var lrc = await DownloadLyricsAsync(id, accessKey, cancellationToken);
        if (string.IsNullOrWhiteSpace(lrc))
        {
            return null;
        }

        var title = GetString(source, "song");
        var artist = GetString(source, "singer");
        return new LyricsCandidate(
            ProviderName,
            $"{id}:{accessKey}",
            string.IsNullOrWhiteSpace(title) ? ExtractTag(lrc, "ti") : title,
            string.IsNullOrWhiteSpace(artist) ? ExtractTag(lrc, "ar") : artist,
            ExtractTag(lrc, "al"),
            GetDouble(source, "duration") / 1000d,
            false,
            null,
            lrc);
    }

    private async Task<string?> DownloadLyricsAsync(
        string id,
        string accessKey,
        CancellationToken cancellationToken)
    {
        var uri = "https://lyrics.kugou.com/download?ver=1&client=pc" +
            $"&id={Uri.EscapeDataString(id)}" +
            $"&accesskey={Uri.EscapeDataString(accessKey)}&fmt=lrc&charset=utf8";
        using var response = await _httpClient.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStreamAsync(cancellationToken));
        if (!document.RootElement.TryGetProperty("content", out var contentElement))
        {
            return null;
        }

        var content = contentElement.GetString();
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        try
        {
            return WebUtility.HtmlDecode(
                Encoding.UTF8.GetString(Convert.FromBase64String(content)));
        }
        catch (FormatException)
        {
            return null;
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
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }
}

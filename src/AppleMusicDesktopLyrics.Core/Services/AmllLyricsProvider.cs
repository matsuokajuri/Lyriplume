using System.Net;
using System.Xml;
using System.Xml.Linq;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// The AMLL TTML DB (https://github.com/amll-dev/amll-ttml-db): lyrics timed word by
/// word by volunteers. Songs are looked up in a copy of its list on this computer;
/// only the lyrics of a song that is there are downloaded.
/// </summary>
public sealed class AmllLyricsProvider : ILyricsProvider
{
    public const string ProviderName = "amll";

    private const int MaximumDownloads = 3;
    private const int MaximumCustomDownloads = 8;

    // The last line may fade out with the song, or be given a little too long.
    private static readonly TimeSpan EndTolerance = TimeSpan.FromSeconds(3);
    private static readonly Uri Repository =
        new("https://raw.githubusercontent.com/amll-dev/amll-ttml-db/main/");
    private static readonly XNamespace AppleLyrics = "http://music.apple.com/lyric-ttml-internal";

    private readonly LrcParser _parser = new();
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly AmllSongIndex _index;

    public AmllLyricsProvider()
        : this(null, null, null)
    {
    }

    /// <param name="indexPath">Where the list of songs is kept.</param>
    internal AmllLyricsProvider(HttpClient? httpClient, string? indexPath, TimeProvider? clock)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "AppleMusicDesktopLyrics/2.3 (Windows; local desktop companion)");
        _index = new AmllSongIndex(
            _httpClient,
            new Uri(Repository, "metadata/raw-lyrics-index.jsonl"),
            indexPath ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AppleMusicDesktopLyrics",
                "amll-songs.jsonl"),
            clock ?? TimeProvider.System);
    }

    public string Name => ProviderName;

    public Task<IReadOnlyList<LyricsCandidate>> SearchAsync(
        TrackMetadata track,
        CancellationToken cancellationToken = default) =>
        LyricsKeywords.For(track) is null
            ? Task.FromResult<IReadOnlyList<LyricsCandidate>>([])
            // Going through thousands of songs is nothing for the interface's thread.
            : Task.Run(() => SearchIndexAsync(track, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<LyricsCandidate>> SearchIndexAsync(
        TrackMetadata track,
        CancellationToken cancellationToken)
    {
        var query = new AmllQuery(track);
        var downloads = (await _index.GetAsync(cancellationToken))
            .Where(song => song.IsFor(query))
            .OrderByDescending(song => song.IsOnAlbum(track.Album))
            // The latest of several corrections.
            .ThenByDescending(song => song.File, StringComparer.Ordinal)
            .DistinctBy(song => song.Identity)
            .Take(track.IsCustomQuery ? MaximumCustomDownloads : MaximumDownloads)
            .Select(song => DownloadAsync(song.File, track, cancellationToken));
        return await LyricsDownloads.CollectCandidatesAsync(downloads, cancellationToken);
    }

    public Task<LyricsCandidate?> GetByIdAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        AmllSongIndex.IsFileName(id)
            ? DownloadAsync(id, null, cancellationToken)
            : Task.FromResult<LyricsCandidate?>(null);

    private async Task<LyricsCandidate?> DownloadAsync(
        string file,
        TrackMetadata? track,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(
            new Uri(Repository, $"raw-lyrics/{file}"),
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null; // Replaced by a correction since the list was downloaded.
        }

        response.EnsureSuccessStatusCode();
        return CreateCandidate(
            file, await response.Content.ReadAsStringAsync(cancellationToken), track);
    }

    private LyricsCandidate? CreateCandidate(string file, string ttml, TrackMetadata? track)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(ttml, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }

        var lines = _parser.ParseTtml(ttml);
        if (document.Root is not { } root || lines.Count == 0
            || (track is { IsCustomQuery: false } && track.Duration > TimeSpan.Zero
                && lines.Max(line => line.End ?? line.Start) > track.Duration + EndTolerance))
        {
            return null; // Longer than the song: for another version of it.
        }

        // Some files come with a romanisation in Apple's form that is not as reliable:
        // the dictionary is better, and Apple's own is added where there is one.
        document.Descendants().Where(element => element.Name.LocalName == "transliteration").Remove();

        // Says what Apple's lyrics say; most files leave it out.
        if (lines.Any(line => line.Words is { Count: > 1 }))
        {
            root.SetAttributeValue(XNamespace.Xmlns + "itunes", AppleLyrics.NamespaceName);
            root.SetAttributeValue(AppleLyrics + "timing", "Word");
        }

        var names = document.Descendants()
            .Where(element => element.Name.LocalName == "meta")
            .ToLookup(
                element => element.Attribute("key")?.Value,
                element => element.Attribute("value")?.Value ?? string.Empty);
        var albums = names["album"].ToArray();
        return new LyricsCandidate(
            ProviderName,
            file,
            // Songs have names in several languages there.
            names["musicName"].FirstOrDefault(title => SongNames.IsSameTitle(title, track?.Title))
                ?? names["musicName"].FirstOrDefault(string.Empty),
            string.Join(", ", names["artists"]),
            albums.FirstOrDefault(album => SongNames.IsSameTitle(album, track?.Album))
                ?? albums.FirstOrDefault(string.Empty),
            // Not stated.
            0,
            false,
            null,
            document.ToString(SaveOptions.DisableFormatting));
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }
}

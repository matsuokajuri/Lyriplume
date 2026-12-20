using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>A song in the AMLL TTML DB, under every name it has there.</summary>
internal sealed class AmllSong(
    string file,
    IReadOnlyList<string> titles,
    IReadOnlyList<string> artists,
    IReadOnlyList<string> albums)
{
    private readonly SongNames.Title[] _titles = titles.Select(SongNames.ParseTitle).ToArray();
    private readonly IReadOnlySet<string> _artists = SongNames.ParseArtists(artists);
    private readonly string[] _albums = albums.Select(album => SongNames.ParseTitle(album).Name).ToArray();

    /// <summary>Begins with the time it was submitted.</summary>
    public string File { get; } = file;

    /// <summary>The same for corrections of the same lyrics.</summary>
    public string Identity { get; } = string.Join('\n', [
        .. titles.Order(StringComparer.Ordinal), string.Empty,
        .. artists.Order(StringComparer.Ordinal), string.Empty,
        .. albums.Order(StringComparer.Ordinal)]);

    public bool IsOnAlbum(string album) =>
        SongNames.ParseTitle(album).Name is { Length: > 0 } name && _albums.Contains(name, StringComparer.Ordinal);

    public bool IsFor(AmllQuery query)
    {
        if (!query.IsCustom)
        {
            return query.Title.Name.Length > 0
                && _titles.Contains(query.Title)
                && SongNames.ShareArtist(_artists, query.Artists);
        }

        // Typed by the user, who looks through the results: every field filled in
        // has to fit, parts of names are enough.
        return (query.Title.Name.Length > 0 || query.Artists.Count > 0 || query.Album.Length > 0)
            && (query.Title.Name.Length == 0 || _titles.Any(title => Fits(title.Name, query.Title.Name)))
            && (query.Artists.Count == 0 || SongNames.ShareArtist(_artists, query.Artists))
            && (query.Album.Length == 0 || query.Title.Name.Length > 0
                || _albums.Any(album => Fits(album, query.Album)));
    }

    private static bool Fits(string name, string typed) =>
        name == typed || (typed.Length >= 2 && name.Contains(typed, StringComparison.Ordinal));
}

/// <summary>What is looked for, prepared once for all songs.</summary>
internal sealed class AmllQuery(TrackMetadata track)
{
    public bool IsCustom { get; } = track.IsCustomQuery;
    public SongNames.Title Title { get; } = SongNames.ParseTitle(track.Title);
    public IReadOnlySet<string> Artists { get; } = SongNames.ParseArtists(track.Artist);
    public string Album { get; } = SongNames.ParseTitle(track.Album).Name;
}

/// <summary>
/// The list of songs in the AMLL TTML DB. It is kept on this computer and searched
/// here, so nobody is told what is played. Once a day it is brought up to date.
/// </summary>
internal sealed partial class AmllSongIndex(HttpClient httpClient, Uri address, string path, TimeProvider clock)
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromDays(1);

    // GitHub cannot be reached from everywhere. Do not wait for it with every song.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private IReadOnlyList<AmllSong>? _songs;
    private string? _entityTag;
    private Task<IReadOnlyList<AmllSong>>? _update;
    private DateTimeOffset _nextUpdate = DateTimeOffset.MinValue;
    private bool _isRead;

    /// <summary>The songs as last downloaded, at once if there are any: an update
    /// then goes on in the background and is used from the next song on.</summary>
    public Task<IReadOnlyList<AmllSong>> GetAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_isRead)
            {
                _isRead = true;
                ReadSaved();
            }

            if (clock.GetUtcNow() >= _nextUpdate && _update is not { IsCompleted: false })
            {
                // Not cancelled with the song that happened to need it first.
                _update = Task.Run(UpdateAsync, CancellationToken.None);
                // Reported by UpdateAsync where nobody waits for it.
                _ = _update.ContinueWith(
                    static task => task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            return _songs is { } songs ? Task.FromResult(songs) : _update!.WaitAsync(cancellationToken);
        }
    }

    private async Task<IReadOnlyList<AmllSong>> UpdateAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (_entityTag is not null && EntityTagHeaderValue.TryParse(_entityTag, out var known))
            {
                request.Headers.IfNoneMatch.Add(known);
            }

            using var response = await httpClient.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NotModified && _songs is { } unchanged)
            {
                Finish(unchanged, _entityTag, UpdateInterval);
                TrySave(() => File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime));
                return unchanged;
            }

            response.EnsureSuccessStatusCode();
            var text = await response.Content.ReadAsStringAsync();
            var songs = Parse(text);
            if (songs.Count == 0)
            {
                throw new InvalidDataException("The list of songs is empty.");
            }

            var entityTag = response.Headers.ETag?.ToString();
            Finish(songs, entityTag, UpdateInterval);
            TrySave(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".new";
                File.WriteAllText(temporary, $"#{entityTag}\n{text}");
                File.Move(temporary, path, overwrite: true);
                File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime);
            });
            return songs;
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                _nextUpdate = clock.GetUtcNow() + RetryInterval;
            }

            PlaybackDiagnostics.Write("lyrics.amll-index-error", new
            {
                type = exception.GetType().FullName,
                exception.Message
            });
            throw;
        }
    }

    private void Finish(IReadOnlyList<AmllSong> songs, string? entityTag, TimeSpan untilNext)
    {
        lock (_gate)
        {
            _songs = songs;
            _entityTag = entityTag;
            _nextUpdate = clock.GetUtcNow() + untilNext;
        }
    }

    private void ReadSaved()
    {
        TrySave(() =>
        {
            if (!File.Exists(path))
            {
                return;
            }

            var text = File.ReadAllText(path);
            var firstLine = text.IndexOf('\n');
            var songs = firstLine > 0 && text[0] == '#' ? Parse(text[(firstLine + 1)..]) : [];
            if (songs.Count == 0)
            {
                return;
            }

            _songs = songs;
            _entityTag = text[1..firstLine];
            var saved = new DateTimeOffset(File.GetLastWriteTimeUtc(path));
            // A clock set back must not stop the updates.
            _nextUpdate = saved <= clock.GetUtcNow() ? saved + UpdateInterval : DateTimeOffset.MinValue;
        });
    }

    /// <summary>The copy on disk only saves the download.</summary>
    private static void TrySave(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            PlaybackDiagnostics.Write("lyrics.amll-index-file-error", new { exception.Message });
        }
    }

    internal static IReadOnlyList<AmllSong> Parse(string lines)
    {
        var songs = new List<AmllSong>();
        foreach (var line in lines.AsSpan().EnumerateLines())
        {
            if (line.IsWhiteSpace())
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(Encoding.UTF8.GetBytes(line.ToString()));
                if (document.RootElement.TryGetProperty("rawLyricFile", out var file)
                    && file.GetString() is { } name && IsFileName(name)
                    && document.RootElement.TryGetProperty("metadata", out var metadata))
                {
                    songs.Add(new AmllSong(
                        name,
                        ReadValues(metadata, "musicName"),
                        ReadValues(metadata, "artists"),
                        ReadValues(metadata, "album")));
                }
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                // One entry of thousands.
            }
        }

        return songs;
    }

    /// <summary>It becomes part of an address.</summary>
    internal static bool IsFileName(string name) => FileNamePattern().IsMatch(name);

    /// <param name="metadata">Pairs of a key and its values.</param>
    private static string[] ReadValues(JsonElement metadata, string key) =>
        metadata.EnumerateArray()
            .Where(pair => pair.GetArrayLength() == 2 && pair[0].GetString() == key)
            .SelectMany(pair => pair[1].EnumerateArray())
            .Select(value => value.GetString())
            .OfType<string>()
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

    [GeneratedRegex(@"\A[0-9A-Za-z_-]+\.ttml\z")]
    private static partial Regex FileNamePattern();
}

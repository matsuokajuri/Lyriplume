using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using AppleMusicDesktopLyrics.Core.Models;
using Microsoft.Data.Sqlite;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class LyricsPreferenceStore
{
    private readonly string _connectionString;

    public LyricsPreferenceStore(string? databasePath = null)
    {
        databasePath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppleMusicDesktopLyrics",
            "lyrics.db");
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS track_choices (
                fingerprint TEXT PRIMARY KEY,
                provider TEXT NOT NULL,
                provider_id TEXT NOT NULL,
                selected_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS lyrics_cache (
                provider TEXT NOT NULL,
                provider_id TEXT NOT NULL,
                track_name TEXT NOT NULL,
                artist_name TEXT NOT NULL,
                album_name TEXT NOT NULL,
                duration_seconds REAL NOT NULL,
                instrumental INTEGER NOT NULL,
                plain_lyrics TEXT NULL,
                synced_lyrics TEXT NULL,
                content_hash TEXT NOT NULL,
                fetched_at TEXT NOT NULL,
                PRIMARY KEY (provider, provider_id)
            );

            CREATE TABLE IF NOT EXISTS track_offsets (
                fingerprint TEXT PRIMARY KEY,
                offset_ms INTEGER NOT NULL,
                updated_at TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<LyricsChoice?> GetChoiceAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT provider, CAST(provider_id AS TEXT), selected_at
            FROM track_choices
            WHERE fingerprint = $fingerprint;
            """;
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new LyricsChoice(
            fingerprint,
            reader.GetString(0),
            Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
            DateTimeOffset.Parse(reader.GetString(2)));
    }

    public async Task SaveChoiceAsync(
        string fingerprint,
        LyricsCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        await SaveCandidateAsync(candidate, cancellationToken);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO track_choices (fingerprint, provider, provider_id, selected_at)
            VALUES ($fingerprint, $provider, $providerId, $selectedAt)
            ON CONFLICT(fingerprint) DO UPDATE SET
                provider = excluded.provider,
                provider_id = excluded.provider_id,
                selected_at = excluded.selected_at;
            """;
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        command.Parameters.AddWithValue("$provider", candidate.Provider);
        command.Parameters.AddWithValue("$providerId", candidate.ProviderId);
        command.Parameters.AddWithValue(
            "$selectedAt",
            DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task DeleteChoiceAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM track_choices WHERE fingerprint = $fingerprint;";
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<LyricsCandidate?> GetCachedCandidateAsync(
        string provider,
        string providerId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT track_name, artist_name, album_name, duration_seconds,
                   instrumental, plain_lyrics, synced_lyrics
            FROM lyrics_cache
            WHERE provider = $provider AND provider_id = $providerId;
            """;
        command.Parameters.AddWithValue("$provider", provider);
        command.Parameters.AddWithValue("$providerId", providerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new LyricsCandidate(
            provider,
            providerId,
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetDouble(3),
            reader.GetInt64(4) != 0,
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    public async Task SaveCandidateAsync(
        LyricsCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        var content = candidate.SyncedLyrics ?? candidate.PlainLyrics ?? string.Empty;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO lyrics_cache (
                provider, provider_id, track_name, artist_name, album_name,
                duration_seconds, instrumental, plain_lyrics, synced_lyrics,
                content_hash, fetched_at)
            VALUES (
                $provider, $providerId, $trackName, $artistName, $albumName,
                $duration, $instrumental, $plainLyrics, $syncedLyrics,
                $contentHash, $fetchedAt)
            ON CONFLICT(provider, provider_id) DO UPDATE SET
                track_name = excluded.track_name,
                artist_name = excluded.artist_name,
                album_name = excluded.album_name,
                duration_seconds = excluded.duration_seconds,
                instrumental = excluded.instrumental,
                plain_lyrics = excluded.plain_lyrics,
                synced_lyrics = excluded.synced_lyrics,
                content_hash = excluded.content_hash,
                fetched_at = excluded.fetched_at;
            """;
        command.Parameters.AddWithValue("$provider", candidate.Provider);
        command.Parameters.AddWithValue("$providerId", candidate.ProviderId);
        command.Parameters.AddWithValue("$trackName", candidate.TrackName);
        command.Parameters.AddWithValue("$artistName", candidate.ArtistName);
        command.Parameters.AddWithValue("$albumName", candidate.AlbumName);
        command.Parameters.AddWithValue("$duration", candidate.DurationSeconds);
        command.Parameters.AddWithValue("$instrumental", candidate.Instrumental ? 1 : 0);
        command.Parameters.AddWithValue(
            "$plainLyrics",
            (object?)candidate.PlainLyrics ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$syncedLyrics",
            (object?)candidate.SyncedLyrics ?? DBNull.Value);
        command.Parameters.AddWithValue("$contentHash", hash);
        command.Parameters.AddWithValue("$fetchedAt", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task SaveCandidatesAsync(
        IEnumerable<LyricsCandidate> candidates,
        CancellationToken cancellationToken = default)
    {
        foreach (var candidate in candidates)
        {
            await SaveCandidateAsync(candidate, cancellationToken);
        }
    }

    public async Task<TimeSpan> GetPlaybackOffsetAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT offset_ms FROM track_offsets WHERE fingerprint = $fingerprint;";
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is null || result is DBNull
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(Convert.ToInt64(result, CultureInfo.InvariantCulture));
    }

    public async Task SavePlaybackOffsetAsync(
        string fingerprint,
        TimeSpan offset,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO track_offsets (fingerprint, offset_ms, updated_at)
            VALUES ($fingerprint, $offsetMs, $updatedAt)
            ON CONFLICT(fingerprint) DO UPDATE SET
                offset_ms = excluded.offset_ms,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        command.Parameters.AddWithValue("$offsetMs", (long)Math.Round(offset.TotalMilliseconds));
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task DeletePlaybackOffsetAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM track_offsets WHERE fingerprint = $fingerprint;";
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<SqliteConnection> OpenAsync(
        CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}

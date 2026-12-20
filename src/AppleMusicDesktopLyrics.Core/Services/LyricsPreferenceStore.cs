using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using AppleMusicDesktopLyrics.Core.Models;
using Microsoft.Data.Sqlite;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class LyricsPreferenceStore
{
    private readonly string _connectionString;
    private readonly string _folder;

    public LyricsPreferenceStore(string? databasePath = null)
    {
        databasePath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppleMusicDesktopLyrics",
            "lyrics.db");
        _folder = Path.GetDirectoryName(databasePath)!;
        Directory.CreateDirectory(_folder);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            // Private cache: shared-cache mode is discouraged with WAL.
            Mode = SqliteOpenMode.ReadWriteCreate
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
            CREATE TABLE IF NOT EXISTS track_matches (
                fingerprint TEXT NOT NULL,
                provider TEXT NOT NULL,
                provider_id TEXT NOT NULL,
                rank INTEGER NOT NULL,
                is_selected INTEGER NOT NULL,
                matched_at TEXT NOT NULL,
                PRIMARY KEY (fingerprint, provider, provider_id)
            );
            CREATE INDEX IF NOT EXISTS ix_track_matches_fingerprint_rank
                ON track_matches (fingerprint, rank);
            CREATE TABLE IF NOT EXISTS track_match_state (
                fingerprint TEXT PRIMARY KEY,
                provider_signature TEXT NOT NULL,
                matched_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS track_offsets (
                fingerprint TEXT PRIMARY KEY,
                offset_milliseconds INTEGER NOT NULL,
                updated_at TEXT NOT NULL
            );
            -- Offsets belong to a lyric version: its timing is what is adjusted.
            -- track_offsets above is the older per-song value, still used for
            -- versions without a row here (and, as before, never for Apple).
            CREATE TABLE IF NOT EXISTS lyrics_offsets (
                fingerprint TEXT NOT NULL,
                provider TEXT NOT NULL,
                provider_id TEXT NOT NULL,
                offset_milliseconds INTEGER NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (fingerprint, provider, provider_id)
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
            CREATE INDEX IF NOT EXISTS ix_track_matches_candidate
                ON track_matches (provider, provider_id);
            -- Apple lyrics fetched before word-timed lyrics were preferred are
            -- re-fetched once; this records which song IDs have been checked.
            CREATE TABLE IF NOT EXISTS apple_word_timing_checks (
                provider_id TEXT PRIMARY KEY,
                checked_at TEXT NOT NULL
            );
            -- Re-searching replaces a track's ranking; lyrics no ranking or
            -- choice refers to any more are never read again.
            DELETE FROM lyrics_cache
            WHERE NOT EXISTS (
                    SELECT 1 FROM track_matches AS matches
                    WHERE matches.provider = lyrics_cache.provider
                      AND matches.provider_id = lyrics_cache.provider_id)
              AND NOT EXISTS (
                    SELECT 1 FROM track_choices AS choices
                    WHERE choices.provider = lyrics_cache.provider
                      AND choices.provider_id = lyrics_cache.provider_id);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
        try
        {
            // Left by the Musixmatch source of version 2.0 and before.
            File.Delete(Path.Combine(_folder, "musixmatch-token.json"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    public async Task<LyricsChoice?> GetAutomaticChoiceAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT provider, CAST(provider_id AS TEXT), matched_at
            FROM track_matches
            WHERE fingerprint = $fingerprint AND is_selected = 1
            ORDER BY rank
            LIMIT 1;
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

    public async Task<IReadOnlyList<LyricsCandidate>> GetAutomaticCandidatesAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        var candidates = new List<LyricsCandidate>();
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT matches.provider, CAST(matches.provider_id AS TEXT),
                   cache.track_name, cache.artist_name, cache.album_name,
                   cache.duration_seconds, cache.instrumental,
                   cache.plain_lyrics, cache.synced_lyrics
            FROM track_matches AS matches
            INNER JOIN lyrics_cache AS cache
                ON cache.provider = matches.provider
               AND cache.provider_id = matches.provider_id
            WHERE matches.fingerprint = $fingerprint
            ORDER BY matches.rank;
            """;
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            candidates.Add(new LyricsCandidate(
                reader.GetString(0),
                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetDouble(5),
                reader.GetInt64(6) != 0,
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8)));
        }

        return candidates;
    }

    public async Task<string?> GetAutomaticMatchProviderSignatureAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT provider_signature FROM track_match_state WHERE fingerprint = $fingerprint;";
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    /// <summary>
    /// Finds stored fingerprints from the pre-v2 format for this exact track,
    /// newest first. Matching is by exact fingerprint only: lyric candidate names
    /// must not decide ownership, or another song or version would inherit them.
    /// </summary>
    public async Task<IReadOnlyList<string>> FindLegacyFingerprintsAsync(
        IReadOnlySet<string> legacyFingerprints,
        CancellationToken cancellationToken = default)
    {
        var matches = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        if (legacyFingerprints.Count == 0)
        {
            return [];
        }

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT fingerprint, MAX(observed_at)
            FROM (
                SELECT fingerprint, matched_at AS observed_at FROM track_matches
                UNION ALL
                SELECT fingerprint, selected_at AS observed_at FROM track_choices
                UNION ALL
                SELECT fingerprint, updated_at AS observed_at FROM track_offsets
            )
            GROUP BY fingerprint;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var fingerprint = reader.GetString(0);
            if (!legacyFingerprints.Contains(fingerprint))
            {
                continue;
            }

            var observedAt = DateTimeOffset.TryParse(reader.GetString(1), out var parsed)
                ? parsed
                : DateTimeOffset.MinValue;
            if (!matches.TryGetValue(fingerprint, out var existing)
                || observedAt > existing)
            {
                matches[fingerprint] = observedAt;
            }
        }

        return matches
            .OrderByDescending(pair => pair.Value)
            .Select(pair => pair.Key)
            .ToArray();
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

    public async Task<TimeSpan> GetPlaybackOffsetAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT offset_milliseconds FROM track_offsets WHERE fingerprint = $fingerprint;";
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
            INSERT INTO track_offsets (fingerprint, offset_milliseconds, updated_at)
            VALUES ($fingerprint, $offsetMilliseconds, $updatedAt)
            ON CONFLICT(fingerprint) DO UPDATE SET
                offset_milliseconds = excluded.offset_milliseconds,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        command.Parameters.AddWithValue("$offsetMilliseconds", (long)Math.Round(offset.TotalMilliseconds));
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> IsAppleWordTimingCheckedAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT 1 FROM apple_word_timing_checks WHERE provider_id = $providerId;";
        command.Parameters.AddWithValue("$providerId", providerId);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    /// <summary>
    /// Apple Music lyrics in use (chosen by the user or automatically) that have
    /// no check with the given suffix yet, the latest used first.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetUncheckedAppleLyricsAsync(
        string checkSuffix,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT used.provider_id
            FROM (
                SELECT provider_id, selected_at AS used_at
                FROM track_choices WHERE provider = $provider
                UNION ALL
                SELECT provider_id, matched_at AS used_at
                FROM track_matches WHERE provider = $provider AND is_selected = 1
            ) AS used
            WHERE NOT EXISTS (
                SELECT 1 FROM apple_word_timing_checks AS checked
                WHERE checked.provider_id = used.provider_id || $suffix)
            GROUP BY used.provider_id
            ORDER BY MAX(used.used_at) DESC;
            """;
        command.Parameters.AddWithValue("$provider", AppleMusicCatalogLyricsProvider.ProviderName);
        command.Parameters.AddWithValue("$suffix", checkSuffix);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    public async Task MarkAppleWordTimingCheckedAsync(
        IEnumerable<string> providerIds,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var checkedAt = DateTimeOffset.UtcNow.ToString("O");
        foreach (var providerId in providerIds.Distinct(StringComparer.Ordinal))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO apple_word_timing_checks (provider_id, checked_at)
                VALUES ($providerId, $checkedAt)
                ON CONFLICT(provider_id) DO UPDATE SET checked_at = excluded.checked_at;
                """;
            command.Parameters.AddWithValue("$providerId", providerId);
            command.Parameters.AddWithValue("$checkedAt", checkedAt);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<LyricsOffsetTable> GetLyricsOffsetsAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        var versions = new Dictionary<(string Provider, string ProviderId), TimeSpan>();
        await using (var connection = await OpenAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT provider, provider_id, offset_milliseconds
                FROM lyrics_offsets
                WHERE fingerprint = $fingerprint;
                """;
            command.Parameters.AddWithValue("$fingerprint", fingerprint);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                versions[(reader.GetString(0), reader.GetString(1))] =
                    TimeSpan.FromMilliseconds(reader.GetInt64(2));
            }
        }

        var legacy = await GetPlaybackOffsetAsync(fingerprint, cancellationToken);
        return new LyricsOffsetTable(fingerprint, versions, legacy);
    }

    public async Task SaveLyricsOffsetAsync(
        string fingerprint,
        LyricsCandidate candidate,
        TimeSpan offset,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO lyrics_offsets (
                fingerprint, provider, provider_id, offset_milliseconds, updated_at)
            VALUES ($fingerprint, $provider, $providerId, $offsetMilliseconds, $updatedAt)
            ON CONFLICT(fingerprint, provider, provider_id) DO UPDATE SET
                offset_milliseconds = excluded.offset_milliseconds,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        command.Parameters.AddWithValue("$provider", candidate.Provider);
        command.Parameters.AddWithValue("$providerId", candidate.ProviderId);
        command.Parameters.AddWithValue("$offsetMilliseconds", (long)Math.Round(offset.TotalMilliseconds));
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task DeletePlaybackOffsetAsync(
        string fingerprint,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM track_offsets WHERE fingerprint = $fingerprint;";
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
        await using var connection = await OpenAsync(cancellationToken);
        await WriteCandidateAsync(connection, null, candidate, cancellationToken);
    }

    private static async Task WriteCandidateAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        LyricsCandidate candidate,
        CancellationToken cancellationToken)
    {
        var content = candidate.SyncedLyrics ?? candidate.PlainLyrics ?? string.Empty;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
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
        // One transaction: per-row commits would each wait for a WAL flush.
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        foreach (var candidate in candidates)
        {
            await WriteCandidateAsync(connection, transaction, candidate, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task SaveAutomaticMatchAsync(
        string fingerprint,
        IReadOnlyList<LyricsCandidate> candidates,
        LyricsCandidate? selected,
        CancellationToken cancellationToken = default)
    {
        await SaveAutomaticMatchAsync(
            fingerprint,
            candidates,
            selected,
            string.Empty,
            cancellationToken);
    }

    public async Task SaveAutomaticMatchAsync(
        string fingerprint,
        IReadOnlyList<LyricsCandidate> candidates,
        LyricsCandidate? selected,
        string providerSignature,
        CancellationToken cancellationToken = default)
    {
        var storedCandidates = candidates
            .Concat(selected is null ? [] : [selected])
            .GroupBy(candidate => (candidate.Provider, candidate.ProviderId))
            .Select(group => group.First())
            .ToArray();

        // Candidates, ranking and state are written as one transaction.
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        foreach (var candidate in storedCandidates)
        {
            await WriteCandidateAsync(connection, transaction, candidate, cancellationToken);
        }

        await using (var deleteCommand = connection.CreateCommand())
        {
            deleteCommand.Transaction = transaction;
            deleteCommand.CommandText =
                "DELETE FROM track_matches WHERE fingerprint = $fingerprint;";
            deleteCommand.Parameters.AddWithValue("$fingerprint", fingerprint);
            await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        var matchedAt = DateTimeOffset.UtcNow.ToString("O");
        for (var rank = 0; rank < storedCandidates.Length; rank++)
        {
            var candidate = storedCandidates[rank];
            await using var insertCommand = connection.CreateCommand();
            insertCommand.Transaction = transaction;
            insertCommand.CommandText =
                """
                INSERT INTO track_matches (
                    fingerprint, provider, provider_id, rank, is_selected, matched_at)
                VALUES (
                    $fingerprint, $provider, $providerId, $rank, $isSelected, $matchedAt);
                """;
            insertCommand.Parameters.AddWithValue("$fingerprint", fingerprint);
            insertCommand.Parameters.AddWithValue("$provider", candidate.Provider);
            insertCommand.Parameters.AddWithValue("$providerId", candidate.ProviderId);
            insertCommand.Parameters.AddWithValue("$rank", rank);
            insertCommand.Parameters.AddWithValue(
                "$isSelected",
                selected is not null
                && string.Equals(candidate.Provider, selected.Provider, StringComparison.Ordinal)
                && string.Equals(candidate.ProviderId, selected.ProviderId, StringComparison.Ordinal)
                    ? 1
                    : 0);
            insertCommand.Parameters.AddWithValue("$matchedAt", matchedAt);
            await insertCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var stateCommand = connection.CreateCommand())
        {
            stateCommand.Transaction = transaction;
            stateCommand.CommandText =
                """
                INSERT INTO track_match_state (fingerprint, provider_signature, matched_at)
                VALUES ($fingerprint, $providerSignature, $matchedAt)
                ON CONFLICT(fingerprint) DO UPDATE SET
                    provider_signature = excluded.provider_signature,
                    matched_at = excluded.matched_at;
                """;
            stateCommand.Parameters.AddWithValue("$fingerprint", fingerprint);
            stateCommand.Parameters.AddWithValue("$providerSignature", providerSignature);
            stateCommand.Parameters.AddWithValue("$matchedAt", matchedAt);
            await stateCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<SqliteConnection> OpenAsync(
        CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}

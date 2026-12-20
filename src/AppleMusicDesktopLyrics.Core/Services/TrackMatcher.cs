using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AppleMusicDesktopLyrics.Core.Models;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed partial class TrackMatcher
{
    private const double PreferredAppleMusicScoreThreshold = 50;
    private const double SameTitleSimilarity = 0.6;
    private const double SameNameSimilarity = 0.9;
    private readonly LrcParser _parser = new();

    // An unrelated song of the same length reaches about 30, the same song
    // written in another Chinese script at least 40.
    private const double AutomaticScoreThreshold = 35;

    private static readonly string[] VersionKeywords =
    [
        "live", "remaster", "remastered", "acoustic", "instrumental",
        "karaoke", "demo", "radio edit", "extended", "sped up", "slowed",
        "现场", "重制", "伴奏", "纯音乐", "翻唱", "加速", "慢速"
    ];

    public string CreateFingerprint(TrackMetadata track)
    {
        var title = NormalizeTitle(track.Title);
        var artist = NormalizeArtist(track.Artist);
        var versions = string.Join(",", ExtractVersionTags(track.Title));
        // Apple Music can briefly report zero or the previous track's duration
        // after a track change. Duration therefore cannot be part of the durable
        // cache key; it remains a matching signal when candidates are rescored.
        var input = $"v2\0{title}\0{artist}\0{versions}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    /// <summary>
    /// Every fingerprint the pre-v2 format could have produced for this exact
    /// title, artist and version tags. That format also hashed a 2-second duration
    /// bucket, which could be zero or the previous track's, so all buckets up to
    /// an hour are included. Other songs and other versions cannot match.
    /// </summary>
    public IReadOnlySet<string> CreateLegacyFingerprints(TrackMetadata track)
    {
        var title = NormalizeTitle(track.Title);
        var artist = NormalizeArtist(track.Artist);
        var versions = string.Join(",", ExtractVersionTags(track.Title));
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        for (var bucket = 0; bucket <= 3600; bucket += 2)
        {
            var input = $"{title}\0{artist}\0{versions}\0{bucket}";
            fingerprints.Add(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))));
        }

        return fingerprints;
    }

    public LyricsCandidate Score(TrackMetadata track, LyricsCandidate candidate)
    {
        // The same name can share few characters: in another Chinese script
        // ("後來", "后来"), or with additions.
        var titleSimilarity = Math.Max(
            Similarity(NormalizeTitle(track.Title), NormalizeTitle(candidate.TrackName)),
            SongNames.IsSameTitle(track.Title, candidate.TrackName) ? SameNameSimilarity : 0);
        var artistSimilarity = Math.Max(
            Similarity(NormalizeArtist(track.Artist), NormalizeArtist(candidate.ArtistName)),
            SongNames.IsSameArtist(track.Artist, candidate.ArtistName) ? SameNameSimilarity : 0);
        var albumSimilarity = Similarity(
            NormalizeText(track.Album),
            NormalizeText(candidate.AlbumName));

        // An unknown duration says nothing either way.
        var durationScore = DurationDifference(track, candidate) switch
        {
            null => 0,
            <= 2 => 15,
            <= 5 => 10,
            <= 10 => 4,
            _ => -25
        };

        // Title, artist, album and duration make up 95 points. A custom search
        // is scored on the fields that were filled in, on the same scale.
        var metadataScore = track.IsCustomQuery
            ? ScoreFilledFields(
                (track.Title, titleSimilarity, 45),
                (track.Artist, artistSimilarity, 30),
                (track.Album, albumSimilarity, 5),
                (track.Duration > TimeSpan.Zero ? "filled" : null, Math.Max(0, durationScore) / 15d, 15))
            : titleSimilarity * 45 +
              artistSimilarity * 30 +
              albumSimilarity * 5 +
              durationScore;

        var versionPenalty = HasVersionConflict(track.Title, candidate.TrackName)
            && !(track.IsCustomQuery && string.IsNullOrWhiteSpace(track.Title))
                ? -30
                : 0;
        var instrumentalPenalty = candidate.Instrumental
            && !ExtractVersionTags(track.Title).Contains("instrumental")
            && !ExtractVersionTags(track.Title).Contains("伴奏")
                ? -100
                : 0;
        var trustedSourceBonus = string.Equals(
            candidate.Provider,
            AppleMusicCatalogLyricsProvider.ProviderName,
            StringComparison.Ordinal)
                ? 8
                : 0;

        var score =
            metadataScore +
            (candidate.IsSynced ? 5 : 0) +
            trustedSourceBonus +
            versionPenalty +
            instrumentalPenalty;

        return candidate with { Score = Math.Round(score, 2) };
    }

    /// <summary>
    /// The lyrics to show without asking, or null when even the best candidate
    /// is not for this song: wrong lyrics are worse than none.
    /// </summary>
    public LyricsCandidate? ChooseAutomatically(IReadOnlyList<LyricsCandidate> ranked) =>
        ranked.Count > 0 && ranked[0].Score >= AutomaticScoreThreshold ? ranked[0] : null;

    public IReadOnlyList<LyricsCandidate> Rank(
        TrackMetadata track,
        IEnumerable<LyricsCandidate> candidates)
    {
        var ranked = candidates
            .Select(candidate => Score(track, candidate))
            .OrderByDescending(candidate => IsPreferredAppleMusicCandidate(track, candidate))
            .ThenByDescending(candidate => IsPreferredWordTimedCandidate(track, candidate))
            .ThenByDescending(candidate => candidate.Score)
            .ThenBy(candidate => track.IsCustomQuery && track.Duration <= TimeSpan.Zero
                ? 0
                : Math.Abs(candidate.DurationSeconds - track.Duration.TotalSeconds))
            .ToList();

        // Where Apple only says when each line is sung, lyrics that also know the
        // words come first, if their lines start when Apple's do: Apple's lyrics
        // are surely for this recording, the others are not.
        if (ranked.Count > 1
            && ranked[0] is { IsSynced: true, IsWordTimed: false } apple
            && IsPreferredAppleMusicCandidate(track, apple)
            && ranked.Exists(candidate => IsPreferredWordTimedCandidate(track, candidate)))
        {
            var lines = _parser.Parse(apple);
            var better = ranked.FindIndex(candidate =>
                IsPreferredWordTimedCandidate(track, candidate)
                && LyricsComparison.HaveSameTiming(lines, _parser.Parse(candidate)));
            if (better > 0)
            {
                var candidate = ranked[better];
                ranked.RemoveAt(better);
                ranked.Insert(0, candidate);
            }
        }

        return ranked;
    }

    private static double ScoreFilledFields(
        params ReadOnlySpan<(string? Value, double Match, double Weight)> fields)
    {
        var score = 0d;
        var weight = 0d;
        foreach (var field in fields)
        {
            if (!string.IsNullOrWhiteSpace(field.Value))
            {
                score += field.Match * field.Weight;
                weight += field.Weight;
            }
        }

        return weight == 0 ? 0 : score / weight * 95;
    }

    /// <summary>
    /// Apple's own lyrics come before better scored ones of other sources, but
    /// only for the same song: by its title, or where Apple lists the title in
    /// another language, by artist and duration.
    /// </summary>
    private bool IsPreferredAppleMusicCandidate(TrackMetadata track, LyricsCandidate candidate) =>
        string.Equals(
            candidate.Provider,
            AppleMusicCatalogLyricsProvider.ProviderName,
            StringComparison.Ordinal)
        && candidate.Score > PreferredAppleMusicScoreThreshold
        && (string.IsNullOrWhiteSpace(track.Title)
            || Similarity(NormalizeTitle(track.Title), NormalizeTitle(candidate.TrackName))
                >= SameTitleSimilarity
            || (DurationDifference(track, candidate) <= 2
                && Similarity(NormalizeArtist(track.Artist), NormalizeArtist(candidate.ArtistName))
                    >= SameTitleSimilarity));

    /// <summary>
    /// After Apple's come lyrics that say when each word is sung, if they are surely
    /// for this song and version. By score they would lose to any line-timed lyrics
    /// whose source also says how long the song is.
    /// </summary>
    private static bool IsPreferredWordTimedCandidate(TrackMetadata track, LyricsCandidate candidate) =>
        candidate.IsWordTimed
        && candidate.Score >= AutomaticScoreThreshold
        && SongNames.IsSameTitle(track.Title, candidate.TrackName)
        && SongNames.IsSameArtist(track.Artist, candidate.ArtistName)
        && !(DurationDifference(track, candidate) > 5);

    private static double? DurationDifference(TrackMetadata track, LyricsCandidate candidate) =>
        track.Duration > TimeSpan.Zero && candidate.DurationSeconds > 0
            ? Math.Abs(track.Duration.TotalSeconds - candidate.DurationSeconds)
            : null;

    public string NormalizeTitle(string value)
    {
        // Removes every bracketed group that contains a version keyword. One
        // compiled pattern replaces 18 per-keyword patterns, which exceeded the
        // static Regex cache and were rebuilt on every call. Fingerprints depend
        // on this output; a test pins it to the previous per-keyword result.
        var normalized = VersionGroupRegex().Replace(NormalizeText(value), " ");
        return CollapseWhitespaceRegex().Replace(normalized, " ").Trim();
    }

    [GeneratedRegex(
        @"[\(\[（【][^\)\]）】]*(?:live|remaster|remastered|acoustic|instrumental|karaoke|demo|radio edit|extended|sped up|slowed|现场|重制|伴奏|纯音乐|翻唱|加速|慢速)[^\)\]）】]*[\)\]）】]",
        RegexOptions.IgnoreCase)]
    private static partial Regex VersionGroupRegex();

    internal static IReadOnlyList<string> VersionKeywordList => VersionKeywords;

    public string NormalizeArtist(string value)
    {
        var normalized = NormalizeText(value);
        normalized = FeaturingRegex().Replace(normalized, " ");
        return CollapseWhitespaceRegex().Replace(normalized, " ").Trim();
    }

    internal static string NormalizeText(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Normalize(NormalizationForm.FormKC)
            .ToLower(CultureInfo.InvariantCulture);
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is UnicodeCategory.DashPunctuation
                or UnicodeCategory.ConnectorPunctuation
                or UnicodeCategory.OtherPunctuation
                or UnicodeCategory.InitialQuotePunctuation
                or UnicodeCategory.FinalQuotePunctuation)
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(character);
            }
        }

        return CollapseWhitespaceRegex().Replace(builder.ToString(), " ").Trim();
    }

    private static HashSet<string> ExtractVersionTags(string title)
    {
        var normalized = title.Normalize(NormalizationForm.FormKC)
            .ToLowerInvariant();
        return VersionKeywords
            .Where(normalized.Contains)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool HasVersionConflict(string left, string right)
    {
        var leftTags = ExtractVersionTags(left);
        var rightTags = ExtractVersionTags(right);
        return (leftTags.Count != 0 || rightTags.Count != 0)
            && !leftTags.SetEquals(rightTags);
    }

    private static double Similarity(string left, string right)
    {
        if (left == right)
        {
            return 1;
        }

        if (left.Length == 0 || right.Length == 0)
        {
            return 0;
        }

        if (left.Contains(right, StringComparison.Ordinal)
            || right.Contains(left, StringComparison.Ordinal))
        {
            return 0.9;
        }

        var distance = LevenshteinDistance(left, right);
        return Math.Max(0, 1d - (double)distance / Math.Max(left.Length, right.Length));
    }

    private static int LevenshteinDistance(string left, string right)
    {
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[right.Length + 1];

        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseWhitespaceRegex();

    [GeneratedRegex(@"(?i)\b(feat(?:uring)?|ft)\.?\s+.*$")]
    private static partial Regex FeaturingRegex();
}

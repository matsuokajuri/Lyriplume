using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Models;

/// <summary>
/// Display offsets of one track, per lyric version. An explicit per-version value
/// wins; otherwise the older per-song value applies to non-Apple versions only,
/// exactly as it did before per-version offsets existed.
/// </summary>
public sealed record LyricsOffsetTable(
    string Fingerprint,
    IReadOnlyDictionary<(string Provider, string ProviderId), TimeSpan> Versions,
    TimeSpan Legacy)
{
    public static LyricsOffsetTable Empty(string fingerprint) =>
        new(fingerprint, new Dictionary<(string Provider, string ProviderId), TimeSpan>(), TimeSpan.Zero);

    public TimeSpan For(LyricsCandidate? candidate)
    {
        if (candidate is null)
        {
            return TimeSpan.Zero;
        }

        if (Versions.TryGetValue((candidate.Provider, candidate.ProviderId), out var offset))
        {
            return offset;
        }

        return IsAppleTimeline(candidate) ? TimeSpan.Zero : Legacy;
    }

    public LyricsOffsetTable With(LyricsCandidate candidate, TimeSpan offset) =>
        this with
        {
            Versions = new Dictionary<(string Provider, string ProviderId), TimeSpan>(Versions)
            {
                [(candidate.Provider, candidate.ProviderId)] = offset
            }
        };

    private static bool IsAppleTimeline(LyricsCandidate candidate) =>
        candidate.IsSynced
        && (string.Equals(candidate.Provider, AppleMusicCatalogLyricsProvider.ProviderName,
                StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate.Provider, "apple-native", StringComparison.OrdinalIgnoreCase));
}

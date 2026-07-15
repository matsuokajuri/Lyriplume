namespace AppleMusicDesktopLyrics.Core.Models;

public sealed record LyricsChoice(
    string Fingerprint,
    string Provider,
    string ProviderId,
    DateTimeOffset SelectedAt);

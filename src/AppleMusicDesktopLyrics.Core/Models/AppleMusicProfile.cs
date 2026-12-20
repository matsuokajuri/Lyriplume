namespace AppleMusicDesktopLyrics.Core.Models;

/// <summary>The user's own profile on Apple Music. Kept in memory only.</summary>
/// <param name="Name">The name there; empty when it has none.</param>
/// <param name="Picture">The picture as a JPEG file, if there is one.</param>
public sealed record AppleMusicProfile(string Name, byte[]? Picture);

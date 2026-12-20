namespace Lyriplume.Core.Services;

/// <summary>The folder with the settings, the saved lyrics and the sign-in.</summary>
public static class UserData
{
    internal const string FolderName = "Lyriplume";

    // The name of the app until version 2.3.
    internal const string FormerFolderName = "AppleMusicDesktopLyrics";

    private static string _folder = Path.Combine(Root, FolderName);

    private static string Root => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string PathOf(string fileName) => Path.Combine(_folder, fileName);

    /// <summary>
    /// Takes over what the app saved under its former name. To be called once, before
    /// anything is read; tests and tools do not call it and so leave the user's data
    /// alone.
    /// </summary>
    public static void TakeOverFormerFolder() => _folder = TakeOverFormerFolder(Root);

    /// <returns>The folder to use: the former one when it cannot be moved now, which
    /// is then tried again the next time.</returns>
    internal static string TakeOverFormerFolder(string root)
    {
        var folder = Path.Combine(root, FolderName);
        var former = Path.Combine(root, FormerFolderName);
        if (Directory.Exists(folder) || !Directory.Exists(former))
        {
            return folder;
        }

        try
        {
            // Only a new name for the same folder: all of it or nothing.
            Directory.Move(former, folder);
            return folder;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            PlaybackDiagnostics.Write("user-data.move-error", new { exception.Message });
            return former;
        }
    }
}

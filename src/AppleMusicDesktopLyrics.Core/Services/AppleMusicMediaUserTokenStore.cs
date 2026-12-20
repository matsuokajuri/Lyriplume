using System.Security.Cryptography;
using System.Text;
using AppleMusicDesktopLyrics.Core.Localization;

namespace AppleMusicDesktopLyrics.Core.Services;

public sealed class AppleMusicMediaUserTokenStore
{
    private const int MaximumTokenCharacters = 64 * 1024;
    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("AppleMusicDesktopLyrics.MediaUserToken.v1");
    private readonly string _tokenPath;

    public AppleMusicMediaUserTokenStore(string? tokenPath = null)
    {
        _tokenPath = tokenPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppleMusicDesktopLyrics",
            "apple-music-auth.bin");
    }

    public bool HasToken => !string.IsNullOrWhiteSpace(Load());

    public string? Load()
    {
        try
        {
            if (!File.Exists(_tokenPath))
            {
                return null;
            }

            var encrypted = File.ReadAllBytes(_tokenPath);
            if (encrypted.Length == 0)
            {
                return null;
            }

            var clear = ProtectedData.Unprotect(
                encrypted,
                Entropy,
                DataProtectionScope.CurrentUser);
            var token = Encoding.UTF8.GetString(clear).Trim();
            CryptographicOperations.ZeroMemory(clear);
            return token.Length is > 0 and <= MaximumTokenCharacters
                ? token
                : null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or CryptographicException)
        {
            return null;
        }
    }

    public void Save(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        token = token.Trim();
        if (token.Length > MaximumTokenCharacters)
        {
            throw new ArgumentOutOfRangeException(
                nameof(token),
                new UiMessage("error.tokenTooLong", MaximumTokenCharacters).ToString());
        }

        var directory = Path.GetDirectoryName(_tokenPath)!;
        Directory.CreateDirectory(directory);
        var clear = Encoding.UTF8.GetBytes(token);
        try
        {
            var encrypted = ProtectedData.Protect(
                clear,
                Entropy,
                DataProtectionScope.CurrentUser);
            var temporaryPath = _tokenPath + ".tmp";
            try
            {
                File.WriteAllBytes(temporaryPath, encrypted);
                File.Move(temporaryPath, _tokenPath, true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public void Clear()
    {
        File.Delete(_tokenPath);
    }
}

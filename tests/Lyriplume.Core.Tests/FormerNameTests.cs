using System.Security.Cryptography;
using System.Text;
using Lyriplume.Core.Services;

namespace Lyriplume.Core.Tests;

/// <summary>What the app saved until version 2.3, when it had another name.</summary>
public sealed class FormerNameTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("lyriplume-former-name-").FullName;

    private string Folder => Path.Combine(_root, "Lyriplume");
    private string Former => Path.Combine(_root, "AppleMusicDesktopLyrics");

    [Fact]
    public void TheFormerFolderIsTakenOverOnce()
    {
        // Nothing there: a new user.
        Assert.Equal(Folder, UserData.TakeOverFormerFolder(_root));
        Assert.False(Directory.Exists(Folder));

        Directory.CreateDirectory(Former);
        File.WriteAllText(Path.Combine(Former, "appearance.json"), "former");
        Assert.Equal(Folder, UserData.TakeOverFormerFolder(_root));
        Assert.Equal("former", File.ReadAllText(Path.Combine(Folder, "appearance.json")));
        Assert.False(Directory.Exists(Former));

        // An older version was started again: its folder does not replace the present one.
        Directory.CreateDirectory(Former);
        File.WriteAllText(Path.Combine(Former, "appearance.json"), "older");
        Assert.Equal(Folder, UserData.TakeOverFormerFolder(_root));
        Assert.Equal("former", File.ReadAllText(Path.Combine(Folder, "appearance.json")));
        Assert.True(File.Exists(Path.Combine(Former, "appearance.json")));
    }

    [Fact]
    public void AFolderInUseIsUsedWhereItIsAndMovedLater()
    {
        Directory.CreateDirectory(Former);
        using (new FileStream(Path.Combine(Former, "lyrics.db"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(Former, UserData.TakeOverFormerFolder(_root));
            Assert.False(Directory.Exists(Folder));
        }

        Assert.Equal(Folder, UserData.TakeOverFormerFolder(_root));
        Assert.True(File.Exists(Path.Combine(Folder, "lyrics.db")));
    }

    [Fact]
    public void TheSignInCanStillBeRead()
    {
        var path = Path.Combine(_root, "apple-music-auth.bin");
        File.WriteAllBytes(path, ProtectedData.Protect(
            Encoding.UTF8.GetBytes("a token"),
            Encoding.UTF8.GetBytes("AppleMusicDesktopLyrics.MediaUserToken.v1"),
            DataProtectionScope.CurrentUser));
        Assert.Equal("a token", new AppleMusicMediaUserTokenStore(path).Load());
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

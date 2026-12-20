using System.Net;
using System.Text;
using AppleMusicDesktopLyrics.Core.Models;
using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>Overlay position, Apple Music sign-in, completing cached lyrics.</summary>
public sealed class EverydayUseTests : IDisposable
{
    private const string Apple = AppleMusicCatalogLyricsProvider.ProviderName;
    private static readonly ScreenArea Main = new(0, 0, 2000, 1000);
    private static readonly ScreenArea MainWorkArea = new(0, 0, 2000, 960);
    private static readonly ScreenArea Right = new(2000, 0, 4000, 1000);
    private readonly string _folder = Directory.CreateTempSubdirectory("amdl-everyday-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void TheOverlayReturnsToWhereItWasLeft()
    {
        Assert.Equal((600, 960 - 200 - 38), Resolve(null, Main));
        Assert.Equal((100, 300), Resolve(new OverlayPlacement(100, 500), Main));
        // Partly outside is fine as long as it can be seen and dragged.
        Assert.Equal((-600, 300), Resolve(new OverlayPlacement(-600, 500), Main));
        Assert.Equal((600, 722), Resolve(new OverlayPlacement(-780, 500), Main));
        Assert.Equal((600, 722), Resolve(new OverlayPlacement(100, 20), Main));
        Assert.Equal((600, 722), Resolve(new OverlayPlacement(double.NaN, 500), Main));
    }

    [Fact]
    public void APositionOnAMissingScreenIsUsedAgainWhenTheScreenIsBack()
    {
        var saved = new OverlayPlacement(2500, 900);
        Assert.Equal((2500, 700), Resolve(saved, Main, Right));
        Assert.Equal((600, 722), Resolve(saved, Main));
    }

    private static (double, double) Resolve(OverlayPlacement? saved, params ScreenArea[] screens) =>
        OverlayPlacement.Resolve(saved, 800, 200, screens, MainWorkArea);

    [Fact]
    public void ThePositionSurvivesARestartAndABrokenFile()
    {
        var path = Path.Combine(_folder, "placement.json");
        Assert.Null(new OverlayPlacementStore(path).Load());
        new OverlayPlacementStore(path).Save(new OverlayPlacement(12.5, 800));
        Assert.Equal(new OverlayPlacement(12.5, 800), new OverlayPlacementStore(path).Load());

        File.WriteAllText(path, "{ broken");
        Assert.Null(new OverlayPlacementStore(path).Load());
        new OverlayPlacementStore(path).Save(null);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task AnExpiredSignInIsReportedOnce()
    {
        var tokens = new AppleMusicMediaUserTokenStore(Path.Combine(_folder, "auth.bin"));
        tokens.Save("old-sign-in");
        var apple = new FakeApple { AcceptedUserToken = "new-sign-in" };
        using var provider = new AppleMusicCatalogLyricsProvider(new HttpClient(apple), tokens);
        var reported = 0;
        provider.AuthorizationRejected += (_, _) => reported++;
        var track = TestData.Track("Song", "Artist");

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.SearchAsync(track));
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.SearchAsync(track));
        Assert.Equal(1, reported);
        Assert.True(provider.IsAuthorizationRejected);

        tokens.Save("new-sign-in");
        Assert.False(provider.IsAuthorizationRejected);
        Assert.Empty(await provider.SearchAsync(track));
        Assert.Equal(1, reported);
    }

    [Fact]
    public async Task TheProfileIsAskedForOnceAndThePictureWithoutTheSignIn()
    {
        var tokens = new AppleMusicMediaUserTokenStore(Path.Combine(_folder, "auth.bin"));
        var apple = new FakeApple { AcceptedUserToken = "sign-in" };
        using var provider = new AppleMusicCatalogLyricsProvider(new HttpClient(apple), tokens);
        Assert.Null(await provider.GetProfileAsync());
        Assert.Empty(apple.Requests);

        tokens.Save("expired");
        Assert.Null(await provider.GetProfileAsync());

        tokens.Save("sign-in");
        var profile = await provider.GetProfileAsync();
        Assert.Equal("Somebody", profile!.Name);
        Assert.Equal("picture"u8.ToArray(), profile.Picture);
        var picture = Assert.Single(apple.Requests, request => request.RequestUri!.Host != "music.apple.com"
            && request.RequestUri.Host != "amp-api.music.apple.com");
        Assert.Equal("https://is1-ssl.mzstatic.com/image/216x216bb.jpg", picture.RequestUri!.ToString());
        Assert.False(picture.Headers.Contains("media-user-token"));
        Assert.Null(picture.Headers.Authorization);

        var asked = apple.Requests.Count;
        Assert.Same(profile, await provider.GetProfileAsync());
        Assert.Equal(asked, apple.Requests.Count);
        tokens.Clear();
        Assert.Null(await provider.GetProfileAsync());
    }

    [Theory]
    [InlineData("https://example.com/{w}x{h}{c}.jpg")]
    [InlineData("http://is1-ssl.mzstatic.com/{w}x{h}{c}.jpg")]
    [InlineData("")]
    public async Task PicturesComeFromAppleOnly(string address)
    {
        var tokens = new AppleMusicMediaUserTokenStore(Path.Combine(_folder, "auth.bin"));
        tokens.Save("sign-in");
        var apple = new FakeApple { AcceptedUserToken = "sign-in", PictureAddress = address };
        using var provider = new AppleMusicCatalogLyricsProvider(new HttpClient(apple), tokens);
        Assert.Equal(new AppleMusicProfile("Somebody", null), await provider.GetProfileAsync());
        Assert.All(apple.Requests, request => Assert.EndsWith("music.apple.com", request.RequestUri!.Host));
    }

    [Fact]
    public async Task TheSignInIsNotSentWhereARedirectPoints()
    {
        using var server = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/";
        var connections = 0;
        var answering = Task.Run(async () =>
        {
            while (true)
            {
                using var connection = await server.AcceptTcpClientAsync();
                connections++;
                var stream = connection.GetStream();
                _ = await stream.ReadAsync(new byte[4096]);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 302 Found\r\nLocation: {address}elsewhere\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            }
        });

        using var client = AppleMusicCatalogLyricsProvider.CreateApiClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.TryAddWithoutValidation("media-user-token", "sign-in");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(1, connections);
        server.Stop();
        await Assert.ThrowsAnyAsync<Exception>(() => answering);
    }

    [Fact]
    public async Task OtherFailuresAreNotBlamedOnTheSignIn()
    {
        var tokens = new AppleMusicMediaUserTokenStore(Path.Combine(_folder, "auth.bin"));
        tokens.Save("sign-in");
        var apple = new FakeApple { AcceptedUserToken = "sign-in", SearchStatus = HttpStatusCode.Forbidden };
        using var provider = new AppleMusicCatalogLyricsProvider(new HttpClient(apple), tokens);
        provider.AuthorizationRejected += (_, _) => Assert.Fail("The sign-in is accepted.");

        await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.SearchAsync(TestData.Track("Song", "Artist")));
        apple.IsOffline = true;
        await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.SearchAsync(TestData.Track("Song", "Artist")));
        Assert.False(provider.IsAuthorizationRejected);
    }

    [Fact]
    public async Task CachedAppleLyricsAreCompletedBeforeTheyArePlayed()
    {
        var asked = new List<string>();
        var provider = new FakeProvider(Apple)
        {
            GetById = id =>
            {
                asked.Add(id);
                return Task.FromResult(id == "gone"
                    ? null
                    : TestData.Candidate(Apple, id, TestData.Track(id, "Artist"), $"[00:01.00]complete {id}"));
            }
        };
        using var fixture = new CoordinatorFixture(provider);
        async Task Cache(string providerName, string id)
        {
            var candidate = TestData.Candidate(providerName, id, TestData.Track(id, "Artist"));
            await fixture.Store.SaveAutomaticMatchAsync($"fingerprint-{id}", [candidate], candidate, "v4|test");
            await Task.Delay(5);
        }

        await Cache(Apple, "older");
        await Cache("lrclib", "other-source");
        await Cache(Apple, "gone");
        await Cache(Apple, "done");
        await fixture.Store.MarkAppleWordTimingCheckedAsync(["done", "done#ja-Latn"]);
        await Cache(Apple, "latest");

        await fixture.Coordinator.CompleteAppleLyricsAsync(CancellationToken.None);

        // Only Apple lyrics that lack the check, the latest first, each once.
        Assert.Equal(["latest", "gone", "older"], asked);
        Assert.Equal("[00:01.00]complete older",
            (await fixture.Store.GetCachedCandidateAsync(Apple, "older"))?.SyncedLyrics);
        Assert.Equal(["gone"], await fixture.Store.GetUncheckedAppleLyricsAsync("#ja-Latn"));
    }

    /// <summary>As much of Apple Music's web API as the provider needs.</summary>
    private sealed class FakeApple : HttpMessageHandler
    {
        private static readonly string DeveloperToken = "eyJhbGciOiJFUzI1NiJ9."
            + Convert.ToBase64String(Encoding.UTF8.GetBytes(
                $$"""{"exp":{{DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds()}}}""")).TrimEnd('=')
            + ".c2lnbmF0dXJl";

        public string AcceptedUserToken { get; init; } = string.Empty;
        public HttpStatusCode SearchStatus { get; init; } = HttpStatusCode.OK;
        public bool IsOffline { get; set; }
        public string PictureAddress { get; init; } = "https://is1-ssl.mzstatic.com/image/{w}x{h}{c}.jpg";
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (IsOffline)
            {
                throw new HttpRequestException("offline");
            }

            Requests.Add(request);
            var path = request.RequestUri!.AbsolutePath;
            var isUserAccepted = !request.Headers.TryGetValues("media-user-token", out var tokens)
                || tokens.Single() == AcceptedUserToken;
            return Task.FromResult(path switch
            {
                "/us/browse" => Text("""<script src="/assets/index~test.js"></script>"""),
                "/assets/index~test.js" => Text($"token=\"{DeveloperToken}\""),
                _ when !isUserAccepted => new HttpResponseMessage(HttpStatusCode.Forbidden),
                "/image/216x216bb.jpg" => Text("picture"),
                "/v1/me/social/profile" => Text(
                    $$$"""{"data":[{"attributes":{"name":"Somebody","artwork":{"url":"{{{PictureAddress}}}"} } } ] }"""),
                "/v1/me/storefront" => Text("""{"data":[{"id":"jp","attributes":{"defaultLanguageTag":"ja"}}]}"""),
                _ when path.EndsWith("/search", StringComparison.Ordinal) =>
                    Text("""{"results":{}}""", SearchStatus),
                _ => Text("{}")
            });
        }

        private static HttpResponseMessage Text(string content, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(content) };
    }
}

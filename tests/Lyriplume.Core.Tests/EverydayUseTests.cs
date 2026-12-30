using System.Net;
using System.Text;
using Lyriplume.Core.Models;
using Lyriplume.Core.Services;

namespace Lyriplume.Core.Tests;

/// <summary>Overlay position, Apple Music sign-in, completing cached lyrics.</summary>
public sealed class EverydayUseTests : IDisposable
{
    private const string Apple = AppleMusicCatalogLyricsProvider.ProviderName;
    private static readonly ScreenArea Main = new(0, 0, 2000, 1000);
    private static readonly ScreenArea MainWorkArea = new(0, 0, 2000, 960);
    private static readonly ScreenArea Right = new(2000, 0, 4000, 1000);
    private readonly string _folder = Directory.CreateTempSubdirectory("lyriplume-everyday-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void TheOverlayReturnsToWhereItWasLeft()
    {
        Assert.Equal((1000, 960 - 38), Resolve(null, Main));
        Assert.Equal((700, 500), Resolve(new OverlayPlacement(700, 500), Main));
        // Partly above or below the screen is fine as long as it can be seen and dragged.
        Assert.Equal((700, 80), Resolve(new OverlayPlacement(700, 80), Main));
        Assert.Equal((1000, 922), Resolve(new OverlayPlacement(700, 20), Main));
        Assert.Equal((1000, 922), Resolve(new OverlayPlacement(-100, 500), Main));
        Assert.Equal((1000, 922), Resolve(new OverlayPlacement(double.NaN, 500), Main));
    }

    [Fact]
    public void NearTheSideOfAScreenTheWidestLineStillFits()
    {
        var corner = new OverlayPlacement(150, 500);
        Assert.Equal((150, 500), Resolve(corner, width: 200, Main));
        Assert.Equal((408, 500), Resolve(corner, width: 800, Main));
        Assert.Equal((1592, 500), Resolve(new OverlayPlacement(1990, 500), width: 800, Main));
        // Wider than the screen: in its middle, and the text is drawn smaller.
        Assert.Equal((1000, 500), Resolve(corner, width: 5000, Main));
        Assert.Equal(1984, OverlayPlacement.Resolve(corner, 5000, 200, Screens(Main), MainWorkArea).AvailableWidth);
    }

    [Fact]
    public void TheMiddleLinesOfTheScreenAttractItLikeMagnets()
    {
        // The middle of the overlay, which is 200 high, on that of the work area.
        const double middle = 960 / 2 + 100;
        var drag = NewDrag();
        Assert.Equal(new OverlayPlacement(960, 300), Settle(drag, 960, 300));
        Assert.Equal(new OverlayPlacement(1000, 300), Settle(drag, 970, 300));
        // It holds on longer than it takes to catch.
        Assert.Equal(new OverlayPlacement(1000, 300), Settle(drag, 1050, 300));
        Assert.Equal(new OverlayPlacement(1060, 300), Settle(drag, 1060, 300));
        Assert.Equal(new OverlayPlacement(1060, 300), drag.Drop());
        Assert.Equal(new OverlayPlacement(1000, middle), Settle(drag, 1020, middle - 30));
        Assert.Equal(new OverlayPlacement(1000, middle, OverlayAlignment.Middle), drag.Drop());
        // The lines of the screen it is on, and none where there is no screen.
        Assert.Equal(new OverlayPlacement(3000, 300), Settle(drag, 3020, 300));
        Assert.Equal(new OverlayPlacement(1000, 5000), Settle(drag, 1000, 5000));

        var free = NewDrag(snaps: false);
        Assert.Equal(new OverlayPlacement(1001, middle), Settle(free, 1001, middle));
        Assert.Equal(new OverlayPlacement(1001, middle), free.Drop());
    }

    [Fact]
    public void ItGlidesToAMiddleLineAndAway()
    {
        var drag = NewDrag();
        Settle(drag, 900, 300);
        var last = 970d;
        // At 60 frames per second, with the pointer standing still.
        for (var frame = 0; frame < 20; frame++)
        {
            var center = Step(970);
            Assert.InRange(center, last, Math.Min(last + 6, 1000));
            last = center;
        }

        Assert.Equal(1000, last, 0.5);
        Assert.InRange(Step(1057), 1000, 1010);
        Assert.InRange(Step(1057), 1002, 1030);
        Assert.Equal(new OverlayPlacement(1057, 300), Settle(drag, 1057, 300));

        // Let go on the way, it still belongs on the line.
        Step(990);
        Assert.Equal(new OverlayPlacement(1000, 300), drag.Drop());

        // On a line from the start it does not move, and without animations it is there at once.
        Assert.Equal(1000, NewDrag().Move(1000, 300, TimeSpan.Zero).Center);
        Assert.Equal(1000, NewDrag(glides: false).Move(980, 300, TimeSpan.Zero).Center);

        double Step(double center) => drag.Move(center, 300, TimeSpan.FromSeconds(1 / 60d)).Center;
    }

    private static OverlayDrag NewDrag(bool snaps = true, bool glides = true) =>
        new(200, [new OverlayScreen(Main, MainWorkArea), new OverlayScreen(Right, Right)], snaps, glides);

    private static OverlayPlacement Settle(OverlayDrag drag, double center, double bottom)
    {
        drag.Move(center, bottom, TimeSpan.Zero);
        return drag.Move(center, bottom, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void WhereItIsDroppedItStaysOnTheNearestScreen()
    {
        Assert.Equal(new OverlayPlacement(700, 500), Drop(700, 500));
        Assert.Equal(new OverlayPlacement(0, 500), Drop(-300, 500));
        Assert.Equal(new OverlayPlacement(700, 60), Drop(700, 10));
        Assert.Equal(new OverlayPlacement(3000, 1140), Drop(3000, 1300));

        static OverlayPlacement Drop(double center, double bottom) =>
            OverlayPlacement.Drop(center, bottom, 200, Screens(Main, Right));
    }

    [Fact]
    public void APositionOnAMissingScreenIsUsedAgainWhenTheScreenIsBack()
    {
        var saved = new OverlayPlacement(2500, 900);
        Assert.Equal((2500, 900), Resolve(saved, Main, Right));
        Assert.Equal((1000, 922), Resolve(saved, Main));
    }

    [Fact]
    public void ItCanBeAlignedWithItsScreen()
    {
        var screens = Screens(Main, Right);
        // From the default position, and clear of the taskbar, which is on every screen.
        Assert.Equal(new OverlayPlacement(1000, 952, OverlayAlignment.Bottom), Align(null, OverlayAlignment.Bottom));
        Assert.Equal(new OverlayPlacement(1000, 208, OverlayAlignment.Top), Align(null, OverlayAlignment.Top));
        // On the screen where it is, and nowhere else from left to right.
        var right = new OverlayPlacement(2300, 500);
        Assert.Equal(new OverlayPlacement(2300, 580, OverlayAlignment.Middle), Align(right, OverlayAlignment.Middle));
        Assert.Equal(new OverlayPlacement(3000, 500), Center(right));
        Assert.Equal(new OverlayPlacement(1000, 922), Center(null));
        // One after the other: in the corner's middle.
        Assert.Equal(new OverlayPlacement(3000, 208, OverlayAlignment.Top), Center(Align(right, OverlayAlignment.Top)));

        OverlayPlacement Align(OverlayPlacement? saved, OverlayAlignment alignment) =>
            OverlayPlacement.Align(saved, alignment, 200, screens, MainWorkArea);
        OverlayPlacement Center(OverlayPlacement? saved) =>
            OverlayPlacement.CenterHorizontally(saved, 200, screens, MainWorkArea);
    }

    [Theory]
    [InlineData(OverlayAlignment.Top, 8)]
    [InlineData(OverlayAlignment.Middle, 330)]
    [InlineData(OverlayAlignment.Bottom, 652)]
    public void AlignedItStaysThereWhateverItsHeight(OverlayAlignment alignment, double top)
    {
        var saved = OverlayPlacement.Align(null, alignment, 200, Screens(Main), MainWorkArea);
        var spot = OverlayPlacement.Resolve(saved, 800, 300, Screens(Main), MainWorkArea);
        Assert.Equal(top, spot.Bottom - 300);
    }

    // With a taskbar of 40 below.
    private static OverlayScreen[] Screens(params ScreenArea[] bounds) =>
        bounds.Select(area => new OverlayScreen(area, area with { Bottom = area.Bottom - 40 })).ToArray();

    private static (double, double) Resolve(OverlayPlacement? saved, params ScreenArea[] screens) =>
        Resolve(saved, 800, screens);

    private static (double, double) Resolve(OverlayPlacement? saved, double width, params ScreenArea[] screens)
    {
        var spot = OverlayPlacement.Resolve(saved, width, 200, Screens(screens), MainWorkArea);
        return (spot.Center, spot.Bottom);
    }

    [Fact]
    public void ThePositionSurvivesARestartAndABrokenFile()
    {
        var path = Path.Combine(_folder, "placement.json");
        Assert.Null(Load());
        new OverlayPlacementStore(path).Save(new OverlayPlacement(12.5, 800));
        Assert.Equal(new OverlayPlacement(12.5, 800), Load());
        new OverlayPlacementStore(path).Save(new OverlayPlacement(12.5, 800, OverlayAlignment.Middle));
        Assert.Equal(new OverlayPlacement(12.5, 800, OverlayAlignment.Middle), Load());

        File.WriteAllText(path, "{ broken");
        Assert.Null(Load());
        new OverlayPlacementStore(path).Save(null);
        Assert.False(File.Exists(path));

        // Until version 1.12: the left edge, and a width set by the user. That width is
        // gone from the settings by the next start.
        File.WriteAllText(path, """{"Left":578,"Bottom":866}""");
        Assert.Equal(new OverlayPlacement(1028, 866), Load(formerWidth: 900));
        Assert.Equal(new OverlayPlacement(1028, 866), Load(formerWidth: 720));

        OverlayPlacement? Load(double formerWidth = 0) => new OverlayPlacementStore(path).Load(() => formerWidth);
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

using System.Text.Json;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PlasmaRemote.Tests;

// Every request here must be rejected before anything runs on the desktop (or go to a fake socket).
public class ApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    HttpClient Client(string? origin = "http://localhost")
    {
        var client = factory.CreateClient();
        if (origin != null) client.DefaultRequestHeaders.Add("Origin", origin);
        return client;
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("https://evil.tail1234.ts.net")]
    [InlineData("null")]
    [InlineData(null)]
    public async Task PostFromAnotherOriginIsForbidden(string? origin) =>
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(origin).PostAsync("/shortcuts/nope", null)).StatusCode);

    [Fact]
    public async Task UnknownHostIsRejected()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/nope") { Headers = { Host = "evil.example" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("not-a-guid/activate")]
    [InlineData("x%22);callDBus(%22a%22);(%22/maximize")]
    [InlineData("not-a-guid/move/DP-1")]
    public async Task WindowIdMustBeAGuid(string path) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().PostAsync($"/windows/{path}", null)).StatusCode);

    [Theory]
    [InlineData("close")]
    [InlineData("w.closeWindow()")]
    public async Task UnknownWindowActionIsNotFound(string action) =>
        Assert.Equal(HttpStatusCode.NotFound, (await Client().PostAsync($"/windows/{Guid.NewGuid()}/{action}", null)).StatusCode);

    [Fact]
    public async Task UnknownShortcutIsNotFound() =>
        Assert.Equal(HttpStatusCode.NotFound, (await Client().PostAsync("/shortcuts/rm -rf", null)).StatusCode);

    [Fact]
    public async Task UnknownRotationIsRejected() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().PostAsync("/outputs/DP-1/rotate/sideways", null)).StatusCode);

    [Fact]
    public async Task UnknownKeyIsRejected() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().PostAsJsonAsync("/keys", new[] { "ctrl", "; rm" })).StatusCode);

    [Fact]
    public void KeysPressInOrderAndReleaseInReverse() =>
        Assert.Equal(["29:1", "46:1", "46:0", "29:0"], Keys.ToArgs(["ctrl", "c"])!);

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData(null)]
    public async Task PointerSocketFromAnotherOriginIsForbidden(string? origin)
    {
        var client = factory.Server.CreateWebSocketClient();
        if (origin != null) client.ConfigureRequest = r => r.Headers.Origin = origin;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ConnectAsync(new Uri("ws://localhost/pointer"), default));
        Assert.Contains("403", error.Message);
    }

    [Fact]
    public void PointerMessagesBecomeInputEvents()
    {
        Assert.Equal([new(2, 0, 5), new(2, 1, -3), new(0, 0, 0)], Pointer.Parse("move 5 -3")!);
        Assert.Equal([new(2, 8, -1), new(0, 0, 0)], Pointer.Parse("scroll -1")!);
        Assert.Equal([new(1, 0x113, 1), new(0, 0, 0), new(1, 0x113, 0), new(0, 0, 0)], Pointer.Parse("click back")!);
        Assert.Equal([new(1, 0x110, 1), new(0, 0, 0)], Pointer.Parse("down left")!);
        Assert.Equal([new(1, 0x110, 0), new(0, 0, 0)], Pointer.Parse("up left")!);
    }

    [Fact]
    public async Task DroppedConnectionReleasesAHeldButton()
    {
        // A fake ydotoold socket: nothing reaches the desktop.
        var path = Path.Combine(Path.GetTempPath(), $"ydotool-test-{Guid.NewGuid():N}");
        using var fake = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        fake.Bind(new UnixDomainSocketEndPoint(path));
        Environment.SetEnvironmentVariable("YDOTOOL_SOCKET", path);
        try
        {
            var client = factory.Server.CreateWebSocketClient();
            client.ConfigureRequest = r => r.Headers.Origin = "http://localhost";
            var ws = await client.ConnectAsync(new Uri("ws://localhost/pointer"), default);
            await ws.SendAsync("down left"u8.ToArray(), WebSocketMessageType.Text, true, default);
            ws.Abort(); // the phone vanishes mid-drag

            var received = new List<(int Code, int Value)>();
            var buffer = new byte[24];
            fake.ReceiveTimeout = 2000;
            while (received.Count < 4)
            {
                Assert.Equal(24, fake.Receive(buffer)); // throws after 2 s if the release never comes
                received.Add((BitConverter.ToUInt16(buffer, 18), BitConverter.ToInt32(buffer, 20)));
            }
            Assert.Equal([(0x110, 1), (0, 0), (0x110, 0), (0, 0)], received);
        }
        finally
        {
            Environment.SetEnvironmentVariable("YDOTOOL_SOCKET", null);
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("move 5")]
    [InlineData("move 5 9999")]
    [InlineData("move 1.5 2")]
    [InlineData("click power")]
    [InlineData("click middle")]
    [InlineData("down power")]
    [InlineData("up")]
    [InlineData("scroll 0 -1")]
    [InlineData("key 29")]
    [InlineData("")]
    public void BadPointerMessagesAreRefused(string message) => Assert.Null(Pointer.Parse(message));

    [Fact]
    public void InputEventsAreEncodedAsLinuxStructs() =>
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 1, 0, 0xFD, 0xFF, 0xFF, 0xFF],
            Pointer.Encode(new(2, 1, -3)));

    [Theory]
    [InlineData]
    [InlineData("ctrl", "C")]
    [InlineData("ctrl", null)]
    [InlineData("a", "b", "c", "d", "e", "f", "g")]
    public void InvalidKeyListsAreRefused(params string?[] keys) => Assert.Null(Keys.ToArgs(keys!));

    // Key codes pressed in order (down only), to read chords at a glance.
    static int[] Downs(string text) => [.. Typing.ToEvents(text, out _)!.SelectMany(c => c).Where(e => e.Type == 1 && e.Value == 1).Select(e => (int)e.Code)];

    [Fact]
    public void TextBecomesKeyChordsForTheUsAltIntlLayout()
    {
        Assert.Equal([30], Downs("a"));
        Assert.Equal([42, 30], Downs("A"));                 // Shift+a
        Assert.Equal([40, 30], Downs("á"));                 // dead acute, then a
        Assert.Equal([40, 30], Downs("a\u0301"));          // same, from a phone that sends a combining accent
        Assert.Equal([42, 41, 49], Downs("ñ"));             // dead tilde (Shift+`), then n
        Assert.Equal([100, 40], Downs("'"));                // AltGr+', since plain ' is a dead key here
        Assert.Equal([42, 3, 57, 42, 53], Downs("@ ?"));
        // Every key goes down and back up, each step followed by a sync.
        Assert.Equal([new(1, 42, 1), new(0, 0, 0), new(1, 30, 1), new(0, 0, 0), new(1, 30, 0), new(0, 0, 0), new(1, 42, 0), new(0, 0, 0)],
            Typing.ToEvents("A", out _)!.Single());
    }

    [Theory]
    [InlineData("¿qué?", "¿")]
    [InlineData("hola 👋", "👋")]
    [InlineData("😀😃😀", "😀😃")]
    [InlineData("", "")]
    public void TextWithoutKeysIsRefused(string text, string unsupported)
    {
        Assert.Null(Typing.ToEvents(text, out var found));
        Assert.Equal(unsupported, found);
    }

    [Fact]
    public void LongTextIsRefused() => Assert.Null(Typing.ToEvents(new string('a', 1001), out _));

    [Fact]
    public async Task TypeRefusesTextWithoutKeysBeforeTyping()
    {
        var res = await Client().PostAsJsonAsync("/type", "¡hola!");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("¡", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unsupported").GetString());
    }

    static (string, string, IDictionary<string, object>) Player(string status, string? title, params string[] artists) =>
        Named("org.mpris.MediaPlayer2.vlc", status, title, artists);

    static (string, string, IDictionary<string, object>) Named(string name, string status, string? title, params string[] artists)
    {
        var metadata = new Dictionary<string, object> { ["xesam:artist"] = artists };
        if (title != null) metadata["xesam:title"] = title;
        return (name, status, metadata);
    }

    [Fact]
    public void MediaShowsThePlayingPlayerFirst()
    {
        Assert.Equal(new Media.NowPlaying("B", "Y, Z", true),
            Media.Pick([Player("Paused", "A", "X"), Player("Playing", "B", "Y", "Z"), Player("Stopped", "C")]));
        Assert.Equal(new Media.NowPlaying("A", "X", false), Media.Pick([Player("Stopped", "C"), Player("Paused", "A", "X")]));
    }

    [Fact]
    public void MediaIsEmptyWithoutATitledPlayer()
    {
        Assert.Null(Media.Pick([]));
        Assert.Null(Media.Pick([Player("Stopped", "C"), Player("Playing", null), Player("Playing", "")]));
        Assert.Equal("", Media.Pick([("vlc", "Playing", new Dictionary<string, object> { ["xesam:title"] = "T" })])!.Artist);
    }

    [Fact]
    public void MediaPrefersPlasmaBrowserIntegrationOverTheSameTabFromTheBrowser()
    {
        var raw = Named("org.mpris.MediaPlayer2.chromium.instance2091", "Paused", "(23) Video - YouTube");
        var clean = Named("org.mpris.MediaPlayer2.plasma-browser-integration", "Paused", "Video", "Channel");
        Assert.Equal(new Media.NowPlaying("Video", "Channel", false), Media.Pick([raw, clean]));
        // Still, another browser that is playing beats a paused tab.
        var playing = Named("org.mpris.MediaPlayer2.chromium.instance7", "Playing", "Song");
        Assert.Equal("Song", Media.Pick([clean, playing])!.Title);
    }

    [Theory]
    [InlineData("..%2F..%2Fetc%2Fpasswd")]
    [InlineData(".hidden")]
    [InlineData("a%20b")]
    public async Task IconNamesThatAreNotAppIdsAreRejected(string app) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().GetAsync($"/icons/{app}")).StatusCode);

    [Fact]
    public void AppIdsAreAccepted()
    {
        Assert.True(Icons.IsAppName("com.microsoft.VSCode"));
        Assert.True(Icons.IsAppName("chrome-abc_Default"));
        Assert.False(Icons.IsAppName("../x"));
        Assert.False(Icons.IsAppName(""));
    }

    [Fact]
    public void DesktopFileIconComesFromTheMainGroupOnly() =>
        Assert.Equal("vscode", Icons.IconName("[Desktop Entry]\nName=Code\nIcon=vscode\n[Desktop Action new]\nIcon=other\n"));

    [Fact]
    public void DesktopFileWithoutAnIconHasNone()
    {
        Assert.Null(Icons.IconName("[Desktop Action new]\nIcon=other\n[Desktop Entry]\nName=Code\n"));
        Assert.Null(Icons.IconName("[Desktop Entry]\nIcon=\n"));
    }

    [Fact]
    public void SvgBeatsTheBiggestPngWhichBeatsSmallerOnes()
    {
        Assert.True(Icons.Score("/usr/share/icons/hicolor/scalable/apps/a.svg") > Icons.Score("/usr/share/icons/hicolor/256x256/apps/a.png"));
        Assert.True(Icons.Score("/usr/share/icons/hicolor/256x256/apps/a.png") > Icons.Score("/usr/share/icons/breeze/apps/48/a.png"));
        Assert.Equal(48, Icons.Score("/usr/share/icons/breeze/apps/48/a.png"));
    }
}

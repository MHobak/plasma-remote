using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PlasmaRemote.Tests;

// Every request here must be rejected before anything runs on the desktop.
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
    [InlineData("not-a-guid")]
    [InlineData("x%22);callDBus(%22a%22);(%22")]
    public async Task WindowIdMustBeAGuid(string id) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().PostAsync($"/windows/{id}/activate", null)).StatusCode);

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
    [InlineData]
    [InlineData("ctrl", "C")]
    [InlineData("ctrl", null)]
    [InlineData("a", "b", "c", "d", "e", "f", "g")]
    public void InvalidKeyListsAreRefused(params string?[] keys) => Assert.Null(Keys.ToArgs(keys!));
}

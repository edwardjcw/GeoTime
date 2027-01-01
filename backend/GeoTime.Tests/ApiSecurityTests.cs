using System.Net;
using System.Net.Http.Json;
using GeoTime.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace GeoTime.Tests;

/// <summary>Only pages from this machine may use the API (CORS, CSRF, WebSocket hijacking, DNS rebinding).</summary>
public class ApiSecurityTests(WebApplicationFactory<GeoTime.Api.Program> factory)
    : IClassFixture<WebApplicationFactory<GeoTime.Api.Program>>
{
    private const string EvilOrigin = "https://evil.example";

    [Theory]
    [InlineData("http://localhost:5173", true)]
    [InlineData("http://127.0.0.1:4173", true)]
    [InlineData("https://[::1]:8443", true)]
    [InlineData("https://geotime.example", true)] // configured below
    [InlineData("https://evil.example", false)]
    [InlineData("http://localhost.evil.example", false)]
    [InlineData("http://localhost@evil.example", false)]
    [InlineData("file://localhost", false)]
    [InlineData("null", false)]
    [InlineData("", false)]
    public void OriginPolicy_AllowsLoopbackAndConfiguredOrigins(string origin, bool allowed)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["GeoTime:AllowedOrigins:0"] = "https://geotime.example/",
            })
            .Build();
        Assert.Equal(allowed, new LocalOriginPolicy(config).IsAllowed(origin));
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client, HttpMethod method, string path, string? origin, string? host = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (method == HttpMethod.Post) request.Content = JsonContent.Create(new { enabled = true });
        if (origin != null) request.Headers.Add("Origin", origin);
        if (host != null) request.Headers.Host = host;
        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.OK)] // not a browser, e.g. Unreal
    [InlineData("http://localhost:5173", HttpStatusCode.OK)]
    [InlineData(EvilOrigin, HttpStatusCode.Forbidden)]
    [InlineData("null", HttpStatusCode.Forbidden)]
    public async Task StateChangingRequest_IsRefusedFromOtherOrigins(string? origin, HttpStatusCode expected)
    {
        using var client = factory.CreateClient();
        var response = await Send(client, HttpMethod.Post, "/api/simulation/adaptive-resolution", origin);
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task CorsHeaders_AreSentToLocalPagesOnly()
    {
        using var client = factory.CreateClient();

        var local = await Send(client, HttpMethod.Get, "/api/simulation/time", "http://127.0.0.1:4173");
        Assert.Equal("http://127.0.0.1:4173", local.Headers.GetValues("Access-Control-Allow-Origin").Single());

        var evil = await Send(client, HttpMethod.Get, "/api/simulation/time", EvilOrigin);
        Assert.False(evil.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("http://localhost:5173", true)]
    [InlineData(EvilOrigin, false)]
    public async Task HubWebSocket_IsRefusedFromOtherOrigins(string origin, bool allowed)
    {
        var sockets = factory.Server.CreateWebSocketClient();
        sockets.ConfigureRequest = request => request.Headers.Origin = origin;
        var connect = sockets.ConnectAsync(new Uri("ws://localhost/hubs/simulation"), CancellationToken.None);
        if (allowed)
        {
            using var socket = await connect;
            Assert.Equal(System.Net.WebSockets.WebSocketState.Open, socket.State);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => connect);
        }
    }

    [Theory]
    [InlineData("localhost:5000", HttpStatusCode.OK)]
    [InlineData("127.0.0.1:5000", HttpStatusCode.OK)]
    [InlineData("[::1]:5000", HttpStatusCode.OK)]
    [InlineData("evil.example", HttpStatusCode.BadRequest)]
    public async Task HostHeader_MustBeLoopback(string host, HttpStatusCode expected)
    {
        using var client = factory.CreateClient();
        var response = await Send(client, HttpMethod.Get, "/api/simulation/time", null, host);
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task HostHeader_IsCheckedWithoutAppSettings()
    {
        // As when started from another directory: appsettings.json is not found there.
        var emptyDir = Directory.CreateTempSubdirectory("geotime-root-").FullName;
        try
        {
            using var other  = factory.WithWebHostBuilder(b => b.UseContentRoot(emptyDir));
            using var client = other.CreateClient();
            var response = await Send(client, HttpMethod.Get, "/api/simulation/time", null, "evil.example");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            Directory.Delete(emptyDir, recursive: true);
        }
    }
}

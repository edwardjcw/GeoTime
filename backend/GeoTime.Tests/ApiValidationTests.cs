using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GeoTime.Api;
using GeoTime.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace GeoTime.Tests;

/// <summary>Requests with unusable numbers are refused instead of corrupting the simulation.</summary>
public sealed class ApiValidationTests : IDisposable
{
    private readonly WebApplicationFactory<GeoTime.Api.Program> _factory =
        new WebApplicationFactory<GeoTime.Api.Program>().WithWebHostBuilder(b =>
            b.ConfigureServices(s => s.AddSingleton(_ => new SimulationOrchestrator(16))));

    public void Dispose() => _factory.Dispose();

    [Theory]
    [InlineData("/api/simulation/advance", """{ "deltaMa": 0 }""")]
    [InlineData("/api/simulation/advance", """{ "deltaMa": -1 }""")]
    [InlineData("/api/simulation/advance", """{ "deltaMa": 1e999 }""")]
    [InlineData("/api/simulation/advance", """{ "deltaMa": "NaN" }""")]
    [InlineData("/api/simulation/advance", "{}")]
    [InlineData("/api/planet/generate", """{ "seed": 1, "plateTectonicsOnsetGa": 1e999 }""")]
    [InlineData("/api/snapshots/restore", """{ "targetTimeMa": 1e999 }""")]
    [InlineData("/api/crosssection", "{}")]
    [InlineData("/api/crosssection", """{ "points": [null, null] }""")]
    [InlineData("/api/crosssection", """{ "points": [{ "lat": 0, "lon": 0 }] }""")]
    [InlineData("/api/crosssection", """{ "points": [{ "lat": 0, "lon": 1e999 }, { "lat": 1, "lon": 1 }] }""")]
    [InlineData("/api/crosssection", """{ "points": [{ "lat": 91, "lon": 0 }, { "lat": 1, "lon": 1 }] }""")]
    public async Task UnusableInput_ReturnsBadRequest(string path, string body)
    {
        using var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var response = await client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("67108864/0/0")] // times 64 this overflows to 0
    [InlineData("-1/0/0")]
    public async Task TerrainTile_OutOfRange_ReturnsBadRequest(string tile)
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync($"/api/unreal/terrain-tile/{tile}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Advance_VeryLongStep_IsCapped()
    {
        using var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });
        var sim    = _factory.Services.GetRequiredService<SimulationOrchestrator>();
        var before = sim.GetCurrentTime();

        var response = await client.PostAsJsonAsync("/api/simulation/advance", new { deltaMa = 1e6 });
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(RequestLimits.MaxDeltaMa, json.GetProperty("deltaMa").GetDouble());
        Assert.Equal(before + RequestLimits.MaxDeltaMa, sim.GetCurrentTime(), 6);
    }

    [Theory]
    [InlineData(-1.0, 1)]
    [InlineData(1.0, 0)]
    [InlineData(1.0, RequestLimits.MaxSteps + 1)]
    public async Task HubAdvance_UnusableInput_Throws(double deltaMa, int steps)
    {
        var server = _factory.Server;
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();
        await connection.StartAsync();

        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("AdvanceSimulation", deltaMa, steps));
    }
}

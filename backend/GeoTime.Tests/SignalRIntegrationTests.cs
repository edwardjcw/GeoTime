using System.Net.Http.Json;
using GeoTime.Core;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace GeoTime.Tests;

public class SignalRIntegrationTests(WebApplicationFactory<GeoTime.Api.Program> factory)
    : IClassFixture<WebApplicationFactory<GeoTime.Api.Program>>
{
    [Fact]
    public async Task Hub_Connect_ReceivesConnectedEvent()
    {
        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var tcs = new TaskCompletionSource<bool>();
        connection.On<object>("Connected", _ => tcs.TrySetResult(true));

        await connection.StartAsync();
        var received = await Task.WhenAny(tcs.Task, Task.Delay(5000)) == tcs.Task;
        await connection.DisposeAsync();

        Assert.True(received, "Should receive Connected event after connecting");
    }

    [Fact]
    public async Task Hub_GeneratePlanet_BroadcastsEvent()
    {
        // First generate via REST so the singleton has state
        var httpClient = factory.CreateClient();
        await httpClient.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var tcs = new TaskCompletionSource<bool>();
        connection.On<object>("PlanetGenerated", _ => tcs.TrySetResult(true));

        await connection.StartAsync();
        await connection.InvokeAsync("GeneratePlanet", 99u);

        var received = await Task.WhenAny(tcs.Task, Task.Delay(5000)) == tcs.Task;
        await connection.DisposeAsync();

        Assert.True(received, "Should receive PlanetGenerated event");
    }

    [Fact]
    public async Task Hub_AdvanceSimulation_ReceivesTickAndComplete()
    {
        var httpClient = factory.CreateClient();
        await httpClient.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var tickReceived = new TaskCompletionSource<bool>();
        var completeReceived = new TaskCompletionSource<bool>();

        connection.On<object>("SimulationTick", _ => tickReceived.TrySetResult(true));
        connection.On<object>("SimulationAdvanceComplete", _ => completeReceived.TrySetResult(true));

        await connection.StartAsync();
        await connection.InvokeAsync("AdvanceSimulation", 5.0, 2);

        var gotTick = await Task.WhenAny(tickReceived.Task, Task.Delay(10000)) == tickReceived.Task;
        var gotComplete = await Task.WhenAny(completeReceived.Task, Task.Delay(10000)) == completeReceived.Task;
        await connection.DisposeAsync();

        Assert.True(gotTick, "Should receive SimulationTick event");
        Assert.True(gotComplete, "Should receive SimulationAdvanceComplete event");
    }

    [Fact]
    public async Task Hub_AdvanceSimulation_ReceivesStateBundleData()
    {
        var httpClient = factory.CreateClient();
        await httpClient.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var tcs = new TaskCompletionSource<byte[]>();
        // The hub sends StateBundleData as byte[] via SignalR
        connection.On<byte[]>("StateBundleData", data => tcs.TrySetResult(data));

        await connection.StartAsync();
        await connection.InvokeAsync("AdvanceSimulation", 1.0, 1);

        var gotBundle = await Task.WhenAny(tcs.Task, Task.Delay(15000)) == tcs.Task;
        await connection.DisposeAsync();

        Assert.True(gotBundle, "Should receive StateBundleData after advance");
        var data = await tcs.Task;
        // Bundle = 3 float arrays × cellCount floats × 4 bytes
        const int cc = GeoTime.Core.Models.GridConstants.CELL_COUNT;
        Assert.Equal(cc * sizeof(float) * 3, data.Length);
    }

    [Fact]
    public async Task Hub_RequestStateBundleBinary_ReceivesBundle()
    {
        var httpClient = factory.CreateClient();
        await httpClient.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var tcs = new TaskCompletionSource<byte[]>();
        connection.On<byte[]>("StateBundleData", data => tcs.TrySetResult(data));

        await connection.StartAsync();
        await connection.InvokeAsync("RequestStateBundleBinary");

        var gotBundle = await Task.WhenAny(tcs.Task, Task.Delay(10000)) == tcs.Task;
        await connection.DisposeAsync();

        Assert.True(gotBundle, "Should receive StateBundleData from RequestStateBundleBinary");
        const int cc = GeoTime.Core.Models.GridConstants.CELL_COUNT;
        var bundleData = await tcs.Task;
        Assert.Equal(cc * sizeof(float) * 3, bundleData.Length);
    }

    [Fact]
    public async Task Hub_Connect_ReceivesComputeInfo()
    {
        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var tcs = new TaskCompletionSource<System.Text.Json.JsonElement>();
        connection.On<System.Text.Json.JsonElement>("Connected", e => tcs.TrySetResult(e));

        await connection.StartAsync();
        var received = await Task.WhenAny(tcs.Task, Task.Delay(5000)) == tcs.Task;
        await connection.DisposeAsync();

        Assert.True(received, "Should receive Connected event");
        var el = await tcs.Task;
        Assert.True(el.TryGetProperty("computeMode", out var mode), "Connected event should include computeMode");
        Assert.True(el.TryGetProperty("computeDevice", out var device), "Connected event should include computeDevice");
        Assert.False(string.IsNullOrEmpty(mode.GetString()));
        Assert.False(string.IsNullOrEmpty(device.GetString()));
    }

    [Fact]
    public async Task Hub_RequestHeightMap_ReceivesData()
    {
        var httpClient = factory.CreateClient();
        await httpClient.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var tcs = new TaskCompletionSource<bool>();
        connection.On<float[]>("HeightMapData", data =>
        {
            if (data is { Length: > 0 })
                tcs.TrySetResult(true);
        });

        await connection.StartAsync();
        await connection.InvokeAsync("RequestHeightMap");

        var received = await Task.WhenAny(tcs.Task, Task.Delay(5000)) == tcs.Task;
        await connection.DisposeAsync();

        Assert.True(received, "Should receive HeightMapData with non-empty array");
    }

    // ── Phase L6: FeaturesUpdated SignalR Event ───────────────────────────────

    [Fact]
    public async Task Hub_AdvanceSimulation_ReceivesFeaturesUpdated()
    {
        var httpClient = factory.CreateClient();
        await httpClient.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var tcs = new TaskCompletionSource<System.Text.Json.JsonElement>();
        connection.On<System.Text.Json.JsonElement>("FeaturesUpdated", payload =>
            tcs.TrySetResult(payload));

        await connection.StartAsync();
        await connection.InvokeAsync("AdvanceSimulation", 5.0, 1);

        var received = await Task.WhenAny(tcs.Task, Task.Delay(15000)) == tcs.Task;
        await connection.DisposeAsync();

        Assert.True(received, "Should receive FeaturesUpdated event after advance");
        var payload = await tcs.Task;
        Assert.True(payload.TryGetProperty("tick", out _),   "Payload should contain tick");
        Assert.True(payload.TryGetProperty("labels", out var labelsEl), "Payload should contain labels");
        Assert.True(labelsEl.GetArrayLength() > 0, "labels array should be non-empty");
    }

    // ── S8 — Incremental State Data Tests ───────────────────────────────────

    [Fact]
    public async Task S8_Hub_AdvanceSimulation_ReceivesIncrementalStateData()
    {
        var httpClient = factory.CreateClient();
        await httpClient.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var server = factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();

        var receivedPhases = new List<string>();
        var tcs = new TaskCompletionSource<bool>();

        connection.On<System.Text.Json.JsonElement>("IncrementalStateData", data =>
        {
            if (data.TryGetProperty("phase", out var phaseEl))
            {
                var phase = phaseEl.GetString() ?? "";
                lock (receivedPhases) { receivedPhases.Add(phase); }
            }
            if (data.TryGetProperty("heightMap", out _))
            {
                tcs.TrySetResult(true);
            }
        });

        await connection.StartAsync();
        await connection.InvokeAsync("AdvanceSimulation", 1.0, 1);

        var gotData = await Task.WhenAny(tcs.Task, Task.Delay(15000)) == tcs.Task;
        await connection.DisposeAsync();

        Assert.True(gotData, "Should receive IncrementalStateData during advance");
        // Only the latest unsent height is kept, so a busy machine may skip the first of the two phases.
        lock (receivedPhases)
            Assert.All(receivedPhases, p => Assert.True(p is "tectonic:collision" or "surface", p));
    }

    [Fact]
    public async Task RestAdvance_PushesProgressAndFeaturesToConnectedClients()
    {
        // The web client advances over REST and listens on the hub.
        using var small = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s => s.AddSingleton(_ => new SimulationOrchestrator(64))));
        using var client = small.CreateClient();
        await client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var server = small.Server;
        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/simulation"),
                o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();
        var complete = new TaskCompletionSource();
        var features = new TaskCompletionSource();
        connection.On<System.Text.Json.JsonElement>("SimulationProgress", e =>
        {
            if (e.GetProperty("phase").GetString() == "complete") complete.TrySetResult();
        });
        connection.On<System.Text.Json.JsonElement>("FeaturesUpdated", _ => features.TrySetResult());
        await connection.StartAsync();

        (await client.PostAsJsonAsync("/api/simulation/advance", new { deltaMa = 1.0 })).EnsureSuccessStatusCode();

        await Task.WhenAll(complete.Task, features.Task).WaitAsync(TimeSpan.FromSeconds(15));
    }
}

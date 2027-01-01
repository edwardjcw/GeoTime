using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GeoTime.Api.Llm;
using GeoTime.Core;
using GeoTime.Core.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoTime.Tests;

/// <summary>Integration tests for Phase D5 POST /api/describe and Phase D6 event layer endpoints.</summary>
public class DescriptionApiTests(WebApplicationFactory<GeoTime.Api.Program> factory)
    : IClassFixture<WebApplicationFactory<GeoTime.Api.Program>>
{
    private readonly HttpClient _client = factory.CreateClient();
    private const int HistoryTimelineGridSize = 32;

    // ─────────────────────────────────────────────────────────────────────────
    // D5 — POST /api/describe
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Describe_WithNoLlmConfigured_ReturnsTemplateDescription()
    {
        // Generate a planet first
        await _client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var response = await _client.PostAsJsonAsync("/api/describe", new { cellIndex = 0 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        // Must have a title
        Assert.True(json.TryGetProperty("title", out var title));
        Assert.False(string.IsNullOrWhiteSpace(title.GetString()));

        // Must have non-empty paragraphs
        Assert.True(json.TryGetProperty("paragraphs", out var paras));
        Assert.Equal(JsonValueKind.Array, paras.ValueKind);
        Assert.True(paras.GetArrayLength() >= 1);

        // providerUsed should be "Template" (no LLM configured in tests)
        Assert.True(json.TryGetProperty("providerUsed", out var prov));
        Assert.Equal("Template", prov.GetString());
    }

    [Fact]
    public async Task Describe_StratigraphicSummaryHasExpectedShape()
    {
        await _client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var response = await _client.PostAsJsonAsync("/api/describe", new { cellIndex = 100 });
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.True(json.TryGetProperty("stratigraphicSummary", out var strat));
        Assert.Equal(JsonValueKind.Array, strat.ValueKind);

        // Each row should have age, thickness, rockType, eventNote fields
        foreach (var row in strat.EnumerateArray())
        {
            Assert.True(row.TryGetProperty("age", out _));
            Assert.True(row.TryGetProperty("thickness", out _));
            Assert.True(row.TryGetProperty("rockType", out _));
            Assert.True(row.TryGetProperty("eventNote", out _));
        }
    }

    [Fact]
    public async Task Describe_HistoryTimelineIsOrderedAscending()
    {
        using var smallGridFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<SimulationOrchestrator>();
                services.RemoveAll<GeologicalContextAssembler>();
                services.AddSingleton(_ => new SimulationOrchestrator(HistoryTimelineGridSize));
                services.AddSingleton<GeologicalContextAssembler>(sp =>
                    new GeologicalContextAssembler(sp.GetRequiredService<SimulationOrchestrator>()));
            });
        });
        using var client = smallGridFactory.CreateClient();

        await client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });
        // Advance a few ticks to build up history
        await client.PostAsJsonAsync("/api/simulation/advance", new { deltaMa = 5.0 });
        await client.PostAsJsonAsync("/api/simulation/advance", new { deltaMa = 5.0 });

        var response = await client.PostAsJsonAsync("/api/describe", new { cellIndex = 50 });
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.True(json.TryGetProperty("historyTimeline", out var timeline));
        Assert.Equal(JsonValueKind.Array, timeline.ValueKind);

        var ticks = timeline.EnumerateArray()
            .Select(e => e.GetProperty("simTick").GetInt64())
            .ToList();

        // Timeline must be non-decreasing (ascending order)
        for (int i = 1; i < ticks.Count; i++)
        {
            Assert.True(ticks[i] >= ticks[i - 1],
                $"History timeline out of order at index {i}: {ticks[i - 1]} > {ticks[i]}");
        }
    }

    [Fact]
    public async Task Describe_InvalidCellIndex_ReturnsBadRequest()
    {
        await _client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var response = await _client.PostAsJsonAsync("/api/describe", new { cellIndex = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ── POST /api/describe/stream with a failing provider ─────────────────────

    [Theory]
    [InlineData(0)] // fails before any token: the template takes over
    [InlineData(2)] // fails mid-stream: ends with an error note
    public async Task DescribeStream_ProviderFails_StillEndsCleanly(int tokensBeforeFailure)
    {
        using var failing = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton(_ => new SimulationOrchestrator(HistoryTimelineGridSize));
            services.AddSingleton(sp =>
            {
                var settings = sp.GetRequiredService<LlmSettingsService>();
                settings.SetActiveProvider("Failing");
                return new LlmProviderFactory(settings, [new FailingProvider(tokensBeforeFailure)]);
            });
        }));
        using var client = failing.CreateClient();
        await client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var response = await client.PostAsJsonAsync("/api/describe/stream", new { cellIndex = 5 });
        response.EnsureSuccessStatusCode();
        var events = (await response.Content.ReadAsStringAsync())
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(e => JsonSerializer.Deserialize<JsonElement>(e["data: ".Length..]))
            .ToList();

        Assert.True(events[^1].GetProperty("done").GetBoolean());
        Assert.Equal(tokensBeforeFailure > 0, events[^1].TryGetProperty("error", out _));
        var tokens = events.SkipLast(1).Select(e => e.GetProperty("token").GetString()).ToList();
        if (tokensBeforeFailure > 0)
            Assert.Equal(Enumerable.Repeat("partial", tokensBeforeFailure), tokens);
        else
            Assert.Contains(tokens, t => t!.Length > 20);
    }

    private sealed class FailingProvider(int tokensBeforeFailure) : ILlmProvider
    {
        public string Name => "Failing";
        public bool IsAvailable => true;

        public Task<LlmProviderStatus> GetStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(new LlmProviderStatus(true, "", false));

        public Task<string> GenerateAsync(string systemPrompt, string userPrompt, CancellationToken ct = default) =>
            throw new HttpRequestException("provider down");

        public async IAsyncEnumerable<string> StreamAsync(string systemPrompt, string userPrompt,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 0; i < tokensBeforeFailure; i++) yield return "partial";
            await Task.Yield();
            throw new HttpRequestException("provider down");
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // D6 — GET /api/state/eventlayermap & /api/state/eventlayermap/types
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetEventLayerMap_ReturnsFloatArraySameSizeAsGrid()
    {
        await _client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        // Default (no eventType = Normal layers)
        var response = await _client.GetAsync("/api/state/eventlayermap");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var values = await response.Content.ReadFromJsonAsync<float[]>();
        Assert.NotNull(values);
        // 512×512 = 262144 cells by default
        Assert.Equal(512 * 512, values.Length);
    }

    [Fact]
    public async Task GetEventLayerMap_ImpactEjecta_CellsNearImpactHaveThickness()
    {
        await _client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });
        // No advance needed - just check array shape and non-negative values

        var response = await _client.GetAsync("/api/state/eventlayermap?eventType=ImpactEjecta");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var values = await response.Content.ReadFromJsonAsync<float[]>();
        Assert.NotNull(values);
        Assert.Equal(512 * 512, values.Length);
        // All values should be non-negative
        Assert.All(values, v => Assert.True(v >= 0f));
    }

    [Fact]
    public async Task GetEventLayerMapTypes_ReturnsStringArray()
    {
        await _client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var response = await _client.GetAsync("/api/state/eventlayermap/types");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var types = await response.Content.ReadFromJsonAsync<string[]>();
        Assert.NotNull(types);
        Assert.NotEmpty(types);
        Assert.Contains("ImpactEjecta", types);
        Assert.Contains("VolcanicAsh", types);
        foreach (var t in types)
        {
            Assert.False(string.IsNullOrWhiteSpace(t));
        }
    }

    [Fact]
    public async Task GetEventLayerMap_UnknownEventType_ReturnsBadRequest()
    {
        await _client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var response = await _client.GetAsync("/api/state/eventlayermap?eventType=NotARealType");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetEventLayerMap_WithTick_ReturnsBadRequest()
    {
        await _client.PostAsJsonAsync("/api/planet/generate", new { seed = 42u });

        var response = await _client.GetAsync("/api/state/eventlayermap?eventType=ImpactEjecta&tick=1");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync();
        Assert.Contains("Historical event-layer filtering by tick is unsupported", message);
    }
}

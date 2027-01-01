using System.Text.Json;
using GeoTime.Api;
using Microsoft.AspNetCore.SignalR;

namespace GeoTime.Tests;

/// <summary>Mid-tick updates must never make the simulation wait for a client.</summary>
public class SimulationPushQueueTests
{
    [Fact]
    public async Task SlowClient_DoesNotBlockPosting_AndGetsOnlyTheLatestHeight()
    {
        var client = new BlockedClient();
        await using var queue = new SimulationPushQueue(client);

        queue.Post("SimulationProgress", new { phase = "first" });
        await client.FirstSend.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The client is stuck on the first message; these calls return at once regardless.
        var map = new[] { 1f, 2f };
        for (var i = 0; i < 1000; i++)
        {
            map[0] = i;
            queue.PostHeight($"tick {i}", map);
        }
        map[0] = -1; // the queue holds a copy

        client.Release.SetResult();
        await queue.DisposeAsync();

        var height = Assert.Single(client.Sent, m => m.Event == "IncrementalStateData").Payload;
        Assert.Equal("tick 999", height.GetProperty("phase").GetString());
        Assert.Equal(999f, BitConverter.ToSingle(height.GetProperty("heightMap").GetBytesFromBase64(), 0));
    }

    [Fact]
    public async Task DiscardPendingHeight_KeepsStaleHeightFromBeingSent()
    {
        var client = new BlockedClient();
        await using var queue = new SimulationPushQueue(client);
        queue.Post("SimulationProgress", new { phase = "first" });
        await client.FirstSend.Task.WaitAsync(TimeSpan.FromSeconds(10));

        queue.PostHeight("surface", [1f]);
        queue.DiscardPendingHeight();
        client.Release.SetResult();
        await queue.DisposeAsync();

        Assert.Equal(["SimulationProgress"], client.Sent.Select(m => m.Event));
    }

    [Fact]
    public async Task FailingClient_DoesNotStopLaterMessages()
    {
        var client = new BlockedClient { FailFirst = true };
        client.Release.SetResult();
        await using var queue = new SimulationPushQueue(client);

        queue.Post("a", new { });
        queue.Post("b", new { });
        await queue.DisposeAsync();

        Assert.Equal(["a", "b"], client.Sent.Select(m => m.Event));
    }

    private sealed class BlockedClient : IClientProxy
    {
        public TaskCompletionSource FirstSend { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailFirst { get; init; }
        public List<(string Event, JsonElement Payload)> Sent { get; } = [];

        public async Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            Sent.Add((method, JsonSerializer.SerializeToElement(args[0])));
            FirstSend.TrySetResult();
            await Release.Task;
            if (FailFirst && Sent.Count == 1) throw new IOException("connection lost");
        }
    }
}

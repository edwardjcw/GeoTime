using System.Threading.Channels;
using GeoTime.Core;
using GeoTime.Core.Models;
using Microsoft.AspNetCore.SignalR;

namespace GeoTime.Api;

/// <summary>
/// Sends mid-tick SignalR updates from a background task, so that a slow client never stalls the
/// simulation. Posting never waits: messages go into a bounded queue that drops the oldest entries,
/// and only the latest height map (about 1 MB) is kept until it can be sent.
/// </summary>
public sealed class SimulationPushQueue : IAsyncDisposable
{
    private const int MaxQueuedMessages = 256;

    private readonly IClientProxy _clients;
    private readonly Channel<(string Event, object Payload)?> _queue =
        Channel.CreateBounded<(string Event, object Payload)?>(new BoundedChannelOptions(MaxQueuedMessages)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
    private readonly Task _pump;
    private HeightUpdate? _pendingHeight;

    public SimulationPushQueue(IClientProxy clients)
    {
        _clients = clients;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Queue a small message for delivery in order.</summary>
    public void Post(string eventName, object payload) => _queue.Writer.TryWrite((eventName, payload));

    /// <summary>
    /// S8: queue a height-only update showing terrain changes mid-tick, replacing any earlier one
    /// that is still unsent. The map is copied, so the simulation may keep changing it.
    /// </summary>
    public void PostHeight(string phase, float[] heightMap)
    {
        var bytes = new byte[heightMap.Length * sizeof(float)];
        Buffer.BlockCopy(heightMap, 0, bytes, 0, bytes.Length);
        Interlocked.Exchange(ref _pendingHeight, new HeightUpdate(phase, bytes));
        // An empty entry wakes the pump, which sends the pending height after every entry it takes.
        _queue.Writer.TryWrite(null);
    }

    /// <summary>Drop a height update that has not been sent yet because newer state is available.</summary>
    public void DiscardPendingHeight() => Interlocked.Exchange(ref _pendingHeight, null);

    /// <summary>
    /// Queue <c>FeaturesUpdated</c> with the labels of features that changed during the most recent
    /// tick, i.e. those whose latest snapshot was created at the registry's current tick.
    /// Call it from the "complete" phase, while the tick still has the feature registry to itself.
    /// </summary>
    public void PostFeaturesUpdated(SimulationOrchestrator sim)
    {
        var registry = sim.State.FeatureRegistry;
        var changedLabels = registry.Features.Values
            .Where(f => f.History.Count > 0
                     && f.Current.SimTickCreated == registry.LastUpdatedTick
                     && f.Current.Status != FeatureStatus.Extinct)
            .Select(f => new
            {
                id        = f.Id,
                name      = f.Current.Name,
                type      = f.Type.ToString(),
                centerLat = f.Current.CenterLat,
                centerLon = f.Current.CenterLon,
                status    = f.Current.Status.ToString(),
                formerNames = f.FormerNames,
            })
            .ToList();

        if (changedLabels.Count > 0)
            Post("FeaturesUpdated", new { tick = registry.LastUpdatedTick, labels = changedLabels });
    }

    /// <summary>Stop accepting messages.</summary>
    public void Complete() => _queue.Writer.TryComplete();

    /// <summary>Stop accepting messages and wait until the queued ones have been sent.</summary>
    public async ValueTask DisposeAsync()
    {
        Complete();
        await _pump;
    }

    private async Task PumpAsync()
    {
        await foreach (var message in _queue.Reader.ReadAllAsync())
        {
            if (message is { } m)
                await SendAsync(m.Event, m.Payload);
            if (Interlocked.Exchange(ref _pendingHeight, null) is { } height)
                await SendAsync("IncrementalStateData", new { phase = height.Phase, heightMap = height.Bytes });
        }
    }

    private async Task SendAsync(string eventName, object payload)
    {
        try { await _clients.SendAsync(eventName, payload); }
        catch { /* These are previews; a client that went away must not stop the others. */ }
    }

    private sealed record HeightUpdate(string Phase, byte[] Bytes);
}

/// <summary>The process-wide <see cref="SimulationPushQueue"/> that reaches every connected client.</summary>
public sealed class SimulationBroadcaster(IHubContext<SimulationHub> hub) : IDisposable
{
    public SimulationPushQueue Queue { get; } = new(hub.Clients.All);

    /// <summary>Stops the queue without waiting: at shutdown the clients are already gone.</summary>
    public void Dispose() => Queue.Complete();
}

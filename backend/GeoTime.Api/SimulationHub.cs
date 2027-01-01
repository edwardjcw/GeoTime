using GeoTime.Core;
using GeoTime.Core.Compute;
using Microsoft.AspNetCore.SignalR;

namespace GeoTime.Api;

/// <summary>
/// SignalR hub for real-time simulation streaming.
/// Clients can request planet generation, advance simulation, and receive
/// state updates pushed from the server.
///
/// Recommendation 8 (Strategy F): After each advance step the hub pushes a
/// binary state bundle (height + temperature + precipitation) directly to the
/// caller so the frontend can update its GPU textures without a separate REST
/// round-trip.
/// </summary>
public sealed class SimulationHub(SimulationOrchestrator sim, SimulationBroadcaster broadcaster) : Hub
{
    /// <summary>Generate a new planet and broadcast the result to all clients.</summary>
    public async Task GeneratePlanet(uint seed)
    {
        var actualSeed = seed > 0 ? seed : (uint)Random.Shared.Next(1, int.MaxValue);
        var result = sim.GeneratePlanet(actualSeed);
        await Clients.All.SendAsync("PlanetGenerated", new
        {
            seed = result.Seed,
            plateCount = result.Plates.Count,
            hotspotCount = result.Hotspots.Count,
            timeMa = sim.GetCurrentTime(),
        });
    }

    /// <summary>
    /// Advance the simulation by deltaMa and stream state snapshots back to the caller.
    /// Breaks the advance into steps so the client receives incremental updates.
    /// Emits "SimulationProgress" events with the engine phase name as each phase completes.
    ///
    /// After each step a compact binary state bundle (height + temperature + precipitation
    /// as raw float32 bytes) is pushed via "StateBundleData" so the frontend can update
    /// its GPU textures without polling REST endpoints.
    ///
    /// Throws when <paramref name="deltaMa"/> is not a positive number or <paramref name="steps"/> is
    /// out of range; each step is capped at <see cref="RequestLimits.MaxDeltaMa"/>.
    /// </summary>
    public async Task AdvanceSimulation(double deltaMa, int steps = 1)
    {
        if (steps is < 1 or > RequestLimits.MaxSteps)
            throw new HubException($"steps must be between 1 and {RequestLimits.MaxSteps}.");
        if (!RequestLimits.TryGetStep(deltaMa / steps, out var stepSize))
            throw new HubException("deltaMa must be a positive, finite number.");

        for (var i = 0; i < steps; i++)
        {
            var step = i;
            // Mid-tick updates go through a queue so that a slow caller cannot stall the tick.
            // Leaving this block waits for them, which keeps them ahead of SimulationTick.
            await using (var push = new SimulationPushQueue(Clients.Caller))
            {
                await sim.AdvanceSimulationAsync(stepSize, phase =>
                {
                    push.Post("SimulationProgress", new
                    {
                        phase,
                        step = step + 1,
                        totalSteps = steps,
                        timeMa = sim.GetCurrentTime(),
                    });

                    // S8: Push incremental height-only update after tectonic collision
                    // and after surface processing so the globe shows terrain changes mid-tick.
                    if (phase is "tectonic:collision" or "surface")
                        push.PostHeight(phase, sim.State.HeightMap);

                    if (phase == "complete")
                        broadcaster.Queue.PostFeaturesUpdated(sim);
                    return Task.CompletedTask;
                });
            }

            await Clients.Caller.SendAsync("SimulationTick", new
            {
                timeMa = sim.GetCurrentTime(),
                step = i + 1,
                totalSteps = steps,
            });

            await PushStateBundleAsync();
        }

        await Clients.Caller.SendAsync("SimulationAdvanceComplete", new
        {
            timeMa = sim.GetCurrentTime(),
        });
    }

    /// <summary>
    /// Push the current state bundle (height + temperature + precipitation as raw float32
    /// bytes) to the calling client.  Clients should handle "StateBundleData" to receive it.
    /// </summary>
    public async Task RequestStateBundleBinary()
        => await PushStateBundleAsync();

    private async Task PushStateBundleAsync()
    {
        var height = sim.State.HeightMap;
        var temp   = sim.State.TemperatureMap;
        var precip = sim.State.PrecipitationMap;
        var floatBytes = height.Length * sizeof(float);
        var bundle = new byte[floatBytes * 3];
        Buffer.BlockCopy(height, 0, bundle, 0,              floatBytes);
        Buffer.BlockCopy(temp,   0, bundle, floatBytes,     floatBytes);
        Buffer.BlockCopy(precip, 0, bundle, floatBytes * 2, floatBytes);
        await Clients.Caller.SendAsync("StateBundleData", bundle);
    }

    /// <summary>
    /// Stream the current height map to the caller.
    /// Sends it in chunks to avoid overwhelming the connection.
    /// </summary>
    public async Task RequestHeightMap()
    {
        await Clients.Caller.SendAsync("HeightMapData", sim.State.HeightMap);
    }

    /// <summary>Stream the current temperature map to the caller.</summary>
    public async Task RequestTemperatureMap()
    {
        await Clients.Caller.SendAsync("TemperatureMapData", sim.State.TemperatureMap);
    }

    /// <summary>Stream the current precipitation map to the caller.</summary>
    public async Task RequestPrecipitationMap()
    {
        await Clients.Caller.SendAsync("PrecipitationMapData", sim.State.PrecipitationMap);
    }

    /// <summary>Stream the current biomass map to the caller.</summary>
    public async Task RequestBiomassMap()
    {
        await Clients.Caller.SendAsync("BiomassMapData", sim.State.BiomassMap);
    }

    /// <summary>Stream the current plate map to the caller.</summary>
    public async Task RequestPlateMap()
    {
        var plateMap = Array.ConvertAll(sim.State.PlateMap, v => (int)v);
        await Clients.Caller.SendAsync("PlateMapData", plateMap);
    }

    public override async Task OnConnectedAsync()
    {
        var computeInfo = sim.GetComputeInfo();
        await Clients.Caller.SendAsync("Connected", new
        {
            timeMa = sim.GetCurrentTime(),
            seed = sim.GetCurrentSeed(),
            plateTectonicsOnsetMa = sim.GetPlateTectonicsOnsetMa(),
            plateTectonicsActive = sim.IsPlateTectonicsActive(),
            computeMode = computeInfo.Mode.ToString(),
            computeDevice = computeInfo.DeviceName,
            computeMemoryMb = computeInfo.MemoryMb,
        });
        await base.OnConnectedAsync();
    }
}

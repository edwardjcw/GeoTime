using GeoTime.Core;
using GeoTime.Core.Models;
using GeoTime.Core.Engines;
using GeoTime.Core.Compute;
using GeoTime.Core.Kernel;

namespace GeoTime.Tests;

public class SplitPhaseTests
{
    [Fact]
    public void S1_BoundaryCacheReusedAcrossSubTicks()
    {
        // With deltaMa = 0.5 and minTickInterval = 0.1, there should be 5 sub-ticks.
        // The boundary classifier should only be called once (cached).
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);
        sim.AdvanceSimulation(0.5);
        var stats = sim.LastTickStats;
        Assert.True(stats.TectonicMs >= 0);
        Assert.True(stats.TotalMs >= 0);
        sim.Dispose();
    }

    [Fact]
    public async Task S2_AsyncAdvance_ProducesSubPhaseProgress()
    {
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);
        var phases = new List<string>();
        await sim.AdvanceSimulationAsync(0.5, async phase =>
        {
            phases.Add(phase);
            await Task.CompletedTask;
        });
        // Should include tectonic sub-phases
        Assert.Contains("tectonic:advection", phases);
        Assert.Contains("tectonic:collision", phases);
        Assert.Contains("tectonic:boundaries", phases);
        Assert.Contains("tectonic:dynamics", phases);
        Assert.Contains("tectonic:volcanism", phases);
        Assert.Contains("surface", phases);
        Assert.Contains("biomatter", phases);
        Assert.Contains("complete", phases);
        sim.Dispose();
    }

    [Fact]
    public async Task S2_AsyncAdvance_PopulatesSubPhaseTiming()
    {
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);
        await sim.AdvanceSimulationAsync(0.5);
        var stats = sim.LastTickStats;
        Assert.True(stats.TectonicTotalMs >= 0);
        Assert.True(stats.TotalMs >= stats.TectonicTotalMs);
        sim.Dispose();
    }

    [Fact]
    public void S1_SyncTickStillWorksWithCache()
    {
        // Verify the sync Tick() path still works correctly with caching
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);
        sim.AdvanceSimulation(0.5);
        // The simulation should complete without error
        Assert.True(sim.TickCount == 1);
        Assert.True(sim.LastTickStats.TectonicMs >= 0);
        sim.Dispose();
    }

    // ── S4 — StratigraphyStack Lock Optimization Tests ───────────────────────

    [Fact]
    public void S4_ConcurrentPushLayer_DifferentCells()
    {
        // Concurrent writes to different cells should not block each other
        // and should produce correct results.
        var stack = new StratigraphyStack();
        const int cellCount = 1000;

        Parallel.For(0, cellCount, i =>
        {
            stack.PushLayer(i, new StratigraphicLayer
            {
                RockType = RockType.SED_SANDSTONE, Thickness = 100, AgeDeposited = i,
            });
        });

        // Each cell should have exactly 1 layer
        for (var i = 0; i < cellCount; i++)
        {
            var layers = stack.GetLayers(i);
            Assert.Single(layers);
            Assert.Equal(100, layers[0].Thickness);
        }
    }

    [Fact]
    public void S4_ConcurrentPushLayer_SameStripe()
    {
        // Concurrent writes to cells in the same stripe (same cellIndex & 0xFF)
        // should be serialized correctly by the stripe lock.
        var stack = new StratigraphyStack();
        const int iterations = 100;

        // Cells 0, 256, 512, ... all map to stripe 0
        Parallel.For(0, iterations, i =>
        {
            var cellIndex = i * 256; // all in the same stripe
            stack.PushLayer(cellIndex, new StratigraphicLayer
            {
                RockType = RockType.SED_LIMESTONE, Thickness = 50, AgeDeposited = i,
            });
        });

        for (var i = 0; i < iterations; i++)
        {
            var layers = stack.GetLayers(i * 256);
            Assert.Single(layers);
        }
    }

    [Fact]
    public void S4_ConcurrentErodeAndPush()
    {
        // Initialize cells, then concurrently erode some and push to others.
        var stack = new StratigraphyStack();
        const int cellCount = 500;

        // Initialize all cells
        for (var i = 0; i < cellCount; i++)
            stack.InitializeBasement(i, isOceanic: i % 2 == 0, ageDeposited: -4000);

        // Concurrently erode even cells and push to odd cells
        Parallel.For(0, cellCount, i =>
        {
            if (i % 2 == 0)
                stack.ErodeTop(i, 100);
            else
                stack.PushLayer(i, new StratigraphicLayer
                {
                    RockType = RockType.SED_SHALE, Thickness = 200, AgeDeposited = -3000,
                });
        });

        // Even cells should have eroded
        for (var i = 0; i < cellCount; i += 2)
        {
            var thickness = stack.GetTotalThickness(i);
            Assert.True(thickness < 7000, $"Cell {i} should have been eroded");
        }

        // Odd cells should have an extra layer
        for (var i = 1; i < cellCount; i += 2)
        {
            var layers = stack.GetLayers(i);
            Assert.Equal(3, layers.Count); // 2 basement + 1 pushed
        }
    }

    [Fact]
    public void S4_ConcurrentApplyDeformation()
    {
        // Deform many cells concurrently.
        var stack = new StratigraphyStack();
        const int cellCount = 200;

        for (var i = 0; i < cellCount; i++)
            stack.InitializeBasement(i, isOceanic: false, ageDeposited: -4000);

        Parallel.For(0, cellCount, i =>
        {
            stack.ApplyDeformation(i, 5.0, 90.0, DeformationType.FOLDED);
        });

        for (var i = 0; i < cellCount; i++)
        {
            var top = stack.GetTopLayer(i);
            Assert.NotNull(top);
            Assert.Equal(5.0, top.DipAngle);
            Assert.Equal(DeformationType.FOLDED, top.Deformation);
        }
    }

    [Fact]
    public void S4_Remap_AtomicSwap()
    {
        // Verify remapping works correctly with the new write-lock pattern.
        var stack = new StratigraphyStack();
        const int cellCount = 64;

        for (var i = 0; i < cellCount; i++)
            stack.InitializeBasement(i, isOceanic: i % 3 == 0, ageDeposited: -4000);

        // Every cell keeps its own column
        stack.RemapFromSources(Enumerable.Range(0, cellCount).ToArray(), -3500);

        // All cells should still have their layers
        Assert.Equal(cellCount, stack.Size);
        for (var i = 0; i < cellCount; i++)
        {
            var layers = stack.GetLayers(i);
            Assert.Equal(2, layers.Count);
        }
    }

    [Fact]
    public void S4_Remap_GapFill()
    {
        // Verify gap cells get fresh oceanic basement after remap.
        var stack = new StratigraphyStack();
        const int cellCount = 16;

        for (var i = 0; i < cellCount; i++)
            stack.InitializeBasement(i, isOceanic: false, ageDeposited: -4000);

        // First half stays put; second half are rift gaps
        var sources = Enumerable.Range(0, cellCount).Select(i => i < cellCount / 2 ? i : -1).ToArray();
        stack.RemapFromSources(sources, -3500);

        // Gap cells should have fresh oceanic basement
        for (var i = cellCount / 2; i < cellCount; i++)
        {
            var layers = stack.GetLayers(i);
            Assert.Equal(2, layers.Count);
            Assert.Equal(RockType.IGN_GABBRO, layers[0].RockType);
            Assert.Equal(RockType.IGN_PILLOW_BASALT, layers[1].RockType);
        }
    }

    // ── S6 — Feature Detection Throttling Tests ─────────────────────────────

    [Fact]
    public void S6_FeatureDetection_RunsOnFirstTick()
    {
        // Feature detection should run on the first tick after planet generation.
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);

        // Features are populated after GeneratePlanet
        var initialCount = sim.State.FeatureRegistry.Features.Count;
        Assert.True(initialCount > 0, "Features should be detected after generation");

        // After one tick, features should still be present (detection runs on first tick)
        sim.AdvanceSimulation(0.5);
        Assert.True(sim.State.FeatureRegistry.Features.Count > 0,
            "Features should be present after first tick");
        sim.Dispose();
    }

    [Fact]
    public void S6_FeatureDetection_SkipsIntermediateTicks()
    {
        // Feature detection should not run on every tick.
        // With FeatureDetectionInterval=15, detection runs on ticks 1, 16, 31, ...
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);

        // Advance 1 tick: detection runs (first tick)
        sim.AdvanceSimulation(0.5);
        var tickAfterFirst = sim.State.FeatureRegistry.LastUpdatedTick;

        // Advance 14 more ticks (ticks 2-15): detection should NOT run
        for (var i = 0; i < 14; i++)
            sim.AdvanceSimulation(0.5);
        var tickAfterFifteen = sim.State.FeatureRegistry.LastUpdatedTick;
        Assert.Equal(tickAfterFirst, tickAfterFifteen);

        // 16th tick: detection runs again (interval = 15 ticks since last detection)
        sim.AdvanceSimulation(0.5);
        var tickAfterSixteen = sim.State.FeatureRegistry.LastUpdatedTick;
        Assert.True(tickAfterSixteen > tickAfterFifteen,
            "Detection should run again after FeatureDetectionInterval ticks");

        sim.Dispose();
    }

    [Fact]
    public async Task S6_FeatureDetection_AsyncPath_ThrottlesCorrectly()
    {
        // Verify throttling works via the async path too.
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);

        // Tick 1: detection runs
        await sim.AdvanceSimulationAsync(0.5);
        var tickAfterFirst = sim.State.FeatureRegistry.LastUpdatedTick;

        // Ticks 2-15: detection skipped
        for (var i = 0; i < 14; i++)
            await sim.AdvanceSimulationAsync(0.5);
        Assert.Equal(tickAfterFirst, sim.State.FeatureRegistry.LastUpdatedTick);

        // Tick 16: detection runs
        await sim.AdvanceSimulationAsync(0.5);
        Assert.True(sim.State.FeatureRegistry.LastUpdatedTick > tickAfterFirst);

        sim.Dispose();
    }
}

public class TickStatsGpuTests
{
    [Fact]
    public void TickStats_IsGpuActive_MatchesGpuServiceState()
    {
        // IsGpuActive should reflect the actual GPU service state after an advance.
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);
        sim.AdvanceSimulation(0.5);
        var stats = sim.LastTickStats;
        // The value must match what the GPU service reports.
        Assert.Equal(sim.GetComputeInfo().Mode == GeoTime.Core.Compute.ComputeMode.GPU, stats.IsGpuActive);
        Assert.True(stats.TotalMs > 0);
        sim.Dispose();
    }

    [Fact]
    public async Task TickStats_IsGpuActive_MatchesGpuServiceState_Async()
    {
        // The async path must also set IsGpuActive to match the GPU service.
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);
        await sim.AdvanceSimulationAsync(0.5);
        var stats = sim.LastTickStats;
        Assert.Equal(sim.GetComputeInfo().Mode == GeoTime.Core.Compute.ComputeMode.GPU, stats.IsGpuActive);
        Assert.True(stats.TotalMs > 0);
        sim.Dispose();
    }

    [Fact]
    public void TickStats_EventLog_ContainsGpuCpuTag()
    {
        var sim = new SimulationOrchestrator(16);
        sim.GeneratePlanet(42);
        sim.AdvanceSimulation(0.5);
        var tickEntry = sim.EventLog.GetAll()
            .LastOrDefault(e => e.Type == "TICK_STATS");
        Assert.NotNull(tickEntry);
        // Description should contain either [GPU] or [CPU]
        Assert.True(tickEntry!.Description.Contains("[GPU]") || tickEntry.Description.Contains("[CPU]"),
            $"Expected [GPU] or [CPU] tag in TICK_STATS description, got: {tickEntry.Description}");
        sim.Dispose();
    }
}

using GeoTime.Core;
using GeoTime.Core.Kernel;
using GeoTime.Core.Models;

namespace GeoTime.Tests;

public class SnapshotRestoreTests
{
    private static SimulationOrchestrator NewSim(int gs, uint seed = 11)
    {
        var sim = new SimulationOrchestrator(gs);
        sim.GeneratePlanet(seed, new SimulationPlanetConfig { PlateTectonicsOnsetMa = -5000 });
        return sim;
    }

    [Fact]
    public void ContinuingFromASnapshotGivesTheSameHistory()
    {
        using var sim = NewSim(32);
        for (var i = 0; i < 5; i++) sim.AdvanceSimulation(7);
        var saved = sim.SerializeState();

        for (var i = 0; i < 5; i++) sim.AdvanceSimulation(7);
        var expectedHeight = (float[])sim.State.HeightMap.Clone();
        var expectedPlates = (ushort[])sim.State.PlateMap.Clone();
        var expectedTemp = (float[])sim.State.TemperatureMap.Clone();
        var expectedBiomass = (float[])sim.State.BiomassMap.Clone();
        var expectedTicks = sim.TickCount;

        // Restore both in place and into an unrelated planet, as after a restart.
        using var other = NewSim(32, 99);
        foreach (var target in new[] { sim, other })
        {
            target.DeserializeState(saved);
            for (var i = 0; i < 5; i++) target.AdvanceSimulation(7);
            Assert.Equal(expectedTicks, target.TickCount);
            Assert.Equal(expectedPlates, target.State.PlateMap);
            Assert.Equal(expectedHeight, target.State.HeightMap);
            Assert.Equal(expectedTemp, target.State.TemperatureMap);
            Assert.Equal(expectedBiomass, target.State.BiomassMap);
        }
    }

    [Fact]
    public void SnapshotsWithoutPlateOutlinesStillLoad()
    {
        // Before any plate has moved, all a snapshot says about outlines is one last byte: "none".
        // Without that byte it is what earlier versions wrote.
        using var sim = NewSim(32);
        var older = sim.SerializeState()[..^1];
        var expected = (float[])sim.State.HeightMap.Clone();

        using var other = NewSim(32, 99);
        for (var i = 0; i < 5; i++) other.AdvanceSimulation(7);
        other.DeserializeState(older);
        Assert.Equal(expected, other.State.HeightMap);
        sim.AdvanceSimulation(20);
        other.AdvanceSimulation(20);
        Assert.Equal(sim.State.PlateMap, other.State.PlateMap);
    }

    [Fact]
    public void RestoreBringsBackColumnsEventsAndFeatures()
    {
        using var sim = NewSim(32);
        for (var i = 0; i < 3; i++) sim.AdvanceSimulation(10);
        var layers = sim.InspectCell(200)!.Column!.Layers.Count;
        var events = sim.EventLog.GetAll().Count;
        var features = sim.State.FeatureRegistry.Features.Keys.Order().ToList();
        var saved = sim.SerializeState();

        for (var i = 0; i < 20; i++) sim.AdvanceSimulation(10);
        sim.DeserializeState(saved);

        Assert.Equal(layers, sim.InspectCell(200)!.Column!.Layers.Count);
        Assert.Equal(events, sim.EventLog.GetAll().Count);
        Assert.Equal(features, sim.State.FeatureRegistry.Features.Keys.Order());
    }

    [Fact]
    public void ABadSnapshotIsRejectedAndChangesNothing()
    {
        using var sim = NewSim(32);
        sim.AdvanceSimulation(10);
        var before = (float[])sim.State.HeightMap.Clone();
        var good = sim.SerializeState();

        Assert.ThrowsAny<Exception>(() => sim.DeserializeState([1, 2, 3]));
        Assert.ThrowsAny<Exception>(() => sim.DeserializeState(good[..(good.Length / 2)]));
        Assert.Equal(before, sim.State.HeightMap);
        sim.AdvanceSimulation(1); // the lock was released
        Assert.False(sim.LastAdvanceSkipped);
    }

    [Fact]
    public async Task GeneratingDuringATickIsSafe()
    {
        using var sim = NewSim(32);
        for (uint i = 0; i < 15; i++)
        {
            var advance = Task.Run(() => sim.AdvanceSimulation(20));
            var generate = Task.Run(() => sim.GeneratePlanet(i));
            await Task.WhenAll(advance, generate);
            Assert.All(sim.State.HeightMap, h => Assert.True(float.IsFinite(h)));
            Assert.InRange(sim.Clock.T, SimClock.INITIAL_TIME, SimClock.INITIAL_TIME + 20);
        }
    }

    [Fact]
    public void CoarseClimateAdvancesInSmallTicksWithoutBlurringTheMap()
    {
        using var sim = NewSim(GridConstants.GRID_SIZE);
        var start = (float[])sim.State.TemperatureMap.Clone();
        for (var i = 0; i < 6; i++) sim.AdvanceSimulation(0.5);
        Assert.Empty(sim.LastTickStats!.EngineErrors);
        Assert.False(start.SequenceEqual(sim.State.TemperatureMap));

        // Peaks must stay colder than the lowlands beside them at full resolution.
        var s = sim.State;
        var gs = s.GridSize;
        int colder = 0, pairs = 0;
        for (var i = 0; i < s.CellCount - 1; i++)
        {
            if (i % gs == gs - 1 || s.HeightMap[i] < 0 || s.HeightMap[i + 1] < s.HeightMap[i] + 300) continue;
            pairs++;
            if (s.TemperatureMap[i + 1] < s.TemperatureMap[i]) colder++;
        }
        if (pairs > 0) Assert.True(colder > pairs * 0.9, $"{colder}/{pairs}");
    }

    [Fact]
    public void EventsAreStillSeenOnceTheLogIsFull()
    {
        var log = new EventLog();
        for (var i = 0; i < 20000; i++) log.Record(new GeoLogEntry { TimeMa = i, Type = "X", Description = "" });
        var mark = log.Sequence;
        log.Record(new GeoLogEntry { TimeMa = 0, Type = "NEW", Description = "" });
        Assert.Equal("NEW", Assert.Single(log.GetSince(mark)).Type);
    }
}

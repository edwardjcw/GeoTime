using GeoTime.Core;
using GeoTime.Core.Engines;
using GeoTime.Core.Models;
using GeoTime.Core.Proc;
using GeoTime.Core.Services;

namespace GeoTime.Tests;

/// <summary>Continents need natural outlines, lowlands and shelves, not plateaus ending in cliffs.</summary>
public class ContinentShapeTests
{
    private static SimulationState Generate(uint seed, int gs, double onsetMa)
    {
        var state = new SimulationState(gs);
        new PlanetGenerator(seed).Generate(state, new SimulationPlanetConfig { PlateTectonicsOnsetMa = onsetMa });
        return state;
    }

    [Theory]
    [InlineData(42u, -3800)]
    [InlineData(7u, -3800)]
    [InlineData(1234u, -3800)]
    [InlineData(42u, -5000)]
    [InlineData(7u, -5000)]
    [InlineData(1234u, -5000)]
    public void ANewPlanetHasLowlandsAndShelves(uint seed, double onsetMa)
    {
        var m = TerrainMetrics.Measure(Generate(seed, 256, onsetMa));
        Assert.InRange(m.LandFraction, 0.18, 0.42);
        Assert.InRange(m.LowlandFraction, 0.12, 0.42);
        Assert.InRange(m.ShelfFraction, 0.03, 0.12);
        Assert.InRange(m.MedianCoastLandM, 0, 300);
        Assert.InRange(m.MedianCoastSeaM, -300, 0);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(25)]
    public void ATornCoastGrowsAShelfWithoutLosingCrust(double stepMa)
    {
        // One plate that never moves, with interior crust right up to the sea.
        const int gs = 256;
        var state = new SimulationState(gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            var land = i % gs is >= 80 and < 180 && i / gs is >= 80 and < 180;
            state.CrustThicknessMap[i] = land ? 31 : 7;
            state.HeightMap[i] = (float)TectonicEngine.EquilibriumHeight(state.CrustThicknessMap[i]);
        }
        Assert.Equal(0, TerrainMetrics.Measure(state).ShelfFraction);
        var before = state.CrustThicknessMap.Sum(c => (double)c);

        for (var t = 0.0; t < 200; t += stepMa) TectonicEngine.SpreadThickCrust(state, stepMa);

        Assert.Equal(before, state.CrustThicknessMap.Sum(c => (double)c), before * 1e-4);
        for (var i = 0; i < state.CellCount; i++)
            state.HeightMap[i] = (float)TectonicEngine.EquilibriumHeight(state.CrustThicknessMap[i]);
        var m = TerrainMetrics.Measure(state);
        Assert.True(m.ShelfFraction > 0.002, $"shelf {m.ShelfFraction:P2}");
        // The plain starts 636 m high. Torn coasts stay steeper than generated ones on purpose.
        Assert.True(m.MedianCoastLandM < 480, $"coast at {m.MedianCoastLandM:F0} m");
    }

    [Fact]
    public void MarginDistanceIsTheInverseOfMarginCrust()
    {
        for (var km = 0; km <= 500; km += 10)
            Assert.Equal(km, ContinentShaper.MarginDistanceKm((float)ContinentShaper.MarginCrust(km)), 0.1);
        Assert.Equal(0, ContinentShaper.MarginDistanceKm(7));
    }

    [Fact]
    public void AGrownContinentIsConnectedHasTheRightAreaAndIsNotADiamond()
    {
        const int gs = 256;
        var noise = new SimplexNoise(new Xoshiro256ss(5));
        const double target = 5000;
        var cells = ContinentShaper.Grow(gs / 2 * gs + gs / 2, target, gs, noise, _ => true);

        Assert.InRange(cells.Sum(c => GridGeometry.RowWeight(c / gs, gs)), target, target + 1);
        var set = cells.ToHashSet();
        Assert.Equal(cells.Count, set.Count);
        var heights = Enumerable.Range(0, gs * gs).Select(i => set.Contains(i) ? 500f : -3000f).ToArray();
        // A diamond or any other straight-sided shape measures 1.0.
        Assert.InRange(TerrainMetrics.Measure(heights, gs).CoastDimension, 1.1, 1.8);
    }

    [Fact]
    public void DistanceToEdgeIsInKilometresAndWrapsAroundThePlanet()
    {
        const int gs = 64;
        var mask = new bool[gs * gs];
        for (var row = 8; row < 56; row++)
            for (var col = -6; col <= 6; col++) mask[row * gs + (col + gs) % gs] = true;
        var d = ContinentShaper.DistanceToEdgeKm(mask, gs);
        // Seven cells of 5.6° along the equator, seen from the antimeridian column.
        Assert.InRange(d[32 * gs], 4200, 4400);
        Assert.Equal(0, d[32 * gs + 20]);
    }
}

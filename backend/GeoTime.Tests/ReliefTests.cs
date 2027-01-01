using GeoTime.Core.Engines;
using GeoTime.Core.Kernel;
using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Tests;

/// <summary>Sea floor, rivers, mountain belts and the crust and water budgets behind them.</summary>
public class ReliefTests
{
    private static double Volume(float[] thickness, int gs)
        => Enumerable.Range(0, thickness.Length).Sum(i => GridGeometry.RowWeight(i / gs, gs) * thickness[i]);

    private static (SimulationState state, StratigraphyStack strat) Land(int gs, Func<int, int, float> height,
        float temp = 15, float precip = 900)
    {
        var state = new SimulationState(gs);
        var strat = new StratigraphyStack();
        strat.EnsureCapacity(state.CellCount);
        for (var i = 0; i < state.CellCount; i++)
        {
            state.HeightMap[i] = height(i / gs, i % gs);
            state.CrustThicknessMap[i] = state.HeightMap[i] >= 0 ? 35 : 7;
            strat.InitializeBasement(i, state.HeightMap[i] < 0, -1000);
        }
        Array.Fill(state.TemperatureMap, temp);
        Array.Fill(state.PrecipitationMap, precip);
        return (state, strat);
    }

    private static TectonicEngine Engine(SimulationState state, params PlateInfo[] plates)
    {
        var engine = new TectonicEngine(new EventBus(), new EventLog(), 1)
            { PlateTectonicsOnsetMa = -5000, PlateMobilityRampEndMa = -5000 };
        engine.Initialize([.. plates], [], new AtmosphericComposition(), state);
        return engine;
    }

    [Fact]
    public void OceanFloorDeepensWithAgeThenLevelsOff()
    {
        Assert.Equal(2600, TectonicEngine.OceanDepth(0), 1);
        Assert.Equal(TectonicEngine.OceanDepth(19.999), TectonicEngine.OceanDepth(20), 50.0);
        for (var age = 1; age < 300; age++)
            Assert.True(TectonicEngine.OceanDepth(age) >= TectonicEngine.OceanDepth(age - 1) - 1);
        Assert.InRange(TectonicEngine.OceanDepth(100), 5300, 5600);
        Assert.InRange(TectonicEngine.OceanDepth(4000), 5600, 5700);
    }

    [Fact]
    public void RidgesStandAboveOldFloorAndTheSeaHoldsAllTheWater()
    {
        // One still plate: half continent, half ocean that is young along one meridian.
        const int Gs = 64;
        var state = new SimulationState(Gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            var col = i % Gs;
            state.CrustThicknessMap[i] = col < 24 ? 34 : 7;
            state.HeightMap[i] = col < 24 ? 1000 : -4000;
            state.RockAgeMap[i] = col < 24 ? -3000 : -1000 - 5 * Math.Abs(col - 44);
        }
        var engine = Engine(state, new PlateInfo { Id = 0, Area = 1, AngularVelocity = new AngularVelocity { Lat = 90, Rate = 0 } });
        for (var t = -999.9; t < -990; t += 0.5) engine.Tick(t, 0.5);
        for (var t = -989.5; t < -960; t += 0.5) engine.Tick(t, 0.5);

        var equator = Gs / 2 * Gs;
        // The whole plate has aged by 40 Ma meanwhile; heights lag their balance by about 10 Ma.
        var expected = TectonicEngine.OceanDepth(40 + 5 * 18) - TectonicEngine.OceanDepth(40);
        Assert.InRange(state.HeightMap[equator + 44] - state.HeightMap[equator + 62], expected * 0.9, expected * 1.5);

        double water = 0, all = 0;
        for (var i = 0; i < state.CellCount; i++)
        {
            var w = GridGeometry.RowWeight(i / Gs, Gs);
            all += w;
            water += w * Math.Max(0, -state.HeightMap[i]);
        }
        Assert.InRange(water / all, TectonicEngine.WATER_LAYER_M * 0.93, TectonicEngine.WATER_LAYER_M * 1.07);
    }

    [Theory]
    [InlineData(7, 0)]
    [InlineData(8, 0.25)]  // sediment: most of it goes down
    [InlineData(15, 8)]    // island arcs are too buoyant to sink
    [InlineData(18, 11)]
    public void SinkingFloorLeavesLighterCrustBehind(float sinking, float kept)
        => Assert.Equal(kept, TectonicEngine.ScrapedCrust(sinking), 3);

    [Fact]
    public void RunoffFollowsClimate()
    {
        Assert.Equal(0, ErosionEngine.Runoff(28, 100)); // hot desert
        Assert.InRange(ErosionEngine.Runoff(26, 2500), 900, 1600); // rain forest
        Assert.True(ErosionEngine.Runoff(2, 700) > ErosionEngine.Runoff(22, 700)); // cold land keeps its water
        for (var p = 0; p < 4000; p += 50)
            Assert.InRange(ErosionEngine.Runoff(15, p), 0, p);
    }

    [Theory]
    [InlineData(900f)]
    [InlineData(3000f)]
    public void RiversMoveCrustWithoutCreatingOrLosingAny(float precip)
    {
        const int Gs = 64;
        var noise = new SimplexNoise(new Xoshiro256ss(5));
        var (state, strat) = Land(Gs, (r, c) => (float)(2500 * noise.Fbm(r * 0.08, c * 0.08, 0, 4)), precip: precip);
        double crust = Volume(state.CrustThicknessMap, Gs) * 1000, height = Volume(state.HeightMap, Gs);
        var engine = new ErosionEngine(Gs);
        var moved = 0.0;
        for (var t = 0; t < 50; t++) moved += engine.Tick(t, 1, state, strat, new Xoshiro256ss(1)).TotalEroded;

        Assert.True(moved > 1000);
        Assert.InRange(Volume(state.HeightMap, Gs) - height, -0.01 * moved, 0.01 * moved);
        Assert.InRange(Volume(state.CrustThicknessMap, Gs) * 1000 - crust, -0.02 * moved, 0.02 * moved);
    }

    [Fact]
    public void RiversCrossLakesToTheSea()
    {
        // A slope to the sea with a closed hollow in it: the land above must drain through the hollow.
        const int Gs = 32;
        static float Height(int r, int c) => c is < 4 or > 27 ? -3000
            : r is > 10 and < 20 && c is > 10 and < 15 ? 50 : c * 40;
        var (state, _) = Land(Gs, Height);
        var area = new ErosionEngine(Gs).ComputeDrainageAreaFor(state.HeightMap);

        // Everything on land reaches the coast: what enters the sea adds up to all land cells.
        var landCells = state.HeightMap.Count(h => h >= 0);
        var intoSea = Enumerable.Range(0, state.CellCount).Where(i => state.HeightMap[i] < 0).Sum(i => area[i] - 1);
        Assert.Equal(landCells, intoSea, 0.5);
    }

    [Fact]
    public void ARangeLosesMostOfItsHeightIn200Ma()
    {
        const int Gs = 256;
        // A rough belt 3 km above its continent, with its root in balance.
        var noise = new SimplexNoise(new Xoshiro256ss(5));
        var (state, strat) = Land(Gs, (r, c) => c is < 60 or > 197 ? -4000
            : (c is >= 124 and <= 131 ? 3500 : 400) + (float)(100 * noise.Fbm(r * 0.3, c * 0.3, 0, 3)), precip: 1200);
        for (var i = 0; i < state.CellCount; i++)
            if (state.HeightMap[i] >= 0)
                state.CrustThicknessMap[i] = (float)((state.HeightMap[i] + 5000) / (1000 * (1 - 2.7 / 3.3)));
        double Crest() => Enumerable.Range(80, 96)
            .Average(r => Enumerable.Range(124, 8).Average(c => state.HeightMap[r * Gs + c]));
        var before = Crest();
        var erosion = new ErosionEngine(Gs);
        for (var t = 0; t < 200; t++)
        {
            erosion.Tick(t, 1, state, strat, new Xoshiro256ss(1));
            for (var i = 0; i < state.CellCount; i++) // isostasy, as TectonicEngine applies it
                state.HeightMap[i] += (float)(0.1 * (TectonicEngine.EquilibriumHeight(state.CrustThicknessMap[i]) - state.HeightMap[i]));
        }
        Assert.InRange(Crest() / before, 0.1, 0.5);
    }

    [Fact]
    public void BeltsHaveFoothillsAndKeepTheirVolume()
    {
        const int Gs = 128;
        var mask = new bool[Gs * Gs];
        for (var i = 0; i < mask.Length; i++) mask[i] = i % Gs is > 20 and < 100;
        var field = new float[Gs * Gs];
        for (var r = 4; r < Gs; r++) field[r * Gs + 60] = 1;
        var before = Volume(field, Gs);
        Belt.Spread(field, mask, Gs, 400);

        Assert.Equal(before, Volume(field, Gs), before * 1e-3);
        var equator = Gs / 2 * Gs;
        Assert.True(field[equator + 60] > field[equator + 61] && field[equator + 61] > field[equator + 63]);
        Assert.True(field[equator + 62] > 0.01f);
        for (var i = 0; i < field.Length; i++) if (!mask[i]) Assert.Equal(0, field[i]);
    }

    [Fact]
    public void CrustKeepsItsVolumeWhenItSpreadsAndMends()
    {
        const int Gs = 64;
        var state = new SimulationState(Gs);
        var rng = new Xoshiro256ss(3);
        for (var i = 0; i < state.CellCount; i++)
        {
            state.CrustThicknessMap[i] = (float)rng.NextFloat(7, 60);
            state.HeightMap[i] = -1000;
        }
        var before = Volume(state.CrustThicknessMap, Gs);
        for (var i = 0; i < 20; i++)
        {
            TectonicEngine.SpreadThickCrust(state, 5);
            TectonicEngine.SmoothSeaFloor(state, 5);
        }
        Assert.Equal(before, Volume(state.CrustThicknessMap, Gs), before * 1e-3);
    }

    [Fact]
    public void OldFloorPullsItsPlateTowardsTheTrench()
    {
        // Ocean plate 0 sinks at its eastern edge under plate 1; plate 1 is drawn to meet it.
        const int Gs = 32;
        var state = new SimulationState(Gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            var east = i % Gs >= 16;
            state.PlateMap[i] = (ushort)(east ? 1 : 0);
            state.CrustThicknessMap[i] = east ? 35 : 7;
            state.RockAgeMap[i] = -100;
        }
        List<BoundaryCell> trench = [];
        for (var r = 8; r < 24; r++)
        {
            trench.Add(new BoundaryCell { CellIndex = r * Gs + 15, NeighborIndex = r * Gs + 16, Type = BoundaryType.CONVERGENT, Plate1 = 0, Plate2 = 1 });
            trench.Add(new BoundaryCell { CellIndex = r * Gs + 16, NeighborIndex = r * Gs + 15, Type = BoundaryType.CONVERGENT, Plate1 = 1, Plate2 = 0 });
        }
        var pull = PlateForces.BalancedRotations(state, 3, trench, 0);

        // Turning eastward at the equator means a positive rotation about the north pole.
        Assert.InRange(pull[0]!.Value.Z, 0.05, 2);
        Assert.InRange(pull[1]!.Value.Z, -2, -0.01);
        Assert.True(pull[0]!.Value.Length > 2 * pull[1]!.Value.Length);
        Assert.Null(pull[2]);

        Array.Fill(state.RockAgeMap, -5); // young, warm floor hardly sinks
        Assert.True(PlateForces.BalancedRotations(state, 3, trench, 0)[0]!.Value.Length < 0.5 * pull[0]!.Value.Length);
    }

    [Fact]
    public void OceanFloorStaysYoungAndLandKeepsItsShare()
    {
        var results = new[] { 7u, 42u }.AsParallel().Select(seed =>
        {
            const int Gs = 96;
            var state = new SimulationState(Gs);
            var planet = new PlanetGenerator(seed).Generate(state, new SimulationPlanetConfig { PlateTectonicsOnsetMa = -5000 });
            EventBus bus = new();
            EventLog log = new();
            var tectonic = new TectonicEngine(bus, log, seed) { PlateTectonicsOnsetMa = -5000, PlateMobilityRampEndMa = -5000 };
            tectonic.Initialize(planet.Plates, planet.Hotspots, planet.Atmosphere, state);
            var surface = new SurfaceEngine(bus, log, seed, Gs);
            surface.Initialize(state, tectonic.Stratigraphy);
            Array.Fill(state.TemperatureMap, 14f);
            Array.Fill(state.PrecipitationMap, 800f);
            double Crust() => Enumerable.Range(0, state.CellCount)
                .Sum(i => GridGeometry.RowWeight(i / Gs, Gs) * (state.CrustThicknessMap[i] - 7));
            var before = Crust();
            var land = new List<double>();
            for (var t = -2000; t < 0; t += 10)
            {
                tectonic.Tick(t, 10);
                surface.Tick(t, 10);
                if (t % 100 == 0) land.Add(GeoTime.Core.Services.TerrainMetrics.Measure(state).LandFraction);
            }
            var ages = Enumerable.Range(0, state.CellCount).Where(i => state.CrustThicknessMap[i] < 10)
                .Select(i => -10 - state.RockAgeMap[i]).Order().ToList();
            return (crust: Crust() / before, land: land.Average(), age: ages[ages.Count / 2]);
        }).ToList();

        Assert.All(results, r =>
        {
            // Arcs make about as much continent as sinking sediment takes away. This even, rather dry
            // climate erodes less than the real one, so crust grows somewhat.
            Assert.InRange(r.crust, 0.7, 1.7);
            Assert.InRange(r.land, 0.2, 0.42);
            Assert.InRange(r.age, 5, 150); // Earth's median is about 60 Ma
        });
    }
}

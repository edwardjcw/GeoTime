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
    public void OceanFloorStaysYoungAndCrustStaysInBalance()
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
            const int Step = 4; // longer steps make too much crust on so coarse a grid
            for (var t = -2000; t < 0; t += Step)
            {
                tectonic.Tick(t, Step);
                surface.Tick(t, Step);
            }
            var ages = Enumerable.Range(0, state.CellCount).Where(i => state.CrustThicknessMap[i] < 10)
                .Select(i => -4 - state.RockAgeMap[i]).Order().ToList();
            return (crust: Crust() / before, age: ages[ages.Count / 2]);
        }).ToList();

        Assert.All(results, r =>
        {
            // What arcs add and sinking sediment takes away are of the same order.
            Assert.InRange(r.crust, 0.7, 1.7);
            Assert.InRange(r.age, 5, 180); // floor older than that is dense enough to sink
        });
    }

    /// <summary>Continent (plate 0, west) above sinking sea floor (plate 1) along a north-south trench.</summary>
    private static (SimulationState state, TectonicEngine engine) Trench(int gs)
    {
        var state = new SimulationState(gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            var west = i % gs < gs / 2;
            state.PlateMap[i] = (ushort)(west ? 0 : 1);
            state.CrustThicknessMap[i] = west ? 30 : 7;
            state.HeightMap[i] = west ? 400 : -4500;
            state.RockAgeMap[i] = -100;
        }
        // The sea floor turns towards the continent at 1°/Ma about the pole.
        var plates = new List<PlateInfo>
        {
            new() { Id = 0, Area = 0.5f, AngularVelocity = new AngularVelocity { Lat = 90, Rate = 0 } },
            new() { Id = 1, Area = 0.5f, IsOceanic = true, AngularVelocity = new AngularVelocity { Lat = 90, Rate = -1 } },
        };
        var engine = new TectonicEngine(new EventBus(), new EventLog(), 1) { PlateTectonicsOnsetMa = -5000, PlateMobilityRampEndMa = -5000 };
        engine.Initialize(plates, [], new AtmosphericComposition(), state);
        return (state, engine);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(256)]
    public void ArcsGrowInlandAndTrenchesEatTheEdge(int gs)
    {
        var (state, engine) = Trench(gs);
        var before = (float[])state.CrustThicknessMap.Clone();
        var boundaries = engine.GetBoundaries().ToList();
        engine.UpdateArcBelts(state, boundaries);
        engine.GrowArcs(state, 1);
        var row = gs / 2;
        var cellKm = Math.PI * 6371 / gs;
        var gain = Enumerable.Range(gs / 4, gs / 4).Select(c => (km: (gs / 2 - c - 0.5) * 2 * cellKm,
            km2: (state.CrustThicknessMap[row * gs + c] - before[row * gs + c]) * 2 * cellKm)).ToList();
        var total = gain.Sum(g => g.km2);
        Assert.InRange(gain.Sum(g => g.km * g.km2) / total, 110, 240); // centre of the arc, km from the trench

        // About 125 km² of melt and 71 km² of erosion per °/Ma for each km of trench, on any grid.
        var speed = boundaries.First(b => b.CellIndex == row * gs + gs / 2 - 1).RelativeSpeed;
        Assert.InRange(total / speed, 70, 160);
        var edge = row * gs + gs / 2 - 1;
        var thick = state.CrustThicknessMap[edge];
        engine.ErodeTrenchEdges(state, boundaries, 1, 0);
        var ground = (thick - state.CrustThicknessMap[edge]) * 2 * cellKm;
        Assert.InRange(ground / speed, 0.7 * TectonicEngine.TRENCH_EROSION_KM2_PER_MA, 1.05 * TectonicEngine.TRENCH_EROSION_KM2_PER_MA);
    }

    [Fact]
    public void AnEdgeThatIsGroundAwayBecomesSeaFloorOfTheSinkingPlate()
    {
        const int Gs = 128;
        var (state, engine) = Trench(Gs);
        var edge = Gs / 2 * Gs + Gs / 2 - 1;
        state.CrustThicknessMap[edge] = 15.1f;
        int[] around = [edge, edge - 1, edge - Gs, edge + Gs];
        var before = around.Sum(i => state.CrustThicknessMap[i]);
        engine.ErodeTrenchEdges(state, engine.GetBoundaries().ToList(), 1, 0);
        Assert.Equal(1, state.PlateMap[edge]);
        Assert.Equal(7, state.CrustThicknessMap[edge]);
        Assert.Equal(0, state.PlateMap[edge - 1]);
        Assert.InRange(around.Sum(i => state.CrustThicknessMap[i]), before - 2, before - 0.1); // only wear is lost
    }

    [Theory]
    [InlineData(1500f, true)]
    [InlineData(150f, false)]
    public void HollowsHoldLakesOnlyWhereEnoughWaterFlowsIn(float rainMm, bool wet)
    {
        const int Gs = 64;
        var state = new SimulationState(Gs);
        Array.Fill(state.TemperatureMap, 20);
        Array.Fill(state.PrecipitationMap, rainMm);
        // Land that falls eastwards to the sea, with a hollow in the middle.
        for (var i = 0; i < state.CellCount; i++)
            state.HeightMap[i] = i % Gs is < 8 or >= 56 ? -3000 : 2000 - 30 * (i % Gs);
        var hollow = Gs / 2 * Gs + 30;
        state.HeightMap[hollow] = 800;

        var water = new ErosionEngine(Gs).FindWater(state);
        Assert.Equal(wet ? 270 : 0, water.LakeDepth[hollow]); // full to the rim one cell east, at 1,070 m
        Assert.Equal(hollow, Array.FindIndex(water.LakeDepth, d => d > 0) is >= 0 and var first ? first : hollow);

        var river = hollow + 3;
        Assert.Equal(5, water.Downstream[river]); // east
        Assert.Equal(-1, water.Downstream[Gs / 2 * Gs + 60]); // the sea has no rivers
        // Runoff times area of the 26 cells upstream in each row. The lake may spill into a row beside it.
        var upstream = 3 * 26 * GridGeometry.CellAreaKm2(river, Gs);
        var expected = ErosionEngine.Runoff(20, rainMm) * upstream * 1000 / 3.156e7;
        Assert.Equal(expected, water.Discharge[river - Gs] + water.Discharge[river] + water.Discharge[river + Gs], expected * 0.05);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RiversFillInlandSeasButWavesKeepOceanShelvesUnderWater(bool oceanNearby)
    {
        const int Gs = 64;
        var state = new SimulationState(Gs);
        Array.Fill(state.CrustThicknessMap, 30);
        Array.Fill(state.PrecipitationMap, 1000f);
        // A high coast beside a sea 30 m deep.
        for (var i = 0; i < state.CellCount; i++)
            state.HeightMap[i] = i % Gs < Gs / 2 ? 300 + 10 * (Gs / 2 - i % Gs)
                : oceanNearby && i % Gs > Gs / 2 ? -3000 : -30;
        var strat = new StratigraphyStack();
        for (var i = 0; i < state.CellCount; i++) strat.InitializeBasement(i, false, -100);
        var rivers = new ErosionEngine(Gs);
        for (var t = 0; t < 200; t++)
        {
            // An ocean is too big for one shore to fill.
            for (var i = 0; oceanNearby && i < state.CellCount; i++)
                if (i % Gs > Gs / 2) state.HeightMap[i] = -3000;
            rivers.Tick(t, 1, state, strat, new Xoshiro256ss(1));
        }
        var coast = state.HeightMap[Gs / 2 * Gs + Gs / 2];
        if (oceanNearby) Assert.InRange(coast, -30, -19);
        else Assert.InRange(coast, 0, 200);
    }

    /// <summary>Edge length of thick crust in cells, its area, and the number of separate pieces.</summary>
    private static (int edge, double area, int pieces) Shape(float[] crust, int gs)
    {
        int edge = 0, pieces = 0;
        double area = 0;
        var seen = new bool[crust.Length];
        var around = new int[4];
        for (var start = 0; start < crust.Length; start++)
        {
            if (crust[start] < 20) continue;
            area += GridGeometry.RowWeight(start / gs, gs);
            var count = GridGeometry.Neighbors4(start, gs, around);
            for (var k = 0; k < count; k++) if (crust[around[k]] < 20) edge++;
            if (seen[start]) continue;
            pieces++;
            var open = new Stack<int>([start]);
            seen[start] = true;
            while (open.TryPop(out var i))
            {
                count = GridGeometry.Neighbors4(i, gs, around);
                for (var k = 0; k < count; k++)
                {
                    if (seen[around[k]] || crust[around[k]] < 20) continue;
                    seen[around[k]] = true;
                    open.Push(around[k]);
                }
            }
        }
        return (edge, area, pieces);
    }

    /// <summary>A round continent, 35° in radius, on a planet of otherwise bare ocean floor.</summary>
    private static SimulationState RoundContinent(int gs, bool ownPlate)
    {
        var state = new SimulationState(gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            var (lat, lon) = GridGeometry.CellToLatLon(i, gs);
            var inside = Math.Cos(lat * Math.PI / 180) * Math.Cos(lon * Math.PI / 180) > Math.Cos(35 * Math.PI / 180);
            state.CrustThicknessMap[i] = inside ? 35 : 7;
            state.PlateMap[i] = (ushort)(ownPlate && inside ? 1 : 0);
        }
        return state;
    }

    private static int Advance(PlateAdvector advector, SimulationState state, PlateInfo[] plates, double[] angles)
    {
        var moved = advector.Move(state, plates, angles).SourceOf;
        var crust = (float[])state.CrustThicknessMap.Clone();
        var plate = (ushort[])state.PlateMap.Clone();
        for (var i = 0; i < moved.Length; i++)
        {
            state.CrustThicknessMap[i] = moved[i] < 0 ? 7 : crust[moved[i]];
            state.PlateMap[i] = moved[i] < 0 ? (ushort)0 : plate[moved[i]];
        }
        return moved.Count(s => s < 0);
    }

    [Theory]
    [InlineData(false)] // in the middle of its plate
    [InlineData(true)]  // at the edge of it, pushing over an ocean plate
    public void PlatesAreRigidHoweverFarTheyTravel(bool ownPlate)
    {
        // With nothing but motion, a continent keeps its shape. Rounding every step to the grid used
        // to tear this one into dozens of pieces.
        const int Gs = 128;
        var state = RoundContinent(Gs, ownPlate);
        var before = Shape(state.CrustThicknessMap, Gs);
        PlateInfo[] plates =
        [
            new() { Id = 0, AngularVelocity = new AngularVelocity { Lat = ownPlate ? -20 : 40, Lon = 60 } },
            new() { Id = 1, AngularVelocity = new AngularVelocity { Lat = 40, Lon = 60 } },
        ];
        var step = 1.3 * 2 * Math.PI / Gs;
        var advector = new PlateAdvector(Gs);
        for (var k = 1; k <= 1500; k++)
        {
            Advance(advector, state, plates, [step, step]);
            if (k % 100 != 0) continue;
            var now = Shape(state.CrustThicknessMap, Gs);
            Assert.InRange(now.area / before.area, 0.95, 1.05);
            Assert.InRange(now.pieces, 1, 3); // a cell or two may hang on by a corner only
            // Around a pole cells are slivers, so count edges only while the continent is away from it.
            var nearPole = Enumerable.Range(0, Gs * 6).Any(i => state.CrustThicknessMap[i] >= 20
                || state.CrustThicknessMap[^(i + 1)] >= 20);
            if (!nearPole) Assert.InRange(now.edge, 0, 1.5 * before.edge);
        }
    }

    [Fact]
    public void PlatesThatMoveTogetherNeitherPartNorOverlap()
    {
        const int Gs = 64;
        var state = RoundContinent(Gs, ownPlate: true);
        var pole = new AngularVelocity { Lat = 25, Lon = -70 };
        PlateInfo[] plates = [new() { Id = 0, AngularVelocity = pole }, new() { Id = 1, AngularVelocity = pole }];
        var advector = new PlateAdvector(Gs);
        for (var k = 0; k < 300; k++) Assert.Equal(0, Advance(advector, state, plates, [0.07, 0.07]));
    }

    [Fact]
    public void CollidingContinentsPileUpAllTheirCrust()
    {
        const int Gs = 96;
        var state = new SimulationState(Gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            var lon = (i % Gs + 0.5) * 360 / Gs - 180;
            state.PlateMap[i] = (ushort)(lon < 0 ? 0 : 1);
            state.CrustThicknessMap[i] = Math.Abs(lon) < 60 ? 30 : 7;
            state.HeightMap[i] = Math.Abs(lon) < 60 ? 500 : -4000;
            state.RockAgeMap[i] = -50;
        }
        // Fast enough to travel some cells before the collision brakes them: no slab pulls here.
        var engine = Engine(state,
            new PlateInfo { Id = 0, Area = 0.5, AngularVelocity = new AngularVelocity { Lat = 90, Rate = 4 } },
            new PlateInfo { Id = 1, Area = 0.5, AngularVelocity = new AngularVelocity { Lat = -90, Rate = 4 } });
        double Continents() => Enumerable.Range(0, state.CellCount).Where(i => state.CrustThicknessMap[i] >= 20)
            .Sum(i => GridGeometry.RowWeight(i / Gs, Gs) * state.CrustThicknessMap[i]);
        var before = Continents();
        // Stop before the belt reaches 70 km, where its root founders into the mantle.
        for (var t = 1; t <= 5; t++) engine.Tick(-50 + t, 1);
        Assert.InRange(Continents() / before, 0.99, 1.01);
        Assert.True(state.CrustThicknessMap.Max() > 36, "the crust should have thickened where the continents met");
    }

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    public void ContinentsBreakAlongOldSuturesIntoTwoWholePieces(int gs)
    {
        // A round continent with an old suture 15° east of its centre.
        var state = RoundContinent(gs, ownPlate: true);
        double Lon(int i) => GridGeometry.CellToLatLon(i, gs).lon;
        for (var i = 0; i < state.CellCount; i++)
            if (state.PlateMap[i] == 1 && Math.Abs(Lon(i) - 15) <= 360.0 / gs) state.SutureMap[i] = 1;
        var engine = Engine(state, new PlateInfo { Id = 0, Area = 0.9 }, new PlateInfo { Id = 1, Area = 0.1 });

        var half = engine.WeakestRift(state, 1, new Vector3D(1, 0, 0))!.Value.cells.ToHashSet();
        var plate = Enumerable.Range(0, state.CellCount).Where(i => state.PlateMap[i] == 1).ToList();
        if (plate.Where(half.Contains).Average(Lon) < 15) half = plate.Where(i => !half.Contains(i)).ToHashSet();

        var misplaced = plate.Count(i => half.Contains(i) ? Lon(i) < 15 - 7 : Lon(i) > 15 + 7);
        Assert.InRange(misplaced, 0, plate.Count / 20); // a cut through the middle would misplace a quarter
        foreach (var side in new[] { true, false })
            Assert.Equal(1, Shape([.. Enumerable.Range(0, state.CellCount)
                .Select(i => state.PlateMap[i] == 1 && half.Contains(i) == side ? 30f : 7f)], gs).pieces);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(256)]
    public void PlumesBuildTheSameVolcanoOnAnyGridAndRaiseIslandsFromTheDeepSea(int gs)
    {
        var (state, strat) = Land(gs, (_, _) => -5000);
        var before = Enumerable.Range(0, state.CellCount).Sum(i => GridGeometry.CellAreaKm2(i, gs) * (double)state.CrustThicknessMap[i]);
        VolcanismEngine.BuildVolcano(new HotspotInfo { Lat = 20, Lon = -155, Strength = 1 }, -1, 0.1, state, strat);
        var built = Enumerable.Range(0, state.CellCount).Sum(i => GridGeometry.CellAreaKm2(i, gs) * (double)state.CrustThicknessMap[i]) - before;
        Assert.InRange(built / VolcanismEngine.BasaltLift, 15_000, 16_200); // 0.16 km³ a year

        for (var t = 1; t < 30; t++) VolcanismEngine.BuildVolcano(new HotspotInfo { Lat = 20, Lon = -155, Strength = 1 }, t * 0.1, 0.1, state, strat);
        // A large cell shows the average of a cone and the deep floor around it.
        Assert.InRange(state.HeightMap.Max(), gs < 200 ? -3000 : 500, 5000);
    }

    [Fact]
    public void AMovingPlateCarriesAChainAwayAndStepLengthDoesNotMatter()
    {
        const int Gs = 256;
        var plates = new[] { new PlateInfo { AngularVelocity = new AngularVelocity { Lat = 90, Rate = 1 } } };
        float[] Chain(int steps)
        {
            var (state, strat) = Land(Gs, (_, _) => -5000);
            for (var s = 1; s <= steps; s++) // cells stay put, so the plate's whole turn is pending
                VolcanismEngine.BuildChain(new HotspotInfo { Strength = 1 }, -1, 10.0 / steps, state, strat,
                    new VolcanismEngine.PlateDrift(plates, [s * 10.0 / steps * Math.PI / 180], 1));
            return state.CrustThicknessMap;
        }
        float[] one = Chain(1), many = Chain(10);
        float[] lava = one.Select(c => (float)((c - 7) / VolcanismEngine.BasaltLift)).ToArray();
        var thick = lava.Select((c, i) => (c, lon: GridGeometry.CellToLatLon(i, Gs).lon)).Where(x => x.c > 5).ToList();
        Assert.InRange(thick.Max(x => x.lon) - thick.Min(x => x.lon), 8, 13);
        Assert.InRange(thick.Min(x => x.lon), -11.5, -8); // the plate went east, so its old rock maps to the west
        Assert.InRange(lava.Max(), 6, 10); // 160,000 km³/Ma along 111 km of track, averaged over cells
        Assert.All(one.Zip(many), x => Assert.InRange(x.First - x.Second, -1.5f, 1.5f));
    }

    [Fact]
    public void PlumesHardlyMeltThroughThickContinents()
    {
        double Built(float crust)
        {
            var (state, strat) = Land(128, (_, _) => 0);
            Array.Fill(state.CrustThicknessMap, crust);
            VolcanismEngine.BuildVolcano(new HotspotInfo { Lat = 0, Lon = 0, Strength = 1 }, -1, 0.1, state, strat);
            return state.CrustThicknessMap.Max() - crust;
        }
        Assert.InRange(Built(35) / Built(7), 0.05, 0.3);
    }
}

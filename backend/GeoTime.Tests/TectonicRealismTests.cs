using GeoTime.Core;
using GeoTime.Core.Engines;
using GeoTime.Core.Kernel;
using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Tests;

/// <summary>Behaviour of plates and crust that only shows over geological time.</summary>
public class TectonicRealismTests
{
    private static double AreaWeight(int cell, int gs) => Math.Cos(Math.PI / 2 - (cell / gs + 0.5) / gs * Math.PI);

    private static double AreaFraction(SimulationState s, Func<int, bool> test)
    {
        double hit = 0, all = 0;
        for (var i = 0; i < s.CellCount; i++)
        {
            var w = AreaWeight(i, s.GridSize);
            all += w;
            if (test(i)) hit += w;
        }
        return hit / all;
    }

    private static (SimulationState state, TectonicEngine engine, EventLog log) NewPlanet(uint seed, int gs = 32)
    {
        var state = new SimulationState(gs);
        var planet = new PlanetGenerator(seed).Generate(state, new SimulationPlanetConfig { PlateTectonicsOnsetMa = -5000 });
        var log = new EventLog();
        var engine = new TectonicEngine(new EventBus(), log, seed) { PlateTectonicsOnsetMa = -5000, PlateMobilityRampEndMa = -5000 };
        engine.Initialize(planet.Plates, planet.Hotspots, planet.Atmosphere, state);
        return (state, engine, log);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(42)]
    public void ContinentsNeitherVanishNorCoverThePlanet(uint seed)
    {
        var (state, engine, _) = NewPlanet(seed);
        for (var t = -3000; t < 0; t += 10) engine.Tick(t, 10);

        Assert.InRange(AreaFraction(state, i => state.CrustThicknessMap[i] >= 20), 0.15, 0.65);
        Assert.InRange(state.PlateMap.Distinct().Count(), 3, 20);
        Assert.InRange(state.HeightMap.Max(), 1000, 9500);
        Assert.InRange(state.CrustThicknessMap.Max(), 25, 75);
    }

    [Fact]
    public void PlateMotionDoesNotWearContinentsAway()
    {
        // Thin continental edges used to sink with the ocean floor, which lost over a quarter of
        // the crust in 2 Ga and drowned most of the land. Without rivers nothing feeds the trenches
        // with sediment, so arcs make crust grow here; ReliefTests checks the full balance.
        double Excess(SimulationState s)
        {
            double sum = 0;
            for (var i = 0; i < s.CellCount; i++)
                sum += AreaWeight(i, s.GridSize) * (s.CrustThicknessMap[i] - 7);
            return sum;
        }
        var ratios = new[] { 1u, 7u, 42u }.AsParallel().Select(seed =>
        {
            var (state, engine, _) = NewPlanet(seed, 128);
            var before = Excess(state);
            for (var t = -2000; t < 0; t += 20) engine.Tick(t, 20);
            return Excess(state) / before;
        }).ToList();
        Assert.InRange(ratios.Average(), 0.85, 1.9);
    }

    [Fact]
    public void SmallTicksMovePlatesAsFarAsLargeOnes()
    {
        // One plate turning about the pole: a marker on the equator must travel rate × time.
        static double MarkerTravelDeg(double tick)
        {
            const int Gs = 64;
            var state = new SimulationState(Gs);
            Array.Fill(state.CrustThicknessMap, 7f);
            Array.Fill(state.HeightMap, -4000f);
            var marker = Gs / 2 * Gs + 10;
            state.TerraneMap[marker] = 9;
            var engine = new TectonicEngine(new EventBus(), new EventLog(), 1)
                { PlateTectonicsOnsetMa = -5000, PlateMobilityRampEndMa = -5000 };
            engine.Initialize(
                [new PlateInfo { Id = 0, Area = 1, AngularVelocity = new AngularVelocity { Lat = 90, Rate = 1 } }],
                [], new AtmosphericComposition(), state);
            for (var i = 1; i <= 60 / tick; i++) engine.Tick(-1000 + i * tick, tick);
            var cols = Enumerable.Range(0, Gs).Where(c => state.TerraneMap[Gs / 2 * Gs + c] == 9).ToList();
            Assert.NotEmpty(cols);
            return (cols.Average() - 10) * 360.0 / Gs;
        }

        Assert.InRange(MarkerTravelDeg(0.5), 48, 72);
        Assert.InRange(MarkerTravelDeg(10), 48, 72);
    }

    [Theory]
    [InlineData(5, -5, BoundaryType.CONVERGENT)]
    [InlineData(-5, 5, BoundaryType.DIVERGENT)]
    public void BoundaryTypeFollowsRelativeMotion(double westRate, double eastRate, BoundaryType expected)
    {
        const int Gs = 16;
        var map = Enumerable.Range(0, Gs * Gs).Select(i => (ushort)(i % Gs < Gs / 2 ? 0 : 1)).ToArray();
        PlateInfo Plate(int id, double rate) => new()
            { Id = id, Area = 0.5, AngularVelocity = new AngularVelocity { Lat = 90, Rate = rate } };
        var cells = BoundaryClassifier.Classify(map, [Plate(0, westRate), Plate(1, eastRate)], Gs);

        // Positive rate is eastward, so the western plate drives into the eastern one mid-map.
        var middle = cells.Where(c => c.CellIndex % Gs is Gs / 2 - 1 or Gs / 2).ToList();
        Assert.NotEmpty(middle);
        Assert.All(middle, c => Assert.Equal(expected, c.Type));
    }

    [Fact]
    public void EulerPolesCoverTheWholeSphereAndSomePlatesAreContinental()
    {
        var plates = Enumerable.Range(1, 12).SelectMany(seed =>
            new PlanetGenerator((uint)seed).Generate(new SimulationState(32)).Plates).ToList();
        Assert.Contains(plates, p => p.AngularVelocity.Lat > 45);
        Assert.Contains(plates, p => p.AngularVelocity.Lat < -45);
        Assert.True(plates.Max(p => p.AngularVelocity.Lon) - plates.Min(p => p.AngularVelocity.Lon) > 270);
        Assert.All(plates, p => Assert.InRange(Math.Abs(p.AngularVelocity.Rate), 0, 1.5));
        Assert.Contains(plates, p => !p.IsOceanic);
        Assert.Contains(plates, p => p.IsOceanic);
    }

    [Fact]
    public void CollisionMergesOnlyAfterSustainedContact()
    {
        const int Gs = 32;
        var state = new SimulationState(Gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            state.PlateMap[i] = (ushort)(i % Gs < Gs / 2 ? 0 : 1);
            state.HeightMap[i] = 900;
            state.CrustThicknessMap[i] = 35;
        }
        PlateInfo Plate(int id, double rate) => new()
            { Id = id, Area = 0.5, AngularVelocity = new AngularVelocity { Lat = 90, Rate = rate } };
        var log = new EventLog();
        var engine = new TectonicEngine(new EventBus(), log, 3) { PlateTectonicsOnsetMa = -5000, PlateMobilityRampEndMa = -5000 };
        engine.Initialize([Plate(0, 0.5), Plate(1, -0.5)], [], new AtmosphericComposition(), state);

        for (var i = 1; i <= 20; i++) engine.Tick(-1000 + i, 1);
        Assert.DoesNotContain(log.GetAll(), e => e.Type == "PLATE_MERGE");
        for (var i = 21; i <= 60; i++) engine.Tick(-1000 + i, 1);
        Assert.Single(log.GetAll(), e => e.Type == "PLATE_MERGE");
        Assert.True(log.GetAll().Count(e => e.Type == "PLATE_COLLISION") <= 3);
    }

    [Fact]
    public void PolarColumnsStayBounded()
    {
        var (state, engine, _) = NewPlanet(5);
        for (var t = -2000; t < -1500; t += 5) engine.Tick(t, 5);
        for (var c = 0; c < state.GridSize; c++)
            Assert.InRange(engine.Stratigraphy.GetLayers(c).Count, 1, 64);
    }

    [Fact]
    public void RareGiantEruptionsLeaveGlobalSootButOrdinaryOnesDoNot()
    {
        const int Gs = 16;
        var state = new SimulationState(Gs);
        var stack = new StratigraphyStack();
        stack.EnsureCapacity(state.CellCount);
        var engine = new EventDepositionEngine();
        GeoLogEntry Eruption(double t, double intensity) => new()
            { TimeMa = t, Type = "VOLCANIC_ERUPTION", Description = "", Location = new LatLon(0, 0), Intensity = intensity };
        const int FarCell = 0; // beside the pole, well away from (0, 0)
        double Soot() => stack.GetEventThickness(FarCell, LayerEventType.VolcanicSoot);

        engine.Deposit(state, stack, [Eruption(-100, 0.6)], -100);
        Assert.Equal(0, Soot());
        engine.Deposit(state, stack, [Eruption(-99, 0.95)], -99);
        var first = Soot();
        Assert.True(first > 0);
        engine.Deposit(state, stack, [Eruption(-98, 0.95)], -98);
        Assert.Equal(first, Soot());
        engine.Deposit(state, stack, [Eruption(-60, 0.95)], -60);
        Assert.True(Soot() > first);
    }
}

/// <summary>Ordinary continents must not all count as mountains.</summary>
public class ContinentElevationTests
{
    [Fact]
    public void ANewPlanetIsMostlyBelowMountainHeight()
    {
        using var sim = new GeoTime.Core.SimulationOrchestrator(64);
        sim.GeneratePlanet(42);
        var land = sim.State.HeightMap.Where(h => h > 0).ToList();
        Assert.InRange(land.Average(), 500, 1500);
        Assert.True(land.Count(h => h >= 1500) < land.Count / 2);
    }
}

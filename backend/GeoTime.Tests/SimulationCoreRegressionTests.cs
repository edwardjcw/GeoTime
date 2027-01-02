using GeoTime.Core;
using GeoTime.Core.Engines;
using GeoTime.Core.Kernel;
using GeoTime.Core.Models;
using GeoTime.Core.Proc;
using GeoTime.Core.Services;

namespace GeoTime.Tests;

/// <summary>Regression tests for the surface, climate and life engines and the feature services.</summary>
public class SimulationCoreRegressionTests
{
    private const uint Seed = 77u;

    private static SimulationState MakeState(int gs, Func<int, int, float> height,
        float temp = 15f, float precip = 800f, float soil = 1f)
    {
        var state = new SimulationState(gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            state.HeightMap[i] = height(i / gs, i % gs);
            state.TemperatureMap[i] = temp;
            state.PrecipitationMap[i] = precip;
            state.SoilDepthMap[i] = soil;
        }
        return state;
    }

    private static void DetectLand(SimulationState state, long tick)
        => new FeatureDetectorService().Detect(state, [], [], [], Seed, tick);

    /// <summary>Runs detection and tracking over a series of worlds; returns the registry after each.</summary>
    private static List<FeatureRegistry> Evolve(int gs, params Func<int, int, float>[] worlds)
    {
        var tracker = new FeatureEvolutionTracker();
        var registry = new FeatureRegistry();
        var results = new List<FeatureRegistry>();
        for (var k = 0; k < worlds.Length; k++)
        {
            var state = MakeState(gs, worlds[k]);
            DetectLand(state, k + 1);
            tracker.Track(state, registry, state.FeatureRegistry, k + 1);
            registry = state.FeatureRegistry;
            results.Add(registry);
        }
        return results;
    }

    private static DetectedFeature LandAt(FeatureRegistry registry, int cell)
        => registry.Features.Values.Single(f => f.Type is FeatureType.Continent or FeatureType.Island or FeatureType.IslandChain
                                                && f.CellIndices.Contains(cell));

    private static bool InBox(int r, int c, int r0, int r1, int c0, int c1) => r >= r0 && r < r1 && c >= c0 && c < c1;

    // ── Erosion ───────────────────────────────────────────────────────────────

    [Fact]
    public void Erosion_DrainageArea_AccumulatesDownTheWholeSlope()
    {
        const int gs = 16;
        // A valley falling west to east against the scan order of rows: every row drains to the last column.
        var height = new float[gs * gs];
        for (var i = 0; i < height.Length; i++)
            height[i] = 2000 - 100 * (i % gs) + 40 * Math.Abs(i / gs - 8);
        for (var row = 0; row < gs; row++) height[row * gs] = 5000; // stops flow across the seam

        var area = new ErosionEngine(gs).ComputeDrainageAreaFor(height);

        for (var col = 2; col < gs; col++)
            Assert.True(area[8 * gs + col] > area[8 * gs + col - 1], $"drainage must grow downstream at column {col}");
        Assert.True(area[8 * gs + gs - 1] > gs);
    }

    [Fact]
    public void Erosion_DrainageArea_DoesNotDependOnScanDirection()
    {
        const int gs = 16;
        float North(int r) => 3000 - 150 * r;
        float South(int r) => 3000 - 150 * (gs - 1 - r);
        var down = new float[gs * gs];
        var up = new float[gs * gs];
        for (var i = 0; i < down.Length; i++) { down[i] = North(i / gs); up[i] = South(i / gs); }

        var engine = new ErosionEngine(gs);
        var a = (float[])engine.ComputeDrainageAreaFor(down).Clone();
        var b = (float[])engine.ComputeDrainageAreaFor(up).Clone();
        Assert.Equal(a.Max(), b.Max(), 3);
        Assert.True(a.Max() >= gs);
    }

    // ── Geometry ──────────────────────────────────────────────────────────────

    [Fact]
    public void Centroid_AcrossAntimeridian_StaysOnTheFeature()
    {
        const int gs = 36;
        var cells = new List<int>();
        for (var row = 16; row < 20; row++)
        for (var k = -3; k < 3; k++)
            cells.Add(row * gs + (k + gs) % gs);

        var (lat, lon) = GridGeometry.Centroid(cells, gs);
        Assert.Equal(0, lat, 1);
        Assert.True(Math.Abs(lon) > 179, $"longitude was {lon}");
    }

    [Fact]
    public void Centroid_PolarCapAndRing_AreFinite()
    {
        const int gs = 24;
        var cap = Enumerable.Range(0, 3 * gs).ToList();
        Assert.True(GridGeometry.Centroid(cap, gs).lat > 85);

        var ring = Enumerable.Range(12 * gs, gs).ToList();
        var (lat, lon) = GridGeometry.Centroid(ring, gs);
        Assert.True(float.IsFinite(lat) && float.IsFinite(lon));
        Assert.True(Math.Abs(lat) < 10);
        Assert.All(new[] { GridGeometry.Centroid([], gs).lat, GridGeometry.Centroid([], gs).lon }, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void Detector_ContinentOnAntimeridian_IsOneFeatureWithCorrectCentre()
    {
        const int gs = 32;
        var state = MakeState(gs, (r, c) => r is >= 10 and < 22 && (c >= 27 || c < 5) ? 500f : -3000f);
        DetectLand(state, 1);

        var land = Assert.Single(state.FeatureRegistry.Features.Values, f => f.Type == FeatureType.Continent);
        Assert.True(Math.Abs(land.Current.CenterLon) > 175);
        Assert.Equal(12 * 10, land.CellIndices.Count);
    }

    [Fact]
    public void CellAreas_SumToTheSphere()
    {
        const int gs = 64;
        var total = GridGeometry.AreaKm2(Enumerable.Range(0, gs * gs).ToList(), gs);
        Assert.InRange(total, 5.09e8, 5.11e8);
    }

    // ── Feature identity ──────────────────────────────────────────────────────

    [Fact]
    public void Tracker_ExtinctFeature_IsClosedOnlyOnce()
    {
        const int gs = 32;
        Func<int, int, float> land = (r, c) => InBox(r, c, 10, 20, 5, 15) ? 500f : -3000f;
        Func<int, int, float> sea = (_, _) => -3000f;

        var steps = Evolve(gs, land, sea, sea, sea, sea);

        var id = LandAt(steps[0], 12 * gs + 8).Id;
        var closed = steps[1].Features[id];
        var last = steps[^1].Features[id];
        Assert.Equal(FeatureStatus.Extinct, last.Current.Status);
        Assert.Equal(2, last.Current.SimTickExtinct);
        Assert.Equal(closed.History.Count, last.History.Count);
        Assert.Empty(last.CellIndices);
    }

    [Fact]
    public void Tracker_ExtinctFeatures_AreCapped()
    {
        const int gs = 32;
        var worlds = new List<Func<int, int, float>>();
        // Sixteen islands that jump to a new place every step, so all of them vanish each time.
        for (var k = 0; k < 40; k++)
        {
            var shift = k % 2 * 4;
            worlds.Add((r, c) => r is >= 4 and < 28 && r % 8 is 0 or 1 && (c + shift) % 8 is 0 or 1 && r is >= 4 and < 28 ? 500f : -3000f);
        }

        var last = Evolve(gs, [.. worlds])[^1];
        var extinct = last.Features.Values.Count(f => f.Current.Status == FeatureStatus.Extinct);
        Assert.InRange(extinct, 1, FeatureEvolutionTracker.MaxExtinctFeatures);
    }

    [Fact]
    public void Tracker_IdentitySurvives_WhenScanOrderChanges()
    {
        const int gs = 32;
        Func<int, int, float> before = (r, c) => InBox(r, c, 14, 24, 4, 14) ? 500f : -3000f;
        // A new continent further north is found first and would have taken the old ID.
        Func<int, int, float> after = (r, c) => InBox(r, c, 14, 24, 5, 15) || InBox(r, c, 3, 11, 18, 30) ? 500f : -3000f;

        var steps = Evolve(gs, before, after, after);
        var original = LandAt(steps[0], 18 * gs + 8);
        var same = LandAt(steps[2], 18 * gs + 8);
        var newcomer = LandAt(steps[2], 6 * gs + 24);

        Assert.Equal(original.Id, same.Id);
        Assert.Equal(original.Current.Name, same.Current.Name);
        Assert.NotEqual(original.Id, newcomer.Id);
        Assert.NotEqual(original.Current.Name, newcomer.Current.Name);
        Assert.Equal(LandAt(steps[1], 6 * gs + 24).Id, newcomer.Id);
    }

    [Fact]
    public void Tracker_IdsAreNotReused_AfterExtinction()
    {
        const int gs = 32;
        Func<int, int, float> west = (r, c) => InBox(r, c, 10, 20, 2, 12) ? 500f : -3000f;
        Func<int, int, float> sea = (_, _) => -3000f;
        Func<int, int, float> east = (r, c) => InBox(r, c, 10, 20, 20, 30) ? 500f : -3000f;

        var steps = Evolve(gs, west, sea, east);
        Assert.NotEqual(LandAt(steps[0], 12 * gs + 5).Id, LandAt(steps[2], 12 * gs + 25).Id);
    }

    [Fact]
    public void Tracker_SplitThenMerge_KeepsLineage()
    {
        const int gs = 32;
        Func<int, int, float> whole = (r, c) => InBox(r, c, 8, 24, 2, 26) ? 500f : -3000f;
        Func<int, int, float> split = (r, c) => InBox(r, c, 8, 24, 2, 16) || InBox(r, c, 8, 24, 17, 26) ? 500f : -3000f;

        var steps = Evolve(gs, whole, split, whole);
        var parent = LandAt(steps[0], 10 * gs + 5);
        var large = LandAt(steps[1], 10 * gs + 5);
        var small = LandAt(steps[1], 10 * gs + 22);

        Assert.Equal(parent.Id, large.Id);
        Assert.Equal(parent.Id, small.History[0].SplitFromId);
        Assert.Contains(parent.Current.Name, small.FormerNames);

        var absorbed = steps[2].Features[small.Id];
        Assert.Equal(FeatureStatus.Extinct, absorbed.Current.Status);
        Assert.Equal(parent.Id, absorbed.Current.MergedIntoId);
        Assert.Equal(parent.Id, LandAt(steps[2], 10 * gs + 22).Id);
    }

    // ── Lakes ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Lake_CoversItsOwnCells_NotItsWholeBasin()
    {
        const int gs = 64;
        // A bowl 20 cells wide with a small deep hollow, on a high plateau that slopes to the sea.
        float Height(int r, int c)
        {
            var d = Math.Sqrt((r - 32) * (r - 32) + (c - 32) * (c - 32));
            if (d < 2.5) return 100f;
            if (d < 14) return (float)(300 + 60 * d);
            return InBox(r, c, 10, 54, 10, 54) ? (float)(1300 - 10 * d) : -3000f;
        }
        var state = MakeState(gs, Height, temp: 15f, precip: 600f);
        DetectLand(state, 1);
        new HydroDetectorService().Detect(state, state.FeatureRegistry, Seed, 1);

        var lake = Assert.Single(state.FeatureRegistry.Features.Values,
            f => f.Type is FeatureType.Lake or FeatureType.InlandSea && f.CellIndices.Contains(32 * gs + 32));
        Assert.True(lake.Metrics["catchment_km2"] > 2 * lake.Current.AreaKm2);
        Assert.Equal(GridGeometry.AreaKm2(lake.CellIndices, gs), lake.Current.AreaKm2, 0);
        Assert.DoesNotContain(32 * gs + 43, lake.CellIndices); // high on the bowl's side
        Assert.InRange(lake.Current.CenterLat, -10, 10);
    }

    // ── Weather ───────────────────────────────────────────────────────────────

    [Fact]
    public void BoundaryCurrents_FollowEastCoasts_WhereverTheyAre()
    {
        const int gs = 72;
        SimulationState World(int shift) => MakeState(gs, (_, c) => (c - shift + gs) % gs is >= 10 and < 30 ? 500f : -4000f);

        foreach (var shift in new[] { 0, 25 })
        {
            var weather = WeatherPatternService.ComputeMonthly(1, World(shift));
            var row = (int)((90 - 33.0) / 180 * gs);
            var coast = row * gs + (30 + shift) % gs;
            var midOcean = row * gs + (55 + shift) % gs;
            Assert.True(weather.OceanCurrentV[coast] > weather.OceanCurrentV[midOcean] + 0.5f, "warm current must run poleward along the coast");

            var south = (gs - 1 - row) * gs + (30 + shift) % gs;
            Assert.True(weather.OceanCurrentV[south] < -0.5f, "southern hemisphere current must also run poleward");
        }
        Assert.Empty(OceanCurrents.FindBoundaryCurrents(MakeState(gs, (_, _) => -4000f).HeightMap, gs));
    }

    [Fact]
    public void CloudsCoverStormTracksAndPolesButNotDeserts()
    {
        // Mean sea-level climate of each belt, with the cover that satellites see there.
        Assert.InRange(WeatherEngine.CloudCover(27, 1900), 0.6, 0.85); // equator: 0.7
        Assert.InRange(WeatherEngine.CloudCover(23, 700), 0.4, 0.65);  // subtropical sea: 0.55
        Assert.InRange(WeatherEngine.CloudCover(10, 900), 0.7, 0.9);   // storm tracks: 0.8
        Assert.InRange(WeatherEngine.CloudCover(-15, 250), 0.6, 0.95); // polar: 0.7
        Assert.InRange(WeatherEngine.CloudCover(27, 50), 0.15, 0.3);   // Sahara: 0.2
    }

    [Fact]
    public void ZonalPrecipitation_HasWetAndDryBelts()
    {
        double Belt(int from, int to) => Enumerable.Range(from, to - from).Average(l => WeatherEngine.ZonalPrecipitation(l));
        // Observed zonal means (GPCP): about 1900, 700 and 900 mm/yr, and 980 over the globe.
        Assert.InRange(Belt(0, 8), 1500, 2000);
        Assert.InRange(Belt(20, 33), 600, 850);
        Assert.InRange(Belt(42, 55), 800, 1000);
        Assert.True(Belt(42, 55) > 1.1 * Belt(20, 33));
        var globe = Enumerable.Range(0, 90).Sum(l => WeatherEngine.ZonalPrecipitation(l + 0.5) * Math.Cos((l + 0.5) * Math.PI / 180))
                    / Enumerable.Range(0, 90).Sum(l => Math.Cos((l + 0.5) * Math.PI / 180));
        Assert.InRange(globe, 850, 1060);
        Assert.True(Belt(42, 55) > 2 * Belt(75, 90));
        for (var lat = -90.0; lat < 90; lat += 0.5)
            Assert.True(Math.Abs(WeatherEngine.ZonalPrecipitation(lat + 0.5) - WeatherEngine.ZonalPrecipitation(lat)) < 120, $"jump at {lat}");
    }

    [Fact]
    public void Weather_MountainsCastARainShadow()
    {
        const int gs = 72;
        var row = (int)((90 - 45.0) / 180 * gs); // westerlies: air moves east
        var state = MakeState(gs, (_, c) => c == 30 ? 3500f : c is > 27 and < 45 ? 200f : -3000f, temp: 12f);
        Array.Fill(state.WindUMap, 5f);
        var engine = new WeatherEngine(gs);
        var rng = new Xoshiro256ss(1);
        for (var k = 0; k < 20; k++) engine.Tick(-20 + k, 1, state, rng);

        Assert.True(state.PrecipitationMap[row * gs + 30] > state.PrecipitationMap[row * gs + 29]);
        Assert.True(state.PrecipitationMap[row * gs + 29] > 1.3 * state.PrecipitationMap[row * gs + 32]);
    }

    // ── Climate ───────────────────────────────────────────────────────────────

    [Fact]
    public void Climate_IceAlbedoFeedback_CoolsButStaysBounded()
    {
        const int gs = 32;
        ClimateResult Run(float startTemp, double co2)
        {
            var state = MakeState(gs, (_, c) => c < 10 ? 300f : -3000f, temp: startTemp);
            var atmo = new AtmosphericComposition { N2 = 0.78, O2 = 0.21, CO2 = co2 };
            var engine = new AtmosphereEngine(new EventBus(), new EventLog(), 1, gs);
            engine.Initialize(state, atmo);
            AtmosphereTickResult? last = null;
            for (var k = 0; k < 200; k++) last = engine.Tick(-500 + k, 1);
            Assert.All(state.TemperatureMap, t => Assert.InRange(t, -90f, 70f));
            return last!.Climate;
        }

        var normal = Run(15, 280e-6);
        Assert.InRange(normal.MeanTemperature, 5, 20);
        // The same climate is reached from a frozen and from a hot start.
        Assert.Equal(normal.MeanTemperature, Run(-60, 280e-6).MeanTemperature, 0.5);
        Assert.Equal(normal.MeanTemperature, Run(50, 280e-6).MeanTemperature, 0.5);
        // Low CO2 cools the planet, and the ice adds to that.
        var cold = Run(15, 70e-6);
        Assert.True(cold.MeanTemperature < normal.MeanTemperature - 6);
        Assert.True(cold.AlbedoTemperatureChange < normal.AlbedoTemperatureChange);
        Assert.True(Run(15, 0.05).MeanTemperature > normal.MeanTemperature + 10);
    }

    [Fact]
    public void Climate_WindBelts_BlowTheRightWay()
    {
        Assert.True(ClimateEngine.ZonalWind(15).u < 0);
        Assert.True(ClimateEngine.ZonalWind(15).v < 0);  // toward the equator from the north
        Assert.True(ClimateEngine.ZonalWind(-15).v > 0);
        Assert.True(ClimateEngine.ZonalWind(35).u > 0);
        Assert.True(ClimateEngine.ZonalWind(55).u > 0);
        Assert.True(ClimateEngine.ZonalWind(75).u < 0);
    }

    [Fact]
    public void Weathering_AeolianErosion_IsReachableWithSimulatedWinds()
    {
        const int gs = 32;
        var state = MakeState(gs, (_, _) => 500f, temp: 25f, precip: 50f, soil: 0f);
        var strat = new StratigraphyStack();
        for (var i = 0; i < state.CellCount; i++)
        {
            strat.InitializeBasement(i, false, -4000);
            (var u, var v) = ClimateEngine.ZonalWind(GridGeometry.RowLatDeg(i / gs, gs));
            state.WindUMap[i] = (float)u;
            state.WindVMap[i] = (float)v;
        }
        var result = new WeatheringEngine(gs).Tick(-100, 1, state, strat, new Xoshiro256ss(1));
        Assert.True(result.AeolianEroded > 0);
        Assert.All(state.HeightMap, h => Assert.True(float.IsFinite(h)));
    }

    // ── Atmosphere chemistry ──────────────────────────────────────────────────

    private static AtmosphericComposition RunLife(int gs, double from, double to, double step, double o2)
    {
        var state = MakeState(gs, (_, c) => c < gs / 4 ? 300f : c < gs / 2 ? -100f : -3000f, temp: 18f);
        var atmo = new AtmosphericComposition { N2 = 0.78, O2 = o2, CO2 = 0.001 };
        var strat = new StratigraphyStack();
        for (var i = 0; i < state.CellCount; i++) strat.InitializeBasement(i, state.HeightMap[i] < 0, -4500);
        var engine = new BiomatterEngine(new EventBus(), new EventLog(), 1, gs);
        engine.Initialize(state, atmo, strat);
        for (var t = from; t < to; t += step) engine.Tick(t + step, step);
        return atmo;
    }

    [Fact]
    public void Oxygen_DoesNotDependOnGridSize()
    {
        var coarse = RunLife(16, -2300, -1800, 10, 1e-6);
        var fine = RunLife(64, -2300, -1800, 10, 1e-6);
        Assert.True(coarse.O2 > 0.01);
        Assert.Equal(coarse.O2, fine.O2, coarse.O2 * 0.05);
        Assert.Equal(coarse.CO2, fine.CO2, coarse.CO2 * 0.05);
    }

    [Fact]
    public void Oxygen_DoesNotDependOnStepSize()
    {
        var small = RunLife(16, -2300, -1800, 1, 1e-6);
        var large = RunLife(16, -2300, -1800, 25, 1e-6);
        Assert.Equal(small.O2, large.O2, small.O2 * 0.1);
        Assert.Equal(small.CO2, large.CO2, small.CO2 * 0.1);
    }

    [Fact]
    public void Oxygen_StaysLowEarly_ThenRises_AndStaysBounded()
    {
        const double cyano = 0.05, plankton = 0.05; // productive planet
        double o2 = 0.21, co2 = 0.01, onset = 0;
        for (var t = -4500.0; t <= 0; t += 5)
        {
            o2 = BiomatterEngine.StepOxygen(o2, t, 5, cyano, plankton);
            co2 = BiomatterEngine.StepCarbonDioxide(co2, t, 5, 13, plankton);
            if (t is > -4300 and < -2800) Assert.True(o2 < 1e-3, $"O2 was {o2} at {t}");
            if (onset == 0 && t > -4300 && o2 > 0.01) onset = t;
            Assert.InRange(o2, 0, BiomatterEngine.O2_MAX);
            Assert.InRange(co2, BiomatterEngine.CO2_MIN, BiomatterEngine.CO2_MAX);
        }
        Assert.InRange(onset, -2700, -2200);
        Assert.InRange(o2, 0.15, 0.35);
        Assert.InRange(co2, 2e-4, 1e-3);
    }

    // ── Accumulators and hidden state ─────────────────────────────────────────

    [Fact]
    public void Engines_ApplyAllTime_HoweverItIsDivided()
    {
        const int gs = 16;
        float[] Grow(double step)
        {
            var state = MakeState(gs, (_, _) => 300f, soil: 1f);
            var engine = new VegetationEngine(new EventBus(), new EventLog(), 3, gs, 1.0);
            engine.Initialize(state);
            for (var k = 0; k < (int)Math.Round(6 / step); k++) engine.Tick(-100 + k * step, step);
            return state.BiomassMap;
        }

        var whole = Grow(6);
        Assert.True(whole[0] > 0);
        Assert.Equal(whole, Grow(1));
        Assert.Equal(whole, Grow(0.1)); // 0.1 is not exact in binary, so the last step needs a tolerance
    }

    [Fact]
    public void TickState_RoundTrips_AndToleratesMissingData()
    {
        const int gs = 16;
        var atmo = new AtmosphericComposition { N2 = 0.78, O2 = 0.01, CO2 = 0.001 };

        (float[] height, float[] temp, float[] bio, float[] life, double o2) Run(bool restore)
        {
            var state = MakeState(gs, (r, c) => c < 8 ? 400f + 200 * r : -150f, temp: 5f);
            var air = new AtmosphericComposition { N2 = atmo.N2, O2 = atmo.O2, CO2 = atmo.CO2 };
            var strat = new StratigraphyStack();
            for (var i = 0; i < state.CellCount; i++) strat.InitializeBasement(i, state.HeightMap[i] < 0, -4000);

            (SurfaceEngine s, AtmosphereEngine a, VegetationEngine v, BiomatterEngine b) Make()
            {
                var e = (new SurfaceEngine(new EventBus(), new EventLog(), 1, gs), new AtmosphereEngine(new EventBus(), new EventLog(), 2, gs),
                    new VegetationEngine(new EventBus(), new EventLog(), 3, gs), new BiomatterEngine(new EventBus(), new EventLog(), 4, gs));
                e.Item1.Initialize(state, strat); e.Item2.Initialize(state, air);
                e.Item3.Initialize(state); e.Item4.Initialize(state, air, strat);
                return e;
            }

            var engines = Make();
            for (var k = 0; k < 12; k++)
            {
                if (restore && k == 6)
                {
                    var (s, a, v, b) = engines;
                    var saved = (s.CaptureTickState(), a.CaptureTickState(), v.CaptureTickState(), b.CaptureTickState());
                    engines = Make();
                    engines.s.RestoreTickState(saved.Item1); engines.a.RestoreTickState(saved.Item2);
                    engines.v.RestoreTickState(saved.Item3); engines.b.RestoreTickState(saved.Item4);
                }
                var t = -1500 + 0.7 * k;
                engines.s.Tick(t, 0.7); engines.a.Tick(t, 0.7); engines.v.Tick(t, 0.7); engines.b.Tick(t, 0.7);
            }
            foreach (var bad in new[] { null, Array.Empty<double>(), new[] { 0.0 } })
            {
                engines.s.RestoreTickState(bad!); engines.a.RestoreTickState(bad!);
                engines.v.RestoreTickState(bad!); engines.b.RestoreTickState(bad!);
            }
            return (state.HeightMap, state.TemperatureMap, state.BiomassMap, state.BiomatterMap, air.O2);
        }

        var straight = Run(false);
        var resumed = Run(true);
        Assert.Equal(straight.height, resumed.height);
        Assert.Equal(straight.temp, resumed.temp);
        Assert.Equal(straight.bio, resumed.bio);
        Assert.Equal(straight.life, resumed.life);
        Assert.Equal(straight.o2, resumed.o2);
    }

    // ── Units ─────────────────────────────────────────────────────────────────

    [Fact]
    public void CrossSection_CrustThickness_IsInKilometres()
    {
        var state = MakeState(16, (_, _) => 500f);
        Array.Fill(state.CrustThicknessMap, 35f);
        var engine = new CrossSectionEngine(8);
        engine.Initialize(state, new StratigraphyStack());
        var profile = engine.BuildProfile([new LatLon(0, 0), new LatLon(10, 40)]);
        Assert.All(profile!.Samples, s => Assert.Equal(35, s.CrustThicknessKm, 3));
    }

    [Fact]
    public async Task ContextAssembler_ConvergenceRate_IsPlausibleAndRockAgeIsPositive()
    {
        // 1 deg/Ma is 111 km per million years, which is 11.1 cm/yr.
        Assert.Equal(11.12, GeologicalContextAssembler.CmPerYearPerDegPerMa, 2);

        var sim = new SimulationOrchestrator(32);
        sim.GeneratePlanet(5, new SimulationPlanetConfig { PlateTectonicsOnsetMa = -5000 });
        var fastest = sim.GetPlates()!.Max(p => p.AngularVelocity.Rate);
        var assembler = new GeologicalContextAssembler(sim);
        var found = 0;
        for (var i = 0; i < sim.State.CellCount; i += 7)
        {
            var ctx = (await assembler.AssembleAsync(i))!;
            Assert.InRange(ctx.ConvergenceRateCmPerYear, 0, 2 * fastest * 11.2);
            Assert.True(ctx.RockAgeMyr >= 0);
            if (ctx.ConvergenceRateCmPerYear > 0) found++;
        }
        Assert.True(found > 0);
    }
}

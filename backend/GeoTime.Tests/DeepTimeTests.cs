using GeoTime.Core;
using GeoTime.Core.Engines;
using GeoTime.Core.Kernel;
using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Tests;

/// <summary>What changes over the life of a planet: its Sun, its air, its ice and what falls on it.</summary>
public class DeepTimeTests
{
    private static SimulationState World(int gs, Func<int, int, float> height, float temp = 15)
    {
        var state = new SimulationState(gs);
        for (var i = 0; i < state.CellCount; i++)
        {
            state.HeightMap[i] = height(i / gs, i % gs);
            state.CrustThicknessMap[i] = state.HeightMap[i] >= 0 ? 35 : 7;
            state.TemperatureMap[i] = temp;
            state.PrecipitationMap[i] = 800;
        }
        return state;
    }

    private static double Volume(SimulationState s, Func<int, double> of)
        => Enumerable.Range(0, s.CellCount).Sum(i => GridGeometry.RowWeight(i / s.GridSize, s.GridSize) * of(i));

    // ── Sun and greenhouse ────────────────────────────────────────────────────

    [Fact]
    public void Sun_BrightensWithAge()
    {
        Assert.Equal(1, ClimateEngine.SunBrightness(0), 6);
        Assert.InRange(ClimateEngine.SunBrightness(-4500), 0.71, 0.73);
        Assert.True(ClimateEngine.SunBrightness(-3000) < ClimateEngine.SunBrightness(-1000));
    }

    [Fact]
    public void Greenhouse_MatchesPublishedForcing()
    {
        Assert.InRange(ClimateEngine.Co2Forcing(560e-6), 3.6, 4.1);   // a doubling
        Assert.InRange(ClimateEngine.Co2Forcing(0.05), 37, 39.5);     // 38.1 W/m² at 50,000 ppm
        Assert.Equal(0, ClimateEngine.MethaneForcing(0.7e-6), 6);
        double last = ClimateEngine.MethaneForcing(0);
        for (var ch4 = 1e-7; ch4 < 9e-4; ch4 *= 1.2)
        {
            var now = ClimateEngine.MethaneForcing(ch4);
            Assert.InRange(now - last, 0, 1);
            last = now;
        }
        // Byrne and Goldblatt (2014): 7.2 W/m² at 100 ppm, 9 at most, and less beyond 1,000 ppm.
        double From0(double ch4) => ClimateEngine.MethaneForcing(ch4) - ClimateEngine.MethaneForcing(0);
        Assert.InRange(From0(1e-4), 6.9, 7.6);
        Assert.InRange(From0(1e-3), 8.5, 9.3);
        Assert.True(From0(1e-2) < From0(1e-3));
        Assert.InRange(ClimateEngine.Co2Forcing(0.01), 22, 27);
        Assert.InRange(ClimateEngine.Co2Forcing(0.2), 48, 53);
    }

    [Fact]
    public void Day_WasShorter()
    {
        Assert.Equal(24, ClimateEngine.DayHours(0), 9);
        Assert.InRange(ClimateEngine.DayHours(-500), 21.5, 23.5);
        Assert.InRange(ClimateEngine.DayHours(-2500), 17, 19.5);
        Assert.InRange(ClimateEngine.DayHours(-4500), 6, 12);
        // Belts of wind and rain crowd towards the equator.
        Assert.Equal(40, ClimateEngine.BeltLatitude(40, 0), 9);
        Assert.Equal(-90, ClimateEngine.BeltLatitude(-90, -4000), 9);
        Assert.True(ClimateEngine.BeltLatitude(24, -4000) > 27);
        Assert.True(ClimateEngine.ZonalWind(ClimateEngine.BeltLatitude(28, 0)).u < 0);
        Assert.True(ClimateEngine.ZonalWind(ClimateEngine.BeltLatitude(28, -4000)).u > 0);
    }

    [Fact]
    public void Poles_ChangeMoreThanTheTropics()
    {
        Assert.Equal(50, ClimateEngine.PoleCooling(0, 15), 6);
        Assert.InRange(ClimateEngine.PoleCooling(0, 25), 32, 42);
        Assert.InRange(ClimateEngine.PoleCooling(0, 9), 53, 60);
        Assert.InRange(ClimateEngine.PoleCooling(0, 200), 1, 30);
        Assert.InRange(ClimateEngine.PoleCooling(-4500, -40), 50, 250);
    }

    [Fact]
    public void TodaysAir_AtTheStart_WouldFreezeThePlanet()
        => Assert.True(ClimateEngine.MeanSeaLevelTemperature + ClimateEngine.GlobalWarming(-4500, 280e-6, 0.7e-6) < -30);

    // ── Carbon cycle ──────────────────────────────────────────────────────────

    /// <summary>Temperature and CO₂ of a planet with 30% land once they have settled.</summary>
    private static (double temp, double co2) Settle(double timeMa, double co2, double step = 1, double biomass = 0)
    {
        double temp = 15;
        for (double t = 0; t < 600; t += step)
        {
            temp = ClimateEngine.MeanSeaLevelTemperature + ClimateEngine.GlobalWarming(timeMa, co2, 0.7e-6);
            var land = CarbonCycle.LandSink(0.3 * CarbonCycle.RockWeathering(temp, 900, biomass));
            co2 = CarbonCycle.Step(co2, CarbonCycle.Supply(timeMa), land, temp, step);
        }
        return (temp, co2);
    }

    [Fact]
    public void CarbonCycle_KeepsWaterLiquidThroughTime()
    {
        foreach (var time in new[] { -4400.0, -3500, -2500, -1500, -500, 0 })
            Assert.InRange(Settle(time, 1e-3).temp, 2, 35);
        // The fainter the Sun, the more CO₂ it takes.
        Assert.True(Settle(-4000, 1e-3).co2 > 100 * Settle(0, 1e-3).co2);
    }

    [Fact]
    public void CarbonCycle_ForgetsItsStart_AndTheStepSize()
    {
        var expected = Settle(-2500, 1e-3);
        foreach (var (start, step) in new[] { (1.0, 1.0), (2e-5, 1.0), (1e-3, 25.0), (1e-3, 100.0) })
            Assert.Equal(expected.temp, Settle(-2500, start, step).temp, 0.5);
    }

    [Fact]
    public void CarbonCycle_PlantsSpeedWeathering()
        => Assert.True(Settle(0, 1e-3, biomass: 20).co2 < 0.6 * Settle(0, 1e-3).co2);

    [Fact]
    public void Biomatter_ManyRoundsOnOneMap_DoNotOvershoot()
    {
        // 100 Ma in one step: the temperature map stays as it was, so the engine must allow for the warming itself.
        var state = World(16, (_, c) => c < 5 ? 300f : -3000f, 15);
        var atmo = new AtmosphericComposition { N2 = 0.78, O2 = 1e-6, CO2 = 0.01 };
        var strat = new StratigraphyStack();
        for (var i = 0; i < state.CellCount; i++) strat.InitializeBasement(i, state.HeightMap[i] < 0, -4500);
        var engine = new BiomatterEngine(new EventBus(), new EventLog(), 1, 16);
        engine.Initialize(state, atmo, strat);
        engine.Tick(-3900, 100);
        var warming = (ClimateEngine.Co2Forcing(atmo.CO2) - ClimateEngine.Co2Forcing(0.01)) * ClimateEngine.WarmingPerWatt;
        Assert.InRange(warming, 0, 25);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(25)]
    public void Eruptions_RaiseCarbonDioxide_ThroughOutgassing(double step)
    {
        double Run(double erupted)
        {
            var state = World(16, (_, c) => c < 5 ? 300f : -3000f, 15);
            var atmo = new AtmosphericComposition { N2 = 0.78, O2 = 0.2, CO2 = 0.001 };
            var strat = new StratigraphyStack();
            for (var i = 0; i < state.CellCount; i++) strat.InitializeBasement(i, state.HeightMap[i] < 0, -4500);
            var engine = new BiomatterEngine(new EventBus(), new EventLog(), 1, 16);
            engine.Initialize(state, atmo, strat);
            for (var t = -100.0; t < 0; t += step)
            {
                atmo.CO2 += erupted * step;
                engine.Tick(t + step, step);
            }
            return atmo.CO2;
        }
        double quiet = Run(0), usual = Run(2.1e-6), busy = Run(6e-6);
        Assert.True(quiet < 0.7 * usual && usual < 0.7 * busy, $"{quiet} {usual} {busy}");
    }

    [Fact]
    public void Methane_FallsWhenOxygenRises()
    {
        Assert.Equal(1e-3, BiomatterEngine.Methane(0, 1), 9);
        Assert.InRange(BiomatterEngine.Methane(0.21, 1.3), 0.3e-6, 2e-6);
        Assert.Equal(0, BiomatterEngine.Methane(0, 0));
        // Mats on land keep it up while there is little oxygen, and no longer today.
        Assert.InRange(BiomatterEngine.Methane(0.005, 1, 0.2), 28e-6, 140e-6);
        Assert.InRange(BiomatterEngine.Methane(0.21, 1, 0.2), 0.5e-6, 1e-6);
    }

    [Fact]
    public void NewPlanet_StartsWithAirThatKeepsItWarm()
        => Assert.InRange(CarbonCycle.Balanced(SimClock.INITIAL_TIME, 0.3), 0.1, CarbonCycle.MaxCo2);

    // ── Ocean heat ────────────────────────────────────────────────────────────

    [Fact]
    public void OceanGyres_WarmTheRightShores_AndOnlyMoveHeat()
    {
        const int gs = 128;
        // One ocean between two halves of a continent.
        var height = World(gs, (_, c) => c is >= 40 and < 90 ? -4000f : 300f).HeightMap;
        var engine = new ClimateEngine(gs);
        int Row(double lat) => (int)((90 - lat) / 180 * gs);
        foreach (var south in new[] { 1, -1 })
        {
            var subpolar = engine.CurrentWarmth(height, Row(58 * south));
            Assert.True(subpolar[85] > 2 && subpolar[44] < -2); // Norway against Labrador
            Assert.True(subpolar[92] > 1);                      // the west wind carries it ashore
            var subtropical = engine.CurrentWarmth(height, Row(25 * south));
            Assert.True(subtropical[44] > 1 && subtropical[85] < -1); // Florida against Morocco
            Assert.Equal(0, subpolar.Average(), 6);
        }
        Assert.All(engine.CurrentWarmth(World(gs, (_, _) => -4000f).HeightMap, Row(58)), w => Assert.Equal(0, w));
    }

    // ── Ice sheets ────────────────────────────────────────────────────────────

    [Fact]
    public void IceSheet_IsThickInTheMiddle_AndLowersTheSea()
    {
        const int gs = 128;
        var state = World(gs, (r, _) => r < 14 ? 800f : -3000f, -30);
        var strat = new StratigraphyStack();
        for (var i = 0; i < state.CellCount; i++) strat.InitializeBasement(i, state.HeightMap[i] < 0, -1000);
        var engine = new GlacialEngine(gs);
        engine.Tick(-10, 1, state, strat, new Xoshiro256ss(1));
        float At(int row) => engine.IceThickness[row * gs + 30];
        Assert.InRange(At(0), 2500, GlacialEngine.MAX_ICE_THICKNESS); // some 2000 km from the shore
        Assert.InRange(At(13), 300, 1500);
        for (var row = 1; row < 14; row++) Assert.True(At(row) <= At(row - 1));
        Assert.Equal(0, At(14));
        Assert.InRange(engine.MeltedLayerM(), 20, 110);

        Array.Fill(state.TemperatureMap, 10f);
        engine.Tick(-9, 1, state, strat, new Xoshiro256ss(1));
        Assert.Equal(0, engine.MeltedLayerM());
    }

    [Theory]
    [InlineData(-8, 65, 20, 1000, true)]    // a wet, cold coast, as in southern Greenland
    [InlineData(-2, 70, 20, 800, false)]    // a mild one, as in northern Norway
    [InlineData(-15, 65, 2500, 400, false)] // Siberia: harsh winters, but warm summers
    [InlineData(-3, 47, 300, 1500, false)]  // high, but not high enough in the Alps
    [InlineData(-30, 80, 1000, 100, true)]  // inland Antarctica
    public void Ice_NeedsCoolSummers(double temp, double lat, double seaKm, double precip, bool grows)
        => Assert.Equal(grows, GlacialEngine.YearlyBalance(temp, GlacialEngine.SeasonRange(lat, seaKm), precip) > 0);

    [Fact]
    public void Seasons_MatchKnownPlaces()
    {
        Assert.InRange(GlacialEngine.SeasonRange(62, 2000), 23, 32); // Yakutsk, 29
        Assert.InRange(GlacialEngine.SeasonRange(50, 500), 9, 14);   // Prague, 10
        Assert.InRange(GlacialEngine.SeasonRange(0, 50), 0.3, 2);
        Assert.Equal(1000, GlacialEngine.YearlyBalance(-30, 10, 1000));
        Assert.True(GlacialEngine.YearlyBalance(0, 10, 1000) > GlacialEngine.YearlyBalance(0, 20, 1000));
    }

    [Fact]
    public void IceSheet_SpreadsInland_ButNotOverTheSea()
    {
        // Snow lasts on the cool coast at columns 0-2; ice from there covers the plain whose summers
        // are too warm for snow. An island with the climate of the plain stays bare.
        const int gs = 64;
        var state = World(gs, (r, c) => r is >= 8 and < 14 && c is < 20 or >= 40 and < 50 ? 500f : -3000f, -2);
        for (var i = 0; i < state.CellCount; i++)
        {
            var inland = i / gs is >= 9 and < 13 && i % gs is < 19 or >= 41 and < 49;
            state.TemperatureMap[i] = i % gs < 3 ? -32 : inland ? -8 : -2;
        }
        var strat = new StratigraphyStack();
        for (var i = 0; i < state.CellCount; i++) strat.InitializeBasement(i, state.HeightMap[i] < 0, -1000);
        for (var i = 0; i < state.CellCount; i++) state.PrecipitationMap[i] = 2000;
        var engine = new GlacialEngine(gs);
        // A moment of the orbital cycles with average summers.
        var time = -10.0;
        while (Math.Abs(OrbitalCycles.SeasonStrength(time, 57) - 1) > 0.01) time += 0.001;
        engine.Tick(time, 1, state, strat, new Xoshiro256ss(1));
        Assert.True(engine.IceThickness[11 * gs + 10] > 1000);
        Assert.Equal(0, engine.IceThickness[11 * gs + 30]); // sea
        Assert.Equal(0, engine.IceThickness[11 * gs + 45]); // island
    }

    // ── Short ice ages ────────────────────────────────────────────────────────

    /// <summary>Times between peaks of a wave, averaged over a stretch before <paramref name="timeMa"/>, in ka.</summary>
    private static double PeriodKa(Func<double, double> wave, double timeMa, double spanMa = 2)
    {
        var peaks = new List<double>();
        for (var t = timeMa - spanMa; t < timeMa; t += 0.0005)
            if (wave(t) > wave(t - 0.0005) && wave(t) >= wave(t + 0.0005)) peaks.Add(t);
        return 1000 * (peaks[^1] - peaks[0]) / (peaks.Count - 1);
    }

    [Fact]
    public void OrbitalCycles_MatchKnownPeriods()
    {
        Assert.InRange(PeriodKa(OrbitalCycles.Tilt, 0), 39, 42);
        double Near(double t) => OrbitalCycles.SeasonStrength(t, -65) - OrbitalCycles.SeasonStrength(t, 65);
        Assert.InRange(PeriodKa(Near, 0), 20, 24);
        Assert.InRange(PeriodKa(Near, -1400), 13, 20); // Meyers and Malinverno (2018) find some 14
        Assert.InRange(OrbitalCycles.Eccentricity(0), 0.015, 0.019); // 0.0167
        Assert.InRange(OrbitalCycles.Tilt(0), 23.3, 23.6);
        for (var t = -3.0; t < 0; t += 0.003)
        {
            Assert.InRange(OrbitalCycles.Eccentricity(t), 0, 0.06);
            foreach (var lat in new[] { 65, -65, 85, 0 })
                Assert.InRange(OrbitalCycles.SeasonStrength(t, lat), 0.6, 1.4);
        }
        Assert.True(OrbitalCycles.SeasonStrength(0, 65) < OrbitalCycles.SeasonStrength(0, -65));
    }

    [Fact]
    public void IceAges_ComeAndGoWithinAStep_AndMoveTheSea()
    {
        // Land from the pole to 40 degrees, with a climate that leaves ice near the pole on average.
        const int gs = 64;
        var state = World(gs, (r, c) => r < 18 && c % 32 < 22 ? 400f : -3000f);
        for (var i = 0; i < state.CellCount; i++)
            state.TemperatureMap[i] = (float)(28 - 50 * Math.Pow(Math.Sin(GridGeometry.RowLatDeg(i / gs, gs) * Math.PI / 180), 2));
        var engine = new GlacialEngine(gs);
        double least = 1e9, most = 0, coldest = 0;
        for (var t = -1.0; t < 0; t += 0.005)
        {
            engine.Update(t, state);
            var layer = engine.MeltedLayerM();
            least = Math.Min(least, layer);
            most = Math.Max(most, layer);
            coldest = Math.Min(coldest, engine.IceAgeWarming);
            Assert.InRange(engine.IceAgeWarming, -8, 8);
            Assert.Equal(layer > 0, engine.SeaFallM > 0); // nothing has settled yet
        }
        Assert.True(most > 1.3 * least, $"{least} to {most} m");
        Assert.True(coldest < -0.5);

        // The same moment gives the same ice, whatever came before.
        engine.Update(-0.3, state);
        var ice = (float[])engine.IceThickness.Clone();
        engine.Update(-0.7, state);
        engine.Update(-0.3, state);
        Assert.Equal(ice, engine.IceThickness);

        Array.Fill(state.TemperatureMap, 25f);
        engine.Update(-0.3, state);
        Assert.Equal(0, engine.MeltedLayerM());
        Assert.Equal(0, engine.IceAgeWarming);
    }

    [Fact]
    public void IceAge_SurvivesASave_AndOldSavesKeepTheirSea()
    {
        const int gs = 32;
        var state = World(gs, (r, c) => r < 8 ? 400f : -3000f, -20);
        Array.Fill(state.PrecipitationMap, 800f);
        SurfaceEngine New()
        {
            var engine = new SurfaceEngine(new EventBus(), new EventLog(), 1, gs);
            var strat = new StratigraphyStack();
            for (var i = 0; i < state.CellCount; i++) strat.InitializeBasement(i, state.HeightMap[i] < 0, -1000);
            engine.Initialize(state, strat);
            return engine;
        }
        var first = New();
        first.Tick(-9, 1);
        var saved = first.CaptureTickState();
        var ice = first.GetGlacialEngine();
        Assert.True(ice.SettledLayerM > 0 && ice.SettledLayerM < ice.MeltedLayerM()); // settles slowly

        var second = New();
        second.RestoreTickState(saved);
        Assert.Equal(ice.SettledLayerM, second.GetGlacialEngine().SettledLayerM);
        Assert.Equal(ice.SeaFallM, second.GetGlacialEngine().SeaFallM);
        Assert.Equal(ice.IceAgeWarming, second.GetGlacialEngine().IceAgeWarming);

        second.RestoreTickState(saved[..^3]);
        Assert.Equal(ice.MeltedLayerM(), second.GetGlacialEngine().SettledLayerM, 6);
        Assert.Equal(0, second.GetGlacialEngine().SeaFallM);
    }

    [Fact]
    public void Picture_ShowsTheIceAgeOfTheMoment()
    {
        const int gs = 64;
        using var sim = new GeoTime.Core.SimulationOrchestrator(gs);
        sim.GeneratePlanet(42);
        var ice = sim.GetIce()!;
        (ice.SeaFallM, ice.IceAgeWarming) = (60, -3);
        Array.Clear(ice.IceThickness);
        ice.IceThickness[100] = 1000;
        var bytes = GeoTime.Api.StateBundle.Build(sim);
        float Height(int i) => BitConverter.ToSingle(bytes, 4 * i) - sim.State.HeightMap[i];
        float Warming(int i) => BitConverter.ToSingle(bytes, 4 * (gs * gs + i)) - sim.State.TemperatureMap[i];
        Assert.Equal(60, Height(gs * 32), 1);
        Assert.Equal(60 + GlacialEngine.IceSurface(1000), Height(100), 1);
        Assert.InRange(Warming(gs * 32), -3, 0);             // the equator cools less than the poles
        Assert.True(Warming(gs * 2) < Warming(gs * 32));
    }

    [Fact]
    public void Haze_CoolsOnlyWhereMethaneRivalsCarbonDioxide()
    {
        Assert.Equal(0, ClimateEngine.HazeForcing(280e-6, 0.8e-6));   // today
        Assert.Equal(0, ClimateEngine.HazeForcing(0.05, 1e-3));       // a young planet with plenty of CO₂
        Assert.Equal(-20, ClimateEngine.HazeForcing(1e-3, 1e-3) * ClimateEngine.WarmingPerWatt, 6);
        double last = -100;
        for (var co2 = 1e-3; co2 < 0.1; co2 *= 1.1)
        {
            var now = ClimateEngine.HazeForcing(co2, 1e-3);
            Assert.True(now >= last);
            last = now;
        }
        // The thermostat answers: less rock dissolves under haze, so CO₂ builds up until it clears.
        var co2Now = 1e-3;
        for (var t = 0; t < 400; t++)
        {
            var temp = ClimateEngine.MeanSeaLevelTemperature + ClimateEngine.GlobalWarming(-2700, co2Now, 1e-3);
            co2Now = CarbonCycle.Step(co2Now, CarbonCycle.Supply(-2700),
                CarbonCycle.LandSink(0.3 * CarbonCycle.RockWeathering(temp, 900, 0)), temp, 1, ch4: 1e-3);
        }
        Assert.Equal(0, ClimateEngine.HazeForcing(co2Now, 1e-3), 3);
    }

    // ── Impacts ───────────────────────────────────────────────────────────────

    [Fact]
    public void Impacts_WereFarMoreCommonEarly()
    {
        Assert.Equal(1, ImpactEngine.RelativeRate(0), 2);
        Assert.InRange(ImpactEngine.RelativeRate(-3000), 1, 3);
        Assert.InRange(ImpactEngine.RelativeRate(-4000), 200, 800);
        Assert.Equal(ImpactEngine.RelativeRate(-4000), ImpactEngine.RelativeRate(-4400));
        Assert.True(ImpactEngine.CratersPerMa(0, 1000) < ImpactEngine.CratersPerMa(0, 100) / 100);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(80, -170)]
    public void Impact_DigsABowl_AndKeepsTheRock(double lat, double lon)
    {
        const int gs = 256;
        var state = World(gs, (_, _) => 500f);
        double height = Volume(state, i => state.HeightMap[i]), crust = Volume(state, i => state.CrustThicknessMap[i]);
        ImpactEngine.Strike(state, lat, lon, 800);
        Assert.Equal(height, Volume(state, i => state.HeightMap[i]), Math.Abs(height) * 1e-4);
        Assert.Equal(crust, Volume(state, i => state.CrustThicknessMap[i]), crust * 1e-5);
        var centre = (int)((90 - lat) / 180 * gs) * gs + (int)((lon + 180) / 360 * gs);
        Assert.InRange(state.HeightMap[centre], 500 - 1100 * ImpactEngine.DepthKm(800), 500 - 900 * ImpactEngine.DepthKm(800));
        Assert.True(state.HeightMap.Max() > 700);
    }

    [Fact]
    public void Impacts_RepeatForTheSamePlanetAndTick_AndNameOnlyTheGreatOnes()
    {
        (float[] map, IReadOnlyList<GeoLogEntry> log) Run(int tick)
        {
            var state = World(128, (_, _) => 500f);
            var log = new EventLog();
            ImpactEngine.Tick(-4200, 10, 7, tick, state, log);
            return (state.HeightMap, log.GetByType("IMPACT"));
        }
        var (map, log) = Run(3);
        Assert.Equal(map, Run(3).map);
        Assert.NotEqual(map, Run(4).map);
        Assert.InRange(log.Count, 1, 30);
        Assert.All(log, e => Assert.True(e.SizeKm >= ImpactEngine.WidthOncePer(1, -4200)));
    }

    // ── Rock hardness ─────────────────────────────────────────────────────────

    [Fact]
    public void SoftRock_WearsFaster_OnceItIsMoreThanASkin()
    {
        var strat = new StratigraphyStack();
        strat.InitializeBasement(0, false, -3000);
        void Lay(RockType rock, double metres)
            => strat.PushLayer(0, new StratigraphicLayer { RockType = rock, Thickness = metres, AgeDeposited = -10 });

        Lay(RockType.SED_SHALE, 5);
        Assert.NotEqual(RockType.SED_SHALE, RockStrength.Outcrop(strat, 0, RockType.IGN_GRANITE));
        Lay(RockType.SED_LOESS, 50);
        Assert.Equal(RockType.SED_LOESS, RockStrength.Outcrop(strat, 0, RockType.IGN_GRANITE));
        Assert.True(RockStrength.At(strat, 0, RockType.IGN_GRANITE) > 2 * RockStrength.Erodibility(RockType.IGN_GRANITE));
    }
}

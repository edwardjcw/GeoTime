using GeoTime.Core.Models;
using GeoTime.Core.Kernel;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Vegetation: Miami Model NPP, biomass, forest fires, albedo feedback.</summary>
public sealed class VegetationEngine(
    EventBus bus,
    EventLog log,
    uint seed,
    int gridSize,
    double minTick = 1.0,
    bool enabled = true)
{
    public const double MAX_BIOMASS = 40;
    /// <summary>Plant growth (g/m² a year) of a tropical rainforest, which carries the most biomass.</summary>
    public const double RAINFOREST_NPP = 2200;
    /// <summary>Soil (m) that forests need to stand at their full weight.</summary>
    public const double ROOTING_DEPTH = 0.5;
    /// <summary>
    /// Oxygen share of the air at which roots suffocate, and at which they breathe freely. Barley roots
    /// slow down clearly at 0-2% and not yet at 6%. Less oxygen also means no ozone to stop ultraviolet.
    /// </summary>
    public const double ROOT_O2_MIN = 0.02, ROOT_O2_FULL = 0.06;
    /// <summary>
    /// Time (Ma) that life takes from the first oxygen in the air to plants on land, and from mosses to
    /// forests. The one planet we know took about 1,900 (2,400 to 470 Ma ago) and 80 (Morris and others, 2018).
    /// </summary>
    public const double LAND_PLANTS_MA = 1900, FORESTS_MA = 80;
    /// <summary>
    /// Oxygen share of the air from which that time counts: just above what sunlight alone makes, which is
    /// how the first lasting oxygen is dated in rocks.
    /// </summary>
    public const double LASTING_O2 = 1e-5;
    public const double BASE_FIRE_PROB = 0.05;
    public const double DRY_PRECIP = 400;
    public const double FIRE_BIOMASS_THRESH = 10;
    public const double FIRE_BURN_FRAC = 0.6;

    private readonly Xoshiro256ss _rng = new(seed);
    private readonly double[] _fireRolls = new double[gridSize * gridSize];
    private SimulationState? _state;
    private double _accumulator;
    private AtmosphericComposition? _air;
    /// <summary>Time (Ma) with oxygen in the air so far; NaN when an older save does not say.</summary>
    private double _oxygenatedMa;
    public bool Enabled { get; } = enabled;

    /// <param name="air">The air the plants breathe; null means enough oxygen.</param>
    public void Initialize(SimulationState state, AtmosphericComposition? air = null)
    {
        _state = state;
        _air = air;
        _accumulator = 0;
        _oxygenatedMa = 0;
    }

    public VegetationTickResult? Tick(double timeMa, double deltaMa)
    {
        if (!Enabled || _state == null || deltaMa <= 0) return null;
        _accumulator += deltaMa;
        VegetationTickResult? last = null;
        while (_accumulator >= minTick - SurfaceEngine.TickEpsilon) { _accumulator = Math.Max(0, _accumulator - minTick); last = Process(timeMa - _accumulator, minTick); }
        return last;
    }

    /// <summary>Cross-tick state: [accumulator, RNG (8), time with oxygen].</summary>
    public double[] CaptureTickState()
    {
        var s = new double[2 + Xoshiro256ss.StateDoubles];
        s[0] = _accumulator;
        _rng.CopyStateTo(s.AsSpan(1));
        s[^1] = _oxygenatedMa;
        return s;
    }

    /// <summary>Restore <see cref="CaptureTickState"/> output; missing trailing values are left alone.</summary>
    public void RestoreTickState(double[]? s)
    {
        if (s == null) return;
        if (s.Length > 0) _accumulator = s[0];
        if (s.Length > 1) _rng.RestoreStateFrom(s.AsSpan(1));
        _oxygenatedMa = s.Length >= 2 + Xoshiro256ss.StateDoubles ? s[^1] : double.NaN;
    }

    public static double ComputeNPP(double tempC, double precipMm)
    {
        if (precipMm <= 0) return 0;
        var nppT = 3000 / (1 + Math.Exp(1.315 - 0.119 * tempC));
        var nppP = 3000 * (1 - Math.Exp(-0.000664 * precipMm));
        return Math.Max(0, Math.Min(nppT, nppP));
    }

    /// <summary>
    /// Plant mass (kg/m²) that a place carries once grown, from plant growth (g/m² a year). Trees keep
    /// what they grow for decades and grass for a year or so, so mass rises faster than growth:
    /// roughly 1 in tundra, 9 in boreal forest and 40 in rainforest (Whittaker and Likens, 1975).
    /// </summary>
    public static double StandingBiomass(double npp, double soilDepth, double o2)
        => MAX_BIOMASS * Math.Pow(Math.Min(1, npp / RAINFOREST_NPP), 1.5)
           * Math.Clamp(soilDepth / ROOTING_DEPTH, 0, 1)
           * Math.Clamp((o2 - ROOT_O2_MIN) / (ROOT_O2_FULL - ROOT_O2_MIN), 0, 1);

    /// <summary>How far plants on land have come (0-1), after a time (Ma) with oxygen in the air.</summary>
    public static double PlantEvolution(double oxygenatedMa)
        => Math.Clamp((oxygenatedMa - LAND_PLANTS_MA) / FORESTS_MA, 0, 1);

    public static double ComputeFireProbability(double precip, double biomass)
    {
        if (biomass < FIRE_BIOMASS_THRESH) return 0;
        var prob = BASE_FIRE_PROB;
        if (precip < DRY_PRECIP) prob *= 1 + (DRY_PRECIP - precip) / DRY_PRECIP;
        prob *= 0.5 + 0.5 * Math.Min(biomass / MAX_BIOMASS, 1);
        return Math.Min(prob, 1);
    }

    private VegetationTickResult Process(double timeMa, double deltaMa)
    {
        var sv = _state!;
        var cc = gridSize * gridSize;

        // Pre-generate per-cell fire random rolls sequentially to maintain
        // determinism while allowing the main loop to run in parallel.
        var fireRolls = _fireRolls;
        var o2 = _air?.O2 ?? 0.21;
        if (double.IsNaN(_oxygenatedMa))
            _oxygenatedMa = o2 < LASTING_O2 ? 0 : Math.Max(0, timeMa - BiomatterEngine.REDUCTANT_CROSSOVER_MA);
        if (o2 >= LASTING_O2) _oxygenatedMa += deltaMa;
        var evolved = _air == null ? 1 : PlantEvolution(_oxygenatedMa);
        for (var i = 0; i < cc; i++)
            fireRolls[i] = _rng.Next();

        var lockObj = new object();
        double totalBio = 0, totalNpp = 0;
        int vegCells = 0, fires = 0;

        Parallel.For(0, cc,
            () => (bio: 0.0, npp: 0.0, veg: 0, fire: 0),
            (i, _, local) =>
            {
                // DirtyMask is not consulted: it only covers height changes in the latest tectonic
                // tick, so bare land whose climate or soil became habitable would never be colonised.
                double h = sv.HeightMap[i], temp = sv.TemperatureMap[i];
                double precip = sv.PrecipitationMap[i], soilD = sv.SoilDepthMap[i];

                if (h <= 0 || temp < -10 || precip < 50) { sv.BiomassMap[i] = 0; return local; }

                var npp = ComputeNPP(temp, precip);
                // Forests regrow within centuries, so over a step plants stand at what climate, soil
                // and air allow, less the share that is always recovering from fire.
                var biomass = evolved * StandingBiomass(npp, soilD, o2);
                if (biomass > 0) { local.npp += npp; local.veg++; }

                var fp = ComputeFireProbability(precip, biomass);
                biomass *= 1 - FIRE_BURN_FRAC * fp;
                if (fireRolls[i] < fp * deltaMa) local.fire++; // events are sent after the loop

                sv.BiomassMap[i] = (float)biomass;
                local.bio += biomass;
                return local;
            },
            local =>
            {
                lock (lockObj)
                {
                    totalBio += local.bio;
                    totalNpp += local.npp;
                    vegCells += local.veg;
                    fires += local.fire;
                }
            });

        // Emit fire events after the parallel loop (bus is not thread-safe).
        if (fires > 0)
        {
            bus.Emit("FOREST_FIRE_BATCH", new { fireCount = fires });
            log.Record(new GeoLogEntry { TimeMa = timeMa, Type = "FOREST_FIRE", Description = $"{fires} forest fire(s)" });
        }

        var meanNpp = vegCells > 0 ? totalNpp / vegCells : 0;
        bus.Emit("VEGETATION_UPDATE", new { totalBiomass = totalBio, meanNpp, cellsWithVegetation = vegCells });

        return new VegetationTickResult { TotalBiomass = totalBio, MeanNpp = meanNpp, CellsWithVegetation = vegCells, FireCount = fires };
    }
}

public sealed class VegetationTickResult
{
    public double TotalBiomass { get; set; }
    public double MeanNpp { get; set; }
    public int CellsWithVegetation { get; set; }
    public int FireCount { get; set; }
}

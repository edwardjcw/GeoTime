using System.Diagnostics;
using GeoTime.Core.Compute;
using GeoTime.Core.Models;
using GeoTime.Core.Kernel;
using GeoTime.Core.Proc;
using System.Numerics;

namespace GeoTime.Core.Engines;

/// <summary>Per-phase breakdown of the most recent plate advection pass (milliseconds).</summary>
public sealed record AdvectionPhaseTimings
{
    /// <summary>Working out which plate covers each cell.</summary>
    public double ResolveMs { get; init; }
    /// <summary>Moving the per-cell maps and applying overlap/rift effects.</summary>
    public double ResampleMs { get; init; }
    /// <summary>Moving the stratigraphic columns.</summary>
    public double StratigraphyRemapMs { get; init; }
    public double TotalMs { get; init; }
}

/// <summary>Accumulated time per tectonic phase over one <see cref="TectonicEngine.Tick"/> (milliseconds).</summary>
public sealed class TectonicPhaseTimings
{
    public double AdvectionMs { get; set; }
    public double CollisionMs { get; set; }
    public double BoundaryMs { get; set; }
    public double DynamicsMs { get; set; }
    public double VolcanismMs { get; set; }
}

/// <summary>
/// Main tectonic engine: plate motion, boundary processes, isostasy, volcanism.
/// </summary>
public sealed class TectonicEngine(EventBus bus, EventLog eventLog, uint seed, double minTickInterval = 0.1)
{
    private const double ISOSTATIC_RATIO = 2.7 / 3.3;
    /// <summary>
    /// Height (m) that crust of zero thickness would float at. Puts ordinary 35 km continents near
    /// +1360 m, below mountain height, and 7 km ocean crust near −3700 m.
    /// </summary>
    private const float ISOSTATIC_DATUM_M = -5000f;

    /// <summary>Height (m) at which crust of the given thickness floats.</summary>
    internal static double EquilibriumHeight(double crustKm)
        => crustKm * 1000 * (1 - ISOSTATIC_RATIO) + ISOSTATIC_DATUM_M;
    private const double DEG2RAD = Math.PI / 180.0;
    private const double TWO_PI = 2 * Math.PI;

    /// <summary>Default deep-ocean floor height for rift gap fill (metres).</summary>
    private const float GAP_FLOOR_HEIGHT = -2600f;

    /// <summary>All the sea water, as the depth (m) it would have spread over the whole planet. Earth's is about 2600.</summary>
    internal const double WATER_LAYER_M = 2500;
    /// <summary>The part of it that lies on land as ice (m).</summary>
    public double IceLayerM { get; set; }

    /// <summary>Thermal age (Ma) of the sea floor of a planet whose plates do not move yet.</summary>
    private const double RESURFACING_AGE_MA = 40;

    /// <summary>Thin oceanic crust thickness for newly created rift cells (km).</summary>
    private const float GAP_CRUST_KM = 7f;

    /// <summary>
    /// Minimum fraction of total cells a connected component must have to be kept as part of its plate.
    /// Fragments smaller than this are reassigned to the surrounding plate.
    /// </summary>
    private const double MIN_FRAGMENT_FRACTION = 0.005; // 0.5% of total cells

    /// <summary>
    /// Minimum fraction of total cells a plate must occupy to survive.
    /// Plates below this threshold are absorbed into their largest neighbor.
    /// </summary>
    private const double MIN_PLATE_FRACTION = 0.005; // 0.5% of total cells

    /// <summary>
    /// Minimum fraction of total cells a rift zone must occupy to nucleate a new plate.
    /// </summary>
    private const double MIN_RIFT_PLATE_FRACTION = 0.02; // 2% of total cells

    /// <summary>Maximum number of plates alive at once.</summary>
    private const int MAX_PLATES = 30;

    /// <summary>Accumulated continental-collision Ma before merging two converging plates.</summary>
    private const double COLLISION_MERGE_THRESHOLD_MA = 40.0;

    /// <summary>Uplift of a continental collision front, metres per Ma per °/Ma of closing speed.</summary>
    private const double COLLISION_UPLIFT_PER_MA = 280.0;

    /// <summary>The same along a coast where ocean floor sinks beneath a continent, as in the Andes.</summary>
    private const double SUBDUCTION_UPLIFT_PER_MA = 120.0;

    /// <summary>Half-width (one standard deviation, km) of a mountain belt.</summary>
    private const double MOUNTAIN_BELT_SIGMA_KM = 110;

    /// <summary>Downward pull (m/Ma) on a sinking plate's edge; isostasy limits the trench to ten times this.</summary>
    private const double TRENCH_PULL_PER_MA = 320;

    /// <summary>Uplift where one plate overrides another during advection (metres per Ma).</summary>
    private const double CONTINENTAL_OVERLAP_UPLIFT_PER_MA = 50.0;
    private const double OCEANIC_OVERLAP_UPLIFT_PER_MA = 10.0;

    /// <summary>Share of ocean-floor sediment scraped off at a trench; the rest is subducted (von Huene and Scholl, 1991).</summary>
    private const float SEDIMENT_ACCRETED_SHARE = 0.25f;

    /// <summary>Thickness (km) of the sediment that ordinary ocean floor carries at most.</summary>
    private const float OCEAN_SEDIMENT_KM = 1f;

    /// <summary>Crust thicker than this (km) is too weak to hold itself up and spreads sideways.</summary>
    private const float SPREADING_CRUST_KM = 34f;

    /// <summary>
    /// How much steeper a torn margin may stay than a generated one. At 1, every rift would drain
    /// so much crust into shelves that the continents slowly drown.
    /// </summary>
    private const float TORN_MARGIN_STEEPNESS = 1.5f;

    /// <summary>How long (Ma) after break-up the edges of a rift go on stretching, and how far (km) from it.</summary>
    private const double RIFT_STRETCHING_MA = 30;
    private const double RIFT_REACH_KM = 250;

    /// <summary>
    /// How fast over-thickened crust spreads (km²/Ma). The hot lower crust flows in a channel, which
    /// gives ρg(1 − ρc/ρm)h³/12η: 50 for a channel h = 15 km thick of viscosity η = 7×10²⁰ Pa s,
    /// within the 10¹⁸ to 10²¹ that Clark and Royden (2000) infer around Tibet.
    /// </summary>
    private const double CRUST_DIFFUSIVITY_KM2_PER_MA = 50;

    /// <summary>
    /// How fast a torn edge stretches (km²/Ma): a margin some 150 km wide forms in the 30 Ma a rift
    /// stays hot, and a front that widens by diffusion covers L² = 2κt.
    /// </summary>
    private const double STRETCHING_DIFFUSIVITY_KM2_PER_MA = 150 * 150 / (2 * RIFT_STRETCHING_MA);

    /// <summary>Time (Ma) over which tears along trenches and rifts are mended.</summary>
    private const double SHOAL_LIFETIME_MA = 15.0;

    /// <summary>Time (Ma) for a continental collision to bring two plates to a common motion.</summary>
    private const double COLLISION_BRAKING_TIME_MA = 15.0;

    /// <summary>
    /// Plate speeds (°/Ma about the Euler pole). 1°/Ma is up to 11 cm/yr, so this spans about
    /// 2–13 cm/yr, the range of plates on Earth.
    /// </summary>
    internal const double MIN_PLATE_RATE = 0.2, MAX_PLATE_RATE = 1.2;

    /// <summary>Time (Ma) for plate motions to follow a change in the forces, as in known reorganisations.</summary>
    private const double FORCE_RESPONSE_TIME_MA = 8.0;

    /// <summary>Age (Ma) at which sea floor beside a continent starts to sink.</summary>
    private const double SINKING_AGE_MA = 180;
    private const double MIN_INITIATION_INTERVAL_MA = 20;
    private const double MIN_BASIN_AREA_KM2 = 5e6;
    /// <summary>First speed (°/Ma) of a plate that has just begun to sink.</summary>
    private const double INITIATION_RATE = 0.3;

    /// <summary>Uplift fades to zero as terrain nears this height; gravity limits real ranges to about 9 km.</summary>
    private const float MAX_MOUNTAIN_HEIGHT_M = 9000f;

    /// <summary>Deepest trench floor (metres).</summary>
    private const float MIN_TRENCH_DEPTH_M = -11000f;

    /// <summary>Thickest crust a collision can build (km), as under Tibet.</summary>
    private const float MAX_CRUST_KM = 70f;

    /// <summary>BF-2: Height (m) assigned when filling an ocean gap between colliding continents.</summary>
    private const float COLLISION_WELD_BRIDGE_HEIGHT_M = 120f;

    /// <summary>BF-2: Minimum crust (km) for welded bridge cells.</summary>
    private const float COLLISION_WELD_BRIDGE_CRUST_KM = 28f;

    /// <summary>A plate counts as continental when at least this share of its area is continental crust.</summary>
    internal const double CONTINENTAL_PLATE_AREA_FRACTION = 0.15;

    /// <summary>Thickness (km) at which the roots of an arc founder as fast as melt adds to them, as under the Andes.</summary>
    private const float MAX_ARC_CRUST_KM = 50f;

    /// <summary>Half-width (km, one standard deviation) of the belt in which an arc's magma rises.</summary>
    private const double ARC_BELT_SIGMA_KM = 50;

    /// <summary>Melt rises where the slab passes about 100 km depth, this far (km) in from the trench.</summary>
    private const double ARC_TRENCH_GAP_KM = 170;

    /// <summary>
    /// New crust (km³ per km of trench per Ma) from melting above a sinking plate, per °/Ma of
    /// closing speed. Earth's arcs make about 3 km³ a year along some 40,000 km of trench at
    /// a mean 0.6°/Ma (Stern and Scholl, 2010; Clift and others, 2009).
    /// </summary>
    private const double ARC_PRODUCTION_KM2_PER_MA = 125;

    /// <summary>
    /// Crust that the sinking plate grinds off the edge above it, in the same units: 1.7 km³ a year
    /// on Earth (Stern, 2011). Subducted sediment is separate.
    /// </summary>
    internal const double TRENCH_EROSION_KM2_PER_MA = 71;

    /// <summary>An edge of sea floor thinner than this (km) is gone.</summary>
    private const float WORN_THROUGH_KM = 1;

    /// <summary>Longest plate step in cells; longer ticks are split so collisions are not jumped over.</summary>
    private const double MAX_CELLS_PER_STEP = 4;
    private const int MAX_STEPS_PER_TICK = 16;

    /// <summary>Longest boundary-process step (Ma) used inside long ticks.</summary>
    private const double MAX_SUB_TICK_MA = 1.0;

    /// <summary>Least time between supercontinent breakups (Ma).</summary>
    private const double MIN_BREAKUP_INTERVAL_MA = 10.0;

    /// <summary>
    /// A plate with more continent than this share of the planet traps the mantle's heat until it
    /// splits (Gurnis, 1988). Eurasia holds 0.11, Pangaea held 0.29.
    /// </summary>
    private const double SUPERCONTINENT_FRACTION = 0.13;
    /// <summary>Time (Ma) for that heat to build up again after a break-up.</summary>
    private const double SUPERCONTINENT_HEATING_MA = 60;

    /// <summary>Strength of an old suture relative to a craton, and the half-width (km) of the weak belt around it.</summary>
    private const float SUTURE_STRENGTH = 0.1f;
    private const double SUTURE_BELT_SIGMA_KM = 50;

    /// <summary>Least time between new plates forming at rifts (Ma).</summary>
    private const double MIN_NUCLEATION_INTERVAL_MA = 40.0;

    public StratigraphyStack Stratigraphy { get; } = new();
    private readonly Xoshiro256ss _rng = new(seed);

    private List<PlateInfo> _plates = [];
    private List<HotspotInfo> _hotspots = [];
    private AtmosphericComposition _atmosphere = new() { N2 = 0.78, O2 = 0.21, CO2 = 0.0004, H2O = 0.01 };
    private SimulationState? _state;

    private double _accumulator;

    /// <summary>
    /// Rotation (radians) each plate has built up since cells last moved. Cells move only once a
    /// plate has travelled a whole cell, so slow ticks lose nothing to rounding.
    /// </summary>
    private double[] _pendingAngles = [];
    private double _pendingMa;

    /// <summary>Outlines of the plates and positions of their rock; null until they first move.</summary>
    private PlateAdvector? _advector;

    /// <summary>Continental crust (km × cell area) still to be put back because of rounding at plate edges.</summary>
    private double _owedCrust;

    /// <summary>Crust (km/Ma) that melt adds to each cell during this step.</summary>
    private float[] _arcGrowth = [];
    private bool _hasArcs;
    private int _initialPlateCount;
    private double _lastBreakupMa = double.NegativeInfinity;
    private double _lastNucleationMa = double.NegativeInfinity;

    /// <summary>
    /// True after plate-coupled crust has been established (either via P2 generation when
    /// onset ≤ start, or via the one-time BF-2 onset transition).
    /// </summary>
    private bool _onsetCrustTransitionApplied;

    private double _lastInitiationMa = double.NegativeInfinity;

    // Derived from the maps at every step, so snapshots do not need them.
    private float[] _thermalOffset = [];
    private float[] _beltUplift = [];
    private bool _hasUplift;

    /// <summary>Boundary cells from the latest classification; replaced, never modified, by later ticks.</summary>
    private volatile List<BoundaryCell>? _boundaries;

    /// <summary>Accumulated continental-collision duration per plate pair (normalized key).</summary>
    private readonly Dictionary<long, double> _collisionDurations = new();

    /// <summary>Timing breakdown from the most recent plate advection pass.</summary>
    public AdvectionPhaseTimings LastAdvectionPhaseTimings { get; private set; } = new();

    /// <summary>Time per phase over the most recent tick.</summary>
    public TectonicPhaseTimings LastPhaseTimings { get; private set; } = new();

    /// <summary>Simulation time (Ma) when lateral plate motion begins. Default −3800 (3.8 Ga).</summary>
    public double PlateTectonicsOnsetMa { get; set; } = SimulationPlanetConfig.DefaultPlateTectonicsOnsetMa;

    /// <summary>Simulation time (Ma) when plate mobility reaches full strength. Default −2500.</summary>
    public double PlateMobilityRampEndMa { get; set; } = SimulationPlanetConfig.DefaultPlateMobilityRampEndMa;

    /// <summary>Whether lateral plate advection and boundary classification run at <paramref name="timeMa"/>.</summary>
    public bool IsPlateTectonicsActive(double timeMa) => timeMa >= PlateTectonicsOnsetMa;

    /// <summary>Mobility factor [0, 1] scaling <see cref="AngularVelocity.Rate"/> at <paramref name="timeMa"/>.</summary>
    public double GetPlateMobilityFactor(double timeMa) =>
        SimulationPlanetConfig.ComputePlateMobilityFactor(timeMa, PlateTectonicsOnsetMa, PlateMobilityRampEndMa);

    public void Initialize(List<PlateInfo> plates, List<HotspotInfo> hotspots,
        AtmosphericComposition atmosphere, SimulationState state)
    {
        _plates = plates;
        _hotspots = hotspots;
        _atmosphere = atmosphere;
        _state = state;
        Stratigraphy.EnsureCapacity(state.CellCount);
        for (var i = 0; i < state.CellCount; i++)
            Stratigraphy.InitializeBasement(i, !IsContinental(state, i), state.RockAgeMap[i]);

        // P2 already ran at gen when onset ≤ INITIAL_TIME; otherwise BF-2 transition waits for onset.
        _onsetCrustTransitionApplied = IsPlateTectonicsActive(SimClock.INITIAL_TIME);
        _collisionDurations.Clear();
        _accumulator = 0;
        _pendingAngles = new double[plates.Count];
        _pendingMa = 0;
        _advector = null;
        _owedCrust = 0;
        _initialPlateCount = plates.Count;
        _lastBreakupMa = double.NegativeInfinity;
        _lastNucleationMa = double.NegativeInfinity;
        _lastInitiationMa = double.NegativeInfinity;
        _boundaries = null;
    }

    /// <summary>True when the crust at a cell is thick enough to be continental.</summary>
    internal static bool IsContinental(SimulationState state, int cell)
        => state.CrustThicknessMap[cell] >= PlateAdvector.ContinentalCrustKm;

    /// <summary>True when this side of a convergent boundary is the one sinking into the mantle.</summary>
    internal static bool IsSubducting(SimulationState state, BoundaryCell b)
    {
        if (IsContinental(state, b.CellIndex)) return false;
        if (b.NeighborIndex < 0 || IsContinental(state, b.NeighborIndex)) return true;
        // Thinned margins and arcs are made of old rock too, but they are too light to sink.
        var buoyant = state.CrustThicknessMap[b.CellIndex] >= PlateAdvector.BuoyantCrustKm;
        if (buoyant != state.CrustThicknessMap[b.NeighborIndex] >= PlateAdvector.BuoyantCrustKm) return !buoyant;
        float mine = state.RockAgeMap[b.CellIndex], theirs = state.RockAgeMap[b.NeighborIndex];
        return mine < theirs || (mine == theirs && b.Plate1 < b.Plate2); // older floor is denser
    }

    public async Task<List<EruptionRecord>> TickAsync(double timeMa, double deltaMa, Func<string, Task>? onSubPhase = null)
    {
        // Progress is reported once per phase; waiting here keeps the order callers rely on.
        await Task.Yield();
        return Tick(timeMa, deltaMa, onSubPhase == null ? null : p => onSubPhase(p).GetAwaiter().GetResult());
    }

    public List<EruptionRecord> Tick(double timeMa, double deltaMa, Action<string>? onSubPhase = null)
    {
        if (_state == null || deltaMa <= 0) return [];
        var state = _state;
        var timings = new TectonicPhaseTimings();
        LastPhaseTimings = timings;
        var all = new List<EruptionRecord>();
        var reported = new HashSet<string>();
        void Report(string phase)
        {
            if (onSubPhase != null && reported.Add(phase)) onSubPhase(phase);
        }

        // Snapshot heights before sub-ticks to compute dirty mask afterward.
        var cc = state.CellCount;
        var prevHeight = new float[cc];
        Array.Copy(state.HeightMap, prevHeight, cc);

        var steps = StepCount(timeMa, deltaMa);
        var dt = deltaMa / steps;
        for (var step = 1; step <= steps; step++)
        {
            var t = timeMa - deltaMa + dt * step;
            List<BoundaryCell> boundaries = [];
            Report("tectonic:advection");
            if (IsPlateTectonicsActive(t))
            {
                var sw = Stopwatch.StartNew();
                MaybeApplyOnsetCrustTransition(state, t);
                var moved = AccumulateMotion(state, dt, t);
                timings.AdvectionMs += sw.Elapsed.TotalMilliseconds;

                Report("tectonic:collision");
                sw.Restart();
                if (moved)
                {
                    ConsolidatePlateFragments(state);
                    ManagePlateLifecycle(state, t);
                    MaybeBreakUpSupercontinent(state, t);
                    MaybeStartSubduction(state, t);
                }
                SmoothSeaFloor(state, dt);
                SpreadThickCrust(state, dt, NearYoungRifts(state, t));
                UpdatePlateProperties(state);
                timings.CollisionMs += sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                boundaries = ClassifyBoundaries(state, t);
                _boundaries = boundaries;
                DrivePlates(state, boundaries, dt, t);
                timings.BoundaryMs += sw.Elapsed.TotalMilliseconds;
            }
            else
            {
                Report("tectonic:collision");
            }

            UpdateOceanFloor(state, t);
            UpdateUpliftBelts(state, boundaries);
            UpdateArcBelts(state, boundaries);

            var plumeTime = Stopwatch.StartNew();
            EruptPlumes(state, t, dt);
            timings.VolcanismMs += plumeTime.Elapsed.TotalMilliseconds;

            Report("tectonic:boundaries");
            Report("tectonic:dynamics");
            _accumulator += dt;
            var subTick = Math.Clamp(dt / 10, minTickInterval, Math.Max(minTickInterval, MAX_SUB_TICK_MA));
            while (_accumulator >= subTick)
            {
                _accumulator -= subTick;
                all.AddRange(ProcessTick(t - _accumulator, subTick, boundaries, timings));
            }
        }
        Report("tectonic:volcanism");

        // Update dirty mask: cells where height changed by > 0.5 m need reprocessing.
        var heightMap = state.HeightMap;
        var dirty = state.DirtyMask;
        const float DirtyThreshold = 0.5f;
        for (var i = 0; i < cc; i++)
            dirty[i] = MathF.Abs(heightMap[i] - prevHeight[i]) > DirtyThreshold;

        return all;
    }

    /// <summary>Build the volcanoes above every plume. Old plumes die out and new ones rise elsewhere.</summary>
    private void EruptPlumes(SimulationState state, double timeMa, double deltaMa)
    {
        var drift = new VolcanismEngine.PlateDrift(_plates, _pendingAngles, GetPlateMobilityFactor(timeMa));
        for (var i = 0; i < _hotspots.Count; i++)
        {
            if (_rng.Next() < 1 - Math.Exp(-deltaMa / VolcanismEngine.PlumeLifeMa)) _hotspots[i] = PlanetGenerator.NewHotspot(_rng);
            VolcanismEngine.BuildChain(_hotspots[i], timeMa, deltaMa, state, Stratigraphy, drift);
        }
    }

    /// <summary>Number of steps needed to keep the fastest plate under <see cref="MAX_CELLS_PER_STEP"/>.</summary>
    private int StepCount(double timeMa, double deltaMa)
    {
        var fastest = 0.0;
        foreach (var p in _plates)
            if (p.Area > 0) fastest = Math.Max(fastest, Math.Abs(p.AngularVelocity.Rate));
        var cells = fastest * GetPlateMobilityFactor(timeMa) * deltaMa / 360.0 * _state!.GridSize;
        return (int)Math.Clamp(Math.Ceiling(cells / MAX_CELLS_PER_STEP), 1, MAX_STEPS_PER_TICK);
    }

    private List<EruptionRecord> ProcessTick(
        double timeMa, double deltaMa, List<BoundaryCell> boundaries, TectonicPhaseTimings timings)
    {
        var state = _state!;

        var sw = Stopwatch.StartNew();
        ProcessConvergent(boundaries, deltaMa, timeMa, state);
        ProcessDivergent(boundaries, deltaMa, timeMa, state);
        if (_hasUplift)
            Parallel.For(0, state.CellCount, i =>
            {
                if (_beltUplift[i] > 0) Uplift(state, i, _beltUplift[i] * deltaMa);
            });
        timings.BoundaryMs += sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        ApplyIsostasy(state, deltaMa);
        timings.DynamicsMs += sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        var eruptions = VolcanismEngine.Tick(timeMa, deltaMa, boundaries, _hotspots, state, Stratigraphy, _rng);
        foreach (var e in eruptions)
        {
            if (e.Intensity <= 0.5) continue;
            bus.Emit("VOLCANIC_ERUPTION", new { lat = e.Lat, lon = e.Lon, intensity = e.Intensity });
            eventLog.Record(new GeoLogEntry
            {
                TimeMa = timeMa, Type = "VOLCANIC_ERUPTION",
                Description = $"Eruption at ({e.Lat:F1}°, {e.Lon:F1}°), intensity {e.Intensity:F2}",
                Location = new LatLon(e.Lat, e.Lon),
                Intensity = e.Intensity,
            });
        }

        // Boundary cells, and so eruptions, scale with grid width; the planet's CO₂ output must not.
        var (co2, _) = VolcanismEngine.TotalDegassing(eruptions);
        _atmosphere.CO2 += co2 * 1e-6 * GridConstants.GRID_SIZE / state.GridSize;
        timings.VolcanismMs += sw.Elapsed.TotalMilliseconds;
        return eruptions;
    }

    // ── Boundary classification ────────────────────────────────────────────────

    private List<BoundaryCell> ClassifyBoundaries(SimulationState state, double timeMa)
    {
        var boundaries = BoundaryClassifier.Classify(state.PlateMap, _plates, state.GridSize);
        var mobility = GetPlateMobilityFactor(timeMa);
        if (mobility < 1.0 - 1e-9)
            foreach (var b in boundaries)
                b.RelativeSpeed *= mobility;
        return boundaries;
    }

    /// <summary>Boundary cells from the latest tick (classified on demand before plates first move).</summary>
    public IReadOnlyList<BoundaryCell> GetBoundaries()
    {
        if (_boundaries is { } known) return known;
        if (_state == null) return [];
        return _boundaries = BoundaryClassifier.Classify(_state.PlateMap, _plates.ToArray(), _state.GridSize);
    }

    /// <summary>
    /// Crust (km) that a sinking plate leaves behind on the plate above. Most sediment goes down with
    /// the floor. Thinned margins and young arcs are lighter: the thicker the piece, the more of it
    /// shears off, and at <see cref="PlateAdvector.BuoyantCrustKm"/> all of it stays
    /// (Cloos, 1993; Tetreault and Buiter, 2014).
    /// </summary>
    internal static float ScrapedCrust(float sinkingKm)
    {
        var extra = sinkingKm - GAP_CRUST_KM;
        if (extra <= 0) return 0;
        const float Buoyant = PlateAdvector.BuoyantCrustKm - GAP_CRUST_KM;
        var thick = Math.Clamp((extra - OCEAN_SEDIMENT_KM) / (Buoyant - OCEAN_SEDIMENT_KM), 0, 1);
        return extra * (SEDIMENT_ACCRETED_SHARE + (1 - SEDIMENT_ACCRETED_SHARE) * thick);
    }

    // ── Plate advection ─────────────────────────────────────────────────────────

    private static double RowToLat(int row, int gs) => Math.PI / 2.0 - (row + 0.5) / gs * Math.PI;
    private static double ColToLon(int col, int gs) => (col + 0.5) / gs * TWO_PI - Math.PI;

    /// <summary>
    /// Add this step's rotation to each plate and move the cells once the fastest plate has
    /// travelled at least one cell. Returns true when cells moved.
    /// </summary>
    private bool AccumulateMotion(SimulationState state, double deltaMa, double timeMa)
    {
        if (_pendingAngles.Length < _plates.Count) Array.Resize(ref _pendingAngles, _plates.Count);
        var mobility = GetPlateMobilityFactor(timeMa);
        var furthest = 0.0;
        for (var p = 0; p < _plates.Count; p++)
        {
            _pendingAngles[p] += _plates[p].AngularVelocity.Rate * mobility * DEG2RAD * deltaMa;
            if (_plates[p].Area > 0) furthest = Math.Max(furthest, Math.Abs(_pendingAngles[p]));
        }
        _pendingMa += deltaMa;
        if (furthest < TWO_PI / state.GridSize) return false;

        AdvectPlates(state, _pendingAngles, _pendingMa, timeMa);
        Array.Clear(_pendingAngles);
        _pendingMa = 0;
        return true;
    }

    /// <summary>
    /// Rotate every plate about its Euler pole by <paramref name="angles"/>. Where plates overlap
    /// one overrides the other (building mountains between continents); where none covers a cell
    /// a rift opens and fills with fresh oceanic crust.
    /// </summary>
    private void AdvectPlates(SimulationState state, double[] angles, double elapsedMa, double timeMa)
    {
        var total = Stopwatch.StartNew();
        var gs = state.GridSize;
        var cc = state.CellCount;

        var moved = (_advector ??= new PlateAdvector(gs)).Move(state, _plates, angles);
        var src = moved.SourceOf;
        var under = moved.OverriddenOf;
        var resolveMs = total.Elapsed.TotalMilliseconds;

        // Effects of overlaps, measured on the crust as it was before the move.
        var owed = _owedCrust + ContinentalVolume(state);
        var uplift = new float[cc];
        var addedCrust = new float[cc];
        var sunkCrust = new float[cc];
        var newSuture = new bool[cc];
        Parallel.For(0, cc, i =>
        {
            if (under[i] < 0) return;
            if (IsContinental(state, src[i]) && IsContinental(state, under[i]))
            {
                uplift[i] = (float)(CONTINENTAL_OVERLAP_UPLIFT_PER_MA * elapsedMa);
                addedCrust[i] = state.CrustThicknessMap[under[i]];
                newSuture[i] = true;
                return;
            }
            sunkCrust[i] = state.CrustThicknessMap[under[i]] - GAP_CRUST_KM;
            addedCrust[i] = ScrapedCrust(state.CrustThicknessMap[under[i]]);
            if (IsContinental(state, src[i]))
                uplift[i] = (float)(OCEANIC_OVERLAP_UPLIFT_PER_MA * elapsedMa);
        });

        // Rock and everything lying on it travels with the plate; rifts get bare new ocean floor.
        Resample(state.HeightMap, src, GAP_FLOOR_HEIGHT);
        Resample(state.CrustThicknessMap, src, GAP_CRUST_KM);
        Resample(state.RockTypeMap, src, (byte)RockType.IGN_BASALT);
        Resample(state.RockAgeMap, src, (float)timeMa);
        Resample(state.TerraneMap, src, (ushort)0);
        Resample(state.SutureMap, src, (byte)0);
        Resample(state.SoilTypeMap, src, (byte)SoilOrder.NONE);
        Resample(state.SoilDepthMap, src, 0f);
        Resample(state.OrganicCarbonMap, src, 0f);
        Resample(state.PlateMap, src, ushort.MaxValue);
        AssignRiftCells(state.PlateMap, src, gs);

        owed -= ContinentalVolume(state);
        for (var i = 0; i < cc; i++)
            if (sunkCrust[i] > 0) owed -= sunkCrust[i] * GridGeometry.RowWeight(i / gs, gs);
        _owedCrust = PileUpCollidedCrust(addedCrust, newSuture, owed, gs);

        if (Array.Exists(newSuture, x => x))
        {
            var continental = ContinentalMask(state);
            Belt.Spread(addedCrust, continental, gs, MOUNTAIN_BELT_SIGMA_KM);
            Belt.Spread(uplift, continental, gs, MOUNTAIN_BELT_SIGMA_KM);
        }

        Parallel.For(0, cc, i =>
        {
            if (uplift[i] > 0) Uplift(state, i, uplift[i]);
            if (addedCrust[i] > 0)
                state.CrustThicknessMap[i] += addedCrust[i]; // SpreadThickCrust shares it out
            if (newSuture[i]) state.SutureMap[i] = 1;
        });
        var resampleMs = total.Elapsed.TotalMilliseconds - resolveMs;

        Stratigraphy.RemapFromSources(src, timeMa);
        var totalMs = total.Elapsed.TotalMilliseconds;
        LastAdvectionPhaseTimings = new AdvectionPhaseTimings
        {
            ResolveMs = resolveMs,
            ResampleMs = resampleMs,
            StratigraphyRemapMs = totalMs - resolveMs - resampleMs,
            TotalMs = totalMs,
        };
        eventLog.Record(new GeoLogEntry
        {
            TimeMa = timeMa,
            Type = "ADVECT_PHASE_STATS",
            Description = $"Advect={totalMs:F1}ms | resolve={resolveMs:F1}ms | resample={resampleMs:F1}ms | strat={LastAdvectionPhaseTimings.StratigraphyRemapMs:F1}ms",
        });
    }

    /// <summary>
    /// Continents are too light to sink, so a collision piles up exactly as much crust as it covers.
    /// Overlaps are counted in whole cells, which is a little off each time; scaling what piles up
    /// keeps the planet's total right. Returns what could not be settled in this step.
    /// </summary>
    /// <param name="owed">Crust that the plates' move took off the map, without what sank.</param>
    private static double PileUpCollidedCrust(float[] added, bool[] collided, double owed, int gs)
    {
        double covered = 0;
        for (var i = 0; i < added.Length; i++)
            if (collided[i]) covered += (added[i] - GAP_CRUST_KM) * GridGeometry.RowWeight(i / gs, gs);
        if (covered <= 0) return owed;
        var scale = Math.Clamp(owed / covered, 0.5, 1.5);
        for (var i = 0; i < added.Length; i++)
            if (collided[i]) added[i] = (float)(GAP_CRUST_KM + (added[i] - GAP_CRUST_KM) * scale);
        return owed - scale * covered;
    }

    /// <summary>All crust beyond what bare ocean floor has, in km × relative cell area.</summary>
    private static double ContinentalVolume(SimulationState state)
    {
        var gs = state.GridSize;
        var rows = new double[gs];
        Parallel.For(0, gs, row =>
        {
            double sum = 0;
            for (var i = row * gs; i < (row + 1) * gs; i++) sum += state.CrustThicknessMap[i] - GAP_CRUST_KM;
            rows[row] = sum * GridGeometry.RowWeight(row, gs);
        });
        return rows.Sum();
    }

    private static void Resample<T>(T[] map, int[] sourceOf, T riftValue)
    {
        var old = (T[])map.Clone();
        Parallel.For(0, map.Length, i => map[i] = sourceOf[i] < 0 ? riftValue : old[sourceOf[i]]);
    }

    /// <summary>
    /// Give rift cells to the bordering plates, growing inwards one ring at a time so a rift is
    /// shared between both sides like a spreading ridge.
    /// </summary>
    private static void AssignRiftCells(ushort[] plateMap, int[] sourceOf, int gs)
    {
        var open = new List<int>();
        for (var i = 0; i < sourceOf.Length; i++) if (sourceOf[i] < 0) open.Add(i);

        while (open.Count > 0)
        {
            var filled = new List<(int cell, ushort plate)>();
            var rest = new List<int>();
            foreach (var cell in open)
            {
                var plate = ushort.MaxValue;
                foreach (var ni in EnumerateNeighbors(cell / gs, cell % gs, gs))
                    if (plateMap[ni] != ushort.MaxValue) { plate = plateMap[ni]; break; }
                if (plate == ushort.MaxValue) rest.Add(cell);
                else filled.Add((cell, plate));
            }
            if (filled.Count == 0) // no plate survives anywhere: fall back to plate 0
            {
                foreach (var cell in rest) plateMap[cell] = 0;
                return;
            }
            foreach (var (cell, plate) in filled) plateMap[cell] = plate;
            open = rest;
        }
    }

    /// <summary>
    /// Trenches and rifts cut plates along whole cells, which splits single cells off shelves and
    /// leaves holes behind. This mends such tears below sea level with a median filter,
    /// which keeps the edges of shelves. Crust is conserved and only moves to adjoining cells.
    /// </summary>
    internal static void SmoothSeaFloor(SimulationState state, double deltaMa)
    {
        var gs = state.GridSize;
        var crust = state.CrustThicknessMap;
        var before = (float[])crust.Clone();
        var share = (float)(1 - Math.Exp(-deltaMa / SHOAL_LIFETIME_MA));
        var fall = new float[crust.Length]; // thickness that leaves each cell for its neighbours
        var perWeight = new float[crust.Length];
        Parallel.For(1, gs - 1, row =>
        {
            Span<float> around = stackalloc float[9];
            // Cells narrow towards the poles, so share out volumes rather than thicknesses.
            float above = (float)(GridGeometry.RowWeight(row - 1, gs) / GridGeometry.RowWeight(row, gs)),
                  below = (float)(GridGeometry.RowWeight(row + 1, gs) / GridGeometry.RowWeight(row, gs));
            for (var col = 0; col < gs; col++)
            {
                var i = row * gs + col;
                if (state.HeightMap[i] >= 0) continue;
                int west = col == 0 ? gs - 1 : -1, east = col == gs - 1 ? 1 - gs : 1, n = 0;
                float here = before[i], low = here, high = here;
                for (var r = i - gs; r <= i + gs; r += gs)
                {
                    float a = before[r + west], b = before[r], c = before[r + east];
                    (around[n], around[n + 1], around[n + 2]) = (a, b, c);
                    n += 3;
                    low = Math.Min(low, Math.Min(a, Math.Min(b, c)));
                    high = Math.Max(high, Math.Max(a, Math.Max(b, c)));
                }
                if (high - low < 1) continue;
                var total = (Weight(around[0]) + Weight(around[1]) + Weight(around[2])) * above
                            + Weight(around[3]) + Weight(around[5])
                            + (Weight(around[6]) + Weight(around[7]) + Weight(around[8])) * below;
                around.Sort();
                var median = around[4];
                fall[i] = (here - median) * share;
                perWeight[i] = fall[i] / total;
            }
        });
        Parallel.For(0, gs, row =>
        {
            for (var col = 0; col < gs; col++)
            {
                var i = row * gs + col;
                int west = col == 0 ? gs - 1 : -1, east = col == gs - 1 ? 1 - gs : 1;
                var gained = perWeight[i + west] + perWeight[i + east];
                if (row > 0) gained += perWeight[i - gs + west] + perWeight[i - gs] + perWeight[i - gs + east];
                if (row < gs - 1) gained += perWeight[i + gs + west] + perWeight[i + gs] + perWeight[i + gs + east];
                crust[i] = before[i] - fall[i] + gained * Weight(before[i]);
            }
        });

        // Crust returns to the thicker body it was split from, not to open ocean floor.
        static float Weight(float km) => Math.Max(0, km - GAP_CRUST_KM) + 0.01f;
    }

    /// <summary>
    /// Cells within <see cref="RIFT_REACH_KM"/> of sea floor younger than <see cref="RIFT_STRETCHING_MA"/>.
    /// A continent's edge stretches while the rift beside it is hot; afterwards it cools, stiffens
    /// and keeps its shape (McKenzie, 1978).
    /// </summary>
    private static bool[] NearYoungRifts(SimulationState state, double timeMa)
    {
        var gs = state.GridSize;
        var near = new bool[state.CellCount];
        Parallel.For(0, near.Length, i =>
            near[i] = state.CrustThicknessMap[i] < 10 && timeMa - state.RockAgeMap[i] < RIFT_STRETCHING_MA);
        GridGeometry.Widen(near, gs, RIFT_REACH_KM);
        return near;
    }

    /// <summary>
    /// Let weak crust flow sideways: crust above <see cref="SPREADING_CRUST_KM"/> into thinner
    /// neighbours, and continental edges steeper than <see cref="ContinentShaper.MarginCrust"/>
    /// (times <see cref="TORN_MARGIN_STEEPNESS"/>) out over the sea floor, which gives the coasts
    /// of a torn continent their shelves. Volume is conserved, so land lost where continents
    /// overlap returns as they widen again, and plateaus sink back instead of staying at full
    /// height for ever.
    /// </summary>
    /// <param name="rifting">Cells warm enough from a rift to stretch; null for all.</param>
    internal static void SpreadThickCrust(SimulationState state, double deltaMa, bool[]? rifting = null)
    {
        var gs = state.GridSize;
        var crust = state.CrustThicknessMap;
        var northKm = Math.PI * GridGeometry.EarthRadiusKm / gs;
        // At most a fifth of the excess goes to one neighbour per pass; long steps take several passes.
        const float Viscous = (float)(CRUST_DIFFUSIVITY_KM2_PER_MA / STRETCHING_DIFFUSIVITY_KM2_PER_MA);
        var reach = STRETCHING_DIFFUSIVITY_KM2_PER_MA * deltaMa;
        var passes = Math.Max(1, (int)Math.Ceiling(reach / (0.2 * northKm * northKm)));
        for (var pass = 0; pass < passes; pass++)
        {
            var before = (float[])crust.Clone();
            Parallel.For(0, gs, row =>
            {
                var width = GridGeometry.RowWeight(row, gs);
                var eastKm = 2 * northKm * width;
                var alongRow = (float)Math.Min(0.2, reach / passes / (eastKm * eastKm));
                var acrossRows = reach / passes / (northKm * northKm);
                // Both cells of a pair must trade the same volume, so each divides by its own width.
                float Share(int other) => (float)(acrossRows * (width + GridGeometry.RowWeight(other, gs)) / (2 * width));
                float up = row > 0 ? Share(row - 1) : 0, down = row < gs - 1 ? Share(row + 1) : 0;
                for (var col = 0; col < gs; col++)
                {
                    var i = row * gs + col;
                    var change = alongRow * (Flow(i, row * gs + (col + gs - 1) % gs, eastKm)
                                             + Flow(i, row * gs + (col + 1) % gs, eastKm));
                    if (row > 0) change += up * Flow(i, i - gs, northKm);
                    if (row < gs - 1) change += down * Flow(i, i + gs, northKm);
                    if (change != 0) crust[i] = before[i] + change;
                }
            });

            // What runs in from one neighbour, relative to stretching: from the thicker side to the thinner.
            float Flow(int i, int n, double km)
            {
                float here = before[i], there = before[n];
                if (here < PlateAdvector.ContinentalCrustKm && there < PlateAdvector.ContinentalCrustKm) return 0;
                var change = Viscous * (Math.Max(0, there - SPREADING_CRUST_KM) - Math.Max(0, here - SPREADING_CRUST_KM));
                if (rifting != null && !(rifting[i] && rifting[n])) return change;
                // Two cells on a settled margin are as far apart as their thicknesses say. If they are
                // nearer, the edge is too steep. Sea floor counts as the outer edge.
                var apart = Math.Abs(ContinentShaper.MarginDistanceKm(there) - ContinentShaper.MarginDistanceKm(here));
                var settled = (float)(km * TORN_MARGIN_STEEPNESS);
                if (apart > settled)
                    change += (Math.Clamp(there, PlateAdvector.ContinentalCrustKm, SPREADING_CRUST_KM)
                               - Math.Clamp(here, PlateAdvector.ContinentalCrustKm, SPREADING_CRUST_KM)) * (1 - settled / apart);
                return change;
            }
        }

        // Roots deeper than this turn dense and founder into the mantle.
        Parallel.For(0, crust.Length, i => crust[i] = Math.Min(crust[i], MAX_CRUST_KM));
    }

    /// <summary>Raise terrain, tapering off towards <see cref="MAX_MOUNTAIN_HEIGHT_M"/>.</summary>
    private static void Uplift(SimulationState state, int cell, double metres)
    {
        var h = state.HeightMap[cell];
        var room = Math.Clamp(1 - h / MAX_MOUNTAIN_HEIGHT_M, 0, 1);
        state.HeightMap[cell] = Math.Max(h, Math.Min(MAX_MOUNTAIN_HEIGHT_M, h + (float)(metres * room)));
    }

    /// <summary>
    /// Refresh plate centres, areas and continental/oceanic class from the maps, weighting each
    /// cell by its true area so polar rows do not dominate.
    /// </summary>
    private void UpdatePlateProperties(SimulationState state)
        => PlateProperties.Update(state, _plates);

    // ── Boundary processes ──────────────────────────────────────────────────────

    private void ProcessConvergent(List<BoundaryCell> boundaries, double deltaMa, double timeMa, SimulationState state)
    {
        HashSet<(int, int)>? colliding = null;
        GrowArcs(state, deltaMa);
        ErodeTrenchEdges(state, boundaries, deltaMa, timeMa);
        foreach (var b in boundaries)
        {
            if (b.Type != BoundaryType.CONVERGENT) continue;
            var ci = b.CellIndex;
            var bothContinental = IsContinental(state, ci)
                && b.NeighborIndex >= 0 && IsContinental(state, b.NeighborIndex);

            if (bothContinental)
            {
                // The belt rises in ProcessTick; crust thickens where the plates overlap, in AdvectPlates.
                state.SutureMap[ci] = 1;
                Stratigraphy.ApplyDeformation(ci, 2 * deltaMa, 0, DeformationType.FOLDED);
            }
            else if (!WeldPinchedGap(b, state))
            {
                if (IsSubducting(state, b))
                {
                    state.HeightMap[ci] = Math.Max(MIN_TRENCH_DEPTH_M, state.HeightMap[ci] - (float)(TRENCH_PULL_PER_MA * deltaMa));
                }
                continue;
            }

            // Many cells share one collision: advance its clock once per step, not once per cell.
            var pair = (Math.Min(b.Plate1, b.Plate2), Math.Max(b.Plate1, b.Plate2));
            if ((colliding ??= []).Add(pair)) RecordCollision(b, state, timeMa);
        }

        // Only sustained contact leads to a merger: pairs that have parted lose the time they built up.
        foreach (var key in _collisionDurations.Keys.ToList())
        {
            if (colliding != null && colliding.Contains(((int)(key >> 32), (int)(key & 0xFFFFFFFF)))) continue;
            var left = _collisionDurations[key] - deltaMa;
            if (left > 0) _collisionDurations[key] = left;
            else _collisionDurations.Remove(key);
        }

        if (colliding == null) return;
        foreach (var (p1, p2) in colliding)
        {
            var key = MakePlatePairKey(p1, p2);
            var duration = _collisionDurations.GetValueOrDefault(key) + deltaMa;
            _collisionDurations[key] = duration;
            BrakeCollision(p1, p2, deltaMa);
            if (duration >= COLLISION_MERGE_THRESHOLD_MA) TryMergeCollidingPlates(p1, p2, state, timeMa);
        }
    }

    /// <summary>
    /// Rate (km/Ma) at which melt above this step's sinking slabs thickens the crust. It rises in a
    /// belt at a fixed distance from the trench, on the upper plate only, and does not depend on the
    /// size of the cells it is drawn with.
    /// </summary>
    internal void UpdateArcBelts(SimulationState state, List<BoundaryCell> boundaries)
    {
        var gs = state.GridSize;
        if (_arcGrowth.Length != state.CellCount) _arcGrowth = new float[state.CellCount];
        else Array.Clear(_arcGrowth);
        _hasArcs = false;
        const double ReachKm = ARC_TRENCH_GAP_KM + 2 * ARC_BELT_SIGMA_KM;
        var northKm = Math.PI * GridGeometry.EarthRadiusKm / gs;
        var rows = (int)Math.Ceiling(ReachKm / northKm);
        // Distance (km) to the nearest trench of the same plate, as the square of a chord.
        var nearest = new float[state.CellCount];
        var speed = new float[state.CellCount];
        Array.Fill(nearest, float.MaxValue);
        double melt = 0; // km³/Ma
        foreach (var b in boundaries)
        {
            if (!IsAboveSlab(state, b)) continue;
            _hasArcs = true;
            melt += ARC_PRODUCTION_KM2_PER_MA * b.RelativeSpeed * TrenchLengthKm(state, b.CellIndex);
            int row = b.CellIndex / gs, col = b.CellIndex % gs;
            var here = UnitVector(RowToLat(row, gs), ColToLon(col, gs));
            for (var r = Math.Max(0, row - rows); r <= Math.Min(gs - 1, row + rows); r++)
            {
                var cols = Math.Min(gs / 2, (int)Math.Ceiling(ReachKm / (2 * northKm * GridGeometry.RowWeight(r, gs))));
                for (var dc = -cols; dc <= cols; dc++)
                {
                    var i = r * gs + (col + dc + gs) % gs;
                    if (state.PlateMap[i] != b.Plate1) continue;
                    var apart = (float)((UnitVector(RowToLat(r, gs), ColToLon(i % gs, gs)) - here).Length * GridGeometry.EarthRadiusKm);
                    if (apart >= nearest[i]) continue;
                    nearest[i] = apart;
                    speed[i] = (float)b.RelativeSpeed;
                }
            }
        }
        if (!_hasArcs) return;
        // The trench runs along the outer side of its cell, so a cell reaches from `near` to `near` + one row.
        Parallel.For(0, state.CellCount, i =>
        {
            if (nearest[i] > ReachKm) return;
            var share = ArcShareWithin(nearest[i] + northKm) - ArcShareWithin(nearest[i]);
            _arcGrowth[i] = (float)(speed[i] * share);
        });
        // Trenches bend and plates end, so share out the melt instead of trusting the profile's width.
        double shares = 0;
        for (var i = 0; i < _arcGrowth.Length; i++)
            if (_arcGrowth[i] > 0) shares += _arcGrowth[i] * GridGeometry.CellAreaKm2(i, gs);
        var scale = shares > 0 ? (float)(melt / shares) : 0;
        Parallel.For(0, _arcGrowth.Length, i => _arcGrowth[i] *= scale);
    }

    /// <summary>Part of an arc's melt that rises within this distance (km) of the trench.</summary>
    private static double ArcShareWithin(double km)
    {
        // A smooth step with the standard deviation of the belt: its slope is a parabola of half width σ√5.
        var half = ARC_BELT_SIGMA_KM * Math.Sqrt(5);
        var x = Math.Clamp((km - ARC_TRENCH_GAP_KM + half) / (2 * half), 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>
    /// Length (km) of plate border along a cell. Borders on a grid are staircases, longer than the
    /// line they stand for by 4/π on average.
    /// </summary>
    internal static double TrenchLengthKm(SimulationState state, int cell)
    {
        int gs = state.GridSize, row = cell / gs, plate = state.PlateMap[cell];
        var northKm = Math.PI * GridGeometry.EarthRadiusKm / gs;
        double edge = 0;
        foreach (var n in EnumerateNeighbors(row, cell % gs, gs))
        {
            if (state.PlateMap[n] == plate) continue;
            edge += n / gs == row ? northKm
                : northKm * (GridGeometry.RowWeight(row, gs) + GridGeometry.RowWeight(n / gs, gs));
        }
        return edge * Math.PI / 4;
    }

    /// <summary>True for a cell on the upper plate at a trench.</summary>
    private static bool IsAboveSlab(SimulationState state, BoundaryCell b)
        => b.Type == BoundaryType.CONVERGENT && b.NeighborIndex >= 0
           && !IsContinental(state, b.NeighborIndex) && !IsSubducting(state, b);

    /// <summary>
    /// The sinking plate grinds away the edge of a continent or arc above it. An edge worn too thin
    /// to float gives way: the trench moves in, sea floor of the sinking plate takes its place, and
    /// what was left of it is pushed under the land behind. An edge of sea floor wears right through
    /// before it goes. This trims the continents that arcs thicken, so they do not widen for ever.
    /// </summary>
    internal void ErodeTrenchEdges(SimulationState state, List<BoundaryCell> boundaries, double deltaMa, double timeMa)
    {
        var gs = state.GridSize;
        var crust = state.CrustThicknessMap;
        foreach (var b in boundaries)
        {
            int i = b.CellIndex, n = b.NeighborIndex, plate = state.PlateMap[i];
            if (!IsAboveSlab(state, b) || state.PlateMap[n] == plate || crust[n] >= PlateAdvector.BuoyantCrustKm) continue;
            var floats = crust[i] >= PlateAdvector.BuoyantCrustKm;
            var worn = TRENCH_EROSION_KM2_PER_MA * b.RelativeSpeed * deltaMa
                * TrenchLengthKm(state, i) / GridGeometry.CellAreaKm2(i, gs);
            crust[i] = (float)Math.Max(floats ? GAP_CRUST_KM : 0, crust[i] - worn);
            if (crust[i] >= (floats ? PlateAdvector.BuoyantCrustKm : WORN_THROUGH_KM)) continue;

            var behind = EnumerateNeighbors(i / gs, i % gs, gs)
                .Where(k => state.PlateMap[k] == plate && crust[k] >= PlateAdvector.BuoyantCrustKm).ToList();
            if (floats && behind.Count == 0) continue; // a lone island sinks when the plates next move
            var left = Math.Max(0, crust[i] - GAP_CRUST_KM) * GridGeometry.RowWeight(i / gs, gs) / behind.Count;
            foreach (var k in behind) crust[k] += (float)(left / GridGeometry.RowWeight(k / gs, gs));
            crust[i] = GAP_CRUST_KM;
            state.HeightMap[i] = state.HeightMap[n];
            state.RockAgeMap[i] = state.RockAgeMap[n];
            state.RockTypeMap[i] = state.RockTypeMap[n];
            state.PlateMap[i] = state.PlateMap[n];
            state.TerraneMap[i] = 0;
            state.SutureMap[i] = 0;
            Stratigraphy.InitializeBasement(i, true, timeMa);
        }
    }

    /// <summary>Melt above sinking slabs builds new crust, replacing what subduction recycles.</summary>
    internal void GrowArcs(SimulationState state, double deltaMa)
    {
        if (!_hasArcs) return;
        Parallel.For(0, state.CellCount, i =>
        {
            var crust = state.CrustThicknessMap[i];
            if (_arcGrowth[i] <= 0 || crust >= MAX_ARC_CRUST_KM) return;
            state.CrustThicknessMap[i] = Math.Min(MAX_ARC_CRUST_KM, crust + (float)(_arcGrowth[i] * deltaMa));
            if (IsContinental(state, i) && state.RockTypeMap[i] == (byte)RockType.IGN_BASALT)
                state.RockTypeMap[i] = (byte)RockType.IGN_ANDESITE;
        });
    }

    /// <summary>
    /// BF-2: turn a one-cell strip of ocean squeezed between two closing continents into land, so
    /// their terrain joins. Returns true when the cell was welded.
    /// </summary>
    private static bool WeldPinchedGap(BoundaryCell b, SimulationState state)
    {
        if (!IsPinched(b.CellIndex, b.Plate1, b.Plate2, state, out var terrane)) return false;
        Weld(b.CellIndex, terrane, state);
        return true;
    }

    /// <summary>Log a collision when two continents first meet, rather than for every cell and step.</summary>
    private void RecordCollision(BoundaryCell b, SimulationState state, double timeMa)
    {
        if (_collisionDurations.ContainsKey(MakePlatePairKey(b.Plate1, b.Plate2))) return;

        var (lat, lon) = CellToLatLon(b.CellIndex, state.GridSize);
        eventLog.Record(new GeoLogEntry
        {
            TimeMa = timeMa,
            Type = "SUTURE_FORMATION",
            Description = $"Suture forming between plates {b.Plate1} and {b.Plate2}",
            Location = new LatLon(lat, lon),
        });
        bus.Emit("PLATE_COLLISION", new { plate1 = b.Plate1, plate2 = b.Plate2 });
        eventLog.Record(new GeoLogEntry
        {
            TimeMa = timeMa, Type = "PLATE_COLLISION",
            Description = $"Collision between plates {b.Plate1} and {b.Plate2}",
            Location = new LatLon(lat, lon),
        });
    }

    private static void ProcessDivergent(List<BoundaryCell> boundaries, double deltaMa, double timeMa, SimulationState state)
    {
        foreach (var b in boundaries)
        {
            if (b.Type != BoundaryType.DIVERGENT) continue;
            // Stretching spreads crust without destroying any: SpreadThickCrust thins the torn edges
            // and carries the crust out over the new sea floor.
            if (!(state.CrustThicknessMap[b.CellIndex] < 10)) continue;
            state.RockTypeMap[b.CellIndex] = (byte)RockType.IGN_BASALT;
            state.RockAgeMap[b.CellIndex] = (float)timeMa;
        }
    }

    /// <summary>
    /// BF-2: one-time repartition of pre-onset noise crust into plate-coupled terranes
    /// the first time lateral tectonics becomes active.
    /// </summary>
    private void MaybeApplyOnsetCrustTransition(SimulationState state, double timeMa)
    {
        if (_onsetCrustTransitionApplied) return;
        var wasContinental = new bool[state.CellCount];
        for (var i = 0; i < wasContinental.Length; i++) wasContinental[i] = IsContinental(state, i);

        PlanetGenerator.ApplyPlateTectonicsOnsetTransition(state, _plates, seed, timeMa);
        _onsetCrustTransitionApplied = true;

        // Columns must describe the crust that is now there.
        for (var i = 0; i < wasContinental.Length; i++)
        {
            var continental = IsContinental(state, i);
            if (continental != wasContinental[i])
                Stratigraphy.InitializeBasement(i, !continental, timeMa);
        }

        eventLog.Record(new GeoLogEntry
        {
            TimeMa = timeMa,
            Type = "PLATE_TECTONICS_ONSET",
            Description = "Plate tectonics onset: repartitioned crust into plate-interior continental terranes",
        });
        bus.Emit("PLATE_TECTONICS_ONSET", new { timeMa });
    }

    private static long MakePlatePairKey(int plate1, int plate2)
    {
        var lo = Math.Min(plate1, plate2);
        var hi = Math.Max(plate1, plate2);
        return ((long)lo << 32) | (uint)hi;
    }

    private void TryMergeCollidingPlates(int plate1, int plate2, SimulationState state, double timeMa)
    {
        var cc = state.CellCount;
        var plateMap = state.PlateMap;
        var count1 = 0;
        var count2 = 0;
        for (var i = 0; i < cc; i++)
        {
            if (plateMap[i] == plate1) count1++;
            else if (plateMap[i] == plate2) count2++;
        }

        if (count1 == 0 || count2 == 0) return;

        var winner = count1 >= count2 ? plate1 : plate2;
        var loser = winner == plate1 ? plate2 : plate1;

        WeldGapsBetween(winner, loser, state);
        for (var i = 0; i < cc; i++)
        {
            if (plateMap[i] == loser)
                plateMap[i] = (ushort)winner;
        }

        RetirePlate(loser);

        eventLog.Record(new GeoLogEntry
        {
            TimeMa = timeMa,
            Type = "PLATE_MERGE",
            Description = $"Plate {loser} merged into plate {winner} after sustained continental collision",
        });
        bus.Emit("PLATE_MERGE", new { winnerPlate = winner, absorbedPlate = loser });
    }

    /// <summary>Mark a plate as gone and forget its unfinished collisions and motion.</summary>
    private void RetirePlate(int plate)
    {
        _plates[plate].Area = 0;
        if (plate < _pendingAngles.Length) _pendingAngles[plate] = 0;
        foreach (var key in _collisionDurations.Keys.ToList())
            if ((int)(key >> 32) == plate || (int)(key & 0xFFFFFFFF) == plate)
                _collisionDurations.Remove(key);
    }

    /// <summary>
    /// Close the last ocean cells pinched between two merging continents so their land joins up.
    /// Works from the terrain as it was, so a filled cell never causes its neighbours to fill:
    /// open seas on the merged plate stay seas.
    /// </summary>
    private static void WeldGapsBetween(int plate1, int plate2, SimulationState state)
    {
        var pinched = new List<(int cell, ushort terrane)>();
        for (var i = 0; i < state.CellCount; i++)
            if ((state.PlateMap[i] == plate1 || state.PlateMap[i] == plate2)
                && IsPinched(i, plate1, plate2, state, out var terrane))
                pinched.Add((i, terrane));
        foreach (var (cell, terrane) in pinched) Weld(cell, terrane, state);
    }

    /// <summary>True for an ocean cell touching continental land of both plates.</summary>
    private static bool IsPinched(int ci, int plate1, int plate2, SimulationState state, out ushort terrane)
    {
        terrane = 0;
        if (state.HeightMap[ci] > 0) return false;
        var gs = state.GridSize;
        bool land1 = false, land2 = false;
        foreach (var ni in EnumerateNeighbors(ci / gs, ci % gs, gs))
        {
            if (state.HeightMap[ni] <= 0 || !IsContinental(state, ni)) continue;
            land1 |= state.PlateMap[ni] == plate1;
            land2 |= state.PlateMap[ni] == plate2;
            if (terrane == 0) terrane = state.TerraneMap[ni];
        }
        return land1 && land2;
    }

    /// <summary>
    /// Turn a pinched cell into land with crust squeezed out of the continents either side, so
    /// welding joins them without creating crust.
    /// </summary>
    private static void Weld(int ci, ushort terrane, SimulationState state)
    {
        var crust = state.CrustThicknessMap;
        var gs = state.GridSize;
        var needed = COLLISION_WELD_BRIDGE_CRUST_KM - crust[ci];
        if (needed > 0)
        {
            var donors = EnumerateNeighbors(ci / gs, ci % gs, gs)
                .Where(ni => state.HeightMap[ni] > 0 && IsContinental(state, ni)).ToList();
            foreach (var ni in donors)
                crust[ni] = Math.Max(PlateAdvector.ContinentalCrustKm, crust[ni] - needed / donors.Count);
            crust[ci] = COLLISION_WELD_BRIDGE_CRUST_KM;
        }
        state.HeightMap[ci] = COLLISION_WELD_BRIDGE_HEIGHT_M;
        state.RockTypeMap[ci] = (byte)RockType.IGN_GRANITE;
        state.SutureMap[ci] = 1;
        if (state.TerraneMap[ci] == 0) state.TerraneMap[ci] = terrane;
    }

    private static (double lat, double lon) CellToLatLon(int ci, int gs)
        => (RowToLat(ci / gs, gs) / DEG2RAD, ColToLon(ci % gs, gs) / DEG2RAD);

    private static IEnumerable<int> EnumerateNeighbors(int row, int col, int gs)
    {
        if (row > 0) yield return (row - 1) * gs + col;
        if (row < gs - 1) yield return (row + 1) * gs + col;
        yield return row * gs + (col - 1 + gs) % gs;
        yield return row * gs + (col + 1) % gs;
    }

    /// <summary>
    /// Depth (m) of ocean floor by age: about 2,600 m at a ridge, deepening as the plate cools and
    /// levelling off near 5,650 m (Stein and Stein, 1992).
    /// </summary>
    internal static double OceanDepth(double ageMa)
    {
        ageMa = Math.Max(0, ageMa);
        return ageMa < 20 ? 2600 + 365 * Math.Sqrt(ageMa) : 5651 - 2473 * Math.Exp(-0.0278 * ageMa);
    }

    /// <summary>
    /// How far (m) each cell floats above or below <see cref="EquilibriumHeight"/>: ocean floor sinks
    /// as it ages, and sea level stands where the basins hold exactly the planet's water. Young
    /// floor or large continents leave less room, so the sea rises over the land, as it did in the
    /// Cretaceous.
    /// </summary>
    private void UpdateOceanFloor(SimulationState state, double timeMa)
    {
        var gs = state.GridSize;
        if (_thermalOffset.Length != state.CellCount) _thermalOffset = new float[state.CellCount];
        // Until plates carry the heat away, lava keeps renewing the floor (Moore and Webb, 2013), so
        // it never gets old and deep.
        var oldest = RESURFACING_AGE_MA / Math.Max(1e-9, 1 - GetPlateMobilityFactor(timeMa));
        // Area by height, in bins of a few metres. Fixed blocks of rows keep the sums repeatable.
        const int Blocks = 16, Bins = 2048;
        const double Lowest = -8000, BinM = 5;
        var areas = new double[Blocks][];
        Parallel.For(0, Blocks, block =>
        {
            var area = areas[block] = new double[Bins];
            for (var row = block * gs / Blocks; row < (block + 1) * gs / Blocks; row++)
            {
                var w = GridGeometry.RowWeight(row, gs);
                for (var i = row * gs; i < (row + 1) * gs; i++)
                {
                    var crust = state.CrustThicknessMap[i];
                    var share = OceanShare(crust);
                    _thermalOffset[i] = share <= 0 ? 0
                        : (float)(-share * (OceanDepth(Math.Min(oldest, timeMa - state.RockAgeMap[i])) + EquilibriumHeight(GAP_CRUST_KM)));
                    var h = EquilibriumHeight(crust) + _thermalOffset[i];
                    area[(int)Math.Clamp((h - Lowest) / BinM, 0, Bins - 1)] += w;
                }
            }
        });

        double total = 0;
        foreach (var block in areas) foreach (var a in block) total += a;
        // Fill from the bottom: each step up floods everything that is already under water.
        double level = Lowest, flooded = 0, left = (WATER_LAYER_M - IceLayerM) * total;
        for (var bin = 0; bin < Bins; bin++)
        {
            foreach (var block in areas) flooded += block[bin];
            if (flooded * BinM >= left) { level += left / flooded; break; }
            left -= flooded * BinM;
            level += BinM;
        }
        var seaLevel = (float)level;
        Parallel.For(0, gs, row =>
        {
            for (var i = row * gs; i < (row + 1) * gs; i++) _thermalOffset[i] -= seaLevel;
        });
    }

    /// <summary>1 for ocean crust, falling to 0 for continental crust.</summary>
    private static double OceanShare(float crustKm)
        => Math.Clamp((PlateAdvector.ContinentalCrustKm - crustKm) / (PlateAdvector.ContinentalCrustKm - 10), 0, 1);

    /// <summary>Let every cell settle towards the height at which its crust floats.</summary>
    private void ApplyIsostasy(SimulationState state, double deltaMa)
    {
        var relax = (float)Math.Min(1, 0.1 * deltaMa);
        var factor = (float)(1000.0 * (1 - ISOSTATIC_RATIO));
        var height = state.HeightMap;
        var crust = state.CrustThicknessMap;
        var gs = state.GridSize;
        Parallel.For(0, gs, row =>
        {
            int i = row * gs, end = i + gs, width = Vector<float>.Count;
            var (vRelax, vFactor, vDatum) = (new Vector<float>(relax), new Vector<float>(factor), new Vector<float>(ISOSTATIC_DATUM_M));
            for (; i + width <= end; i += width)
            {
                var h = new Vector<float>(height, i);
                var eq = new Vector<float>(crust, i) * vFactor + vDatum + new Vector<float>(_thermalOffset, i);
                (h + (eq - h) * vRelax).CopyTo(height, i);
            }
            for (; i < end; i++)
                height[i] += (crust[i] * factor + ISOSTATIC_DATUM_M + _thermalOffset[i] - height[i]) * relax;
        });
    }

    /// <summary>
    /// Rate (m/Ma) at which mountains rise around this step's plate contacts: a broad belt with
    /// foothills rather than a wall one cell wide.
    /// </summary>
    private void UpdateUpliftBelts(SimulationState state, List<BoundaryCell> boundaries)
    {
        var gs = state.GridSize;
        if (_beltUplift.Length != state.CellCount) _beltUplift = new float[state.CellCount];
        else Array.Clear(_beltUplift);
        var highest = 0f;
        foreach (var b in boundaries)
        {
            if (b.Type != BoundaryType.CONVERGENT || b.NeighborIndex < 0 || !IsContinental(state, b.CellIndex)) continue;
            var rate = IsContinental(state, b.NeighborIndex) ? COLLISION_UPLIFT_PER_MA : SUBDUCTION_UPLIFT_PER_MA;
            _beltUplift[b.CellIndex] = Math.Max(_beltUplift[b.CellIndex], (float)(rate * b.RelativeSpeed));
            highest = Math.Max(highest, _beltUplift[b.CellIndex]);
        }
        _hasUplift = highest > 0;
        if (!_hasUplift) return;

        var source = (float[])_beltUplift.Clone();
        Belt.Spread(_beltUplift, ContinentalMask(state), gs, MOUNTAIN_BELT_SIGMA_KM);
        // Spreading keeps the sum, so restore the height of the crest. Contacts are two cells wide.
        var rows = MOUNTAIN_BELT_SIGMA_KM * gs / (Math.PI * GridGeometry.EarthRadiusKm);
        var gain = (float)Math.Max(1, Math.Sqrt(2 * Math.PI) * rows / 2);
        Parallel.For(0, source.Length, i =>
            _beltUplift[i] = Math.Min(highest, rows < 1 ? Math.Max(source[i], _beltUplift[i]) : _beltUplift[i] * gain));
    }

    private static bool[] ContinentalMask(SimulationState state)
        => Array.ConvertAll(state.CrustThicknessMap, c => c >= PlateAdvector.ContinentalCrustKm);

    // ── Plate consolidation: remove lattice-like fragmentation ─────────────────

    /// <summary>
    /// Give small detached pieces of a plate to whichever plate borders them most, so plates stay
    /// in one body. Pieces above <see cref="MIN_FRAGMENT_FRACTION"/> of the grid are kept.
    /// </summary>
    internal void ConsolidatePlateFragments(SimulationState state)
    {
        var gs = state.GridSize;
        var cc = state.CellCount;
        var plateMap = state.PlateMap;
        var minFragmentSize = Math.Max(2, (int)(cc * MIN_FRAGMENT_FRACTION));

        var visited = new bool[cc];
        var cells = new List<int>();
        var borderCounts = new Dictionary<ushort, int>();
        for (var start = 0; start < cc; start++)
        {
            if (visited[start]) continue;
            var plate = plateMap[start];
            cells.Clear();
            borderCounts.Clear();
            cells.Add(start);
            visited[start] = true;
            for (var head = 0; head < cells.Count; head++)
            {
                int cell = cells[head], row = cell / gs, col = cell % gs;
                if (row > 0) Visit(cell - gs);
                if (row < gs - 1) Visit(cell + gs);
                Visit(row * gs + (col - 1 + gs) % gs);
                Visit(row * gs + (col + 1) % gs);
            }
            if (cells.Count >= minFragmentSize || borderCounts.Count == 0) continue;

            var target = borderCounts.MaxBy(kv => (kv.Value, -kv.Key)).Key;
            foreach (var cell in cells) plateMap[cell] = target;

            void Visit(int ni)
            {
                if (plateMap[ni] != plate)
                {
                    borderCounts[plateMap[ni]] = borderCounts.GetValueOrDefault(plateMap[ni]) + 1;
                }
                else if (!visited[ni])
                {
                    visited[ni] = true;
                    cells.Add(ni);
                }
            }
        }
    }

    // ── Plate lifecycle management ──────────────────────────────────────────────

    /// <summary>
    /// Manages plate lifecycle:
    /// 1) Absorbs plates that have shrunk below the minimum viable size into
    ///    their largest neighbor.
    /// 2) Nucleates new plates at large contiguous rift/gap zones where new
    ///    oceanic crust has formed with no strong plate affinity.
    /// </summary>
    internal void ManagePlateLifecycle(SimulationState state, double timeMa)
    {
        AbsorbTinyPlates(state, timeMa);
        NucleateRiftPlates(state, timeMa);
    }

    /// <summary>
    /// Index for a new plate: the end of the list, or once that holds <see cref="MAX_PLATES"/> the
    /// slot of a plate that no longer exists. −1 when all of them are alive.
    /// </summary>
    private int FindFreePlateSlot(SimulationState state)
    {
        if (_plates.Count < MAX_PLATES) return _plates.Count;
        var alive = new bool[_plates.Count];
        foreach (var p in state.PlateMap) if (p < alive.Length) alive[p] = true;
        return Array.IndexOf(alive, false);
    }

    /// <summary>Install a plate at its <see cref="PlateInfo.Id"/>, reusing a retired slot if there is one.</summary>
    private void PlacePlate(PlateInfo plate)
    {
        if (plate.Id < _plates.Count)
        {
            RetirePlate(plate.Id);
            _plates[plate.Id] = plate;
        }
        else
        {
            _plates.Add(plate);
        }
        if (_pendingAngles.Length < _plates.Count) Array.Resize(ref _pendingAngles, _plates.Count);
        _pendingAngles[plate.Id] = 0;
    }

    /// <summary>An Euler pole drawn evenly over the sphere (degrees) with a rate in °/Ma.</summary>
    internal static AngularVelocity RandomEulerPole(Xoshiro256ss rng, double minRate, double maxRate) => new()
    {
        Lat = Math.Asin(rng.NextFloat(-1, 1)) / DEG2RAD,
        Lon = rng.NextFloat(-180, 180),
        Rate = rng.NextFloat(minRate, maxRate),
    };

    /// <summary>
    /// A continent large enough to trap the mantle's heat splits where it is weakest, and the halves
    /// part. With only two plates left nothing could move past anything else, so then the one with
    /// most continent splits whatever its size.
    /// </summary>
    private void MaybeBreakUpSupercontinent(SimulationState state, double timeMa)
    {
        if (_initialPlateCount < 6 || timeMa - _lastBreakupMa < MIN_BREAKUP_INTERVAL_MA) return;
        PlateProperties.Update(state, _plates);
        var alive = _plates.Where(p => p.Area > 0).ToList();
        if (alive.Count == 0) return;
        var locked = alive.Count <= 2;
        if (!locked && timeMa - _lastBreakupMa < SUPERCONTINENT_HEATING_MA) return;
        var id = FindFreePlateSlot(state);
        if (id < 0 || FindLargestContinent(state, locked ? 0 : SUPERCONTINENT_FRACTION) is not var (parent, c)) return;
        if (WeakestRift(state, parent.Id, c) is not var (split, n)) return;
        if (split.Count == 0 || split.Count >= state.PlateMap.Count(p => p == parent.Id)) return;

        // Parent's motion plus a rotation about c × n, which carries the centre towards n.
        var av = parent.AngularVelocity;
        var omega = ToVector(av)
                    + Vector3D.Cross(c, n) * _rng.NextFloat(0.4, 0.8);
        PlacePlate(new PlateInfo
        {
            Id = id,
            IsOceanic = parent.IsOceanic,
            Area = parent.Area / 2,
            CenterLat = parent.CenterLat,
            CenterLon = parent.CenterLon,
            AngularVelocity = ToAngularVelocity(omega),
        });
        foreach (var i in split) state.PlateMap[i] = (ushort)id;
        _lastBreakupMa = timeMa;

        eventLog.Record(new GeoLogEntry
        {
            TimeMa = timeMa,
            Type = "PLATE_BREAKUP",
            Description = $"Plate {parent.Id} rifted apart, forming plate {id}",
            Location = new LatLon(parent.CenterLat, parent.CenterLon),
        });
        bus.Emit("PLATE_BREAKUP", new { parentPlate = parent.Id, newPlate = id });
    }

    /// <summary>
    /// The easiest way to tear a plate in two: rifts follow weak crust, such as old sutures, and go
    /// round strong cratons (Wilson, 1966; Vauchez and others, 1997). Fronts spread from two opposite
    /// sides of the plate, slowly through weak crust, so that they meet along it. Of several directions the one
    /// whose tear needs the least force wins. Both halves are in one piece.
    /// </summary>
    /// <returns>Cells of the new half and the direction in which it parts.</returns>
    internal (List<int> cells, Vector3D direction)? WeakestRift(SimulationState state, int plate, Vector3D centre)
    {
        const int Directions = 8;
        var gs = state.GridSize;
        var northKm = Math.PI * GridGeometry.EarthRadiusKm / gs;
        // Strength of a continent's plate relative to a craton: a belt around each suture stays weak.
        var suture = new float[state.CellCount];
        for (var i = 0; i < suture.Length; i++) suture[i] = state.SutureMap[i] != 0 ? 1 : 0;
        var all = new bool[suture.Length];
        Array.Fill(all, true);
        Belt.Spread(suture, all, gs, SUTURE_BELT_SIGMA_KM);
        var strength = Array.ConvertAll(suture, x => Math.Max(SUTURE_STRENGTH, 1 - 3 * x));
        var at = new Vector3D[suture.Length];
        var members = new List<int>();
        for (var i = 0; i < at.Length; i++)
        {
            at[i] = UnitVector(RowToLat(i / gs, gs), ColToLon(i % gs, gs));
            if (state.PlateMap[i] == plate) members.Add(i);
        }
        var random = UnitVector(Math.Asin(_rng.NextFloat(-1, 1)), _rng.NextFloat(-Math.PI, Math.PI));
        var first = random - centre * Vector3D.Dot(random, centre);
        if (first.Length < 1e-6) return null;
        first /= first.Length;
        var second = Vector3D.Cross(centre, first);

        var tries = new (double force, List<int> cells, Vector3D direction)?[Directions];
        Parallel.For(0, Directions, d =>
        {
            var angle = Math.PI * d / Directions;
            var n = first * Math.Cos(angle) + second * Math.Sin(angle);
            // Start from the continent's own far sides, so the tear runs between them.
            int a = -1, b = -1;
            double far = 0.05, near = -0.05;
            foreach (var i in members)
            {
                if (!IsContinental(state, i) || Vector3D.Dot(at[i], centre) < 0) continue;
                var x = Vector3D.Dot(at[i], n);
                if (x > far) { far = x; a = i; }
                if (x < near) { near = x; b = i; }
            }
            if (a < 0 || b < 0) return;
            var side = new sbyte[at.Length];
            var time = new float[at.Length];
            Array.Fill(time, float.MaxValue);
            var queue = new PriorityQueue<(int cell, sbyte side), (float, int)>();
            time[a] = time[b] = 0;
            queue.Enqueue((a, 1), (0, a));
            queue.Enqueue((b, 2), (0, b));
            Span<int> around = stackalloc int[4];
            while (queue.TryDequeue(out var front, out var when))
            {
                if (side[front.cell] != 0) continue;
                side[front.cell] = front.side;
                var count = GridGeometry.Neighbors4(front.cell, gs, around);
                for (var k = 0; k < count; k++)
                {
                    var next = around[k];
                    if (side[next] != 0 || state.PlateMap[next] != plate) continue;
                    var km = (float)((at[next] - at[front.cell]).Length * GridGeometry.EarthRadiusKm);
                    var t = when.Item1 + km * 2 / (strength[next] + strength[front.cell]);
                    if (!(t < time[next])) continue;
                    time[next] = t;
                    queue.Enqueue((next, front.side), (t, next));
                }
            }
            double force = 0;
            var cells = new List<int>();
            foreach (var i in members)
            {
                if (side[i] != 1) continue;
                cells.Add(i);
                if (!IsContinental(state, i)) continue;
                var count = GridGeometry.Neighbors4(i, gs, around);
                for (var k = 0; k < count; k++)
                    if (side[around[k]] == 2)
                        force += strength[i] * (around[k] / gs == i / gs ? northKm : 2 * northKm * GridGeometry.RowWeight(i / gs, gs));
            }
            tries[d] = (force, cells, n);
        });
        var best = tries.Where(t => t != null).MinBy(t => t!.Value.force);
        return best is { } found ? (found.cells, found.direction) : null;
    }

    /// <summary>The plate that carries the most continent, with the middle of that continent, if it covers that share of the planet.</summary>
    private (PlateInfo plate, Vector3D centre)? FindLargestContinent(SimulationState state, double leastShare)
    {
        var gs = state.GridSize;
        var area = new double[_plates.Count];
        var middle = new Vector3D[_plates.Count];
        double total = 0;
        for (var i = 0; i < state.CellCount; i++)
        {
            var w = GridGeometry.RowWeight(i / gs, gs);
            total += w;
            int p = state.PlateMap[i];
            if (p >= area.Length || !IsContinental(state, i)) continue;
            area[p] += w;
            middle[p] += UnitVector(RowToLat(i / gs, gs), ColToLon(i % gs, gs)) * w;
        }
        var largest = Array.IndexOf(area, area.Max());
        if (area[largest] < leastShare * total || middle[largest].Length < 1e-6) return null;
        return (_plates[largest], middle[largest] / middle[largest].Length);
    }

    private static Vector3D ToVector(AngularVelocity av)
        => UnitVector(av.Lat * DEG2RAD, av.Lon * DEG2RAD) * av.Rate;

    private static AngularVelocity ToAngularVelocity(Vector3D omega)
    {
        var rate = Math.Max(omega.Length, 1e-9);
        return new AngularVelocity
        {
            Lat = Math.Asin(Math.Clamp(omega.Z / rate, -1, 1)) / DEG2RAD,
            Lon = Math.Atan2(omega.Y, omega.X) / DEG2RAD,
            Rate = Math.Min(rate, MAX_PLATE_RATE),
        };
    }

    /// <summary>Turn each plate towards the rotation at which the forces on it balance.</summary>
    private void DrivePlates(SimulationState state, List<BoundaryCell> boundaries, double deltaMa, double timeMa)
    {
        var balanced = PlateForces.BalancedRotations(state, _plates.Count, boundaries, timeMa);
        var share = (1 - Math.Exp(-deltaMa / FORCE_RESPONSE_TIME_MA)) * GetPlateMobilityFactor(timeMa);
        for (var p = 0; p < balanced.Length; p++)
        {
            if (balanced[p] is not { } target) continue;
            var now = ToVector(_plates[p].AngularVelocity);
            _plates[p].AngularVelocity = ToAngularVelocity(now + (target - now) * share);
        }
    }

    /// <summary>
    /// Start a new trench where the sea floor beside a continent has grown old. Cold floor is denser
    /// than the mantle below it, and hardly any on Earth gets past 200 Ma before it sinks. The ocean
    /// breaks away from the continent it was attached to and begins to close: the second half of a
    /// Wilson cycle.
    /// </summary>
    private void MaybeStartSubduction(SimulationState state, double timeMa)
    {
        if (timeMa - _lastInitiationMa < MIN_INITIATION_INTERVAL_MA) return;
        var id = FindFreePlateSlot(state);
        if (id < 0) return;

        // Old margin cells per plate, weighted by area.
        var gs = state.GridSize;
        var oldMargin = new double[_plates.Count];
        var margins = new List<int>();
        Span<int> around = stackalloc int[4];
        for (var i = 0; i < state.CellCount; i++)
        {
            if (IsContinental(state, i) || timeMa - state.RockAgeMap[i] < SINKING_AGE_MA) continue;
            int plate = state.PlateMap[i];
            var count = GridGeometry.Neighbors4(i, gs, around);
            for (var k = 0; k < count; k++)
            {
                if (state.PlateMap[around[k]] != plate || !IsContinental(state, around[k])) continue;
                oldMargin[plate] += GridGeometry.RowWeight(i / gs, gs);
                margins.Add(i);
                break;
            }
        }
        if (margins.Count == 0) return;
        var parentId = Array.IndexOf(oldMargin, oldMargin.Max());

        // The ocean basin that holds most of that margin becomes a plate of its own.
        var basin = new List<int>();
        double mostMargin = 0;
        var seen = new bool[state.CellCount];
        foreach (var start in margins)
        {
            if (seen[start] || state.PlateMap[start] != parentId) continue;
            var cells = new List<int> { start };
            seen[start] = true;
            for (var head = 0; head < cells.Count; head++)
            {
                var count = GridGeometry.Neighbors4(cells[head], gs, around);
                for (var k = 0; k < count; k++)
                {
                    var n = around[k];
                    if (seen[n] || state.PlateMap[n] != parentId || IsContinental(state, n)) continue;
                    seen[n] = true;
                    cells.Add(n);
                }
            }
            if (cells.Count <= mostMargin) continue;
            mostMargin = cells.Count;
            basin = cells;
        }
        if (GridGeometry.AreaKm2(basin, gs) < MIN_BASIN_AREA_KM2) return;

        // It sinks first beside its oldest margin, so that is the way it starts to move.
        var (lat, lon) = GridGeometry.Centroid(basin, gs);
        var centre = UnitVector(lat * DEG2RAD, lon * DEG2RAD);
        var inBasin = basin.ToHashSet();
        var trench = margins.Where(inBasin.Contains).MinBy(i => (state.RockAgeMap[i], i));
        var target = UnitVector(RowToLat(trench / gs, gs), ColToLon(trench % gs, gs));
        var axis = Vector3D.Cross(centre, target);
        if (axis.Length < 1e-6) return;
        var parent = _plates[parentId];
        PlacePlate(new PlateInfo
        {
            Id = id, IsOceanic = true, Area = parent.Area * basin.Count / Math.Max(1, state.PlateMap.Count(p => p == parentId)),
            CenterLat = lat, CenterLon = lon,
            AngularVelocity = ToAngularVelocity(ToVector(parent.AngularVelocity) + axis / axis.Length * INITIATION_RATE),
        });
        foreach (var i in basin) state.PlateMap[i] = (ushort)id;
        _lastInitiationMa = timeMa;

        eventLog.Record(new GeoLogEntry
        {
            TimeMa = timeMa,
            Type = "SUBDUCTION_INITIATION",
            Description = $"Old sea floor broke away from plate {parentId} and began to sink, forming plate {id}",
            Location = new LatLon(lat, lon),
        });
        bus.Emit("SUBDUCTION_INITIATION", new { parentPlate = parentId, newPlate = id });
    }

    /// <summary>Colliding continents resist: draw both plates towards their shared mean motion.</summary>
    private void BrakeCollision(int plate1, int plate2, double deltaMa)
    {
        PlateInfo a = _plates[plate1], b = _plates[plate2];
        if (a.Area + b.Area <= 0) return;
        Vector3D va = ToVector(a.AngularVelocity), vb = ToVector(b.AngularVelocity);
        var mean = (va * a.Area + vb * b.Area) / (a.Area + b.Area);
        var keep = Math.Exp(-deltaMa / COLLISION_BRAKING_TIME_MA);
        a.AngularVelocity = ToAngularVelocity(mean + (va - mean) * keep);
        b.AngularVelocity = ToAngularVelocity(mean + (vb - mean) * keep);
    }

    private static Vector3D UnitVector(double lat, double lon)
        => new(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));

    /// <summary>
    /// Plates that have shrunk below MIN_PLATE_FRACTION of total cells are absorbed:
    /// all their cells are reassigned to the most common neighboring plate.
    /// The plate entry is kept in the list (to preserve indices) but its area becomes 0.
    /// </summary>
    private void AbsorbTinyPlates(SimulationState state, double timeMa)
    {
        var cc = state.CellCount;
        var gs = state.GridSize;
        var plateMap = state.PlateMap;
        var numPlates = _plates.Count;

        // Count cells per plate
        var plateCounts = new int[numPlates];
        for (var i = 0; i < cc; i++)
        {
            int p = plateMap[i];
            if (p < numPlates) plateCounts[p]++;
        }

        var minPlateSize = (int)(cc * MIN_PLATE_FRACTION);
        if (minPlateSize < 2) minPlateSize = 2;

        for (var p = 0; p < numPlates; p++)
        {
            if (plateCounts[p] == 0 || plateCounts[p] >= minPlateSize) continue;

            // Find the most common neighboring plate for this plate's cells
            var neighborCounts = new int[numPlates];
            for (var i = 0; i < cc; i++)
            {
                if (plateMap[i] != p) continue;
                var row = i / gs;
                var col = i % gs;
                // Check 4-connected neighbors
                if (row > 0 && plateMap[(row - 1) * gs + col] != p)
                    neighborCounts[plateMap[(row - 1) * gs + col]]++;
                if (row < gs - 1 && plateMap[(row + 1) * gs + col] != p)
                    neighborCounts[plateMap[(row + 1) * gs + col]]++;
                var left = row * gs + ((col - 1 + gs) % gs);
                if (plateMap[left] != p) neighborCounts[plateMap[left]]++;
                var right = row * gs + ((col + 1) % gs);
                if (plateMap[right] != p) neighborCounts[plateMap[right]]++;
            }

            // Find the dominant neighbor
            var bestNeighbor = -1;
            var bestCount = 0;
            for (var n = 0; n < numPlates; n++)
            {
                if (neighborCounts[n] > bestCount)
                {
                    bestCount = neighborCounts[n];
                    bestNeighbor = n;
                }
            }

            if (bestNeighbor < 0) continue;

            // Reassign all cells of this plate to the dominant neighbor
            for (var i = 0; i < cc; i++)
            {
                if (plateMap[i] == p)
                    plateMap[i] = (ushort)bestNeighbor;
            }

            RetirePlate(p);

            bus.Emit("PLATE_ABSORBED", new { absorbedPlate = p, absorbingPlate = bestNeighbor });
            eventLog.Record(new GeoLogEntry
            {
                TimeMa = timeMa,
                Type = "PLATE_ABSORBED",
                Description = $"Plate {p} absorbed by plate {bestNeighbor} (too small to sustain)",
            });
        }
    }

    /// <summary>
    /// Look for large contiguous regions of young oceanic crust that span
    /// multiple plate territories.  When a rift zone is big enough, nucleate
    /// a new plate to represent the freshly created oceanic lithosphere.
    /// </summary>
    private void NucleateRiftPlates(SimulationState state, double timeMa)
    {
        // Rifts always hold young floor. Without a limit nearly every one would become a plate.
        if (timeMa - _lastNucleationMa < MIN_NUCLEATION_INTERVAL_MA) return;
        if (_plates.Count(p => p.Area > 0) >= Math.Max(_initialPlateCount, 8)) return;
        if (FindFreePlateSlot(state) < 0) return;

        var cc = state.CellCount;
        var gs = state.GridSize;
        var plateMap = state.PlateMap;
        var minRiftSize = (int)(cc * MIN_RIFT_PLATE_FRACTION);

        // Identify rift candidates: young oceanic basalt with thin crust
        // that sits at a plate boundary (neighbors with different plates).
        // Rock age must be recent (within 5 Ma of current time) to distinguish
        // newly formed rift crust from the planet's original oceanic lithosphere.
        var isRiftCandidate = new bool[cc];
        const float MaxRiftAge = 5f; // Ma
        for (var i = 0; i < cc; i++)
        {
            if (state.RockTypeMap[i] != (byte)RockType.IGN_BASALT) continue;
            if (state.CrustThicknessMap[i] > 10f) continue;
            if (Math.Abs(state.RockAgeMap[i] - timeMa) > MaxRiftAge) continue;

            // Must be at or near a boundary
            var row = i / gs;
            var col = i % gs;
            int myPlate = plateMap[i];
            var atBoundary = false;
            if (row > 0 && plateMap[(row - 1) * gs + col] != myPlate) atBoundary = true;
            if (!atBoundary && row < gs - 1 && plateMap[(row + 1) * gs + col] != myPlate) atBoundary = true;
            if (!atBoundary)
            {
                var left = row * gs + ((col - 1 + gs) % gs);
                if (plateMap[left] != myPlate) atBoundary = true;
            }
            if (!atBoundary)
            {
                var right = row * gs + ((col + 1) % gs);
                if (plateMap[right] != myPlate) atBoundary = true;
            }

            isRiftCandidate[i] = atBoundary;
        }

        // Flood-fill to find contiguous rift zones
        var visited = new bool[cc];
        var queue = new Queue<int>();
        var riftCells = new List<int>();
        var neighbors = new int[4];

        for (var i = 0; i < cc; i++)
        {
            if (!isRiftCandidate[i] || visited[i]) continue;

            riftCells.Clear();
            queue.Enqueue(i);
            visited[i] = true;

            while (queue.Count > 0)
            {
                var cell = queue.Dequeue();
                riftCells.Add(cell);

                var row = cell / gs;
                var col = cell % gs;
                var nCount = 0;
                if (row > 0) neighbors[nCount++] = (row - 1) * gs + col;
                if (row < gs - 1) neighbors[nCount++] = (row + 1) * gs + col;
                neighbors[nCount++] = row * gs + ((col - 1 + gs) % gs);
                neighbors[nCount++] = row * gs + ((col + 1) % gs);

                for (var n = 0; n < nCount; n++)
                {
                    var ni = neighbors[n];
                    if (!visited[ni] && isRiftCandidate[ni])
                    {
                        visited[ni] = true;
                        queue.Enqueue(ni);
                    }
                }
            }

            if (riftCells.Count < minRiftSize) continue;

            // Create a new plate for this rift zone
            var newPlateId = FindFreePlateSlot(state);
            if (newPlateId < 0) break;
            // Compute center of the rift zone
            double sumX = 0, sumY = 0, sumZ = 0;
            foreach (var cell in riftCells)
            {
                var row = cell / gs;
                var col = cell % gs;
                var lat = RowToLat(row, gs);
                var lon = ColToLon(col, gs);
                var cosLat = Math.Cos(lat);
                sumX += cosLat * Math.Cos(lon);
                sumY += cosLat * Math.Sin(lon);
                sumZ += Math.Sin(lat);
            }
            var r = Math.Sqrt(sumX * sumX + sumY * sumY + sumZ * sumZ);
            var centerLat = r > 1e-12 ? Math.Asin(Math.Clamp(sumZ / r, -1, 1)) / DEG2RAD : 0;
            var centerLon = r > 1e-12 ? Math.Atan2(sumY, sumX) / DEG2RAD : 0;

            // Give the new plate a slow random angular velocity
            var newPlate = new PlateInfo
            {
                Id = newPlateId,
                CenterLat = centerLat,
                CenterLon = centerLon,
                AngularVelocity = RandomEulerPole(_rng, MIN_PLATE_RATE, MAX_PLATE_RATE),
                IsOceanic = true,
                Area = (double)riftCells.Count / cc,
            };
            PlacePlate(newPlate);
            _lastNucleationMa = timeMa;

            // Reassign cells
            foreach (var cell in riftCells)
                plateMap[cell] = (ushort)newPlateId;

            bus.Emit("PLATE_NUCLEATED", new { plateId = newPlateId, cellCount = riftCells.Count });
            eventLog.Record(new GeoLogEntry
            {
                TimeMa = timeMa,
                Type = "PLATE_NUCLEATED",
                Description = $"New plate {newPlateId} nucleated at rift zone ({riftCells.Count} cells, center {centerLat:F1}°, {centerLon:F1}°)",
            });
        }
    }

    public IReadOnlyList<PlateInfo> GetPlates() => _plates;
    public IReadOnlyList<HotspotInfo> GetHotspots() => _hotspots;
    public AtmosphericComposition GetAtmosphere() => _atmosphere;

    // ── Snapshots ───────────────────────────────────────────────────────────────

    /// <summary>Everything the engine carries between ticks apart from the maps and columns.</summary>
    public sealed record TickState(
        List<PlateInfo> Plates, List<HotspotInfo> Hotspots, AtmosphericComposition Atmosphere,
        ulong[] Rng, double Accumulator, double[] PendingAngles, double PendingMa,
        int InitialPlateCount, double? LastBreakupMa, double? LastNucleationMa, bool OnsetApplied,
        Dictionary<long, double> CollisionDurations, double? LastInitiationMa = null,
        double OwedCrust = 0);

    public TickState CaptureTickState() => new(
        _plates, _hotspots, _atmosphere, _rng.GetState(), _accumulator, _pendingAngles, _pendingMa,
        _initialPlateCount, double.IsFinite(_lastBreakupMa) ? _lastBreakupMa : null,
        double.IsFinite(_lastNucleationMa) ? _lastNucleationMa : null,
        _onsetCrustTransitionApplied, _collisionDurations,
        double.IsFinite(_lastInitiationMa) ? _lastInitiationMa : null, _owedCrust);

    /// <summary>Write the exact outlines of the plates, which the maps only show rounded to cells.</summary>
    public void SaveMotion(BinaryWriter w)
    {
        w.Write(_advector != null);
        _advector?.Save(w);
    }

    internal static PlateAdvector? LoadMotion(BinaryReader r, int gridSize)
        => r.ReadBoolean() ? PlateAdvector.Load(r, gridSize) : null;

    internal void RestoreMotion(PlateAdvector? motion) => _advector = motion;

    public void RestoreTickState(TickState s)
    {
        _plates = s.Plates;
        _hotspots = s.Hotspots;
        // Other engines hold this object, so copy into it rather than replace it.
        _atmosphere.N2 = s.Atmosphere.N2;
        _atmosphere.O2 = s.Atmosphere.O2;
        _atmosphere.CO2 = s.Atmosphere.CO2;
        _atmosphere.H2O = s.Atmosphere.H2O;
        _atmosphere.CH4 = s.Atmosphere.CH4;
        _rng.SetState(s.Rng);
        _accumulator = s.Accumulator;
        _pendingAngles = s.PendingAngles;
        _pendingMa = s.PendingMa;
        _advector = null; // RestoreMotion brings it back; older snapshots start from the map
        _owedCrust = s.OwedCrust;
        _initialPlateCount = s.InitialPlateCount;
        _lastBreakupMa = s.LastBreakupMa ?? double.NegativeInfinity;
        _lastNucleationMa = s.LastNucleationMa ?? double.NegativeInfinity;
        _lastInitiationMa = s.LastInitiationMa ?? double.NegativeInfinity;
        _onsetCrustTransitionApplied = s.OnsetApplied;
        _collisionDurations.Clear();
        foreach (var (k, v) in s.CollisionDurations) _collisionDurations[k] = v;
        _boundaries = null;
    }
}

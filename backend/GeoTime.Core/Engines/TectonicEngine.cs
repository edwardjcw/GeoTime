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
public sealed class TectonicEngine(EventBus bus, EventLog eventLog, uint seed, double minTickInterval = 0.1, GpuComputeService? gpu = null)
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
    private const float GAP_FLOOR_HEIGHT = -4000f;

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

    /// <summary>Uplift where one plate overrides another during advection (metres per Ma).</summary>
    private const double CONTINENTAL_OVERLAP_UPLIFT_PER_MA = 50.0;
    private const double OCEANIC_OVERLAP_UPLIFT_PER_MA = 10.0;

    /// <summary>Crust thicker than this (km) is too weak to hold itself up and spreads sideways.</summary>
    private const float SPREADING_CRUST_KM = 34f;

    /// <summary>
    /// How much steeper a torn margin may stay than a generated one. At 1, every rift would drain
    /// so much crust into shelves that the continents slowly drown.
    /// </summary>
    private const float TORN_MARGIN_STEEPNESS = 1.5f;

    /// <summary>Time (Ma) for over-thickened crust to spread out, as Tibet is doing today.</summary>
    private const double CRUST_SPREADING_TIME_MA = 25.0;

    /// <summary>Time (Ma) for a continental collision to bring two plates to a common motion.</summary>
    private const double COLLISION_BRAKING_TIME_MA = 15.0;

    /// <summary>
    /// Plate speeds (°/Ma about the Euler pole). 1°/Ma is up to 11 cm/yr, so this spans about
    /// 2–13 cm/yr, the range of plates on Earth.
    /// </summary>
    internal const double MIN_PLATE_RATE = 0.2, MAX_PLATE_RATE = 1.2;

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

    /// <summary>Thickness (km) at which an arc stops growing, and its growth rate per °/Ma of closing speed.</summary>
    private const float MATURE_ARC_CRUST_KM = 31f;
    private const double ARC_GROWTH_KM_PER_MA = 0.5;

    /// <summary>Longest plate step in cells; longer ticks are split so collisions are not jumped over.</summary>
    private const double MAX_CELLS_PER_STEP = 4;
    private const int MAX_STEPS_PER_TICK = 16;

    /// <summary>Longest boundary-process step (Ma) used inside long ticks.</summary>
    private const double MAX_SUB_TICK_MA = 1.0;

    /// <summary>Least time between supercontinent breakups (Ma).</summary>
    private const double MIN_BREAKUP_INTERVAL_MA = 10.0;

    /// <summary>How far a rift strays from a straight line, in planet radii.</summary>
    private const double RIFT_WAVINESS = 0.35;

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
    private long _advectionSteps;
    private int _initialPlateCount;
    private double _lastBreakupMa = double.NegativeInfinity;
    private double _lastNucleationMa = double.NegativeInfinity;

    /// <summary>
    /// True after plate-coupled crust has been established (either via P2 generation when
    /// onset ≤ start, or via the one-time BF-2 onset transition).
    /// </summary>
    private bool _onsetCrustTransitionApplied;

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
        _advectionSteps = 0;
        _initialPlateCount = plates.Count;
        _lastBreakupMa = double.NegativeInfinity;
        _lastNucleationMa = double.NegativeInfinity;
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
                }
                SpreadThickCrust(state, dt);
                UpdatePlateProperties(state);
                timings.CollisionMs += sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                boundaries = ClassifyBoundaries(state, t);
                _boundaries = boundaries;
                timings.BoundaryMs += sw.Elapsed.TotalMilliseconds;
            }
            else
            {
                Report("tectonic:collision");
            }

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

        var (jitterRow, jitterCol) = PlateAdvector.Jitter(_advectionSteps++);
        var moved = PlateAdvector.Resolve(state, _plates, angles, jitterRow, jitterCol);
        var src = moved.SourceOf;
        var under = moved.OverriddenOf;
        var resolveMs = total.Elapsed.TotalMilliseconds;

        // Effects of overlaps, measured on the crust as it was before the move.
        var uplift = new float[cc];
        var addedCrust = new float[cc];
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
            // Only plain ocean crust sinks. Anything thicker (arcs, the thin outer edge of a
            // continent) is scraped off onto the plate above, or continents would waste away.
            addedCrust[i] = Math.Max(0, state.CrustThicknessMap[under[i]] - GAP_CRUST_KM);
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
    /// Let weak crust flow sideways: crust above <see cref="SPREADING_CRUST_KM"/> into thinner
    /// neighbours, and continental edges steeper than <see cref="ContinentShaper.MarginCrust"/>
    /// (times <see cref="TORN_MARGIN_STEEPNESS"/>) out over the sea floor, which gives the coasts
    /// of a torn continent their shelves. Volume is conserved, so land lost where continents
    /// overlap returns as they widen again, and plateaus sink back instead of staying at full
    /// height for ever.
    /// </summary>
    internal static void SpreadThickCrust(SimulationState state, double deltaMa)
    {
        var gs = state.GridSize;
        var crust = state.CrustThicknessMap;
        var northKm = Math.PI * GridGeometry.EarthRadiusKm / gs;
        // An eighth of the excess per neighbour per pass at most; long steps take several passes.
        var passes = (int)Math.Clamp(Math.Ceiling(deltaMa / CRUST_SPREADING_TIME_MA * 2), 1, 8);
        var share = (float)(Math.Min(1, deltaMa / CRUST_SPREADING_TIME_MA / passes) / 8);
        for (var pass = 0; pass < passes; pass++)
        {
            var before = (float[])crust.Clone();
            Parallel.For(0, gs, row =>
            {
                for (var col = 0; col < gs; col++)
                {
                    var i = row * gs + col;
                    float here = before[i], change = 0;
                    for (var dr = -1; dr <= 1; dr++)
                    {
                        if (row + dr < 0 || row + dr >= gs) continue;
                        // Both cells of a pair must use the same distance, or volume would leak.
                        var eastKm = 2 * northKm * GridGeometry.RowWeight(dr < 0 ? row - 1 : row, gs);
                        for (var dc = -1; dc <= 1; dc++)
                        {
                            if (dr == 0 && dc == 0) continue;
                            var there = before[(row + dr) * gs + (col + dc + gs) % gs];
                            if (here < PlateAdvector.ContinentalCrustKm && there < PlateAdvector.ContinentalCrustKm) continue;
                            var km = Math.Sqrt(dr * dr * northKm * northKm + dc * dc * eastKm * eastKm);
                            change += Flow(here, there, (float)(km * TORN_MARGIN_STEEPNESS));
                        }
                    }
                    if (change != 0) crust[i] = here + change;
                }
            });
        }

        // Roots deeper than this turn dense and founder into the mantle.
        Parallel.For(0, crust.Length, i => crust[i] = Math.Min(crust[i], MAX_CRUST_KM));

        // Net gain from one neighbour: excess runs from the thicker side to the thinner.
        float Flow(float here, float there, float km)
        {
            var change = Math.Max(0, there - SPREADING_CRUST_KM) - Math.Max(0, here - SPREADING_CRUST_KM);
            // Two cells on a settled margin are as far apart as their thicknesses say. If they are
            // nearer, the edge is too steep. Sea floor counts as the outer edge.
            var apart = Math.Abs(ContinentShaper.MarginDistanceKm(there) - ContinentShaper.MarginDistanceKm(here));
            if (apart > km)
            {
                var step = Math.Clamp(there, PlateAdvector.ContinentalCrustKm, SPREADING_CRUST_KM)
                           - Math.Clamp(here, PlateAdvector.ContinentalCrustKm, SPREADING_CRUST_KM);
                change += step * (1 - km / apart);
            }
            return share * change;
        }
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
        foreach (var b in boundaries)
        {
            if (b.Type != BoundaryType.CONVERGENT) continue;
            var ci = b.CellIndex;
            var bothContinental = IsContinental(state, ci)
                && b.NeighborIndex >= 0 && IsContinental(state, b.NeighborIndex);

            if (bothContinental)
            {
                Uplift(state, ci, COLLISION_UPLIFT_PER_MA * deltaMa * b.RelativeSpeed);
                // Crust thickens where the plates overlap (see AdvectPlates), so none is added here.
                state.SutureMap[ci] = 1;
                Stratigraphy.ApplyDeformation(ci, 2 * deltaMa, 0, DeformationType.FOLDED);
            }
            else if (!WeldPinchedGap(b, state))
            {
                if (IsSubducting(state, b))
                {
                    state.HeightMap[ci] = Math.Max(MIN_TRENCH_DEPTH_M, state.HeightMap[ci] - (float)(50 * deltaMa));
                    // Thicker crust is not consumed here; see AdvectPlates.
                    if (state.CrustThicknessMap[ci] <= GAP_CRUST_KM)
                        state.CrustThicknessMap[ci] = Math.Max(3, state.CrustThicknessMap[ci] - (float)(0.5 * deltaMa));
                }
                else if (state.CrustThicknessMap[ci] < MATURE_ARC_CRUST_KM)
                {
                    // Melt above the sinking slab builds new crust, replacing what subduction recycles.
                    state.CrustThicknessMap[ci] = Math.Min(MATURE_ARC_CRUST_KM,
                        state.CrustThicknessMap[ci] + (float)(ARC_GROWTH_KM_PER_MA * deltaMa * b.RelativeSpeed));
                    if (IsContinental(state, ci) && state.RockTypeMap[ci] == (byte)RockType.IGN_BASALT)
                        state.RockTypeMap[ci] = (byte)RockType.IGN_ANDESITE;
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
            var thinning = 0.3 * deltaMa * b.RelativeSpeed;
            state.CrustThicknessMap[b.CellIndex] = Math.Max(3, state.CrustThicknessMap[b.CellIndex] - (float)thinning);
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
    /// Apply isostatic equilibrium adjustment to height.
    /// When a <see cref="GpuComputeService"/> is available the ILGPU kernel is used (GPU or
    /// multi-threaded CPU via ILGPU).  Otherwise falls back to SIMD + Parallel.For.
    /// Equilibrium: eq = crust * 1000 * (1 − ISOSTATIC_RATIO) + ISOSTATIC_DATUM_M
    /// height_new  = height * (1 − relax) + eq * relax
    /// </summary>
    private void ApplyIsostasy(SimulationState state, double deltaMa)
    {
        var relaxF  = (float)Math.Min(1, 0.1 * deltaMa);
        var factor  = (float)(1000.0 * (1 - ISOSTATIC_RATIO));
        const float offset = ISOSTATIC_DATUM_M;

        if (gpu != null)
        {
            try
            {
                // ── GPU / ILGPU path ──────────────────────────────────────────
                gpu.ApplyIsostasy(state.HeightMap, state.CrustThicknessMap, relaxF, factor, offset);
                return;
            }
            catch (Exception ex)
            {
                // GPU isostasy failed — fall through to CPU path
                System.Diagnostics.Debug.WriteLine($"[TectonicEngine] GPU isostasy failed: {ex.Message}");
            }
        }

        // ── CPU SIMD + Parallel.For fallback ─────────────────────────────
        var cc = state.CellCount;
        var vRelax     = new Vector<float>(relaxF);
        var vRelaxComp = new Vector<float>(1f - relaxF);
        var vFactor    = new Vector<float>(factor);
        var vOffset    = new Vector<float>(offset);
        var height     = state.HeightMap;
        var crust      = state.CrustThicknessMap;
        var vLen       = Vector<float>.Count; // typically 8 on AVX2

        Parallel.For(0, (cc + vLen - 1) / vLen, chunk =>
        {
            var start = chunk * vLen;
            var end   = Math.Min(start + vLen, cc);
            var len   = end - start;

            if (len == vLen)
            {
                var vCrust = new Vector<float>(crust, start);
                var vH     = new Vector<float>(height, start);
                var vEq    = vCrust * vFactor + vOffset;
                var vNew   = vH * vRelaxComp + vEq * vRelax;
                vNew.CopyTo(height, start);
            }
            else
            {
                var relax = (double)relaxF;
                for (var i = start; i < end; i++)
                {
                    var eq = EquilibriumHeight(crust[i]);
                    height[i] += (float)((eq - height[i]) * relax);
                }
            }
        });
    }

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
    /// Collisions only ever reduce the number of plates, so without rifting the planet would end
    /// up as one immobile plate. When fewer than two thirds of the original plates remain, split the
    /// largest along a wavy line through its centre and send the halves apart.
    /// </summary>
    private void MaybeBreakUpSupercontinent(SimulationState state, double timeMa)
    {
        if (_initialPlateCount < 6 || timeMa - _lastBreakupMa < MIN_BREAKUP_INTERVAL_MA) return;
        PlateProperties.Update(state, _plates);
        var alive = _plates.Where(p => p.Area > 0).ToList();
        if (alive.Count == 0 || alive.Count >= _initialPlateCount * 2 / 3) return;
        var id = FindFreePlateSlot(state);
        if (id < 0) return;

        var parent = alive.MaxBy(p => p.Area)!;
        var c = UnitVector(parent.CenterLat * DEG2RAD, parent.CenterLon * DEG2RAD);
        // Any direction at right angles to the centre: the way the new half will drift.
        var random = UnitVector(Math.Asin(_rng.NextFloat(-1, 1)), _rng.NextFloat(-Math.PI, Math.PI));
        var n = random - c * Vector3D.Dot(random, c);
        if (n.Length < 1e-6) return;
        n /= n.Length;

        var gs = state.GridSize;
        var split = new List<int>();
        var rift = new SimplexNoise(new Xoshiro256ss((uint)_rng.NextInt(1, int.MaxValue - 1)));
        for (var i = 0; i < state.CellCount; i++)
        {
            if (state.PlateMap[i] != parent.Id) continue;
            var u = UnitVector(RowToLat(i / gs, gs), ColToLon(i % gs, gs));
            var bend = RIFT_WAVINESS * rift.Fbm(u.X * 1.5, u.Y * 1.5, u.Z * 1.5, 5);
            if (Vector3D.Dot(u, n) > bend) split.Add(i);
        }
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

    private readonly record struct Vector3D(double X, double Y, double Z)
    {
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
        public static double Dot(Vector3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static Vector3D Cross(Vector3D a, Vector3D b)
            => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public static Vector3D operator +(Vector3D a, Vector3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vector3D operator -(Vector3D a, Vector3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vector3D operator *(Vector3D a, double k) => new(a.X * k, a.Y * k, a.Z * k);
        public static Vector3D operator /(Vector3D a, double k) => a * (1 / k);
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
            if (state.HeightMap[i] > -2000f) continue;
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
        ulong[] Rng, double Accumulator, double[] PendingAngles, double PendingMa, long AdvectionSteps,
        int InitialPlateCount, double? LastBreakupMa, double? LastNucleationMa, bool OnsetApplied,
        Dictionary<long, double> CollisionDurations);

    public TickState CaptureTickState() => new(
        _plates, _hotspots, _atmosphere, _rng.GetState(), _accumulator, _pendingAngles, _pendingMa,
        _advectionSteps, _initialPlateCount, double.IsFinite(_lastBreakupMa) ? _lastBreakupMa : null,
        double.IsFinite(_lastNucleationMa) ? _lastNucleationMa : null,
        _onsetCrustTransitionApplied, _collisionDurations);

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
        _advectionSteps = s.AdvectionSteps;
        _initialPlateCount = s.InitialPlateCount;
        _lastBreakupMa = s.LastBreakupMa ?? double.NegativeInfinity;
        _lastNucleationMa = s.LastNucleationMa ?? double.NegativeInfinity;
        _onsetCrustTransitionApplied = s.OnsetApplied;
        _collisionDurations.Clear();
        foreach (var (k, v) in s.CollisionDurations) _collisionDurations[k] = v;
        _boundaries = null;
    }
}

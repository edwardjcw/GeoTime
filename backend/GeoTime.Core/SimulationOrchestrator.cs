using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using GeoTime.Core.Compute;
using GeoTime.Core.Models;
using GeoTime.Core.Kernel;
using GeoTime.Core.Proc;
using GeoTime.Core.Engines;
using GeoTime.Core.Services;

namespace GeoTime.Core;

/// <summary>Per-phase timing breakdown for the most recent simulation tick.</summary>
public sealed class SimulationTickStats
{
    // Tectonic sub-phases
    public long TectonicAdvectionMs  { get; set; }
    public long TectonicCollisionMs  { get; set; }
    public long TectonicBoundaryMs   { get; set; }
    public long TectonicDynamicsMs   { get; set; }
    public long TectonicVolcanismMs  { get; set; }
    public long TectonicTotalMs      { get; set; }
    // Keep existing fields
    public long TectonicMs  { get; set; }   // keep for backward compatibility, same as TectonicTotalMs
    public long SurfaceMs   { get; set; }
    public long AtmosphereMs { get; set; }
    public long VegetationMs { get; set; }
    public long BiomatterMs  { get; set; }
    public long TotalMs      { get; set; }
    public double TimeMa     { get; set; }
    /// <summary>True when at least one GPU kernel ran successfully this tick.</summary>
    public bool IsGpuActive  { get; set; }
    /// <summary>Simulation step size for this tick (Ma).</summary>
    public double DeltaMa { get; set; }
    public int GridSize { get; set; }
    public bool AdaptiveResolutionUsed { get; set; }
    public long AdaptiveDownsampleMs { get; set; }
    public long AdaptiveUpsampleMs { get; set; }
    public bool FeatureDetectionRan { get; set; }
    public long FeatureDetectionMs { get; set; }
    public long EventDepositionMs { get; set; }
    public int EventsThisTick { get; set; }
    /// <summary>Engines that failed this tick, with the reason; empty when all ran.</summary>
    public List<string> EngineErrors { get; set; } = [];
}

/// <summary>
/// Top-level simulation orchestrator that owns all engines and state.
/// Replaces the TypeScript main.ts game loop logic on the backend.
/// </summary>
public sealed class SimulationOrchestrator : IDisposable
{
    public SimulationState State { get; private set; }
    public SimClock Clock { get; }
    public EventBus Bus { get; }
    public EventLog EventLog { get; }
    public SnapshotManager Snapshots { get; }

    /// <summary>Timing breakdown of the most recent completed tick.</summary>
    public SimulationTickStats LastTickStats { get; private set; } = new();

    /// <summary>Total number of simulation ticks completed since planet generation.</summary>
    public int TickCount { get; private set; }

    /// <summary>True when the most recent advance call was skipped due to a concurrent tick.</summary>
    public bool LastAdvanceSkipped { get; private set; }

    /// <summary>Active simulation grid dimension (cells per edge).</summary>
    public int GridSize => _gridSize;

    /// <summary>User-tunable planet configuration (plate-tectonics onset, etc.).</summary>
    public SimulationPlanetConfig PlanetConfig { get; } = new();

    /// <summary>Prevents concurrent AdvanceSimulation calls from corrupting shared state.</summary>
    private readonly SemaphoreSlim _advanceLock = new(1, 1);

    /// <summary>
    /// Strategy D (Rec 7): When true, the atmosphere and vegetation engines run at
    /// 128×128 coarse resolution and upsample results to the full 512×512 grid.
    /// Enabled by default; can be toggled by the REST API for benchmarking.
    /// </summary>
    public bool AdaptiveResolutionEnabled { get; set; } = true;

    private readonly GpuComputeService _gpu;
    private TectonicEngine? _tectonic;
    private SurfaceEngine? _surface;
    private AtmosphereEngine? _atmosphere;
    private VegetationEngine? _vegetation;
    private BiomatterEngine? _biomatter;
    private CrossSectionEngine? _crossSection;
    private readonly FeatureDetectorService _featureDetector = new();
    private readonly FeatureEvolutionTracker _featureEvolution = new();
    private readonly EventDepositionEngine _eventDeposition = new();

    private uint _currentSeed;
    private readonly int _gridSize;

    /// <summary>Climate and vegetation step length (Ma); shorter ticks accumulate until this much is due.</summary>
    private const double ClimateStepMa = 1.0;

    // Strategy D keeps its coarse climate between ticks. Rebuilding it from the display maps each
    // time would blur them and restart the engines before they were ever due to run.
    private SimulationState? _coarseState;
    private AtmosphereEngine? _coarseAtmosphere;
    private double _coarsePendingMa;

    /// <summary>S6/P1-2: Run feature detection only every N ticks to reduce overhead (~500 ms/run at 512²).</summary>
    private const int FeatureDetectionInterval = 15;
    /// <summary>S6: Counter tracking ticks since last feature detection run.</summary>
    private int _ticksSinceLastDetection;

    public SimulationOrchestrator(int gridSize = GridConstants.GRID_SIZE)
    {
        _gridSize = gridSize;
        _gpu = new GpuComputeService();
        Bus = new EventBus();
        Clock = new SimClock(Bus, 0.05);
        EventLog = new EventLog();
        Snapshots = new SnapshotManager(10, 500);
        State = new SimulationState(gridSize);
    }

    /// <summary>Returns the active compute backend information for the UI toolbar.</summary>
    public ComputeInfo GetComputeInfo() => _gpu.Info;

    /// <summary>Generate a new planet with the given seed.</summary>
    public PlanetGeneratorResult GeneratePlanet(uint seed, SimulationPlanetConfig? config = null)
    {
        // Wait for a running tick: its engines still write to the planet being replaced.
        _advanceLock.Wait();
        try { return GeneratePlanetCore(seed, config); }
        finally { _advanceLock.Release(); }
    }

    private PlanetGeneratorResult GeneratePlanetCore(uint seed, SimulationPlanetConfig? config)
    {
        _currentSeed = seed;
        if (config != null)
        {
            PlanetConfig.PlateTectonicsOnsetMa = config.PlateTectonicsOnsetMa;
            PlanetConfig.PlateMobilityRampEndMa = config.PlateMobilityRampEndMa;
        }

        State = new SimulationState(_gridSize);

        var gen = new PlanetGenerator(seed);
        var result = gen.Generate(State, PlanetConfig);

        EventLog.Clear();
        Snapshots.Clear();
        TickCount = 0;
        _ticksSinceLastDetection = FeatureDetectionInterval - 1; // S6: first increment reaches threshold → detection runs on tick 1

        _tectonic = new TectonicEngine(Bus, EventLog, seed, 0.1);
        _tectonic.PlateTectonicsOnsetMa = PlanetConfig.PlateTectonicsOnsetMa;
        _tectonic.PlateMobilityRampEndMa = PlanetConfig.PlateMobilityRampEndMa;
        _tectonic.Initialize(result.Plates, result.Hotspots, result.Atmosphere, State);

        _surface = new SurfaceEngine(Bus, EventLog, seed, _gridSize, 0.5);
        _surface.Initialize(State, _tectonic.Stratigraphy);

        _atmosphere = new AtmosphereEngine(Bus, EventLog, seed, _gridSize, 1.0, EngineGpu);
        _atmosphere.Initialize(State, result.Atmosphere);

        _crossSection = new CrossSectionEngine();
        _crossSection.Initialize(State, _tectonic.Stratigraphy);

        _vegetation = new VegetationEngine(Bus, EventLog, seed, _gridSize, 1.0);
        _vegetation.Initialize(State, _tectonic.GetAtmosphere());

        _biomatter = new BiomatterEngine(Bus, EventLog, seed, _gridSize, 1.0);
        _biomatter.Initialize(State, result.Atmosphere, _tectonic.Stratigraphy);

        _coarseState = null;
        _coarsePendingMa = 0;
        _eventDeposition.LastGlobalSootMa = null;

        Clock.SeekTo(SimClock.INITIAL_TIME);

        // Detect features after generation so the registry is populated immediately.
        _featureDetector.Detect(State, result.Plates, result.Hotspots,
            EventLog.GetAll(), seed, 0L, Clock.T);

        // Populate climate / surface / vegetation maps for layer overlays immediately
        // (without advancing sim time or tick count).
        BootstrapDerivedMaps();

        Bus.Emit("PLANET_GENERATED", new { seed, timeMa = Clock.T });
        return result;
    }

    /// <summary>
    /// Run one engine-tick of surface, atmosphere, and vegetation processing so
    /// temperature, precipitation, and biomass maps are non-trivial before the
    /// first simulation advance.  Does not change <see cref="SimClock.T"/> or
    /// <see cref="TickCount"/>.
    /// </summary>
    private void BootstrapDerivedMaps()
    {
        const double dt = 1.0; // matches engine minTick thresholds
        _surface?.Tick(Clock.T, dt);
        if (UseCoarseClimate)
        {
            RunCoarseClimate(dt, new SimulationTickStats());
            return;
        }
        _atmosphere?.Tick(Clock.T, dt);
        _vegetation?.Tick(Clock.T, dt);
    }

    /// <summary>
    /// The compute service only when a real GPU is behind it. Without one, the engines' own
    /// multi-threaded loops are far faster than ILGPU emulating a GPU on the CPU. Tectonics and
    /// the coarse climate never use it: copying their maps to a GPU and back takes longer than
    /// the arithmetic (about 15 ms against 1 ms for isostasy at 512×512).
    /// </summary>
    private GpuComputeService? EngineGpu => _gpu.IsGpuActive ? _gpu : null;

    private bool UseCoarseClimate => AdaptiveResolutionEnabled && _gridSize == GridConstants.GRID_SIZE;

    /// <summary>Advance the simulation by deltaMa million years.</summary>
    /// <param name="deltaMa">Simulation time step in millions of years.</param>
    /// <param name="onProgress">Optional callback invoked at each engine phase with the phase name.</param>
    public void AdvanceSimulation(double deltaMa, Action<string>? onProgress = null)
    {
        if (!(deltaMa > 0) || !double.IsFinite(deltaMa)) return;

        // Prevent concurrent advance calls from corrupting simulation state.
        if (!_advanceLock.Wait(0))
        {
            LastAdvanceSkipped = true;
            System.Diagnostics.Debug.WriteLine("[SimulationOrchestrator] Concurrent advance skipped — previous tick still running.");
            return;
        }
        try
        {
            if (_tectonic == null) return;
            LastAdvanceSkipped = false;
            AdvanceSimulationCore(deltaMa, onProgress);
        }
        finally
        {
            _advanceLock.Release();
        }
    }

    /// <summary>Advance the simulation asynchronously, with sub-phase progress callbacks.</summary>
    public Task AdvanceSimulationAsync(double deltaMa, Func<string, Task>? onProgress = null)
        => Task.Run(() => AdvanceSimulation(deltaMa,
            onProgress == null ? null : phase => onProgress(phase).GetAwaiter().GetResult()));

    private void AdvanceSimulationCore(double deltaMa, Action<string>? onProgress)
    {
        var total = Stopwatch.StartNew();
        var sw    = new Stopwatch();
        var stats = new SimulationTickStats
        {
            TimeMa = Clock.T + deltaMa,
            DeltaMa = deltaMa,
            GridSize = _gridSize,
            AdaptiveResolutionUsed = UseCoarseClimate,
        };

        // Marks where this tick's events start; stays valid once the log begins evicting.
        var firstEvent = EventLog.Sequence;

        Clock.T += deltaMa;
        TickCount++;

        // Tectonic must run first (it updates boundaries, heights, plate map).
        // BF-2: when time first crosses PlateTectonicsOnsetMa, TectonicEngine applies a
        // one-time plate-coupled crust transition before advection.
        onProgress?.Invoke("tectonic");
        // Craters first: the step's own isostasy then lets their floors spring back.
        RunEngine("impacts", stats, () => ImpactEngine.Tick(Clock.T, deltaMa, _currentSeed, TickCount, State, EventLog));
        sw.Restart();
        _tectonic!.IceLayerM = _surface!.GetGlacialEngine().SettledLayerM;
        _tectonic.Tick(Clock.T, deltaMa, onProgress);
        stats.TectonicMs = stats.TectonicTotalMs = sw.ElapsedMilliseconds;
        var phases = _tectonic.LastPhaseTimings;
        stats.TectonicAdvectionMs = (long)phases.AdvectionMs;
        stats.TectonicCollisionMs = (long)phases.CollisionMs;
        stats.TectonicBoundaryMs  = (long)phases.BoundaryMs;
        stats.TectonicDynamicsMs  = (long)phases.DynamicsMs;
        stats.TectonicVolcanismMs = (long)phases.VolcanismMs;

        RunSurfaceAndClimate(deltaMa, onProgress, stats);

        // Biomatter runs after Surface to avoid concurrent modification of StratigraphyStack.
        onProgress?.Invoke("biomatter");
        stats.BiomatterMs = RunEngine("biomatter", stats, () => _biomatter?.Tick(Clock.T, deltaMa));

        // S6: Run feature detection only every FeatureDetectionInterval ticks
        // to reduce per-tick overhead.  Always run on the first tick (counter starts
        // one short after GeneratePlanet) so the registry is populated immediately.
        _ticksSinceLastDetection++;
        if (_ticksSinceLastDetection >= FeatureDetectionInterval)
        {
            _ticksSinceLastDetection = 0;
            stats.FeatureDetectionRan = true;
            stats.FeatureDetectionMs = RunEngine("features", stats, () =>
            {
                var prevRegistry = State.FeatureRegistry;
                _featureDetector.Detect(State, _tectonic.GetPlates(), _tectonic.GetHotspots(),
                    EventLog.GetAll(), _currentSeed, prevRegistry.LastUpdatedTick + 1, Clock.T);
                // Phase L4: carry forward history and detect change events.
                _featureEvolution.Track(State, prevRegistry, State.FeatureRegistry,
                    State.FeatureRegistry.LastUpdatedTick);
            });
        }

        // Phase D1: deposit event-horizon layers for events raised this tick.
        var tickEvents = EventLog.GetSince(firstEvent);
        stats.EventsThisTick = tickEvents.Count;
        if (tickEvents.Count > 0)
            stats.EventDepositionMs = RunEngine("deposition", stats,
                () => _eventDeposition.Deposit(State, _tectonic.Stratigraphy, tickEvents, Clock.T));

        stats.TotalMs = Math.Max(1, (long)Math.Ceiling(total.Elapsed.TotalMilliseconds));
        stats.IsGpuActive = _gpu.IsGpuActive;
        LastTickStats = stats;

        // Log per-tick timing so the event log helps diagnose slow ticks.
        var compute = stats.IsGpuActive ? "GPU" : "CPU";
        EventLog.Record(new GeoLogEntry
        {
            TimeMa = Clock.T,
            Type = "TICK_STATS",
            Description = $"[{compute}] Total={stats.TotalMs}ms | Tectonic={stats.TectonicMs}ms | Surface={stats.SurfaceMs}ms | Atmo={stats.AtmosphereMs}ms | Veg={stats.VegetationMs}ms | Bio={stats.BiomatterMs}ms",
        });

        onProgress?.Invoke("complete");
    }

    /// <summary>
    /// Run one engine and return its time in ms. A failure is logged and kept in the tick's stats
    /// rather than abandoning a tick whose clock and plates have already moved.
    /// </summary>
    private long RunEngine(string name, SimulationTickStats stats, Action tick)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            tick();
        }
        catch (Exception ex)
        {
            lock (stats.EngineErrors) stats.EngineErrors.Add($"{name}: {ex.Message}");
            EventLog.Record(new GeoLogEntry
            {
                TimeMa = Clock.T,
                Type = "ENGINE_ERROR",
                Description = $"{name} failed: {ex}",
            });
        }
        return sw.ElapsedMilliseconds;
    }

    /// <summary>
    /// Surface, atmosphere and vegetation read each other's maps (erosion needs rain, climate needs
    /// terrain), so they run in turn: the same planet then always has the same history. Each one
    /// is multi-threaded inside.
    /// </summary>
    private void RunSurfaceAndClimate(double deltaMa, Action<string>? onProgress, SimulationTickStats stats)
    {
        onProgress?.Invoke("surface");
        stats.SurfaceMs = RunEngine("surface", stats, () => _surface?.Tick(Clock.T, deltaMa));
        if (UseCoarseClimate)
        {
            RunCoarseClimate(deltaMa, stats);
            return;
        }
        stats.AtmosphereMs = RunEngine("atmosphere", stats, () => _atmosphere?.Tick(Clock.T, deltaMa));
        stats.VegetationMs = RunEngine("vegetation", stats, () => _vegetation?.Tick(Clock.T, deltaMa));
    }

    /// <summary>
    /// Strategy D: atmosphere on a 128×128 grid. The coarse maps are the authoritative climate; the
    /// full-size ones are redrawn from them after each climate step. Plants grow on the full grid, so
    /// that they follow coasts and mountains, and the coarse climate sees their average.
    /// </summary>
    private void RunCoarseClimate(double deltaMa, SimulationTickStats stats)
    {
        _coarsePendingMa += deltaMa;
        if (_coarsePendingMa < ClimateStepMa) return;
        var due = _coarsePendingMa;
        _coarsePendingMa = 0;

        const int Coarse = GridConstants.COARSE_GRID_SIZE;
        var full = _gridSize;
        var sw = Stopwatch.StartNew();
        if (_coarseState == null) CreateCoarseClimate();
        var cs = _coarseState!;

        // Terrain and soil come from the full-size engines.
        CopyInto(AdaptiveResolutionService.Downsample(State.HeightMap, full, Coarse), cs.HeightMap);
        CopyInto(AdaptiveResolutionService.Downsample(State.SoilDepthMap, full, Coarse), cs.SoilDepthMap);
        AdaptiveResolutionService.DownsampleNearestInto(State.SoilTypeMap, full, cs.SoilTypeMap, Coarse);
        Array.Fill(cs.DirtyMask, true);
        stats.AdaptiveDownsampleMs = sw.ElapsedMilliseconds;

        stats.AtmosphereMs = RunEngine("atmosphere", stats, () => _coarseAtmosphere!.Tick(Clock.T, due));

        sw.Restart();
        AdaptiveResolutionService.UpsampleInto(cs.PrecipitationMap, Coarse, State.PrecipitationMap, full);
        AdaptiveResolutionService.UpsampleInto(cs.WindUMap,         Coarse, State.WindUMap,         full);
        AdaptiveResolutionService.UpsampleInto(cs.WindVMap,         Coarse, State.WindVMap,         full);
        AdaptiveResolutionService.UpsampleInto(cs.CloudCoverMap,    Coarse, State.CloudCoverMap,    full);
        AdaptiveResolutionService.UpsampleNearestInto(cs.CloudTypeMap, Coarse, State.CloudTypeMap,  full);
        UpsampleTemperature(cs, Coarse, full);
        stats.AdaptiveUpsampleMs = sw.ElapsedMilliseconds;

        stats.VegetationMs = RunEngine("vegetation", stats, () => _vegetation!.Tick(Clock.T, due));
        CopyInto(AdaptiveResolutionService.Downsample(State.BiomassMap, full, Coarse), cs.BiomassMap);
    }

    private void CreateCoarseClimate()
    {
        const int Coarse = GridConstants.COARSE_GRID_SIZE;
        var cs = new SimulationState(Coarse);
        CopyInto(AdaptiveResolutionService.Downsample(State.TemperatureMap,   _gridSize, Coarse), cs.TemperatureMap);
        CopyInto(AdaptiveResolutionService.Downsample(State.PrecipitationMap, _gridSize, Coarse), cs.PrecipitationMap);
        CopyInto(AdaptiveResolutionService.Downsample(State.BiomassMap,       _gridSize, Coarse), cs.BiomassMap);
        _coarseState = cs;
        _coarseAtmosphere = new AtmosphereEngine(Bus, EventLog, _currentSeed, Coarse, ClimateStepMa);
        _coarseAtmosphere.Initialize(cs, _tectonic!.GetAtmosphere());
    }

    /// <summary>
    /// Upsample temperature, then correct each cell for how far its height differs from the
    /// smoothed coarse terrain, so mountains and coasts stay sharp.
    /// </summary>
    private void UpsampleTemperature(SimulationState coarse, int coarseSize, int fullSize)
    {
        const float LapseRatePerM = 6.5f / 1000f;
        var land = Array.ConvertAll(coarse.HeightMap, h => Math.Max(0f, h));
        var smoothHeight = AdaptiveResolutionService.Upsample(land, coarseSize, fullSize);
        var temperature = AdaptiveResolutionService.Upsample(coarse.TemperatureMap, coarseSize, fullSize);
        var height = State.HeightMap;
        var target = State.TemperatureMap;
        Parallel.For(0, target.Length, i =>
            target[i] = temperature[i] - (Math.Max(0f, height[i]) - smoothHeight[i]) * LapseRatePerM);
    }

    private static void CopyInto(float[] src, float[] dest) => Array.Copy(src, dest, src.Length);

    /// <summary>Build a cross-section profile along the given path.</summary>
    public CrossSectionProfile? GetCrossSection(List<LatLon> pathPoints)
        => _crossSection?.BuildProfile(pathPoints);

    /// <summary>Get current simulation time.</summary>
    public double GetCurrentTime() => Clock.T;

    /// <summary>Plate-tectonics onset time (Ma). Lateral advection begins at/after this time.</summary>
    public double GetPlateTectonicsOnsetMa() => PlanetConfig.PlateTectonicsOnsetMa;

    /// <summary>Whether lateral plate motion is active at the current simulation time.</summary>
    public bool IsPlateTectonicsActive() => PlanetConfig.IsPlateTectonicsActive(Clock.T);

    /// <summary>Get the current seed.</summary>
    public uint GetCurrentSeed() => _currentSeed;

    /// <summary>Get plates info.</summary>
    public IReadOnlyList<PlateInfo>? GetPlates() => _tectonic?.GetPlates();

    /// <summary>Get hotspots info.</summary>
    public IReadOnlyList<HotspotInfo>? GetHotspots() => _tectonic?.GetHotspots();

    /// <summary>Get atmosphere info.</summary>
    public AtmosphericComposition? GetAtmosphere() => _tectonic?.GetAtmosphere();

    /// <summary>Thickness (m) of the ice on land, or null before a planet exists.</summary>
    public float[]? GetIceThickness() => _surface?.GetGlacialEngine().IceThickness;

    /// <summary>Where the ice age of the moment stands, or null before a planet exists.</summary>
    public GlacialEngine? GetIce() => _surface?.GetGlacialEngine();

    private readonly Lock _waterLock = new();
    private ErosionEngine? _water;

    /// <summary>Rivers and lakes on the current surface, for display.</summary>
    public WaterMaps FindWater()
    {
        // The engine keeps its working arrays between calls, and several requests may come at once.
        lock (_waterLock) return (_water ??= new ErosionEngine(_gridSize)).FindWater(State);
    }

    /// <summary>The rock that shows at each cell: the uppermost real bed, or the basement.</summary>
    public byte[] GetOutcrops()
    {
        var rocks = (byte[])State.RockTypeMap.Clone();
        if (_tectonic is { Stratigraphy: var strat })
            Parallel.For(0, rocks.Length, i => rocks[i] = (byte)RockStrength.Outcrop(strat, i, (RockType)rocks[i]));
        return rocks;
    }

    /// <summary>Get the current feature registry.</summary>
    public FeatureRegistry GetFeatureRegistry() => State.FeatureRegistry;

    /// <summary>
    /// Return a snapshot of all stratigraphic columns as a StratigraphicColumn?[] array
    /// indexed by cell index.  Returns null if the planet has not been generated yet.
    /// </summary>
    public StratigraphicColumn?[]? GetStratigraphicColumns()
    {
        if (_tectonic == null) return null;
        var cellCount = State.CellCount;
        var result = new StratigraphicColumn?[cellCount];
        for (int i = 0; i < cellCount; i++)
        {
            var layers = _tectonic.Stratigraphy.GetLayers(i);
            if (layers.Count > 0)
                result[i] = new StratigraphicColumn { Layers = [..layers] };
        }
        return result;
    }

    /// <summary>Total thickness (m) per cell of the layers one kind of event left behind.</summary>
    public float[] GetEventLayerThickness(LayerEventType eventType)
    {
        var result = new float[State.CellCount];
        if (_tectonic is { } tectonic)
            Parallel.For(0, result.Length, i =>
                result[i] = (float)tectonic.Stratigraphy.GetEventThickness(i, eventType));
        return result;
    }

    /// <summary>Inspect a cell by grid index.</summary>
    public CellInspection? InspectCell(int cellIndex)
    {
        if (cellIndex < 0 || cellIndex >= State.CellCount) return null;

        double h = State.HeightMap[cellIndex];
        double temp = State.TemperatureMap[cellIndex];
        var reefPresent = h is < 0 and >= BiomatterEngine.REEF_MAX_DEPTH
                          && temp is >= BiomatterEngine.REEF_MIN_TEMP and <= BiomatterEngine.REEF_MAX_TEMP
                          && State.BiomatterMap[cellIndex] > 0;

        // ── Phase D1: extended fields ─────────────────────────────────────────

        // Build StratigraphicColumn from the existing stratigraphy stack.
        StratigraphicColumn? column = null;
        if (_tectonic != null)
        {
            var layers = _tectonic.Stratigraphy.GetLayers(cellIndex);
            column = new StratigraphicColumn { Layers = [..layers] };
        }

        // Snapshot features so concurrent feature detection cannot invalidate enumeration.
        var features = State.FeatureRegistry.Features.Values.ToList();

        // Collect feature IDs that contain this cell.
        var featureIds = features
            .Where(f => f.CellIndices.Contains(cellIndex))
            .Select(f => f.Id)
            .ToList();

        // River name: find a river feature whose cells include this cell.
        string? riverName = null;
        string? watershedId = null;
        foreach (var feat in features)
        {
            if (feat.CellIndices.Contains(cellIndex))
            {
                if (feat.Type == FeatureType.River && riverName == null)
                    riverName = feat.Current.Name;
                if (feat.Type is FeatureType.Lake or FeatureType.Ocean or FeatureType.Sea
                    && watershedId == null)
                    watershedId = feat.Id;
            }
        }

        // Nearest plate boundary distance and type.
        float distToMarginKm = float.MaxValue;
        var   nearestMarginType = BoundaryType.NONE;
        if (_tectonic != null)
        {
            var boundaries = _tectonic.GetBoundaries();
            int row = cellIndex / State.GridSize;
            int col = cellIndex % State.GridSize;
            double cellLat = 90.0 - (row + 0.5) * 180.0 / State.GridSize;
            double cellLon = (col + 0.5) * 360.0 / State.GridSize - 180.0;

            foreach (var b in boundaries)
            {
                int br = b.CellIndex / State.GridSize;
                int bc = b.CellIndex % State.GridSize;
                double bLat = 90.0 - (br + 0.5) * 180.0 / State.GridSize;
                double bLon = (bc + 0.5) * 360.0 / State.GridSize - 180.0;
                float dKm = (float)(CrossSectionEngine.CentralAngle(cellLat, cellLon, bLat, bLon)
                             * CrossSectionEngine.EARTH_RADIUS_KM);
                if (dKm < distToMarginKm)
                {
                    distToMarginKm     = dKm;
                    nearestMarginType  = b.Type;
                }
            }
            if (distToMarginKm == float.MaxValue) distToMarginKm = 0f;
        }

        // Estimated rock age in million years (current time − deposition time).
        float estimatedRockAgeMy = 0f;
        if (column?.Surface != null)
            estimatedRockAgeMy = (float)(Clock.T - column.Surface.AgeDeposited);

        // Local events: all log entries that have a location within one equatorial cell-width.
        // Cell width = full equatorial circumference / grid columns = 2π R / gs.
        // We accept events within 1 cell-width radius to capture immediate-vicinity geology.
        var cellWidthKm = (float)(2.0 * Math.PI * CrossSectionEngine.EARTH_RADIUS_KM / State.GridSize);
        int cellRow = cellIndex / State.GridSize;
        int cellCol = cellIndex % State.GridSize;
        double lat0 = 90.0 - (cellRow + 0.5) * 180.0 / State.GridSize;
        double lon0 = (cellCol + 0.5) * 360.0 / State.GridSize - 180.0;
        var localEvents = EventLog.GetAll()
            .Where(e => e.Location.HasValue
                && (float)(CrossSectionEngine.CentralAngle(lat0, lon0,
                    e.Location.Value.Lat, e.Location.Value.Lon)
                    * CrossSectionEngine.EARTH_RADIUS_KM) <= cellWidthKm)
            .OrderBy(e => e.TimeMa)
            .ToList();

        return new CellInspection
        {
            CellIndex = cellIndex,
            Height = State.HeightMap[cellIndex],
            CrustThickness = State.CrustThicknessMap[cellIndex],
            RockType = (RockType)State.RockTypeMap[cellIndex],
            RockAge = Math.Max(0f, (float)(Clock.T - State.RockAgeMap[cellIndex])),
            PlateId = State.PlateMap[cellIndex],
            SoilType = (SoilOrder)State.SoilTypeMap[cellIndex],
            SoilDepth = State.SoilDepthMap[cellIndex],
            Temperature = State.TemperatureMap[cellIndex],
            Precipitation = State.PrecipitationMap[cellIndex],
            Biomass = State.BiomassMap[cellIndex],
            BiomatterDensity = State.BiomatterMap[cellIndex],
            OrganicCarbon = State.OrganicCarbonMap[cellIndex],
            ReefPresent = reefPresent,
            // D1 fields:
            Column = column,
            FeatureIds = featureIds,
            RiverName = riverName,
            WatershedFeatureId = watershedId,
            DistanceToPlateMarginKm = distToMarginKm,
            NearestMarginType = nearestMarginType,
            EstimatedRockAgeMyears = estimatedRockAgeMy,
            LocalEvents = localEvents,
        };
    }

    // ── Snapshots ───────────────────────────────────────────────────────────────

    /// <summary>Version tag of the snapshot layout ("GTS2").</summary>
    private const int SnapshotMagic = 0x32535447;

    private static readonly JsonSerializerOptions SnapshotJson = new()
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    /// <summary>Non-map state saved with a snapshot.</summary>
    private sealed record SnapshotMeta(
        uint Seed, int TickCount, int TicksSinceDetection, double OnsetMa, double RampEndMa,
        TectonicEngine.TickState Tectonic, double? LastGlobalSootMa,
        FeatureRegistry Features, List<GeoLogEntry> Events,
        double CoarsePendingMa, bool HasCoarse);

    private static float[][] FloatMaps(SimulationState s) =>
    [
        s.HeightMap, s.CrustThicknessMap, s.RockAgeMap, s.SoilDepthMap, s.TemperatureMap, s.PrecipitationMap,
        s.WindUMap, s.WindVMap, s.CloudCoverMap, s.BiomassMap, s.BiomatterMap, s.OrganicCarbonMap, s.RiverChannelMap,
    ];

    private static byte[][] ByteMaps(SimulationState s) => [s.RockTypeMap, s.SoilTypeMap, s.CloudTypeMap, s.SutureMap];

    private static ushort[][] UshortMaps(SimulationState s) => [s.PlateMap, s.TerraneMap];

    /// <summary>
    /// Serialize everything needed to continue from this moment: maps, rock columns, plates and
    /// engine state, atmosphere, features and the event log. Waits for a running tick to finish.
    /// </summary>
    public byte[] SerializeState()
    {
        _advanceLock.Wait();
        try
        {
            using var buffer = new MemoryStream();
            using (var w = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                // Maps stay uncompressed so the block-wise snapshot delta remains useful.
                w.Write(SnapshotMagic);
                w.Write(State.GridSize);
                w.Write(Clock.T);
                WriteMaps(w, State);
                WriteEngineState(w);
                _tectonic?.SaveMotion(w); // last, so snapshots from before it existed still load
            }
            return buffer.ToArray();
        }
        finally
        {
            _advanceLock.Release();
        }
    }

    private void WriteEngineState(BinaryWriter w)
    {
        w.Write(_tectonic != null);
        if (_tectonic == null) return;
        var meta = new SnapshotMeta(
            _currentSeed, TickCount, _ticksSinceLastDetection,
            PlanetConfig.PlateTectonicsOnsetMa, PlanetConfig.PlateMobilityRampEndMa,
            _tectonic.CaptureTickState(), _eventDeposition.LastGlobalSootMa,
            State.FeatureRegistry, [.. EventLog.GetAll()], _coarsePendingMa, _coarseState != null);
        var json = JsonSerializer.SerializeToUtf8Bytes(meta, SnapshotJson);
        w.Write(json.Length);
        w.Write(json);
        StratigraphyCodec.Write(w, _tectonic.Stratigraphy, State.CellCount);
        WriteTickState(w, _surface!.CaptureTickState());
        WriteTickState(w, _atmosphere!.CaptureTickState());
        WriteTickState(w, _vegetation!.CaptureTickState());
        WriteTickState(w, _biomatter!.CaptureTickState());
        if (_coarseState == null) return;
        WriteMaps(w, _coarseState);
        WriteTickState(w, _coarseAtmosphere!.CaptureTickState());
        WriteTickState(w, []); // held the coarse vegetation, which older snapshots still have
    }

    private static void WriteTickState(BinaryWriter w, double[] state)
    {
        w.Write(state.Length);
        w.Write(MemoryMarshal.AsBytes<double>(state));
    }

    private static double[] ReadTickState(BinaryReader r)
    {
        var state = new double[r.ReadInt32()];
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(state.AsSpan()));
        return state;
    }

    /// <summary>
    /// Restore a snapshot made by <see cref="SerializeState"/> on the same grid size. The data is
    /// fully read before anything changes, so a bad snapshot leaves the simulation as it was.
    /// </summary>
    public void DeserializeState(byte[] data)
    {
        _advanceLock.Wait();
        try
        {
            using var buffer = new MemoryStream(data);
            using var r = new BinaryReader(buffer);
            if (data.Length < 16 || r.ReadInt32() != SnapshotMagic)
                throw new InvalidDataException("Not a GeoTime snapshot.");
            var gridSize = r.ReadInt32();
            if (gridSize != State.GridSize)
                throw new InvalidDataException($"Snapshot is for a {gridSize} grid, not {State.GridSize}.");
            var time = r.ReadDouble();
            var maps = new SimulationState(gridSize);
            ReadMaps(r, maps);

            SnapshotMeta? meta = null;
            List<StratigraphicLayer>?[]? columns = null;
            SimulationState? coarse = null;
            double[][] ticks = [], coarseTicks = [];
            PlateAdvector? motion = null;
            if (r.ReadBoolean())
            {
                meta = JsonSerializer.Deserialize<SnapshotMeta>(r.ReadBytes(r.ReadInt32()), SnapshotJson)
                       ?? throw new InvalidDataException("Snapshot has no engine state.");
                columns = StratigraphyCodec.Read(r, State.CellCount);
                ticks = [ReadTickState(r), ReadTickState(r), ReadTickState(r), ReadTickState(r)];
                if (meta.HasCoarse)
                {
                    coarse = new SimulationState(GridConstants.COARSE_GRID_SIZE);
                    ReadMaps(r, coarse);
                    coarseTicks = [ReadTickState(r), ReadTickState(r)];
                }
                if (buffer.Position < buffer.Length) motion = TectonicEngine.LoadMotion(r, gridSize);
            }

            Clock.T = time;
            CopyMaps(maps, State);
            Array.Fill(State.DirtyMask, true);
            if (meta == null || _tectonic == null) return;

            _currentSeed = meta.Seed;
            TickCount = meta.TickCount;
            _ticksSinceLastDetection = meta.TicksSinceDetection;
            _tectonic.PlateTectonicsOnsetMa = PlanetConfig.PlateTectonicsOnsetMa = meta.OnsetMa;
            _tectonic.PlateMobilityRampEndMa = PlanetConfig.PlateMobilityRampEndMa = meta.RampEndMa;
            _tectonic.RestoreTickState(meta.Tectonic);
            _tectonic.RestoreMotion(motion);
            _tectonic.Stratigraphy.ReplaceAll(columns!);
            _surface!.RestoreTickState(ticks[0]);
            _atmosphere!.RestoreTickState(ticks[1]);
            _vegetation!.RestoreTickState(ticks[2]);
            _biomatter!.RestoreTickState(ticks[3]);
            _eventDeposition.LastGlobalSootMa = meta.LastGlobalSootMa;
            State.FeatureRegistry = meta.Features;
            EventLog.ReplaceAll(meta.Events);
            _coarsePendingMa = meta.CoarsePendingMa;
            _coarseState = null;
            if (coarse == null) return;
            CreateCoarseClimate();
            CopyMaps(coarse, _coarseState!);
            _coarseAtmosphere!.RestoreTickState(coarseTicks[0]);
        }
        finally
        {
            _advanceLock.Release();
        }
    }

    private static void WriteMaps(BinaryWriter w, SimulationState s)
    {
        foreach (var m in FloatMaps(s)) w.Write(MemoryMarshal.AsBytes<float>(m));
        foreach (var m in ByteMaps(s)) w.Write(m);
        foreach (var m in UshortMaps(s)) w.Write(MemoryMarshal.AsBytes<ushort>(m));
    }

    private static void ReadMaps(BinaryReader r, SimulationState s)
    {
        foreach (var m in FloatMaps(s)) r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(m.AsSpan()));
        foreach (var m in ByteMaps(s)) r.BaseStream.ReadExactly(m);
        foreach (var m in UshortMaps(s)) r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(m.AsSpan()));
    }

    private static void CopyMaps(SimulationState from, SimulationState to)
    {
        foreach (var (a, b) in FloatMaps(from).Zip(FloatMaps(to))) a.CopyTo(b, 0);
        foreach (var (a, b) in ByteMaps(from).Zip(ByteMaps(to))) a.CopyTo(b, 0);
        foreach (var (a, b) in UshortMaps(from).Zip(UshortMaps(to))) a.CopyTo(b, 0);
    }

    public void Dispose() { _gpu.Dispose(); _advanceLock.Dispose(); }
}

/// <summary>Cell inspection result.</summary>
public sealed class CellInspection
{
    public int CellIndex { get; set; }
    public float Height { get; set; }
    public float CrustThickness { get; set; }
    public RockType RockType { get; set; }
    public float RockAge { get; set; }
    public int PlateId { get; set; }
    public SoilOrder SoilType { get; set; }
    public float SoilDepth { get; set; }
    public float Temperature { get; set; }
    public float Precipitation { get; set; }
    public float Biomass { get; set; }
    public float BiomatterDensity { get; set; }
    public float OrganicCarbon { get; set; }
    public bool ReefPresent { get; set; }

    // ── Phase D1: extended geological context ─────────────────────────────────

    /// <summary>Full stratigraphic column for this cell (oldest layer first).</summary>
    public StratigraphicColumn? Column { get; set; }

    /// <summary>IDs of all detected geographic features that contain this cell.</summary>
    public List<string> FeatureIds { get; set; } = [];

    /// <summary>Name of the river flowing through this cell, or null.</summary>
    public string? RiverName { get; set; }

    /// <summary>Feature ID of the watershed basin this cell drains into, or null.</summary>
    public string? WatershedFeatureId { get; set; }

    /// <summary>Distance in km to the nearest tectonic plate boundary.</summary>
    public float DistanceToPlateMarginKm { get; set; }

    /// <summary>Type of the nearest plate boundary (CONVERGENT, DIVERGENT, TRANSFORM, or NONE).</summary>
    public BoundaryType NearestMarginType { get; set; }

    /// <summary>
    /// Estimated age of the surface rock in millions of sim-years, derived from
    /// <see cref="RockAge"/> and the current simulation time.
    /// </summary>
    public float EstimatedRockAgeMyears { get; set; }

    /// <summary>All geologic events that have affected this cell, ordered by simulation time.</summary>
    public List<GeoLogEntry> LocalEvents { get; set; } = [];
}

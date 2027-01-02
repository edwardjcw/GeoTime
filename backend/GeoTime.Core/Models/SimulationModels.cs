namespace GeoTime.Core.Models;

/// <summary>Grid constants and state buffer layout.</summary>
public static class GridConstants
{
    public const int GRID_SIZE = 512;
    public const int CELL_COUNT = GRID_SIZE * GRID_SIZE; // 262_144

    /// <summary>
    /// Coarse-grid size used by the adaptive-resolution system (Strategy D).
    /// Atmosphere and vegetation engines run at this resolution when the
    /// camera is in orbital view, then upsample for display.
    /// </summary>
    public const int COARSE_GRID_SIZE = 128;
}

/// <summary>Holds all simulation state arrays for a planet.</summary>
public sealed class SimulationState
{
    public int GridSize { get; }
    public int CellCount { get; }

    public float[] HeightMap { get; }
    public float[] CrustThicknessMap { get; }
    public byte[] RockTypeMap { get; }
    public float[] RockAgeMap { get; }
    public ushort[] PlateMap { get; }
    /// <summary>
    /// Crustal provenance block per cell (0 = oceanic / no terrane).
    /// Distinct from <see cref="PlateMap"/> (kinematic lithospheric unit).
    /// </summary>
    public ushort[] TerraneMap { get; }
    /// <summary>
    /// Persistent suture cells from continental collision (0 = none, non-zero = welded terrane boundary).
    /// </summary>
    public byte[] SutureMap { get; }
    public byte[] SoilTypeMap { get; }
    public float[] SoilDepthMap { get; }
    public float[] TemperatureMap { get; }
    public float[] PrecipitationMap { get; }
    public float[] WindUMap { get; }
    public float[] WindVMap { get; }
    public byte[] CloudTypeMap { get; }
    public float[] CloudCoverMap { get; }
    public float[] BiomassMap { get; }
    public float[] BiomatterMap { get; }
    public float[] OrganicCarbonMap { get; }

    /// <summary>
    /// Dirty mask: true for cells that changed significantly in the last tick and
    /// need full reprocessing in vegetation/biomatter engines.  Initialized to true
    /// (all dirty) so the first tick processes every cell.
    /// </summary>
    public bool[] DirtyMask { get; }

    /// <summary>
    /// Flow accumulation per cell (number of upstream cells draining through this cell).
    /// Populated by <see cref="GeoTime.Core.Services.HydroDetectorService"/> each tick.
    /// Zero means no upstream drainage. High values indicate major river channels.
    /// Used by <see cref="GeoTime.Core.Engines.ErosionEngine"/> to apply enhanced
    /// channel erosion along river beds.
    /// </summary>
    public float[] RiverChannelMap { get; }

    /// <summary>Registry of all detected geographic features on this planet.</summary>
    public FeatureRegistry FeatureRegistry { get; set; } = new();

    public SimulationState(int gridSize = GridConstants.GRID_SIZE)
    {
        GridSize = gridSize;
        CellCount = gridSize * gridSize;

        HeightMap = new float[CellCount];
        CrustThicknessMap = new float[CellCount];
        RockTypeMap = new byte[CellCount];
        RockAgeMap = new float[CellCount];
        PlateMap = new ushort[CellCount];
        TerraneMap = new ushort[CellCount];
        SutureMap = new byte[CellCount];
        SoilTypeMap = new byte[CellCount];
        SoilDepthMap = new float[CellCount];
        TemperatureMap = new float[CellCount];
        PrecipitationMap = new float[CellCount];
        WindUMap = new float[CellCount];
        WindVMap = new float[CellCount];
        CloudTypeMap = new byte[CellCount];
        CloudCoverMap = new float[CellCount];
        BiomassMap = new float[CellCount];
        BiomatterMap = new float[CellCount];
        OrganicCarbonMap = new float[CellCount];

        // All cells start dirty so the first tick fully processes every cell.
        DirtyMask = new bool[CellCount];
        Array.Fill(DirtyMask, true);

        RiverChannelMap = new float[CellCount];
    }
}

/// <summary>Stratigraphic layer at a cell.</summary>
public sealed class StratigraphicLayer
{
    public RockType RockType { get; set; }
    public double AgeDeposited { get; set; }
    public double Thickness { get; set; }
    public double DipAngle { get; set; }
    public double DipDirection { get; set; }
    public DeformationType Deformation { get; set; }
    public bool Unconformity { get; set; }
    public SoilOrder SoilHorizon { get; set; }
    public int FormationName { get; set; }

    // ── Event-horizon fields (Phase D1) ──────────────────────────────────────
    /// <summary>Classification of the event that produced this layer, if any.</summary>
    public LayerEventType EventType { get; set; } = LayerEventType.Normal;

    /// <summary>ID of the <see cref="GeoLogEntry"/> that caused this layer (null for ordinary layers).</summary>
    public string? EventId { get; set; }

    /// <summary>Fractional isotope anomaly relative to background (0 = normal; e.g. 0.5 = +50 % above background).</summary>
    public float IsotopeAnomaly { get; set; }

    /// <summary>Organic carbon as a fraction of layer mass (0–1).</summary>
    public float OrganicCarbonFraction { get; set; }

    /// <summary>Soot concentration in parts-per-million (relevant for VolcanicSoot and MassExtinction layers).</summary>
    public float SootConcentrationPpm { get; set; }

    /// <summary>True when this horizon is planet-wide (e.g., major bolide impact, GRB, mega-eruption).</summary>
    public bool IsGlobal { get; set; }

    public StratigraphicLayer Clone() => new()
    {
        RockType = RockType,
        AgeDeposited = AgeDeposited,
        Thickness = Thickness,
        DipAngle = DipAngle,
        DipDirection = DipDirection,
        Deformation = Deformation,
        Unconformity = Unconformity,
        SoilHorizon = SoilHorizon,
        FormationName = FormationName,
        EventType = EventType,
        EventId = EventId,
        IsotopeAnomaly = IsotopeAnomaly,
        OrganicCarbonFraction = OrganicCarbonFraction,
        SootConcentrationPpm = SootConcentrationPpm,
        IsGlobal = IsGlobal,
    };
}

/// <summary>Tectonic plate information.</summary>
public sealed class PlateInfo
{
    public int Id { get; set; }
    public double CenterLat { get; set; }
    public double CenterLon { get; set; }
    public AngularVelocity AngularVelocity { get; set; } = new();
    public bool IsOceanic { get; set; }
    public double Area { get; set; }
}

public sealed class AngularVelocity
{
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double Rate { get; set; }
}

/// <summary>Mantle plume hotspot.</summary>
public sealed class HotspotInfo
{
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double Strength { get; set; }
}

/// <summary>Atmospheric gas fractions.</summary>
public sealed class AtmosphericComposition
{
    public double N2 { get; set; }
    public double O2 { get; set; }
    public double CO2 { get; set; }
    public double H2O { get; set; }
    public double CH4 { get; set; }
}

/// <summary>Boundary cell between two plates.</summary>
public sealed class BoundaryCell
{
    public int CellIndex { get; set; }
    public BoundaryType Type { get; set; }
    public int Plate1 { get; set; }
    public int Plate2 { get; set; }
    /// <summary>Adjacent cell on <see cref="Plate2"/>, or −1 when unknown.</summary>
    public int NeighborIndex { get; set; } = -1;
    /// <summary>Relative plate speed at this cell in degrees of arc per Ma (1°/Ma ≈ 11.1 cm/yr).</summary>
    public double RelativeSpeed { get; set; }
}

/// <summary>Record of a volcanic eruption.</summary>
public sealed class EruptionRecord
{
    public int CellIndex { get; set; }
    public VolcanoType VolcanoType { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double Intensity { get; set; }
    public double HeightAdded { get; set; }
    public RockType RockType { get; set; }
    public double CO2Degassed { get; set; }
    public double SO2Degassed { get; set; }
}

/// <summary>User-tunable planet / simulation configuration.</summary>
public sealed class SimulationPlanetConfig
{
    /// <summary>Default plate-tectonics onset: 3.8 Ga ago (−3800 Ma in simulation time).</summary>
    public const double DefaultPlateTectonicsOnsetMa = -3800;

    /// <summary>Default time when plate mobility reaches full strength (−2500 Ma, late Archean).</summary>
    public const double DefaultPlateMobilityRampEndMa = -2500;

    /// <summary>
    /// Simulation time (Ma) when lateral plate advection and boundary processes begin.
    /// Times more negative than this are pre-tectonic (stagnant-lid / vertical processes only).
    /// </summary>
    public double PlateTectonicsOnsetMa { get; set; } = DefaultPlateTectonicsOnsetMa;

    /// <summary>
    /// Simulation time (Ma) when plate mobility factor reaches 1.0 after the Archean ramp.
    /// Must be greater than <see cref="PlateTectonicsOnsetMa"/>.
    /// </summary>
    public double PlateMobilityRampEndMa { get; set; } = DefaultPlateMobilityRampEndMa;

    /// <summary>True when <paramref name="timeMa"/> is at or after plate-tectonics onset.</summary>
    public bool IsPlateTectonicsActive(double timeMa) => timeMa >= PlateTectonicsOnsetMa;

    /// <summary>Mobility factor [0, 1] for lateral plate motion at <paramref name="timeMa"/>.</summary>
    public double GetPlateMobilityFactor(double timeMa) =>
        ComputePlateMobilityFactor(timeMa, PlateTectonicsOnsetMa, PlateMobilityRampEndMa);

    /// <summary>
    /// Smoothstep ramp from 0 at <paramref name="onsetMa"/> to 1 at <paramref name="rampEndMa"/>.
    /// Before onset returns 0; after ramp end returns 1.
    /// </summary>
    public static double ComputePlateMobilityFactor(double timeMa, double onsetMa, double rampEndMa)
    {
        if (timeMa < onsetMa) return 0;
        if (rampEndMa <= onsetMa) return 1;
        if (timeMa >= rampEndMa) return 1;

        var t = (timeMa - onsetMa) / (rampEndMa - onsetMa);
        return t * t * (3.0 - 2.0 * t);
    }
}

/// <summary>Result of planet generation.</summary>
public sealed class PlanetGeneratorResult
{
    public List<PlateInfo> Plates { get; set; } = [];
    public List<HotspotInfo> Hotspots { get; set; } = [];
    public AtmosphericComposition Atmosphere { get; set; } = new();
    public uint Seed { get; set; }
}

/// <summary>Lat/lon coordinate in degrees.</summary>
public record struct LatLon(double Lat, double Lon);

/// <summary>Cross-section sample column.</summary>
public sealed class CrossSectionSample
{
    public double DistanceKm { get; set; }
    public double SurfaceElevation { get; set; }
    public double CrustThicknessKm { get; set; }
    public SoilOrder SoilType { get; set; }
    public double SoilDepthM { get; set; }
    public List<StratigraphicLayer> Layers { get; set; } = [];
}

/// <summary>Deep earth zone.</summary>
public sealed class DeepEarthZone
{
    public string Name { get; set; } = "";
    public double TopKm { get; set; }
    public double BottomKm { get; set; }
    public RockType RockType { get; set; }
}

/// <summary>Cross-section profile.</summary>
public sealed class CrossSectionProfile
{
    public List<CrossSectionSample> Samples { get; set; } = [];
    public double TotalDistanceKm { get; set; }
    public List<LatLon> PathPoints { get; set; } = [];
    public List<DeepEarthZone> DeepEarthZones { get; set; } = [];
}

/// <summary>Geological event log entry.</summary>
public sealed class GeoLogEntry
{
    public double TimeMa { get; set; }
    public string Type { get; set; } = "";
    public string Description { get; set; } = "";
    public LatLon? Location { get; set; }
    /// <summary>Event magnitude in [0, 1] where the source engine provides one.</summary>
    public double? Intensity { get; set; }
    /// <summary>Width (km) of what the event left, such as a crater.</summary>
    public double? SizeKm { get; set; }
}

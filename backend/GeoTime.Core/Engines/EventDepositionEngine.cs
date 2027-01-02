using GeoTime.Core.Models;
using GeoTime.Core.Kernel;

namespace GeoTime.Core.Engines;

/// <summary>
/// Deposits event-horizon stratigraphic layers into the <see cref="StratigraphyStack"/>
/// at the end of each simulation tick.  For each <see cref="GeoLogEntry"/> generated
/// during the tick it checks the event type and, when applicable, appends an
/// extraordinary-event layer to all affected cells.
/// </summary>
/// <remarks>
/// <para>
/// Rules applied per event type:
/// <list type="bullet">
/// <item><term>IMPACT</term><description>
///   Deposits <see cref="LayerEventType.ImpactEjecta"/> in and around the crater, thinning with the
///   cube of distance. The greatest impacts also leave a film of dust everywhere.
/// </description></item>
/// <item><term>VOLCANIC_ERUPTION (VEI ≥ 8 — flood basalt)</term><description>
///   Deposits <see cref="LayerEventType.VolcanicAsh"/> around the source. An eruption of
///   intensity ≥ 0.9 (a proxy for VEI 8+) also leaves a planet-wide
///   <see cref="LayerEventType.VolcanicSoot"/> horizon, at most once every 25 Ma.
/// </description></item>
/// <item><term>GRB (gamma-ray burst)</term><description>
///   Deposits a thin <see cref="LayerEventType.GammaRayBurst"/> layer globally
///   with <see cref="StratigraphicLayer.IsotopeAnomaly"/> proportional to intensity.
/// </description></item>
/// <item><term>OCEAN_ANOXIC_EVENT</term><description>
///   Deposits an <see cref="LayerEventType.OceanAnoxicEvent"/> black-shale layer
///   on every submerged cell.
/// </description></item>
/// <item><term>SNOWBALL_EARTH / SNOWBALL_GLACIAL</term><description>
///   Deposits a <see cref="LayerEventType.SnowballGlacial"/> diamictite layer on
///   all land cells.
/// </description></item>
/// <item><term>CARBON_ISOTOPE_EXCURSION</term><description>
///   Deposits a thin <see cref="LayerEventType.CarbonIsotopeExcursion"/> marker
///   globally with a fractional isotope anomaly.
/// </description></item>
/// </list>
/// </para>
/// </remarks>
public sealed class EventDepositionEngine
{
    /// <summary>Planet radius used for great-circle distance calculations.</summary>
    private const double PlanetRadiusKm = CrossSectionEngine.EARTH_RADIUS_KM;

    // ── Impact ejecta parameters ──────────────────────────────────────────────
    /// <summary>Crater width (km) of an impact whose event does not say.</summary>
    private const double DefaultCraterKm = 150;
    /// <summary>Share of a crater's depth that broken and melted rock fills again.</summary>
    private const double FallbackShare = 0.3;
    /// <summary>Dust (m) that the greatest impacts leave all over the planet, such as the iridium clay of 66 Ma ago.</summary>
    private const double GlobalDustM = 0.01;

    /// <summary>Isotope anomaly fraction in ejecta beds near a crater.</summary>
    private const float ProximalIsotopeAnomaly = 0.5f;

    /// <summary>Isotope anomaly fraction in the dust that settles everywhere.</summary>
    private const float DistalIsotopeAnomaly = 0.05f;

    // ── Volcanic deposition parameters ────────────────────────────────────────
    /// <summary>Radius in km around the eruption source that receives volcanic ash.</summary>
    private const double VolcanicAshRadiusKm = 500.0;

    /// <summary>Least intensity treated as an extinction-scale (VEI 8+) eruption.</summary>
    private const double GlobalSootIntensity = 0.9;

    /// <summary>
    /// Least time between global soot horizons (Ma), about the spacing of flood-basalt provinces on Earth.
    /// </summary>
    private const double GlobalSootIntervalMa = 25.0;

    /// <summary>Ash falls closer together than this (Ma) form one layer.</summary>
    private const double AshMergeWindowMa = 5.0;

    /// <summary>Time of the last global soot horizon, or null if there has been none.</summary>
    public double? LastGlobalSootMa { get; set; }

    /// <summary>Thickness in metres of the volcanic ash layer near the source.</summary>
    private const float VolcanicAshThicknessM = 0.5f;

    /// <summary>Thickness in metres of the global volcanic soot horizon.</summary>
    private const float VolcanicSootThicknessM = 0.1f;

    /// <summary>Soot concentration in ppm deposited by a major eruption.</summary>
    private const float VolcanicSootPpm = 500f;

    /// <summary>Organic carbon fraction of a volcanic soot layer.</summary>
    private const float VolcanicSootCarbonFraction = 0.05f;

    /// <summary>
    /// Process all <see cref="GeoLogEntry"/> items for the current tick and deposit
    /// appropriate event-horizon layers into <paramref name="stratigraphy"/>.
    /// </summary>
    /// <param name="state">Current simulation state (height map, cell count, grid size).</param>
    /// <param name="stratigraphy">The per-cell stratigraphic stack to append layers to.</param>
    /// <param name="tickEvents">
    ///   Events generated during this tick.  Only events at <paramref name="currentTimeMa"/>
    ///   are processed; older events were already handled in prior ticks.
    /// </param>
    /// <param name="currentTimeMa">Simulation time in Ma for the layer's <c>AgeDeposited</c>.</param>
    public void Deposit(
        SimulationState state,
        StratigraphyStack stratigraphy,
        IEnumerable<GeoLogEntry> tickEvents,
        double currentTimeMa)
    {
        var gs = state.GridSize;
        var n  = state.CellCount;

        foreach (var evt in tickEvents)
        {
            switch (evt.Type)
            {
                case "IMPACT" when evt.Location.HasValue:
                    DepositImpactEjecta(state, stratigraphy, evt, currentTimeMa, n, gs);
                    break;

                case "VOLCANIC_ERUPTION" when evt.Location.HasValue:
                    DepositVolcanicHorizons(stratigraphy, evt, currentTimeMa, n, gs);
                    break;

                case "GRB":
                    DepositGlobalLayer(stratigraphy, n, currentTimeMa,
                        RockType.SED_CHERT, LayerEventType.GammaRayBurst,
                        thickness: 0.5f, isotope: 0.3f, isGlobal: true, eventId: evt.Type);
                    break;

                case "OCEAN_ANOXIC_EVENT":
                    DepositConditionalLayer(state, stratigraphy, n, currentTimeMa,
                        isOcean: true, RockType.SED_SHALE, LayerEventType.OceanAnoxicEvent,
                        thickness: 2.0f, carbon: 0.15f, eventId: evt.Type);
                    break;

                case "SNOWBALL_EARTH":
                case "SNOWBALL_GLACIAL":
                    DepositConditionalLayer(state, stratigraphy, n, currentTimeMa,
                        isOcean: false, RockType.SED_CONGLOMERATE, LayerEventType.SnowballGlacial,
                        thickness: 5.0f, eventId: evt.Type);
                    break;

                case "CARBON_ISOTOPE_EXCURSION":
                    DepositGlobalLayer(stratigraphy, n, currentTimeMa,
                        RockType.SED_LIMESTONE, LayerEventType.CarbonIsotopeExcursion,
                        thickness: 0.5f, isotope: 0.2f, isGlobal: true, eventId: evt.Type);
                    break;
            }
        }
    }

    // ── private helpers ───────────────────────────────────────────────────────

    private static void DepositImpactEjecta(
        SimulationState state, StratigraphyStack stratigraphy,
        GeoLogEntry evt, double timeMa, int n, int gs)
    {
        var srcLat = (double)evt.Location!.Value.Lat;
        var srcLon = (double)evt.Location!.Value.Lon;
        var widthKm = evt.SizeKm ?? DefaultCraterKm;
        var radius = widthKm / 2;
        var rim = ImpactEngine.RimM(widthKm);
        var depth = ImpactEngine.DepthKm(widthKm) * 1000;
        // Dust from the greatest impacts settles everywhere; about one in 100 Ma is that large.
        var global = widthKm >= ImpactEngine.WidthOncePer(100, timeMa);

        var near = ImpactEngine.EjectaReach * radius / (Math.PI * PlanetRadiusKm / gs); // rows
        var centre = (90 - srcLat) / 180 * gs;
        int first = global ? 0 : Math.Max(0, (int)(centre - near) - 1), last = global ? gs : Math.Min(gs, (int)(centre + near) + 2);
        Parallel.For(first * gs, last * gs, i =>
        {
            var (lat, lon) = CellToLatLon(i, gs);
            var r = GreatCircleKm(srcLat, srcLon, lat, lon) / radius;
            // Broken and melted rock fills part of the bowl; outside it the blanket thins out quickly.
            var thick = r < 1 ? depth * FallbackShare : rim / (r * r * r);
            if (r >= ImpactEngine.EjectaReach)
            {
                if (!global) return;
                thick = GlobalDustM;
            }
            stratigraphy.PushLayer(i, new StratigraphicLayer
            {
                RockType    = thick > 1 ? RockType.SED_BRECCIA : RockType.SED_CONGLOMERATE,
                AgeDeposited = timeMa,
                Thickness    = thick,
                EventType    = LayerEventType.ImpactEjecta,
                EventId      = evt.Type,
                IsotopeAnomaly = thick > 1 ? ProximalIsotopeAnomaly : DistalIsotopeAnomaly,
                IsGlobal     = global,
            });
        });
    }

    private void DepositVolcanicHorizons(
        StratigraphyStack stratigraphy,
        GeoLogEntry evt, double timeMa, int n, int gs)
    {
        var srcLat = (double)evt.Location!.Value.Lat;
        var srcLon = (double)evt.Location!.Value.Lon;

        // Only rows within the ash radius can be reached.
        var reachDeg = VolcanicAshRadiusKm / PlanetRadiusKm * 180.0 / Math.PI;
        var firstRow = Math.Max(0, (int)((90.0 - srcLat - reachDeg) / 180.0 * gs));
        var lastRow  = Math.Min(gs - 1, (int)((90.0 - srcLat + reachDeg) / 180.0 * gs));
        Parallel.For(firstRow * gs, (lastRow + 1) * gs, i =>
        {
            var (lat, lon) = CellToLatLon(i, gs);
            if (GreatCircleKm(srcLat, srcLon, lat, lon) > VolcanicAshRadiusKm) return;
            stratigraphy.PushOrMerge(i, new StratigraphicLayer
            {
                RockType     = RockType.IGN_TUFF,
                AgeDeposited = timeMa,
                Thickness    = VolcanicAshThicknessM,
                EventType    = LayerEventType.VolcanicAsh,
                EventId      = evt.Type,
            }, AshMergeWindowMa);
        });

        if (evt.Intensity is not >= GlobalSootIntensity) return;
        if (LastGlobalSootMa is { } last && timeMa - last < GlobalSootIntervalMa) return;
        LastGlobalSootMa = timeMa;
        Parallel.For(0, n, i =>
        {
            stratigraphy.PushLayer(i, new StratigraphicLayer
            {
                RockType              = RockType.SED_SHALE,
                AgeDeposited          = timeMa,
                Thickness             = VolcanicSootThicknessM,
                EventType             = LayerEventType.VolcanicSoot,
                EventId               = evt.Type,
                SootConcentrationPpm  = VolcanicSootPpm,
                OrganicCarbonFraction = VolcanicSootCarbonFraction,
                IsGlobal              = true,
            });
        });
    }

    private static void DepositGlobalLayer(
        StratigraphyStack stratigraphy,
        int n, double timeMa,
        RockType rock, LayerEventType eventType,
        float thickness, float isotope = 0f,
        bool isGlobal = true, string? eventId = null)
    {
        Parallel.For(0, n, i =>
        {
            stratigraphy.PushLayer(i, new StratigraphicLayer
            {
                RockType       = rock,
                AgeDeposited   = timeMa,
                Thickness      = thickness,
                EventType      = eventType,
                EventId        = eventId,
                IsotopeAnomaly = isotope,
                IsGlobal       = isGlobal,
            });
        });
    }

    private static void DepositConditionalLayer(
        SimulationState state,
        StratigraphyStack stratigraphy,
        int n, double timeMa,
        bool isOcean,
        RockType rock, LayerEventType eventType,
        float thickness, float carbon = 0f, string? eventId = null)
    {
        Parallel.For(0, n, i =>
        {
            var h = state.HeightMap[i];
            var isUnderwater = h < 0;
            if (isUnderwater != isOcean) return;

            stratigraphy.PushLayer(i, new StratigraphicLayer
            {
                RockType              = rock,
                AgeDeposited          = timeMa,
                Thickness             = thickness,
                EventType             = eventType,
                EventId               = eventId,
                OrganicCarbonFraction = carbon,
            });
        });
    }

    // ── geometric helpers ─────────────────────────────────────────────────────

    private static (double lat, double lon) CellToLatLon(int ci, int gs)
    {
        int row = ci / gs;
        int col = ci % gs;
        double lat = 90.0 - (row + 0.5) * 180.0 / gs;
        double lon = (col + 0.5) * 360.0 / gs - 180.0;
        return (lat, lon);
    }

    private static double GreatCircleKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double r2d = Math.PI / 180.0;
        var φ1 = lat1 * r2d;
        var φ2 = lat2 * r2d;
        var Δλ = (lon2 - lon1) * r2d;
        var sinΔφ = Math.Sin((φ2 - φ1) / 2);
        var sinΔλ = Math.Sin(Δλ / 2);
        var a = sinΔφ * sinΔφ + Math.Cos(φ1) * Math.Cos(φ2) * sinΔλ * sinΔλ;
        return 2 * PlanetRadiusKm * Math.Asin(Math.Sqrt(a));
    }
}

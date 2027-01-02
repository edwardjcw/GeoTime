using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>
/// Models volcanic eruptions at subduction arcs, mid-ocean ridges, and hotspots.
/// </summary>
public sealed class VolcanismEngine
{
    private const double TWO_PI = 2 * Math.PI;
    private const double DEG2RAD = Math.PI / 180;

    /// <summary>Lavas of one kind erupted within this time (Ma) at a cell form one layer.</summary>
    private const double LayerMergeWindowMa = 5.0;

    /// <summary>
    /// Magma (km³/Ma) of the strongest plume, such as Hawaii's 0.16 km³ a year at most (White, 1993).
    /// The average over all strengths is 0.04 km³ a year; volcanoes in oceans make 0.03 (White and others, 2006).
    /// </summary>
    private const double PlumeMagmaKm3PerMa = 160_000;

    /// <summary>Half-width (km, one standard deviation) of the volcanoes above a plume.</summary>
    private const double PlumeSigmaKm = 50;

    /// <summary>Crust (km) so thick that the plate above a plume keeps the mantle from melting.</summary>
    private const double PlumeLidKm = 40;

    /// <summary>Height (m) that lava can climb to; the tallest island volcanoes stand 4 to 5 km above the sea.</summary>
    private const double LavaHeadM = 5000;

    /// <summary>
    /// Share of a new volcano's thickness that shows as height at once. The stiff plate carries part of
    /// the load: for an elastic thickness of 25 km and a load 300 km across, 54% is compensated
    /// (Turcotte and Schubert), leaving 0.46 + 0.54 × (1 - 2.95 / 3.3). The rest sinks as the plate
    /// relaxes, which drowns old islands.
    /// </summary>
    private const double EdificeShare = 0.51;

    /// <summary>
    /// Lift of basalt (2.95 t/m³) over the mantle (3.3), relative to the granite-like crust (2.7) that the
    /// crust map counts in. So 29 km of basalt floats like 20 km of continent, and thinner plateaus sink
    /// at trenches with the sea floor they stand on, as Cloos (1993) worked out for Earth.
    /// </summary>
    internal const double BasaltLift = (3.3 - 2.95) / (3.3 - 2.7);

    /// <summary>Lava (m) that hides the rock below; thinner flows fill valleys and leave the hills bare.</summary>
    private const double LavaCoverM = 100;

    /// <summary>Mean life (Ma) of a plume. The longest tracks on Earth span 80 to 130 Ma.</summary>
    internal const double PlumeLifeMa = 100;

    /// <summary>Arc volcanoes grow on the overriding side of a subduction zone, not on the sinking slab.</summary>
    private static bool IsArcCell(SimulationState state, BoundaryCell b)
        => !TectonicEngine.IsSubducting(state, b)
           && b.NeighborIndex >= 0 && !TectonicEngine.IsContinental(state, b.NeighborIndex);

    private static double RowToLat(int row, int gs) => Math.PI / 2 - (row + 0.5) / gs * Math.PI;
    private static double ColToLon(int col, int gs) => (col + 0.5) / gs * TWO_PI - Math.PI;

    public static List<EruptionRecord> Tick(double timeMa, double deltaMa,
        List<BoundaryCell> boundaries, List<HotspotInfo> hotspots, SimulationState state,
        StratigraphyStack stratigraphy, Xoshiro256ss rng)
    {
        var eruptions = new List<EruptionRecord>();
        ProcessSubduction(timeMa, deltaMa, boundaries, state, stratigraphy, rng, eruptions);
        ProcessRidge(timeMa, deltaMa, boundaries, state, stratigraphy, rng, eruptions);
        ProcessHotspot(deltaMa, hotspots, state, rng, eruptions);
        return eruptions;
    }

    private static void ProcessSubduction(double timeMa, double deltaMa,
        List<BoundaryCell> boundaries, SimulationState state,
        StratigraphyStack stratigraphy, Xoshiro256ss rng, List<EruptionRecord> eruptions)
    {
        var gs = state.GridSize;
        var prob = Math.Min(0.02 * deltaMa, 0.5);
        foreach (var b in boundaries.Where(b => b.Type == BoundaryType.CONVERGENT)
                     .Where(b => IsArcCell(state, b))
                     .Where(b => !(rng.Next() > prob)))
        {
            int row = b.CellIndex / gs, col = b.CellIndex % gs;
            double lat = RowToLat(row, gs) / DEG2RAD, lon = ColToLon(col, gs) / DEG2RAD;
            var intensity = 0.3 + rng.Next() * 0.7;
            var rockType = rng.Next() > 0.5 ? RockType.IGN_ANDESITE : RockType.IGN_DACITE;
            var heightAdded = intensity * 200 * deltaMa;
            var co2 = intensity * 0.1 * deltaMa;

            state.HeightMap[b.CellIndex] += (float)heightAdded;
            state.CrustThicknessMap[b.CellIndex] += (float)(heightAdded / 1000);

            stratigraphy.PushOrMerge(b.CellIndex, new StratigraphicLayer
            {
                RockType = rockType, AgeDeposited = timeMa, Thickness = heightAdded,
                DipAngle = 5 + rng.Next() * 15, DipDirection = rng.NextFloat(0, 360),
                Deformation = DeformationType.UNDEFORMED,
            }, LayerMergeWindowMa);

            eruptions.Add(new EruptionRecord
            {
                CellIndex = b.CellIndex, VolcanoType = VolcanoType.STRATOVOLCANO,
                Lat = lat, Lon = lon, Intensity = intensity, HeightAdded = heightAdded,
                RockType = rockType, CO2Degassed = co2, SO2Degassed = intensity * 0.05 * deltaMa,
            });
        }
    }

    private static void ProcessRidge(double timeMa, double deltaMa,
        List<BoundaryCell> boundaries, SimulationState state,
        StratigraphyStack stratigraphy, Xoshiro256ss rng, List<EruptionRecord> eruptions)
    {
        var gs = state.GridSize;
        var prob = Math.Min(0.05 * deltaMa, 0.8);
        foreach (var b in boundaries.Where(b => b.Type == BoundaryType.DIVERGENT)
                     .Where(b => !TectonicEngine.IsContinental(state, b.CellIndex))
                     .Where(b => !(rng.Next() > prob)))
        {
            int row = b.CellIndex / gs, col = b.CellIndex % gs;
            double lat = RowToLat(row, gs) / DEG2RAD, lon = ColToLon(col, gs) / DEG2RAD;
            var intensity = 0.1 + rng.Next() * 0.3;
            var heightAdded = intensity * 50 * deltaMa;

            state.HeightMap[b.CellIndex] += (float)heightAdded;
            stratigraphy.PushOrMerge(b.CellIndex, new StratigraphicLayer
            {
                RockType = RockType.IGN_PILLOW_BASALT, AgeDeposited = timeMa, Thickness = heightAdded,
                Deformation = DeformationType.UNDEFORMED,
            }, LayerMergeWindowMa);

            eruptions.Add(new EruptionRecord
            {
                CellIndex = b.CellIndex, VolcanoType = VolcanoType.SUBMARINE_RIDGE,
                Lat = lat, Lon = lon, Intensity = intensity, HeightAdded = heightAdded,
                RockType = RockType.IGN_PILLOW_BASALT, CO2Degassed = intensity * 0.02 * deltaMa,
            });
        }
    }

    /// <summary>Report eruptions of plume volcanoes. <see cref="BuildChain"/> piles up their lava.</summary>
    private static void ProcessHotspot(double deltaMa, List<HotspotInfo> hotspots, SimulationState state,
        Xoshiro256ss rng, List<EruptionRecord> eruptions)
    {
        var gs = state.GridSize;
        foreach (var hs in hotspots.Select(hs => new { hs, prob = Math.Min(0.1 * hs.Strength * deltaMa, 0.9) })
                     .Where(@t => !(rng.Next() > @t.prob))
                     .Select(@t => @t.hs))
        {
            double latRad = hs.Lat * DEG2RAD, lonRad = hs.Lon * DEG2RAD;
            var row = Math.Clamp((int)((Math.PI / 2 - latRad) / Math.PI * gs), 0, gs - 1);
            var col = Math.Clamp((int)((lonRad + Math.PI) / TWO_PI * gs), 0, gs - 1);
            var ci = row * gs + col;

            var isOceanic = state.HeightMap[ci] < 0;
            var intensity = hs.Strength * (0.5 + rng.Next() * 0.5);

            eruptions.Add(new EruptionRecord
            {
                CellIndex = ci,
                VolcanoType = isOceanic ? VolcanoType.SUBMARINE_RIDGE : VolcanoType.SHIELD,
                Lat = hs.Lat, Lon = hs.Lon, Intensity = intensity,
                RockType = RockType.IGN_BASALT, CO2Degassed = intensity * 0.05 * deltaMa,
            });
        }
    }

    /// <summary>How plates slide over the plumes. Cells lag behind their plate by the pending angle.</summary>
    /// <param name="Plates">The plates, by number.</param>
    /// <param name="PendingAngles">Turn (radians) of each plate that its cells have yet to make.</param>
    /// <param name="Mobility">Factor on every plate's rate of turning.</param>
    public sealed record PlateDrift(IReadOnlyList<PlateInfo> Plates, IReadOnlyList<double> PendingAngles, double Mobility);

    /// <summary>
    /// Lay what a plume erupts during a step along the track of the plate above it, so that a long
    /// step makes the same chain as many short ones.
    /// </summary>
    internal static void BuildChain(HotspotInfo plume, double timeMa, double deltaMa, SimulationState state,
        StratigraphyStack stratigraphy, PlateDrift? drift)
    {
        var gs = state.GridSize;
        var row = Math.Clamp((int)((90 - plume.Lat) / 180 * gs), 0, gs - 1);
        var col = Math.Clamp((int)((plume.Lon + 180) / 360 * gs), 0, gs - 1);
        var plate = state.PlateMap[row * gs + col];
        if (drift is null || plate >= drift.Plates.Count || plate >= drift.PendingAngles.Count)
        {
            BuildVolcano(plume, timeMa, deltaMa, state, stratigraphy);
            return;
        }

        var pole = drift.Plates[plate].AngularVelocity;
        var turn = pole.Rate * drift.Mobility * DEG2RAD * deltaMa;
        var parts = Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) * GridGeometry.EarthRadiusKm / PlumeSigmaKm));
        for (var i = 0; i < parts; i++)
        {
            // Rock that passed the plume some time ago has moved on since.
            var (lat, lon) = Turn(plume.Lat, plume.Lon, pole, turn * (parts - i - 0.5) / parts - drift.PendingAngles[plate]);
            BuildVolcano(new HotspotInfo { Lat = lat, Lon = lon, Strength = plume.Strength },
                timeMa, deltaMa / parts, state, stratigraphy);
        }
    }

    /// <summary>Turn a place (degrees) about a pole by an angle (radians).</summary>
    private static (double lat, double lon) Turn(double lat, double lon, AngularVelocity pole, double angle)
    {
        static (double x, double y, double z) Point(double latDeg, double lonDeg)
        {
            double a = latDeg * DEG2RAD, o = lonDeg * DEG2RAD;
            return (Math.Cos(a) * Math.Cos(o), Math.Cos(a) * Math.Sin(o), Math.Sin(a));
        }
        var (px, py, pz) = Point(lat, lon);
        var (kx, ky, kz) = Point(pole.Lat, pole.Lon);
        double c = Math.Cos(angle), s = Math.Sin(angle), along = (kx * px + ky * py + kz * pz) * (1 - c);
        var x = px * c + (ky * pz - kz * py) * s + kx * along;
        var y = py * c + (kz * px - kx * pz) * s + ky * along;
        var z = pz * c + (kx * py - ky * px) * s + kz * along;
        return (Math.Asin(Math.Clamp(z, -1, 1)) / DEG2RAD, Math.Atan2(y, x) / DEG2RAD);
    }

    /// <summary>
    /// Pile up what a plume erupts during a step, over a round patch of fixed width.
    /// </summary>
    internal static void BuildVolcano(HotspotInfo plume, double timeMa, double deltaMa, SimulationState state,
        StratigraphyStack stratigraphy)
    {
        var gs = state.GridSize;
        var rowKm = Math.PI * GridGeometry.EarthRadiusKm / gs;
        var centreRow = (int)((90 - plume.Lat) / 180 * gs);
        var centreCol = (int)((plume.Lon + 180) / 360 * gs);
        // A cell shows the average over its own area, which widens the patch on a coarse grid. Without
        // that, a plume between the centres of large cells would reach none of them.
        var spread = PlumeSigmaKm * PlumeSigmaKm + rowKm * rowKm * 5 / 24;
        var reach = (int)Math.Ceiling(3 * Math.Sqrt(spread) / rowKm);
        var patch = new List<(int cell, double share)>();
        double total = 0;
        for (var r = Math.Max(0, centreRow - reach); r <= Math.Min(gs - 1, centreRow + reach); r++)
        {
            var width = GridGeometry.RowWeight(r, gs);
            var side = Math.Min(gs / 2 - 1, (int)Math.Ceiling(3 * Math.Sqrt(spread) / (2 * rowKm * width)));
            for (var dc = -side; dc <= side; dc++)
            {
                var cell = r * gs + ((centreCol + dc) % gs + gs) % gs;
                var (lat, lon) = GridGeometry.CellToLatLon(cell, gs);
                var km = GridGeometry.GreatCircleDeg(lat, lon, plume.Lat, plume.Lon) * DEG2RAD * GridGeometry.EarthRadiusKm;
                var share = Math.Exp(-km * km / (2 * spread));
                if (share < 0.01) continue;
                patch.Add((cell, share));
                total += share * GridGeometry.CellAreaKm2(cell, gs);
            }
        }
        var magma = plume.Strength * PlumeMagmaKm3PerMa * deltaMa;
        foreach (var (cell, share) in patch)
        {
            var lid = Math.Clamp((PlumeLidKm - state.CrustThicknessMap[cell]) / (PlumeLidKm - 7), 0, 1);
            var head = Math.Clamp(1 - state.HeightMap[cell] / LavaHeadM, 0, 1);
            var thickness = Math.Min(magma * share / total * lid * head, PlumeLidKm - state.CrustThicknessMap[cell]); // km
            if (!(thickness > 1e-5)) continue;
            var rise = Math.Min(thickness * 1000 * EdificeShare, LavaHeadM - state.HeightMap[cell]);
            state.CrustThicknessMap[cell] += (float)(thickness * BasaltLift);
            state.HeightMap[cell] += (float)rise;
            stratigraphy.PushOrMerge(cell, new StratigraphicLayer
            {
                RockType = RockType.IGN_BASALT, AgeDeposited = timeMa, Thickness = thickness * 1000,
                Deformation = DeformationType.UNDEFORMED,
            }, LayerMergeWindowMa);
            if (stratigraphy.GetTopLayer(cell)?.Thickness >= LavaCoverM) state.RockTypeMap[cell] = (byte)RockType.IGN_BASALT;
        }
    }

    public static (double co2, double so2) TotalDegassing(List<EruptionRecord> eruptions)
    {
        double co2 = 0, so2 = 0;
        foreach (var e in eruptions) { co2 += e.CO2Degassed; so2 += e.SO2Degassed; }
        return (co2, so2);
    }
}

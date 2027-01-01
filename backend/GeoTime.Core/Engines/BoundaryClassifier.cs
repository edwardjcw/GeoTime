using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

/// <summary>
/// Classifies plate boundaries as convergent, divergent, or transform
/// based on relative plate velocity at each boundary cell.
/// </summary>
public sealed class BoundaryClassifier
{
    private const double TWO_PI = 2 * Math.PI;
    private const double DEG2RAD = Math.PI / 180;

    /// <summary>Share of the relative speed that must be normal to the boundary before it is not a transform.</summary>
    private const double NormalFractionThreshold = 0.3;

    // Cell centres, so no row sits exactly on a pole.
    private static double RowToLat(int row, int gs) => Math.PI / 2 - (row + 0.5) / gs * Math.PI;
    private static double ColToLon(int col, int gs) => (col + 0.5) / gs * TWO_PI - Math.PI;

    /// <summary>
    /// Northward and eastward surface velocity of a plate at a point (radians in), in the
    /// units of <see cref="AngularVelocity.Rate"/> (degrees of arc per Ma).
    /// </summary>
    public static (double vLat, double vLon) PlateVelocityAt(PlateInfo plate, double lat, double lon)
    {
        var poleLat = plate.AngularVelocity.Lat * DEG2RAD;
        var poleLon = plate.AngularVelocity.Lon * DEG2RAD;
        var omega = plate.AngularVelocity.Rate;
        var dLon = lon - poleLon;
        var vLat = omega * Math.Cos(poleLat) * Math.Sin(dLon);
        var vLon = omega * (Math.Sin(poleLat) * Math.Cos(lat)
                            - Math.Cos(poleLat) * Math.Sin(lat) * Math.Cos(dLon));
        return (vLat, vLon);
    }

    public static int[] GetNeighborIndices(int row, int col, int gs)
    {
        var n = new List<int>(4);
        if (row > 0) n.Add((row - 1) * gs + col);
        if (row < gs - 1) n.Add((row + 1) * gs + col);
        n.Add(row * gs + (col - 1 + gs) % gs);
        n.Add(row * gs + (col + 1) % gs);
        return n.ToArray();
    }

    public static List<BoundaryCell> Classify(ushort[] plateMap, IReadOnlyList<PlateInfo> plates, int gridSize)
    {
        var rows = new List<BoundaryCell>?[gridSize];
        Parallel.For(0, gridSize, row => rows[row] = ClassifyRow(plateMap, plates, gridSize, row));

        var all = new List<BoundaryCell>(rows.Sum(r => r?.Count ?? 0));
        foreach (var r in rows)
            if (r != null) all.AddRange(r);
        return all;
    }

    private static List<BoundaryCell>? ClassifyRow(
        ushort[] plateMap, IReadOnlyList<PlateInfo> plates, int gs, int row)
    {
        List<BoundaryCell>? found = null;
        var lat = RowToLat(row, gs);
        for (var col = 0; col < gs; col++)
        {
            var idx = row * gs + col;
            int mine = plateMap[idx];

            // Outward normal towards the first differing plate, summed over all sides that
            // touch it. Steps are ±1 cell, so longitude wrap needs no special case.
            int other = -1, neighbor = -1, north = 0, east = 0;
            Consider(row > 0 ? idx - gs : -1, 1, 0);
            Consider(row < gs - 1 ? idx + gs : -1, -1, 0);
            Consider(row * gs + (col - 1 + gs) % gs, 0, -1);
            Consider(row * gs + (col + 1) % gs, 0, 1);
            if (other < 0) continue;

            void Consider(int ni, int dNorth, int dEast)
            {
                if (ni < 0) return;
                int p = plateMap[ni];
                if (p == mine || (other >= 0 && p != other)) return;
                if (other < 0) { other = p; neighbor = ni; }
                north += dNorth;
                east += dEast;
            }

            var lon = ColToLon(col, gs);
            var (v1Lat, v1Lon) = PlateVelocityAt(plates[mine], lat, lon);
            var (v2Lat, v2Lon) = PlateVelocityAt(plates[other], lat, lon);
            double dvLat = v1Lat - v2Lat, dvLon = v1Lon - v2Lon;
            var relSpeed = Math.Sqrt(dvLat * dvLat + dvLon * dvLon);

            var type = BoundaryType.TRANSFORM;
            var normalLen = Math.Sqrt(north * north + east * east);
            if (normalLen > 0)
            {
                // Positive: this plate is moving towards its neighbour.
                var closing = (dvLat * north + dvLon * east) / normalLen;
                var threshold = relSpeed * NormalFractionThreshold;
                if (closing > threshold) type = BoundaryType.CONVERGENT;
                else if (closing < -threshold) type = BoundaryType.DIVERGENT;
            }

            (found ??= []).Add(new BoundaryCell
            {
                CellIndex = idx, NeighborIndex = neighbor, Type = type,
                Plate1 = mine, Plate2 = other, RelativeSpeed = relSpeed,
            });
        }
        return found;
    }
}

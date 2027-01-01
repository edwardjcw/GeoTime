using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

/// <summary>
/// Moves rigid plates by looking up, for every destination cell, which plates now cover it.
/// </summary>
/// <remarks>
/// Pushing cells forward and rounding makes a rigid plate collide with itself and tear holes in
/// its own interior, worst near the poles. Looking backwards cannot: each plate covers a cell or
/// it does not, so overlaps are always two different plates and gaps are always real rifts.
/// </remarks>
internal static class PlateAdvector
{
    private const double DEG2RAD = Math.PI / 180.0;
    private const double TWO_PI = 2 * Math.PI;

    /// <summary>Crust at least this thick (km) is treated as continental.</summary>
    public const float ContinentalCrustKm = 20f;

    /// <summary>Crust thicker than this (km), such as an island arc, is too buoyant to sink (Cloos, 1993).</summary>
    public const float BuoyantCrustKm = 15f;

    internal sealed class Result
    {
        /// <summary>Per destination cell: the cell its surface rock came from, or −1 for a rift gap.</summary>
        public required int[] SourceOf { get; init; }
        /// <summary>Per destination cell: the best-placed cell overridden there, or −1 when nothing was.</summary>
        public required int[] OverriddenOf { get; init; }
    }

    /// <param name="angles">Rotation of each plate about its Euler pole, in radians.</param>
    /// <param name="jitterRow">Sub-cell offset in (−0.5, 0.5); see <see cref="Jitter"/>.</param>
    /// <param name="jitterCol">Sub-cell offset in (−0.5, 0.5); see <see cref="Jitter"/>.</param>
    public static Result Resolve(
        SimulationState state, IReadOnlyList<PlateInfo> plates, double[] angles,
        double jitterRow, double jitterCol)
    {
        var gs = state.GridSize;
        var cc = state.CellCount;
        var plateMap = state.PlateMap;
        var crust = state.CrustThicknessMap;

        var present = new bool[plates.Count];
        foreach (var p in plateMap) if (p < present.Length) present[p] = true;
        var active = Enumerable.Range(0, plates.Count).Where(p => present[p]).ToArray();

        // Inverse rotation matrix per plate: where did the rock now at r start from?
        var inverse = new double[plates.Count][];
        foreach (var p in active) inverse[p] = RotationMatrix(plates[p].AngularVelocity, -angles[p]);

        var oceanFloorAge = MeanOceanicRockAge(state, plates.Count);

        var cosLon = new double[gs];
        var sinLon = new double[gs];
        for (var col = 0; col < gs; col++)
        {
            var lon = (col + 0.5) / gs * TWO_PI - Math.PI;
            cosLon[col] = Math.Cos(lon);
            sinLon[col] = Math.Sin(lon);
        }

        var sourceOf = new int[cc];
        var overridden = new int[cc];

        Parallel.For(0, gs, row =>
        {
            var lat = Math.PI / 2 - (row + 0.5) / gs * Math.PI;
            var cosLat = Math.Cos(lat);
            var z = Math.Sin(lat);
            for (var col = 0; col < gs; col++)
            {
                var dest = row * gs + col;
                double x = cosLat * cosLon[col], y = cosLat * sinLon[col];
                int best = -1, loser = -1;
                foreach (var p in active)
                {
                    var src = angles[p] == 0 ? dest : Locate(inverse[p], x, y, z, gs, jitterRow, jitterCol);
                    if (plateMap[src] != p) continue;
                    if (best < 0) { best = src; continue; }

                    if (Overrides(src, best, dest)) { loser = best; best = src; }
                    else if (loser < 0) loser = src;
                }
                sourceOf[dest] = best;
                overridden[dest] = loser;
            }
        });

        return new Result { SourceOf = sourceOf, OverriddenOf = overridden };

        // Which of two overlapping plates ends up on top. Continents and island arcs are buoyant and
        // always override ocean floor; between two ocean floors the older, denser one sinks; otherwise the
        // plate already in place stays. All plate-level or positional, so margins stay coherent.
        bool Overrides(int challenger, int holder, int dest)
        {
            var c = crust[challenger] >= BuoyantCrustKm;
            var h = crust[holder] >= BuoyantCrustKm;
            if (c != h) return c;
            int cp = plateMap[challenger], hp = plateMap[holder];
            if (!c && oceanFloorAge[cp] != oceanFloorAge[hp]) return oceanFloorAge[cp] > oceanFloorAge[hp];
            return plateMap[dest] == cp;
        }
    }

    /// <summary>
    /// Low-discrepancy sub-cell offsets for a step. Nearest-cell sampling alone would never move
    /// rock that travels under half a cell per step (near an Euler pole); a changing offset makes
    /// the average displacement right everywhere.
    /// </summary>
    public static (double row, double col) Jitter(long step)
    {
        // Additive recurrence on the plastic number: evenly spread in two dimensions.
        const double A1 = 0.7548776662466927, A2 = 0.5698402909980532;
        const double Range = 0.98; // stay clear of ±0.5, where a stationary cell would slip
        return ((Frac(0.5 + step * A1) - 0.5) * Range, (Frac(0.5 + step * A2) - 0.5) * Range);

        static double Frac(double v) => v - Math.Floor(v);
    }

    private static int Locate(double[] m, double x, double y, double z, int gs, double jr, double jc)
    {
        var sx = m[0] * x + m[1] * y + m[2] * z;
        var sy = m[3] * x + m[4] * y + m[5] * z;
        var sz = m[6] * x + m[7] * y + m[8] * z;
        var row = (int)Math.Floor((Math.PI / 2 - Math.Asin(Math.Clamp(sz, -1, 1))) / Math.PI * gs + jr);
        var col = (int)Math.Floor((Math.Atan2(sy, sx) + Math.PI) / TWO_PI * gs + jc);
        return Math.Clamp(row, 0, gs - 1) * gs + (col % gs + gs) % gs;
    }

    private static double[] RotationMatrix(AngularVelocity pole, double angle)
    {
        double lat = pole.Lat * DEG2RAD, lon = pole.Lon * DEG2RAD;
        double kx = Math.Cos(lat) * Math.Cos(lon), ky = Math.Cos(lat) * Math.Sin(lon), kz = Math.Sin(lat);
        double c = Math.Cos(angle), s = Math.Sin(angle), t = 1 - c;
        return
        [
            t * kx * kx + c,      t * kx * ky - s * kz, t * kx * kz + s * ky,
            t * kx * ky + s * kz, t * ky * ky + c,      t * ky * kz - s * kx,
            t * kx * kz - s * ky, t * ky * kz + s * kx, t * kz * kz + c,
        ];
    }

    /// <summary>Mean deposition time (Ma, larger = younger) of each plate's oceanic crust.</summary>
    private static double[] MeanOceanicRockAge(SimulationState state, int plateCount)
    {
        var sum = new double[plateCount];
        var n = new int[plateCount];
        for (var i = 0; i < state.CellCount; i++)
        {
            int p = state.PlateMap[i];
            if (p >= plateCount || state.CrustThicknessMap[i] >= ContinentalCrustKm) continue;
            sum[p] += state.RockAgeMap[i];
            n[p]++;
        }
        for (var p = 0; p < plateCount; p++) if (n[p] > 0) sum[p] /= n[p];
        return sum;
    }
}

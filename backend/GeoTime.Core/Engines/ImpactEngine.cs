using GeoTime.Core.Kernel;
using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>
/// Asteroids and comets that leave craters large enough for the grid to show. How many fall follows the
/// Moon's dated surfaces; each digs a bowl and throws the rock out over its surroundings.
/// </summary>
public static class ImpactEngine
{
    /// <summary>Smallest crater (km) worth a cell of the full-size grid.</summary>
    private const double SmallestKm = 100;
    private const double LargestKm = 2000;
    /// <summary>
    /// Craters wider than <see cref="SmallestKm"/> on the whole planet per Ma today: 5.5e-15 a year per
    /// km² above 20 km (Grieve and Shoemaker, 1994), falling with the square of the width.
    /// </summary>
    private const double RatePerMa = 0.11;
    /// <summary>Above this width (km) numbers fall faster, so that few basins exceed 1000 km.</summary>
    private const double BasinKm = 300;
    private const double CraterExponent = 2, BasinExponent = 3.5;
    /// <summary>No dated surface tells how many fell before this time (Ma), so the rate is held there.</summary>
    private const double OldestDatedMa = -4000;
    /// <summary>Ejecta thin out with the cube of distance (McGetchin and others, 1973); stop at this many radii.</summary>
    public const double EjectaReach = 5;
    /// <summary>Crust (km) that no crater digs through: the mantle wells up below.</summary>
    private const float LeastCrustKm = 3;

    /// <summary>Crater-forming impacts at a time against today's (Neukum and others, 2001).</summary>
    public static double RelativeRate(double timeMa)
    {
        var age = Math.Clamp(-timeMa, 0, -OldestDatedMa) / 1000;
        return (5.44e-14 * 6.93 * Math.Exp(6.93 * age) + 8.38e-4) / 8.38e-4;
    }

    /// <summary>Craters per Ma wider than <paramref name="km"/>.</summary>
    public static double CratersPerMa(double timeMa, double km)
        => RatePerMa * RelativeRate(timeMa) * (km < BasinKm
            ? Math.Pow(km / SmallestKm, -CraterExponent)
            : Math.Pow(BasinKm / SmallestKm, -CraterExponent) * Math.Pow(km / BasinKm, -BasinExponent));

    /// <summary>Width (km) that one crater in <paramref name="everyMa"/> exceeds.</summary>
    public static double WidthOncePer(double everyMa, double timeMa)
    {
        double low = 1, high = LargestKm;
        for (var i = 0; i < 40; i++)
        {
            var middle = Math.Sqrt(low * high);
            if (CratersPerMa(timeMa, middle) * everyMa > 1) low = middle; else high = middle;
        }
        return high;
    }

    /// <summary>
    /// Depth (km) of a fresh complex crater in hard rock. Wide ones are shallow, because their floors
    /// spring back (Grieve, 1987).
    /// </summary>
    public static double DepthKm(double widthKm) => 0.15 * Math.Pow(widthKm, 0.43);

    /// <summary>Height (m) of the rim above its surroundings, which holds all the rock thrown out of the bowl.</summary>
    public static double RimM(double widthKm) => DepthKm(widthKm) * 1000 / (3 * (1 - 1 / EjectaReach));

    /// <summary>
    /// The impacts of one step. The dice depend on the planet and the tick alone, so a restored planet
    /// meets the same ones.
    /// </summary>
    public static int Tick(double timeMa, double deltaMa, uint seed, int tickCount, SimulationState state, EventLog log)
    {
        var rng = new Xoshiro256ss(seed * 2654435761u ^ (uint)tickCount * 40503u ^ 0x1Fu);
        // Craters must span a few cells to have a shape.
        var smallest = Math.Max(SmallestKm, 2.5 * Math.PI * GridGeometry.EarthRadiusKm / state.GridSize);
        if (smallest >= LargestKm) return 0;
        var perMa = CratersPerMa(timeMa, smallest);
        var count = 0;
        for (var wait = -Math.Log(1 - rng.Next()) / perMa; wait < deltaMa; wait -= Math.Log(1 - rng.Next()) / perMa)
        {
            var width = Math.Min(LargestKm, WidthAt(rng.Next(), smallest));
            var lat = Math.Asin(2 * rng.Next() - 1) * 180 / Math.PI;
            var lon = rng.NextFloat(-180, 180);
            Strike(state, lat, lon, width);
            count++;
            if (width < WidthOncePer(1, timeMa)) continue; // the early rain of smaller ones would drown the log
            log.Record(new GeoLogEntry
            {
                TimeMa = timeMa, Type = "IMPACT", Location = new LatLon(lat, lon), SizeKm = width,
                Intensity = Math.Min(1, width / 300),
                Description = $"Impact left a crater {width:F0} km wide at ({lat:F1}°, {lon:F1}°)",
            });
        }
        return count;
    }

    /// <summary>Width (km) with a share <paramref name="u"/> of all craters wider than it.</summary>
    private static double WidthAt(double u, double smallest)
    {
        u = Math.Max(u, 1e-9);
        if (smallest >= BasinKm) return smallest * Math.Pow(u, -1 / BasinExponent);
        var basins = Math.Pow(BasinKm / smallest, -CraterExponent);
        return u > basins
            ? smallest * Math.Pow(u, -1 / CraterExponent)
            : BasinKm * Math.Pow(u / basins, -1 / BasinExponent);
    }

    /// <summary>Dig the bowl and spread the rock. What comes out of one lands in the other.</summary>
    public static void Strike(SimulationState state, double lat, double lon, double widthKm)
    {
        var gs = state.GridSize;
        var radius = widthKm / 2;
        var reach = EjectaReach * radius;
        var rows = (int)Math.Ceiling(reach / (Math.PI * GridGeometry.EarthRadiusKm / gs)) + 1;
        var centre = (int)((90 - lat) / 180 * gs);
        int first = Math.Max(0, centre - rows), last = Math.Min(gs - 1, centre + rows);
        var depth = (float)(DepthKm(widthKm) * 1000);

        // Haversine formula, with the part that depends on longitude worked out once for all rows.
        var acrossCol = new double[gs];
        for (var col = 0; col < gs; col++)
            acrossCol[col] = Math.Pow(Math.Sin((GridGeometry.ColLonDeg(col, gs) - lon) * Math.PI / 360), 2);

        // A flat floor with walls, and a blanket beyond the rim, as shares of the depth.
        var farthest = Math.Pow(Math.Sin(Math.Min(reach / GridGeometry.EarthRadiusKm, Math.PI) / 2), 2);
        var shape = new float[(last - first + 1) * gs];
        var dug = new double[last - first + 1];
        var thrown = new double[last - first + 1];
        Parallel.For(first, last + 1, row =>
        {
            var w = GridGeometry.RowWeight(row, gs);
            var rowLat = GridGeometry.RowLatDeg(row, gs);
            var alongRow = Math.Pow(Math.Sin((rowLat - lat) * Math.PI / 360), 2);
            var narrowing = Math.Cos(rowLat * Math.PI / 180) * Math.Cos(lat * Math.PI / 180);
            // Columns that the blanket can reach in this row; near a pole, all of them.
            var spread = Math.Sin(Math.Min(reach / GridGeometry.EarthRadiusKm, Math.PI / 2)) / Math.Max(Math.Cos(lat * Math.PI / 180), 1e-6);
            var half = spread >= 1 ? gs / 2 : Math.Min(gs / 2, (int)(Math.Asin(spread) / (2 * Math.PI) * gs) + 2);
            var middle = (int)((lon + 180) / 360 * gs);
            for (var k = middle - half; k < middle - half + Math.Min(gs, 2 * half + 1); k++)
            {
                var col = (k % gs + gs) % gs;
                var half2 = alongRow + narrowing * acrossCol[col];
                if (half2 >= farthest) continue;
                var d = 2 * Math.Asin(Math.Sqrt(half2)) * GridGeometry.EarthRadiusKm / radius;
                if (d >= EjectaReach) continue;
                var i = (row - first) * gs + col;
                if (d < 1)
                {
                    shape[i] = -(float)(1 - d * d * d * d);
                    var room = Math.Max(0, state.CrustThicknessMap[row * gs + col] - LeastCrustKm) * 1000;
                    shape[i] = Math.Max(shape[i], -room / depth);
                    dug[row - first] -= w * shape[i];
                }
                else
                {
                    shape[i] = (float)(1 / (d * d * d));
                    thrown[row - first] += w * shape[i];
                }
            }
        });
        var landing = thrown.Sum();
        if (landing <= 0) return;
        var blanket = (float)(dug.Sum() / landing);
        Parallel.For(0, shape.Length, k =>
        {
            if (shape[k] == 0) return;
            var change = depth * (shape[k] > 0 ? shape[k] * blanket : shape[k]);
            state.HeightMap[first * gs + k] += change;
            state.CrustThicknessMap[first * gs + k] += change / 1000;
        });
    }
}

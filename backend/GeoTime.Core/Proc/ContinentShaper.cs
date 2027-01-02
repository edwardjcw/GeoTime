using GeoTime.Core.Engines;
using GeoTime.Core.Models;

namespace GeoTime.Core.Proc;

/// <summary>
/// Gives continents natural outlines and a crust that thins towards its edge, so that isostasy
/// produces lowlands, shelves and slopes instead of a plateau ending in a cliff.
/// </summary>
internal static class ContinentShaper
{
    /// <summary>Mean crust (km) of continental interiors: about 640 m above the sea.</summary>
    private const double InteriorCrustKm = 31;

    /// <summary>
    /// A settled continental margin: crust thickness (km) by distance from the outer edge (km). A
    /// slope rises from the sea floor to a wide, nearly level shelf, then to the coastal plain.
    /// Crust of 27.5 km lies at sea level.
    /// </summary>
    private static readonly (float Km, float Crust)[] Margin =
        [(0, PlateAdvector.ContinentalCrustKm), (160, 26.3f), (330, 27.8f), (510, 34f)];

    /// <summary>Crust (km) that a settled margin has at a distance from its outer edge.</summary>
    public static double MarginCrust(double km)
    {
        for (var k = 1; k < Margin.Length; k++)
        {
            var (a, b) = (Margin[k - 1], Margin[k]);
            if (km <= b.Km) return a.Crust + (b.Crust - a.Crust) * (Math.Max(km, 0) - a.Km) / (b.Km - a.Km);
        }
        return Margin[^1].Crust;
    }

    /// <summary>Inverse of <see cref="MarginCrust"/>: how far inland crust this thick belongs.</summary>
    public static float MarginDistanceKm(float crust)
    {
        if (crust <= Margin[0].Crust) return 0;
        for (var k = 1; k < Margin.Length; k++)
        {
            var (a, b) = (Margin[k - 1], Margin[k]);
            if (crust <= b.Crust) return a.Km + (b.Km - a.Km) * (crust - a.Crust) / (b.Crust - a.Crust);
        }
        return Margin[^1].Km;
    }

    private const float OceanicCrustKm = 7f;
    private const double InteriorVariationKm = 6;
    private const double OceanFloorVariationM = 250;
    /// <summary>Gaps in a continent smaller than this (km²) are filled; each would become a round lake.</summary>
    private const double MinSeaKm2 = 1.5e6;

    // How far noise bends outlines, relative to a feature's own size.
    private const double OutlineRoughness = 0.9;
    private const double PlateBorderWarp = 0.16;

    /// <summary>Moves a point on the unit sphere by noise, to turn straight borders into wavy ones.</summary>
    public static (double x, double y, double z) Warp(SimplexNoise noise, double x, double y, double z)
    {
        const double f = 1.7;
        return (x + PlateBorderWarp * noise.Fbm(x * f + 11.3, y * f, z * f, 5),
                y + PlateBorderWarp * noise.Fbm(x * f, y * f + 27.1, z * f, 5),
                z + PlateBorderWarp * noise.Fbm(x * f, y * f, z * f + 43.7, 5));
    }

    /// <summary>
    /// Grow one connected region from <paramref name="seed"/> through cells that
    /// <paramref name="allowed"/> accepts, nearest first by great-circle distance stretched by
    /// noise, until it covers <paramref name="targetArea"/> (in units of a cell on the equator).
    /// </summary>
    public static List<int> Grow(int seed, double targetArea, int gs, SimplexNoise noise, Func<int, bool> allowed)
    {
        var domain = new List<int>();
        if (targetArea <= 0 || !allowed(seed)) return domain;

        var centre = Position(seed, gs);
        // Radius of a cap with the wanted area; an equatorial cell covers (2π/gs)(π/gs).
        var radius = Math.Sqrt(targetArea * 2 * Math.PI / (gs * (double)gs));
        var queue = new PriorityQueue<int, double>();
        var seen = new HashSet<int> { seed };
        queue.Enqueue(seed, 0);
        var area = 0.0;
        Span<int> neighbors = stackalloc int[4];
        while (area < targetArea && queue.TryDequeue(out var cell, out _))
        {
            domain.Add(cell);
            area += GridGeometry.RowWeight(cell / gs, gs);
            var count = GridGeometry.Neighbors4(cell, gs, neighbors);
            for (var k = 0; k < count; k++)
            {
                var next = neighbors[k];
                if (!allowed(next) || !seen.Add(next)) continue;
                queue.Enqueue(next, Cost(next));
            }
        }
        return domain;

        double Cost(int cell)
        {
            var (x, y, z) = Position(cell, gs);
            var distance = Math.Acos(Math.Clamp(x * centre.x + y * centre.y + z * centre.z, -1, 1));
            var f = 0.8 / Math.Max(radius, 0.05);
            return distance / radius + OutlineRoughness * noise.Fbm(x * f, y * f, z * f, 6, 2, 0.55);
        }
    }

    /// <summary>
    /// Set crust, rock type and height everywhere from a map of which cells are continental. Crust
    /// thickens with distance from the edge, at a rate that varies along the coast.
    /// </summary>
    public static void Apply(SimulationState state, bool[] continental, SimplexNoise noise)
    {
        var gs = state.GridSize;
        var depth = DistanceToEdgeKm(continental, gs);
        Parallel.For(0, state.CellCount, i =>
        {
            var (x, y, z) = Position(i, gs);
            if (!continental[i])
            {
                state.CrustThicknessMap[i] = OceanicCrustKm;
                state.RockTypeMap[i] = (byte)RockType.IGN_BASALT;
                state.HeightMap[i] = (float)(TectonicEngine.EquilibriumHeight(OceanicCrustKm)
                    + OceanFloorVariationM * noise.Fbm(x * 3, y * 3, z * 3, 4));
                return;
            }
            var width = 1 + 0.9 * noise.Fbm(x * 2.5 + 5, y * 2.5, z * 2.5, 3);
            var margin = MarginCrust(depth[i] / width);
            var interior = InteriorCrustKm + InteriorVariationKm * noise.Fbm(x * 3, y * 3 + 7, z * 3, 6);
            state.CrustThicknessMap[i] = (float)Math.Max(SmoothMin(margin, interior), PlateAdvector.ContinentalCrustKm);
            state.RockTypeMap[i] = (byte)RockType.IGN_GRANITE;
            state.HeightMap[i] = (float)TectonicEngine.EquilibriumHeight(state.CrustThicknessMap[i]);
        });
    }

    /// <summary>Smaller of two values, rounded off where they cross.</summary>
    private static double SmoothMin(double a, double b)
    {
        const double k = 1.5;
        var h = Math.Max(k - Math.Abs(a - b), 0) / k;
        return Math.Min(a, b) - h * h * k / 4;
    }

    /// <summary>
    /// Mark small enclosed gaps as part of the continent around them. Gaps that touch a plate border stay open, since
    /// continents generated on moving plates must not cross one.
    /// </summary>
    public static void FillSmallSeas(SimulationState state, bool[] continental)
    {
        var gs = state.GridSize;
        var plateMap = state.PlateMap;
        var visited = new bool[continental.Length];
        var sea = new List<int>();
        Span<int> neighbors = stackalloc int[4];
        for (var start = 0; start < continental.Length; start++)
        {
            if (continental[start] || visited[start]) continue;
            sea.Clear();
            sea.Add(start);
            visited[start] = true;
            var onePlate = true;
            ushort terrane = 0;
            for (var k = 0; k < sea.Count; k++)
            {
                var count = GridGeometry.Neighbors4(sea[k], gs, neighbors);
                for (var n = 0; n < count; n++)
                {
                    var next = neighbors[n];
                    onePlate &= plateMap[next] == plateMap[start];
                    if (continental[next]) terrane = state.TerraneMap[next];
                    if (continental[next] || visited[next]) continue;
                    visited[next] = true;
                    sea.Add(next);
                }
            }
            if (!onePlate || GridGeometry.AreaKm2(sea, gs) >= MinSeaKm2) continue;
            foreach (var cell in sea)
            {
                continental[cell] = true;
                state.TerraneMap[cell] = terrane;
            }
        }
    }

    /// <summary>Distance (km) from each marked cell to the nearest unmarked one; 0 for unmarked cells.</summary>
    internal static float[] DistanceToEdgeKm(bool[] mask, int gs)
    {
        var distance = new float[mask.Length];
        var queue = new PriorityQueue<int, float>();
        for (var i = 0; i < mask.Length; i++)
        {
            distance[i] = mask[i] ? float.PositiveInfinity : 0;
            if (!mask[i]) queue.Enqueue(i, 0);
        }
        var northKm = Math.PI * GridGeometry.EarthRadiusKm / gs;
        while (queue.TryDequeue(out var cell, out var d))
        {
            if (d > distance[cell]) continue; // superseded by a shorter path
            int row = cell / gs, col = cell % gs;
            var eastKm = 2 * northKm * GridGeometry.RowWeight(row, gs);
            for (var dr = -1; dr <= 1; dr++)
            {
                if (row + dr < 0 || row + dr >= gs) continue;
                for (var dc = -1; dc <= 1; dc++)
                {
                    if (dr == 0 && dc == 0) continue;
                    var next = (row + dr) * gs + (col + dc + gs) % gs;
                    var step = (float)Math.Sqrt(dr * dr * northKm * northKm + dc * dc * eastKm * eastKm);
                    if (d + step >= distance[next]) continue;
                    distance[next] = d + step;
                    queue.Enqueue(next, d + step);
                }
            }
        }
        return distance;
    }

    private static (double x, double y, double z) Position(int cell, int gs)
    {
        double lat = GridGeometry.RowLatDeg(cell / gs, gs) * Math.PI / 180,
               lon = GridGeometry.ColLonDeg(cell % gs, gs) * Math.PI / 180;
        var cosLat = Math.Cos(lat);
        return (cosLat * Math.Cos(lon), cosLat * Math.Sin(lon), Math.Sin(lat));
    }
}

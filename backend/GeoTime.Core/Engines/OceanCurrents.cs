using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

/// <summary>A warm, poleward boundary current found along the east coast of a landmass.</summary>
public sealed class BoundaryCurrent
{
    public List<int> CellIndices { get; } = [];
    public double CenterLat { get; set; }
    public double CenterLon { get; set; }
}

/// <summary>
/// Derives the major ocean currents from this planet's own coastlines. In every ocean basin the
/// subtropical gyre piles up against the western side, so a strong warm current runs poleward along
/// the east coast of the land there, then turns east across the basin.
/// </summary>
public static class OceanCurrents
{
    private const double MinLat = 15, MaxLat = 50;
    private const double MinBasinWidthKm = 2000;
    private const double MinLandWidthKm = 300;
    private const double CurrentWidthKm = 300;
    private const double ExtensionLengthKm = 3000;
    private const double CoreLat = 33, CoreLatWidth = 12;
    private const double ExtensionLat = 42, ExtensionLatWidth = 8;
    /// <summary>Latitude span a coast needs before its current counts as a named feature.</summary>
    private const double MinNamedSpanDeg = 10;

    /// <summary>
    /// Calls <paramref name="visit"/> for each sea cell of a basin with a western boundary current,
    /// with the cell index and its distance (km) east of that boundary.
    /// </summary>
    private static void VisitBasins(float[] height, int gs, Action<int, double> visit)
    {
        for (var row = 0; row < gs; row++)
        {
            if (Math.Abs(GridGeometry.RowLatDeg(row, gs)) is < MinLat or > MaxLat) continue;
            var cellKm = 2 * Math.PI * GridGeometry.EarthRadiusKm * GridGeometry.RowWeight(row, gs) / gs;
            bool IsSea(int col) => height[row * gs + (col % gs + gs) % gs] < 0;

            for (var coast = 0; coast < gs; coast++)
            {
                if (!IsSea(coast) || IsSea(coast - 1)) continue; // need land directly to the west
                var land = 1;
                while (land < gs && !IsSea(coast - 1 - land)) land++;
                var width = 1;
                while (width < gs && IsSea(coast + width)) width++;
                if (land * cellKm < MinLandWidthKm || width * cellKm < MinBasinWidthKm) continue;
                for (var k = 0; k < width; k++) visit(row * gs + (coast + k) % gs, k * cellKm);
            }
        }
    }

    /// <summary>
    /// Adds boundary currents and their eastward extensions to the current field
    /// (U westward-positive, V northward-positive, as in <see cref="WeatherPatternResult"/>).
    /// </summary>
    public static void AddBoundaryCurrents(float[] height, int gs, float[] currentU, float[] currentV)
    {
        VisitBasins(height, gs, (ci, distanceKm) =>
        {
            var lat = GridGeometry.RowLatDeg(ci / gs, gs);
            var poleward = lat >= 0 ? 1 : -1;
            var absLat = Math.Abs(lat);
            var coastal = 1.5 * Math.Exp(-Math.Pow(distanceKm / CurrentWidthKm, 2))
                              * Math.Exp(-Math.Pow((absLat - CoreLat) / CoreLatWidth, 2));
            var extension = 0.8 * Math.Exp(-distanceKm / ExtensionLengthKm)
                                * Math.Exp(-Math.Pow((absLat - ExtensionLat) / ExtensionLatWidth, 2));
            currentV[ci] += (float)(poleward * (coastal + 0.2 * extension));
            currentU[ci] -= (float)extension;
        });
    }

    /// <summary>Finds coherent boundary currents, one per continuous stretch of coast.</summary>
    public static List<BoundaryCurrent> FindBoundaryCurrents(float[] height, int gs)
    {
        var isCurrent = new bool[gs * gs];
        VisitBasins(height, gs, (ci, distanceKm) =>
        {
            if (distanceKm <= CurrentWidthKm) isCurrent[ci] = true;
        });

        var result = new List<BoundaryCurrent>();
        var stack = new Stack<int>();
        Span<int> neighbors = stackalloc int[8];
        for (var start = 0; start < isCurrent.Length; start++)
        {
            if (!isCurrent[start]) continue;
            var current = new BoundaryCurrent();
            int minRow = gs, maxRow = 0;
            isCurrent[start] = false;
            stack.Push(start);
            while (stack.TryPop(out var ci))
            {
                current.CellIndices.Add(ci);
                minRow = Math.Min(minRow, ci / gs);
                maxRow = Math.Max(maxRow, ci / gs);
                var count = GridGeometry.Neighbors8(ci, gs, neighbors);
                for (var k = 0; k < count; k++)
                {
                    if (!isCurrent[neighbors[k]]) continue;
                    isCurrent[neighbors[k]] = false;
                    stack.Push(neighbors[k]);
                }
            }
            if ((maxRow - minRow + 1) * 180.0 / gs < MinNamedSpanDeg) continue;
            (current.CenterLat, current.CenterLon) = GridGeometry.Centroid(current.CellIndices, gs);
            result.Add(current);
        }
        return result;
    }

    /// <summary>
    /// Ocean basins along one row as (first column, width in cells), from shore to shore. Water flows
    /// round islands, so land narrower than a continent does not end one. A row without a shore has none:
    /// there the water circles the planet, as round Antarctica.
    /// </summary>
    public static IEnumerable<(int start, int width)> Basins(float[] height, int gs, int row, double leastWidth)
    {
        var cellKm = 2 * Math.PI * GridGeometry.EarthRadiusKm * GridGeometry.RowWeight(row, gs) / gs;
        var line = new float[gs];
        for (var col = 0; col < gs; col++) line[col] = -height[row * gs + col]; // land and sea swapped
        var islands = SeaStretches(line, gs, 0);
        for (var col = 0; col < gs; col++) line[col] = height[row * gs + col];
        foreach (var (start, width) in islands)
            if (width < gs && width * cellKm < MinLandWidthKm)
                for (var k = 0; k < width; k++) line[(start + k) % gs] = -1;
        return SeaStretches(line, gs, 0).Where(s => s.width < gs && s.width >= leastWidth);
    }

    /// <summary>
    /// Continuous sea stretches along one row as (first column, width in cells), widest first.
    /// A row with no land gives one stretch of the full width.
    /// </summary>
    public static List<(int start, int width)> SeaStretches(float[] height, int gs, int row)
    {
        var result = new List<(int start, int width)>();
        var firstLand = 0;
        while (firstLand < gs && height[row * gs + firstLand] < 0) firstLand++;
        if (firstLand == gs) return [(0, gs)];

        var width = 0;
        for (var k = 1; k <= gs; k++) // ends back on the first land cell
        {
            var col = (firstLand + k) % gs;
            if (height[row * gs + col] < 0) { width++; continue; }
            if (width > 0) result.Add(((col - width + gs) % gs, width));
            width = 0;
        }
        result.Sort((a, b) => b.width.CompareTo(a.width));
        return result;
    }
}

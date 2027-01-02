using GeoTime.Core.Engines;
using GeoTime.Core.Models;

namespace GeoTime.Core.Services;

/// <summary>
/// Measures how Earth-like a planet's terrain is. Shares are fractions of the whole surface,
/// weighted by true cell area.
/// </summary>
public sealed record TerrainMetrics
{
    /// <summary>Depth (m) of the shallowest sea floor that is no longer continental shelf.</summary>
    public const float ShelfDepthM = -200f;

    /// <summary>Resolutions (cells) at which <see cref="CoastDimension"/> measures the coast.</summary>
    private static readonly int[] BlockSizes = [1, 2, 4, 8];

    public double LandFraction { get; init; }
    /// <summary>Land below 1 km. Earth: about 0.21.</summary>
    public double LowlandFraction { get; init; }
    /// <summary>Sea floor between 0 and -200 m. Earth: about 0.05.</summary>
    public double ShelfFraction { get; init; }
    /// <summary>Surface above 4 km. Earth: about 0.005.</summary>
    public double HighMountainFraction { get; init; }
    /// <summary>Median height (m) of land cells next to the sea.</summary>
    public double MedianCoastLandM { get; init; }
    /// <summary>Median height (m) of sea cells next to land.</summary>
    public double MedianCoastSeaM { get; init; }
    /// <summary>
    /// How much longer the coast gets when measured more finely, as a fractal dimension, between
    /// 60°N and 60°S: 1.0 for straight edges such as a diamond's, more for indented coasts.
    /// </summary>
    public double CoastDimension { get; init; }
    public float MinHeightM { get; init; }
    public float MaxHeightM { get; init; }
    /// <summary>Share of the surface per 1 km band, keyed by the band's lower edge in km.</summary>
    public required SortedDictionary<int, double> HeightBandsKm { get; init; }

    public static TerrainMetrics Measure(SimulationState state) => Measure(state.HeightMap, state.GridSize);

    public static TerrainMetrics Measure(float[] heights, int gs)
    {
        double total = 0, land = 0, lowland = 0, shelf = 0, high = 0;
        var bands = new SortedDictionary<int, double>();
        List<float> coastLand = [], coastSea = [];
        Span<int> neighbors = stackalloc int[4];

        for (var i = 0; i < heights.Length; i++)
        {
            var w = GridGeometry.RowWeight(i / gs, gs);
            var h = heights[i];
            total += w;
            if (h >= 0) land += w;
            if (h is >= 0 and < 1000) lowland += w;
            if (h is < 0 and >= ShelfDepthM) shelf += w;
            if (h >= 4000) high += w;
            var band = (int)Math.Floor(h / 1000);
            bands[band] = bands.GetValueOrDefault(band) + w;

            var count = GridGeometry.Neighbors4(i, gs, neighbors);
            for (var k = 0; k < count; k++)
            {
                if (heights[neighbors[k]] >= 0 == h >= 0) continue;
                (h >= 0 ? coastLand : coastSea).Add(h);
                break;
            }
        }

        foreach (var band in bands.Keys.ToList()) bands[band] /= total;
        return new TerrainMetrics
        {
            LandFraction = land / total,
            LowlandFraction = lowland / total,
            ShelfFraction = shelf / total,
            HighMountainFraction = high / total,
            MedianCoastLandM = Median(coastLand),
            MedianCoastSeaM = Median(coastSea),
            CoastDimension = Dimension(heights, gs),
            MinHeightM = heights.Min(),
            MaxHeightM = heights.Max(),
            HeightBandsKm = bands,
        };
    }

    private static double Median(List<float> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        return values[values.Count / 2];
    }

    /// <summary>
    /// Coast length L at block size s follows s^(1 - D); D comes from a least-squares fit. A block
    /// is land when most of it is. Length along the grid lines is the same for any straight edge
    /// at every block size, whatever its direction.
    /// </summary>
    private static double Dimension(float[] heights, int gs)
    {
        double sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var size in BlockSizes)
        {
            var n = gs / size;
            var land = new bool[n * n];
            for (var i = 0; i < land.Length; i++)
            {
                var count = 0;
                for (var k = 0; k < size * size; k++)
                    if (heights[(i / n * size + k / size) * gs + i % n * size + k % size] >= 0) count++;
                land[i] = 2 * count > size * size;
            }

            var edges = 0;
            for (var row = n / 6; row < n - n / 6; row++)
                for (var col = 0; col < n; col++)
                {
                    var here = land[row * n + col];
                    if (here != land[row * n + (col + 1) % n]) edges++;
                    if (here != land[(row + 1) * n + col]) edges++;
                }
            if (edges == 0) return 0;
            double x = Math.Log(size), y = Math.Log(edges * size);
            sx += x; sy += y; sxx += x * x; sxy += x * y;
        }
        var m = BlockSizes.Length;
        return 1 - (m * sxy - sx * sy) / (m * sxx - sx * sx);
    }
}

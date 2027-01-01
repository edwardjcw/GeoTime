using GeoTime.Core.Services;

namespace GeoTime.Tests;

public class TerrainMetricsTests
{
    private const int Gs = 128;

    private static float[] Map(Func<int, int, float> height)
    {
        var map = new float[Gs * Gs];
        for (var row = 0; row < Gs; row++)
            for (var col = 0; col < Gs; col++)
                map[row * Gs + col] = height(row, col);
        return map;
    }

    [Fact]
    public void SharesAreWeightedByTrueArea()
    {
        // North of 30°N is land: a quarter of the sphere, but a third of the rows.
        var m = TerrainMetrics.Measure(Map((row, _) => row < Gs / 3 ? 500 : -100), Gs);
        Assert.InRange(m.LandFraction, 0.24, 0.26);
        Assert.Equal(m.LandFraction, m.LowlandFraction, 9);
        Assert.Equal(1 - m.LandFraction, m.ShelfFraction, 9);
        Assert.Equal(1, m.HeightBandsKm.Values.Sum(), 9);
        Assert.Equal(m.LandFraction, m.HeightBandsKm[0], 9);
        Assert.Equal(500, m.MedianCoastLandM);
        Assert.Equal(-100, m.MedianCoastSeaM);
    }

    [Fact]
    public void AnIndentedCoastHasAHigherDimensionThanADiamond()
    {
        static bool Diamond(int row, int col) => Math.Abs(row - 64) + Math.Abs(col - 64) < 36;
        var smooth = TerrainMetrics.Measure(Map((r, c) => Diamond(r, c) ? 500 : -3000), Gs);
        var ragged = TerrainMetrics.Measure(
            Map((r, c) => Diamond(r, c) && Math.Sin(r * 0.9) * Math.Sin(c * 0.7) > -0.4 ? 500 : -3000), Gs);
        Assert.InRange(smooth.CoastDimension, 0.85, 1.1);
        Assert.True(ragged.CoastDimension > smooth.CoastDimension + 0.1,
            $"ragged {ragged.CoastDimension:F2}, diamond {smooth.CoastDimension:F2}");
    }

    [Fact]
    public void APlanetWithoutLandHasNoCoast()
    {
        var m = TerrainMetrics.Measure(Map((_, _) => -3000), Gs);
        Assert.Equal(0, m.LandFraction);
        Assert.Equal(0, m.CoastDimension);
        Assert.Equal(0, m.MedianCoastLandM);
    }
}

using System.Numerics;
using GeoTime.Core.Engines;

namespace GeoTime.Core.Proc;

/// <summary>Spreads per-cell thicknesses over a wide belt, without changing their total volume.</summary>
internal static class Belt
{
    private const double MaxShare = 0.2; // largest stable exchange with one neighbour per pass

    /// <summary>
    /// Blur <paramref name="field"/> to a belt with standard deviation <paramref name="sigmaKm"/>.
    /// Only cells that <paramref name="mask"/> accepts exchange anything.
    /// </summary>
    public static void Spread(float[] field, bool[] mask, int gs, double sigmaKm)
    {
        var northKm = Math.PI * GridGeometry.EarthRadiusKm / gs;
        var rows = sigmaKm / northKm;
        // Each pass adds 2 × share to the variance, measured in rows.
        var passes = (int)Math.Ceiling(rows * rows / (2 * MaxShare));
        if (passes == 0) return;
        var share = rows * rows / (2 * passes);
        var open = Array.ConvertAll(mask, m => m ? 1f : 0f);
        var next = new float[field.Length];
        var current = field;
        for (var pass = 0; pass < passes; pass++)
        {
            var from = current;
            var to = next;
            Parallel.For(0, gs, row => SpreadRow(from, to, open, gs, row, share));
            (current, next) = (to, from);
        }
        if (!ReferenceEquals(current, field)) Array.Copy(current, field, field.Length);
    }

    private static void SpreadRow(float[] from, float[] to, float[] open, int gs, int row, double share)
    {
        // Cells narrow towards the poles: what crosses an edge is a volume, so both sides agree on
        // it only when each divides by its own width.
        var width = GridGeometry.RowWeight(row, gs);
        float EdgeShare(int other) => (float)(share * (width + GridGeometry.RowWeight(other, gs)) / (2 * width));
        var up = row > 0 ? EdgeShare(row - 1) : 0;
        var down = row < gs - 1 ? EdgeShare(row + 1) : 0;
        var side = (float)Math.Min(MaxShare, share / (4 * width * width));
        int start = row * gs, above = row > 0 ? -gs : 0, below = row < gs - 1 ? gs : 0;

        Cell(0);
        var col = 1;
        var lanes = Vector<float>.Count;
        for (; col + lanes < gs; col += lanes)
        {
            var i = start + col;
            var here = new Vector<float>(from, i);
            var sum = new Vector<float>(up) * new Vector<float>(open, i + above) * (new Vector<float>(from, i + above) - here)
                + new Vector<float>(down) * new Vector<float>(open, i + below) * (new Vector<float>(from, i + below) - here)
                + new Vector<float>(side) * (new Vector<float>(open, i - 1) * (new Vector<float>(from, i - 1) - here)
                                             + new Vector<float>(open, i + 1) * (new Vector<float>(from, i + 1) - here));
            (here + new Vector<float>(open, i) * sum).CopyTo(to, i);
        }
        for (; col < gs; col++) Cell(col);

        void Cell(int c)
        {
            var i = start + c;
            int w = start + (c == 0 ? gs - 1 : c - 1), e = start + (c == gs - 1 ? 0 : c + 1);
            var here = from[i];
            var sum = up * open[i + above] * (from[i + above] - here) + down * open[i + below] * (from[i + below] - here)
                + side * (open[w] * (from[w] - here) + open[e] * (from[e] - here));
            to[i] = here + open[i] * sum;
        }
    }
}

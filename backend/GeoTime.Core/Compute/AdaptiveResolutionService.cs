using GeoTime.Core.Models;

namespace GeoTime.Core.Compute;

/// <summary>
/// Strategy D – Adaptive Resolution.
/// When the camera is at orbital distance the atmosphere and vegetation engines
/// can operate on a coarser 128×128 grid and upsample results back to the full
/// 512×512 grid for display.  This gives a 4–16× speedup for climate/vegetation
/// at the cost of slightly blurred spatial detail.
///
/// The tectonic engine always runs at full 512×512 because geological accuracy
/// requires fine resolution.
/// </summary>
public static class AdaptiveResolutionService
{
    /// <summary>
    /// Downsample a full-resolution array to the coarse grid using 2×2-block average pooling.
    /// </summary>
    /// <param name="full">Source array at gridSize × gridSize.</param>
    /// <param name="fullSize">Full grid dimension (e.g., 512).</param>
    /// <param name="coarseSize">Coarse grid dimension (e.g., 128).</param>
    /// <returns>New array of length coarseSize × coarseSize.</returns>
    public static float[] Downsample(float[] full, int fullSize, int coarseSize)
    {
        var ratio = fullSize / coarseSize;        // e.g., 4 for 512→128
        var coarse = new float[coarseSize * coarseSize];

        Parallel.For(0, coarseSize, cr =>
        {
            for (var cc = 0; cc < coarseSize; cc++)
            {
                var sum = 0f;
                var count = 0;
                for (var dr = 0; dr < ratio; dr++)
                {
                    for (var dc = 0; dc < ratio; dc++)
                    {
                        var fr = cr * ratio + dr;
                        var fc = cc * ratio + dc;
                        if (fr < fullSize && fc < fullSize)
                        {
                            sum += full[fr * fullSize + fc];
                            count++;
                        }
                    }
                }
                coarse[cr * coarseSize + cc] = count > 0 ? sum / count : 0f;
            }
        });

        return coarse;
    }

    /// <summary>
    /// Upsample a coarse-resolution array back to the full grid using bilinear interpolation.
    /// </summary>
    /// <param name="coarse">Source array at coarseSize × coarseSize.</param>
    /// <param name="coarseSize">Coarse grid dimension (e.g., 128).</param>
    /// <param name="fullSize">Full grid dimension (e.g., 512).</param>
    /// <returns>New array of length fullSize × fullSize.</returns>
    public static float[] Upsample(float[] coarse, int coarseSize, int fullSize)
    {
        // Cubic B-splines: unlike straight-line blending they leave no creases along cell borders,
        // and they never overshoot, so rainfall stays positive.
        var full = new float[fullSize * fullSize];
        var rows = new float[coarseSize * fullSize]; // stretched east-west only
        var taps = new (int cell, float w0, float w1, float w2, float w3)[fullSize];
        for (var i = 0; i < fullSize; i++)
        {
            var at = (i + 0.5f) * coarseSize / fullSize - 0.5f; // align cell centres
            var cell = (int)MathF.Floor(at);
            float t = at - cell, u = 1 - t;
            taps[i] = (cell, u * u * u / 6, (3 * t * t * t - 6 * t * t + 4) / 6,
                (3 * u * u * u - 6 * u * u + 4) / 6, t * t * t / 6);
        }
        Parallel.For(0, coarseSize, r =>
        {
            int Col(int c) => r * coarseSize + (c + coarseSize) % coarseSize; // longitude wraps
            for (var c = 0; c < fullSize; c++)
            {
                var (k, w0, w1, w2, w3) = taps[c];
                rows[r * fullSize + c] = coarse[Col(k - 1)] * w0 + coarse[Col(k)] * w1 + coarse[Col(k + 1)] * w2 + coarse[Col(k + 2)] * w3;
            }
        });
        Parallel.For(0, fullSize, r =>
        {
            var (k, w0, w1, w2, w3) = taps[r];
            int Row(int row) => Math.Clamp(row, 0, coarseSize - 1) * fullSize;
            int a = Row(k - 1), b = Row(k), d = Row(k + 1), e = Row(k + 2);
            for (var c = 0; c < fullSize; c++)
                full[r * fullSize + c] = rows[a + c] * w0 + rows[b + c] * w1 + rows[d + c] * w2 + rows[e + c] * w3;
        });

        return full;
    }

    /// <summary>
    /// Copy the upsampled coarse result back into the full-resolution target array in-place.
    /// </summary>
    public static void UpsampleInto(float[] coarse, int coarseSize, float[] target, int fullSize)
    {
        var upsampled = Upsample(coarse, coarseSize, fullSize);
        Array.Copy(upsampled, target, target.Length);
    }

    /// <summary>Upsample class codes (soil order, cloud type) by nearest cell; codes cannot be blended.</summary>
    public static void UpsampleNearestInto(byte[] coarse, int coarseSize, byte[] target, int fullSize)
    {
        var ratio = fullSize / coarseSize;
        Parallel.For(0, fullSize, r =>
        {
            for (var c = 0; c < fullSize; c++)
                target[r * fullSize + c] = coarse[r / ratio * coarseSize + c / ratio];
        });
    }

    /// <summary>Downsample class codes by taking the cell nearest each block's centre.</summary>
    public static void DownsampleNearestInto(byte[] full, int fullSize, byte[] target, int coarseSize)
    {
        var ratio = fullSize / coarseSize;
        for (var r = 0; r < coarseSize; r++)
            for (var c = 0; c < coarseSize; c++)
                target[r * coarseSize + c] = full[(r * ratio + ratio / 2) * fullSize + c * ratio + ratio / 2];
    }
}

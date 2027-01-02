namespace GeoTime.Core.Engines;

/// <summary>
/// Shared geometry for the N x N equirectangular grid: cell centres, true (cos-latitude)
/// cell areas, spherical centroids and allocation-free neighbour lookup.
/// Columns wrap across the antimeridian; rows do not wrap across the poles.
/// </summary>
public static class GridGeometry
{
    public const double EarthRadiusKm = 6371.0;
    private const double Deg2Rad = Math.PI / 180.0;

    /// <summary>
    /// When the horizontal part of a feature's mean direction is weaker than this fraction of its
    /// possible maximum, the feature rings the planet and has no meaningful mean direction.
    /// </summary>
    private const double CircumpolarResultant = 0.1;

    public static double RowLatDeg(int row, int gs) => 90.0 - (row + 0.5) * 180.0 / gs;
    public static double ColLonDeg(int col, int gs) => (col + 0.5) * 360.0 / gs - 180.0;

    public static (double lat, double lon) CellToLatLon(int ci, int gs)
        => (RowLatDeg(ci / gs, gs), ColLonDeg(ci % gs, gs));

    /// <summary>Relative cell area (cos of latitude) for a row.</summary>
    public static double RowWeight(int row, int gs) => Math.Cos(RowLatDeg(row, gs) * Deg2Rad);

    public static double CellAreaKm2(int ci, int gs)
        => EarthRadiusKm * EarthRadiusKm * (Math.PI / gs) * (2 * Math.PI / gs) * RowWeight(ci / gs, gs);

    public static float AreaKm2(List<int> cells, int gs)
    {
        double sum = 0;
        foreach (var ci in cells) sum += CellAreaKm2(ci, gs);
        return (float)sum;
    }

    /// <summary>
    /// Area-weighted spherical centroid. Correct across the antimeridian and for features that
    /// contain a pole. A belt that rings the planet without touching a pole has no mean direction,
    /// so its area-weighted mean latitude is reported instead.
    /// </summary>
    public static (float lat, float lon) Centroid(List<int> cells, int gs)
    {
        if (cells.Count == 0) return (0f, 0f);

        double x = 0, y = 0, z = 0, weight = 0, horizontalMax = 0, latSum = 0;
        var touchesPole = false;
        foreach (var ci in cells)
        {
            var row = ci / gs;
            touchesPole |= row == 0 || row == gs - 1;
            var (lat, lon) = CellToLatLon(ci, gs);
            double cosLat = Math.Cos(lat * Deg2Rad), lonRad = lon * Deg2Rad;
            x += cosLat * cosLat * Math.Cos(lonRad);
            y += cosLat * cosLat * Math.Sin(lonRad);
            z += cosLat * Math.Sin(lat * Deg2Rad);
            horizontalMax += cosLat * cosLat;
            weight += cosLat;
            latSum += cosLat * lat;
        }

        var horizontal = Math.Sqrt(x * x + y * y);
        var meanLon = horizontal > 1e-6 * horizontalMax ? Math.Atan2(y, x) / Deg2Rad : 0;
        // The second test covers a feature spread evenly over the whole sphere.
        var ringsPlanet = !touchesPole && horizontal < CircumpolarResultant * horizontalMax;
        var noDirection = Math.Sqrt(horizontal * horizontal + z * z) < 1e-6 * weight;
        var meanLat = ringsPlanet || noDirection ? latSum / weight : Math.Atan2(z, horizontal) / Deg2Rad;
        return ((float)meanLat, (float)meanLon);
    }

    /// <summary>
    /// Writes the 4-connected neighbours of <paramref name="ci"/> into <paramref name="dest"/>
    /// (length at least 4) and returns how many there are.
    /// </summary>
    public static int Neighbors4(int ci, int gs, Span<int> dest)
    {
        int row = ci / gs, col = ci % gs, rowStart = ci - col, n = 0;
        if (row > 0) dest[n++] = ci - gs;
        if (row < gs - 1) dest[n++] = ci + gs;
        dest[n++] = rowStart + (col == 0 ? gs - 1 : col - 1);
        dest[n++] = rowStart + (col == gs - 1 ? 0 : col + 1);
        return n;
    }

    /// <summary>8-connected version of <see cref="Neighbors4"/>; needs length 8.</summary>
    public static int Neighbors8(int ci, int gs, Span<int> dest)
    {
        int row = ci / gs, col = ci % gs, n = 0;
        int west = col == 0 ? gs - 1 : col - 1, east = col == gs - 1 ? 0 : col + 1;
        for (var r = Math.Max(0, row - 1); r <= Math.Min(gs - 1, row + 1); r++)
        {
            dest[n++] = r * gs + west;
            if (r != row) dest[n++] = r * gs + col;
            dest[n++] = r * gs + east;
        }
        return n;
    }

    /// <summary>Mark every cell within about <paramref name="km"/> of a marked one.</summary>
    public static void Widen(bool[] cells, int gs, double km)
    {
        // Widen north-south row by row, then along each row by the same distance in km.
        var northKm = Math.PI * EarthRadiusKm / gs;
        var rows = (int)Math.Ceiling(km / northKm);
        var wide = new bool[cells.Length];
        Parallel.For(0, gs, col =>
        {
            var until = -1;
            for (var row = 0; row < gs; row++) Mark(row);
            until = -1;
            for (var row = gs - 1; row >= 0; row--) MarkUp(row);

            void Mark(int row)
            {
                if (cells[row * gs + col]) until = row + rows;
                if (until >= row) wide[row * gs + col] = true;
            }
            void MarkUp(int row)
            {
                if (cells[row * gs + col]) until = gs - 1 - row + rows;
                if (until >= gs - 1 - row) wide[row * gs + col] = true;
            }
        });
        Parallel.For(0, gs, row =>
        {
            var cols = Math.Min(gs / 2, (int)Math.Ceiling(km / (2 * northKm * RowWeight(row, gs))));
            int start = row * gs, left = int.MinValue / 2;
            // Twice round, so that the reach also crosses the date line.
            for (var k = 0; k < 2 * gs; k++)
            {
                if (wide[start + k % gs]) left = k;
                cells[start + k % gs] = k - left <= cols;
            }
            var right = int.MaxValue / 2;
            for (var k = 2 * gs - 1; k >= 0; k--)
            {
                if (wide[start + k % gs]) right = k;
                if (k < gs && right - k <= cols) cells[start + k] = true;
            }
        });
    }

    public static double GreatCircleDeg(double lat1, double lon1, double lat2, double lon2)
        => CrossSectionEngine.CentralAngle(lat1, lon1, lat2, lon2) / Deg2Rad;
}

using GeoTime.Core.Engines;
using GeoTime.Core.Models;

namespace GeoTime.Core.Proc;

/// <summary>Derives plate centre, area and continental/oceanic class from the cell maps.</summary>
internal static class PlateProperties
{
    /// <summary>Update every plate in place, weighting each cell by its true area on the sphere.</summary>
    public static void Update(SimulationState state, List<PlateInfo> plates)
    {
        var gs = state.GridSize;
        var n = plates.Count;
        double[] x = new double[n], y = new double[n], z = new double[n];
        double[] area = new double[n], continental = new double[n];
        var total = 0.0;

        var cosLon = new double[gs];
        var sinLon = new double[gs];
        for (var col = 0; col < gs; col++)
        {
            var lon = (col + 0.5) / gs * 2 * Math.PI - Math.PI;
            cosLon[col] = Math.Cos(lon);
            sinLon[col] = Math.Sin(lon);
        }

        for (var row = 0; row < gs; row++)
        {
            var lat = Math.PI / 2 - (row + 0.5) / gs * Math.PI;
            double w = Math.Cos(lat), sinLat = Math.Sin(lat);
            total += w * gs;
            for (var col = 0; col < gs; col++)
            {
                var i = row * gs + col;
                int p = state.PlateMap[i];
                if (p >= n) continue;
                area[p] += w;
                x[p] += w * w * cosLon[col];
                y[p] += w * w * sinLon[col];
                z[p] += w * sinLat;
                if (TectonicEngine.IsContinental(state, i)) continental[p] += w;
            }
        }

        for (var p = 0; p < n; p++)
        {
            var plate = plates[p];
            plate.Area = area[p] / total;
            if (area[p] == 0) continue;
            plate.IsOceanic = continental[p] / area[p] < TectonicEngine.CONTINENTAL_PLATE_AREA_FRACTION;
            var r = Math.Sqrt(x[p] * x[p] + y[p] * y[p] + z[p] * z[p]);
            if (r / area[p] < 1e-9) continue;
            plate.CenterLat = Math.Asin(Math.Clamp(z[p] / r, -1, 1)) * 180 / Math.PI;
            plate.CenterLon = Math.Atan2(y[p], x[p]) * 180 / Math.PI;
        }
    }
}

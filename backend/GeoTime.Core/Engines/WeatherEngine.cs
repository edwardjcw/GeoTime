using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Frontal systems, tropical cyclones, orographic precipitation, clouds.</summary>
public sealed class WeatherEngine(int gridSize)
{
    private const double CYCLONE_SST = 26;
    private const double CYCLONE_LAT_MIN = 5;
    private const double CYCLONE_LAT_MAX = 20;
    private const double STORM_PRECIP = 500;
    private const double OROG_LEEWARD = 0.6;
    private const double OROG_MIN_STEP = 150;       // m between neighbours that counts as relief
    private const double OROG_MAX_BOOST = 1.5;
    private const double OCEAN_RECHARGE_KM = 600;   // distance over which sea air re-moistens
    private const double LAND_DRYING_KM = 2500;     // distance over which inland air dries out
    private const double DESERT_DRYING_KM = 900;    // the same under the sinking air of the subtropics
    /// <summary>
    /// Extra rain per °C of warming. Air holds 7% more water per °C, but the energy to evaporate it
    /// limits rain to 2-3% (Held and Soden, 2006).
    /// </summary>
    private const double RAIN_PER_DEGREE = 0.025;
    private const double LAPSE_RATE = 6.5;          // °C per km
    private const double MIN_AIR_MOISTURE = 0.2;
    private const double RELAX_PER_MA = 0.7;
    private const int REFERENCE_GRID = 128;

    private readonly double[] _rolls = new double[gridSize * gridSize * 3];

    /// <summary>
    /// Zonal-mean annual precipitation (mm/yr) by latitude: wet ITCZ, dry subtropics,
    /// wet mid-latitude storm tracks, dry poles. Smooth in latitude, and close to the satellite
    /// record (GPCP): about 1900 at the equator, 700 at 25°, 900 at 45° and 250 near the poles.
    /// </summary>
    public static double ZonalPrecipitation(double latDeg)
    {
        var absLat = Math.Abs(latDeg);
        return 200
            + 500 * Math.Exp(-Math.Pow(absLat / 62, 4))
            + 1200 * Math.Exp(-Math.Pow(absLat / 10, 2))
            + 350 * Math.Exp(-Math.Pow((absLat - 47) / 13, 2));
    }

    /// <summary>
    /// Share of the sky under cloud (0-1). Clouds follow relative humidity: the rain a place gets
    /// against what its air could evaporate (Holland, 1978). Satellites see about 0.7 along the equator
    /// and the storm tracks, 0.5 over subtropical seas and 0.2 over deserts.
    /// </summary>
    public static double CloudCover(double tempC, double precipMm)
    {
        var evaporable = 1.2e10 * Math.Exp(-4620 / Math.Max(150, tempC + 273.15)); // mm/yr
        return 0.2 + 0.75 * (1 - Math.Exp(-2 * Math.Max(0, precipMm) / evaporable));
    }

    /// <summary>Cold air holds less water.</summary>
    private static double TemperatureFactor(double tempC)
        => Math.Clamp(0.25 + 0.75 * (tempC + 20) / 40, 0.15, 1.3);

    public WeatherResult Tick(double timeMa, double deltaMa, SimulationState state, Xoshiro256ss rng)
    {
        // Pre-generate random rolls sequentially to maintain determinism across
        // parallel execution.  Each cell gets 3 rolls (variability, extratropical, tropical).
        var roll = _rolls;
        for (var i = 0; i < roll.Length; i++)
            roll[i] = rng.NextFloat(0.0, 1.0);

        // Precipitation moves toward the current climate; exponential, so step size does not matter.
        var relax = 1 - Math.Exp(-RELAX_PER_MA * deltaMa);
        // Storm chance is per area, not per cell, so finer grids do not get more storms.
        var stormScale = deltaMa * Math.Min(4, Math.Pow((double)REFERENCE_GRID / gridSize, 2));

        int fronts = 0, cyclones = 0, precipCells = 0;
        // Per-row lists keep the cyclone order independent of thread scheduling.
        var tropicalsByRow = new List<TropicalCyclone>?[gridSize];
        var lockObj = new object();

        Parallel.For(0, gridSize,
            () => (fronts: 0, cyclones: 0, precipCells: 0, air: new double[gridSize], relief: new double[gridSize]),
            (row, _, local) =>
            {
                var latDeg = GridGeometry.RowLatDeg(row, gridSize);
                var belt = ClimateEngine.BeltLatitude(latDeg, timeMa);
                var absLat = Math.Abs(belt);
                var zonal = ZonalPrecipitation(belt);
                var isFrontal = absLat is < 10 or (> 40 and < 60);
                TraceMoisture(state, row, absLat, local.air, local.relief);

                for (var col = 0; col < gridSize; col++)
                {
                    var i = row * gridSize + col;
                    var r1 = roll[i * 3 + 1];
                    var r2 = roll[i * 3 + 2];

                    double h = state.HeightMap[i], temp = state.TemperatureMap[i];
                    var isOcean = h < 0;
                    var moisture = Math.Clamp(local.air[col] * TemperatureFactor(temp), 0, 1);
                    if (isFrontal) local.fronts++;

                    double cyclonicP = 0;
                    if (absLat is > 30 and < 60 && r1 < 0.002 * stormScale)
                    { cyclonicP = STORM_PRECIP * moisture * (1 + 2 * r2); local.cyclones++; }

                    if (isOcean && temp > CYCLONE_SST && absLat is > CYCLONE_LAT_MIN and < CYCLONE_LAT_MAX
                        && r2 < 0.0005 * stormScale)
                    {
                        var lon = (double)col / gridSize * 360 - 180;
                        var intensity = Math.Clamp((int)((temp - CYCLONE_SST) / 2) + 1, 1, 5);
                        (tropicalsByRow[row] ??= []).Add(new TropicalCyclone { Lat = latDeg, Lon = lon, Intensity = intensity });
                        cyclonicP += STORM_PRECIP * 4 * moisture;
                    }

                    var variability = 0.85 + 0.3 * roll[i * 3];
                    // The zonal mean already holds the normal cold of each latitude, and rain that falls
                    // on a mountain condensed from the warm air below it: only a warmer or colder world counts.
                    var warmth = temp + LAPSE_RATE * Math.Max(0, h) / 1000 - ClimateEngine.SeaLevelTemperature(latDeg);
                    var target = (zonal * Math.Exp(RAIN_PER_DEGREE * warmth) * (0.1 + local.air[col]) * variability + cyclonicP)
                                 * local.relief[col];
                    var precip = Math.Max(0, state.PrecipitationMap[i] + (target - state.PrecipitationMap[i]) * relax);
                    state.PrecipitationMap[i] = (float)precip;
                    if (precip > 10) local.precipCells++;

                    state.CloudTypeMap[i] = (byte)AssignCloud(temp, precip, moisture, absLat);
                    state.CloudCoverMap[i] = (float)CloudCover(temp, precip);
                }
                return local;
            },
            local =>
            {
                lock (lockObj)
                {
                    fronts += local.fronts;
                    cyclones += local.cyclones;
                    precipCells += local.precipCells;
                }
            });

        var tropicalList = tropicalsByRow.Where(l => l != null).SelectMany(l => l!).ToList();
        return new WeatherResult { FrontCount = fronts, CycloneCount = cyclones + tropicalList.Count, TropicalCyclones = tropicalList, PrecipCells = precipCells };
    }

    /// <summary>
    /// Follows air along one latitude circle in the wind direction. It picks up moisture over sea,
    /// dries over land, and rains out when it climbs, which leaves a rain shadow behind mountains.
    /// </summary>
    private void TraceMoisture(SimulationState state, int row, double absLat, double[] air, double[] relief)
    {
        double windSum = 0;
        for (var col = 0; col < gridSize; col++) windSum += state.WindUMap[row * gridSize + col];
        var step = windSum >= 0 ? 1 : -1; // U is eastward

        var cellKm = 2 * Math.PI * GridGeometry.EarthRadiusKm * GridGeometry.RowWeight(row, gridSize) / gridSize;
        var recharge = 1 - Math.Exp(-cellKm / OCEAN_RECHARGE_KM);
        var subtropical = Math.Exp(-Math.Pow((absLat - 24) / 8, 2));
        var keep = Math.Exp(-cellKm * ((1 - subtropical) / LAND_DRYING_KM + subtropical / DESERT_DRYING_KM));

        var moisture = 1.0;
        // The first lap only settles the starting value, since the circle has no beginning.
        for (var k = 0; k < 2 * gridSize; k++)
        {
            var col = step > 0 ? k % gridSize : gridSize - 1 - k % gridSize;
            double h = state.HeightMap[row * gridSize + col];
            var upwind = Math.Max(0, state.HeightMap[row * gridSize + (col - step + gridSize) % gridSize]);
            var climb = Math.Max(0, h) - upwind;

            if (h < 0) moisture += (1 - moisture) * recharge;
            else moisture *= keep;

            var boost = 1.0;
            if (climb > OROG_MIN_STEP)
            {
                boost += Math.Min(OROG_MAX_BOOST, climb / 1000);
                air[col] = Math.Max(MIN_AIR_MOISTURE, moisture);
                moisture *= Math.Exp(-climb / 3000);
            }
            else
            {
                if (climb < -OROG_MIN_STEP && h >= 0) boost = OROG_LEEWARD;
                air[col] = Math.Max(MIN_AIR_MOISTURE, moisture);
            }
            relief[col] = boost;
            moisture = Math.Max(MIN_AIR_MOISTURE, moisture);
        }
    }

    private static CloudGenus AssignCloud(double temp, double precip, double moisture, double absLat)
    {
        if (moisture < 0.1 && precip < 50) return CloudGenus.NONE;
        switch (precip)
        {
            case > 400 when temp > 10:
                return CloudGenus.CUMULONIMBUS;
            case > 200:
                return CloudGenus.NIMBOSTRATUS;
        }

        if (absLat < 20 && temp > 20) return CloudGenus.CIRRUS;

        switch (temp)
        {
            case > 15 when moisture > 0.5:
                return CloudGenus.CUMULUS;
            case < 10 when moisture > 0.4:
                return CloudGenus.STRATUS;
        }

        if (absLat is > 30 and < 60 && moisture > 0.3) return CloudGenus.STRATOCUMULUS;
        return precip > 50 ? CloudGenus.ALTOSTRATUS : CloudGenus.CIRROSTRATUS;
    }
}

public sealed class TropicalCyclone
{
    public double Lat { get; set; }
    public double Lon { get; set; }
    public int Intensity { get; set; }
}

public sealed class WeatherResult
{
    public int FrontCount { get; set; }
    public int CycloneCount { get; set; }
    public List<TropicalCyclone> TropicalCyclones { get; set; } = [];
    public int PrecipCells { get; set; }
}

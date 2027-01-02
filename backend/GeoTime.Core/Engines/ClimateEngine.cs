using GeoTime.Core.Compute;
using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>
/// General circulation model + ice-age forcing. Temperature and wind run on the CPU on every
/// backend: they are cheap, and one implementation keeps CPU and GPU runs identical.
/// </summary>
public sealed class ClimateEngine(int gridSize, GpuComputeService? gpu = null)
{
    private const double S0 = 1361;
    /// <summary>Warming (°C) per W/m² of extra heat: 3 °C for a doubling of CO₂.</summary>
    internal const double WarmingPerWatt = 3.0 / 3.7;
    /// <summary>Gas levels (share of today's air) at which the temperature profile below holds.</summary>
    private const double CO2_REF = 280e-6, CH4_REF = 0.7e-6;
    /// <summary>Share of sunlight that a planet like this sends back to space.</summary>
    private const double PLANETARY_ALBEDO = 0.3;
    /// <summary>Age of the Sun (Ma).</summary>
    private const double SUN_AGE_MA = 4570;
    private const double LAPSE_RATE = 6.5;
    private const double ALBEDO_OCEAN = 0.06;
    private const double ALBEDO_LAND = 0.30;
    private const double ALBEDO_ICE = 0.85;
    private const double SNOWBALL_THRESHOLD = -10;

    // Sea-level temperature profile today: equator 28 C, poles -22 C, area mean about 11 C.
    private const double EQUATOR_TEMP = 28;
    private const double POLE_COOLING = 50;
    /// <summary>
    /// Heat (W/m² per °C) that air and sea carry towards the poles today, in the energy balance models
    /// of Budyko, Sellers and North.
    /// </summary>
    private const double HEAT_TRANSPORT = 0.6;
    /// <summary>Part of it that moves as water vapour, of which air holds 6.5% more for each °C.</summary>
    private const double VAPOUR_SHARE = 0.5, VAPOUR_PER_DEGREE = 0.065;
    private const double REFERENCE_TEMP = 15;

    // ── Spin ─────────────────────────────────────────────────────────────────
    internal const double DAY_HOURS = 24;
    /// <summary>Spin of the Moon's orbit against that of the planet today.</summary>
    private const double MOON_SPIN = 4.86;
    private const double MOON_AGE_MA = 4500;

    // ── Ice-albedo feedback ──────────────────────────────────────────────────
    /// <summary>Surface albedo at which the profile above holds without correction.</summary>
    private const double ALBEDO_REFERENCE = 0.26;
    /// <summary>Share of a surface-albedo change that reaches space through air and cloud.</summary>
    private const double SURFACE_ALBEDO_WEIGHT = 0.15;
    /// <summary>Darker land under full vegetation.</summary>
    private const double VEGETATION_DARKENING = 0.12;
    // With the constants above, 1 C of cooling adds under 0.4 C of further cooling near today's
    // ice line, so the loop converges. The limits also bound it for extreme ice cover.
    private const double MAX_ALBEDO_COOLING = -15;
    private const double MAX_ALBEDO_WARMING = 8;

    // Peak zonal wind (m/s) of the trades, westerlies and polar easterlies.
    private const double TRADE_WIND = 7;
    private const double WESTERLY_WIND = 8;
    private const double POLAR_WIND = 4;

    // ── Heat carried by ocean currents ───────────────────────────────────────
    /// <summary>
    /// Greatest warming or cooling (°C) of the sea against its latitude. Gyres pile warm water up in the
    /// west of subtropical basins and carry it to the east of subpolar ones, as off Japan and Norway.
    /// </summary>
    private const double CURRENT_WARMTH = 6;
    private const double MIN_BASIN_KM = 2000;
    /// <summary>Distance (km) over which wind takes on the warmth of the sea, and loses it over land.</summary>
    private const double MARITIME_REACH_KM = 1000;

    private float[]? _diffusionScratch;

    /// <summary>
    /// Diffusion coefficient: fraction of the Laplacian spread per climate tick.
    /// Small value (0.02) keeps the diffusion numerically stable on a 512×512 grid.
    /// </summary>
    private const float DiffusionAlpha = 0.02f;

    public ClimateResult Tick(double timeMa, double deltaMa, SimulationState state,
        AtmosphericComposition atmo, Xoshiro256ss _rng)
    {
        var cc = gridSize * gridSize;
        var co2Ppm = atmo.CO2 * 1_000_000;
        var dT_global = GlobalWarming(timeMa, atmo.CO2, atmo.CH4);
        var alpha = Math.Min(1, deltaMa * 0.5);
        // Uses the ice left by the previous tick, so the feedback acts through time.
        var dT_albedo = AlbedoTemperatureChange(MeanSurfaceAlbedo(state));
        var mean = MeanSeaLevelTemperature + dT_global + dT_albedo;
        var contrast = PoleCooling(timeMa, mean);

        Parallel.For(0, gridSize, row =>
        {
            var latDeg = GridGeometry.RowLatDeg(row, gridSize);
            var s = Math.Sin(latDeg * Math.PI / 180);
            var T_row = mean + contrast * (1.0 / 3 - s * s);
            var currents = CurrentWarmth(state.HeightMap, row, timeMa);
            // The circulation is zonal, so the wind is the same for the whole row.
            var (u, v) = ZonalWind(BeltLatitude(latDeg, timeMa));
            for (var col = 0; col < gridSize; col++)
            {
                var i = row * gridSize + col;
                var hKm = Math.Max(0, state.HeightMap[i] / 1000.0);
                var T_final = T_row + currents[col] - hKm * LAPSE_RATE;
                state.TemperatureMap[i] = (float)(state.TemperatureMap[i] * (1 - alpha) + T_final * alpha);
                state.WindUMap[i] = (float)u;
                state.WindVMap[i] = (float)v;
            }
        });

        // Smooth heat across neighbours once per tick using a 5-point Laplacian.
        DiffuseTemperature(state.TemperatureMap);

        // Area-weighted aggregates (reporting only)
        double tempSum = 0, weightSum = 0, eqTempSum = 0, eqWeight = 0, iceWeight = 0;
        var iceCells = 0;
        for (var row = 0; row < gridSize; row++)
        {
            var w = GridGeometry.RowWeight(row, gridSize);
            double rowSum = 0;
            var rowIce = 0;
            for (var col = 0; col < gridSize; col++)
            {
                var t = state.TemperatureMap[row * gridSize + col];
                rowSum += t;
                if (t < -5) rowIce++;
            }
            tempSum += w * rowSum;
            weightSum += w * gridSize;
            iceWeight += w * rowIce;
            iceCells += rowIce;
            if (Math.Abs(GridGeometry.RowLatDeg(row, gridSize)) < 10) { eqTempSum += w * rowSum; eqWeight += w * gridSize; }
        }

        var meanT = tempSum / weightSum;
        var eqT = eqWeight > 0 ? eqTempSum / eqWeight : meanT;

        return new ClimateResult
        {
            MeanTemperature = meanT, EquatorialTemperature = eqT,
            CO2Ppm = co2Ppm, IceAlbedoFeedback = iceWeight / weightSum,
            AlbedoTemperatureChange = dT_albedo,
            SnowballTriggered = eqT < SNOWBALL_THRESHOLD, IceCells = iceCells,
        };
    }

    /// <summary>Mean of <see cref="SeaLevelTemperature"/> over the globe.</summary>
    internal const double MeanSeaLevelTemperature = EQUATOR_TEMP - POLE_COOLING / 3;

    /// <summary>
    /// Sunlight against today's. The Sun brightens as helium gathers in its core: it began at 72%
    /// (Gough, 1981).
    /// </summary>
    public static double SunBrightness(double timeMa) => 1 / (1 - 0.4 * timeMa / SUN_AGE_MA);

    /// <summary>
    /// Hours in a day. Tides move the Moon out, with a pull that falls steeply with distance, and its
    /// orbit takes up the spin that the planet loses: 8 hours at the start, 18.5 at 2,500 Ma ago.
    /// </summary>
    public static double DayHours(double timeMa)
    {
        return DAY_HOURS / (1 + MOON_SPIN * (1 - Math.Sqrt(MoonDistance(timeMa))));
    }

    /// <summary>Distance to the Moon against today's.</summary>
    public static double MoonDistance(double timeMa)
        => Math.Pow(Math.Clamp(1 + timeMa / MOON_AGE_MA, 1e-3, 1), 2.0 / 13);

    /// <summary>
    /// How much (°C) a latitude warms when the whole planet warms by one: less at the equator, more at the poles,
    /// from the slope of <see cref="PoleCooling"/>.
    /// </summary>
    public static double WarmingShare(double latDeg, double timeMa, double meanTemp)
    {
        var s = Math.Sin(latDeg * Math.PI / 180);
        return 1 + (PoleCooling(timeMa, meanTemp + 0.5) - PoleCooling(timeMa, meanTemp - 0.5)) * (1.0 / 3 - s * s);
    }

    /// <summary>
    /// Latitude at which today's planet has the winds and rain that this latitude has on a planet that
    /// spins faster. Its Hadley cells, which end at 30° today, are narrower: their width goes with the
    /// cube root of the day (Mitchell and Hill, 2021).
    /// </summary>
    public static double BeltLatitude(double latDeg, double timeMa)
    {
        var edge = 30 * Math.Cbrt(DayHours(timeMa) / DAY_HOURS);
        var absLat = Math.Abs(latDeg);
        return Math.Sign(latDeg) * (absLat < edge ? absLat * 30 / edge : 30 + (absLat - edge) * 60 / (90 - edge));
    }

    /// <summary>
    /// How much colder (°C) the poles are than the equator. Sunlight drives the difference and heat
    /// carried poleward wears it down (North, 1975). Warm air carries more, as vapour; on a planet that spins
    /// fast, small eddies carry less. So the poles warm and cool more than the tropics.
    /// </summary>
    public static double PoleCooling(double timeMa, double meanTemp)
    {
        // This pattern of heat spreads six times as fast as the coefficient says: 2·(2 + 1).
        var carried = 6 * HEAT_TRANSPORT * DayHours(timeMa) / DAY_HOURS
            * (1 - VAPOUR_SHARE + VAPOUR_SHARE * Math.Exp(VAPOUR_PER_DEGREE * (Math.Min(meanTemp, 60) - REFERENCE_TEMP)));
        const double lost = 1 / WarmingPerWatt;
        return POLE_COOLING * SunBrightness(timeMa) * (lost + 6 * HEAT_TRANSPORT) / (lost + carried);
    }

    /// <summary>
    /// Extra heat (W/m²) from CO₂ against the reference level. Byrne and Goldblatt (2014) find 26 W/m² at
    /// 1% and the 50 that the young Sun lacked at 20% CO₂; this gives 24 and 52.
    /// </summary>
    public static double Co2Forcing(double co2)
    {
        var x = Math.Log(Math.Max(co2, 1e-7) / CO2_REF);
        return 5.32 * x + (x > 0 ? 0.39 * x * x : 0);
    }

    /// <summary>
    /// The same for methane: with its square root while scarce, then ever more slowly. Beyond 100 ppm it
    /// also catches sunlight high in the air, so the gain peaks at 9 W/m² near 1,000 ppm and then
    /// shrinks (Byrne and Goldblatt, 2014).
    /// </summary>
    public static double MethaneForcing(double ch4)
    {
        const double scarce = 2.5e-6, plenty = 1e-4;
        var little = Math.Min(Math.Max(ch4, 0), scarce);
        var forcing = 1173 * (Math.Sqrt(little) - Math.Sqrt(CH4_REF)) - 71636 * (little - CH4_REF);
        if (ch4 <= scarce) return forcing;
        var x = Math.Log(Math.Min(ch4, plenty) / scarce);
        var decades = Math.Clamp(Math.Log10(ch4 / plenty), 0, 2);
        return forcing + 0.8 * x + 0.2 * x * x + 1.6 * (1 - (1 - decades) * (1 - decades));
    }

    /// <summary>
    /// Heat (W/m²) lost to a haze of hydrocarbons, which sunlight makes where there is more than a tenth as much
    /// methane as CO₂. It swallows light high up. Thick haze cools the ground by about 20 °C and then shades its
    /// own source, so it gets no thicker (Arney and others, 2016).
    /// </summary>
    public static double HazeForcing(double co2, double ch4)
    {
        const double thickest = -20 / WarmingPerWatt;
        return thickest * Ramp(0.1, 0.3, ch4 / Math.Max(co2, 1e-9)) * Ramp(1e-5, 1e-3, ch4);

        static double Ramp(double from, double to, double x)
        {
            var t = Math.Clamp((x - from) / (to - from), 0, 1);
            return t * t * (3 - 2 * t);
        }
    }

    /// <summary>Warming (°C) of the whole planet against today, from the age of the Sun and the gases in the air.</summary>
    public static double GlobalWarming(double timeMa, double co2, double ch4)
        => WarmingPerWatt * (S0 / 4 * (1 - PLANETARY_ALBEDO) * (SunBrightness(timeMa) - 1)
                             + Co2Forcing(co2) + MethaneForcing(ch4) + HazeForcing(co2, ch4));

    /// <summary>
    /// Warmth (°C) that ocean gyres bring to each cell of a row, over sea and, carried by the wind, over
    /// land. It only moves heat along the row, so the row's mean is zero.
    /// </summary>
    internal double[] CurrentWarmth(float[] height, int row, double timeMa = 0)
    {
        var warmth = new double[gridSize];
        var latDeg = BeltLatitude(GridGeometry.RowLatDeg(row, gridSize), timeMa); // winds drive the gyres
        var absLat = Math.Abs(latDeg);
        // Subtropical gyres turn one way, subpolar ones the other; they meet near 40 degrees.
        var gyre = absLat is > 8 and < 72 ? Math.Sin((absLat - 40) / 32 * Math.PI) * (absLat < 40 ? 0.6 : 1) : 0;
        if (Math.Abs(gyre) < 0.05) return warmth;
        var cellKm = 2 * Math.PI * GridGeometry.EarthRadiusKm * GridGeometry.RowWeight(row, gridSize) / gridSize;
        var sea = new bool[gridSize];
        foreach (var (start, width) in OceanCurrents.Basins(height, gridSize, row, MIN_BASIN_KM / cellKm))
        {
            for (var k = 0; k < width; k++)
            {
                var col = (start + k) % gridSize;
                sea[col] = true;
                // gyre > 0 (subpolar): cold in the west, warm in the east.
                warmth[col] = CURRENT_WARMTH * gyre * (2 * (k + 0.5) / width - 1);
            }
        }

        // The wind brings that air ashore.
        var step = ZonalWind(latDeg).u >= 0 ? 1 : -1;
        var keep = Math.Exp(-cellKm / MARITIME_REACH_KM);
        double air = 0;
        for (var k = 0; k < 2 * gridSize; k++) // the first lap only finds the starting value
        {
            var col = step > 0 ? k % gridSize : gridSize - 1 - k % gridSize;
            air = sea[col] ? air * keep + warmth[col] * (1 - keep) : air * keep;
            if (k >= gridSize && !sea[col]) warmth[col] = air;
        }
        var mean = warmth.Average();
        for (var col = 0; col < gridSize; col++) warmth[col] -= mean;
        return warmth;
    }

    /// <summary>Climatological sea-level temperature (C) before greenhouse and albedo changes.</summary>
    public static double SeaLevelTemperature(double latDeg)
    {
        var s = Math.Sin(latDeg * Math.PI / 180);
        return EQUATOR_TEMP - POLE_COOLING * s * s;
    }

    /// <summary>
    /// Three-cell surface wind in m/s, U eastward and V northward: easterly trades (0-30 deg),
    /// westerlies (30-60) and polar easterlies (60-90), each zero at its cell edges.
    /// </summary>
    public static (double u, double v) ZonalWind(double latDeg)
    {
        var absLat = Math.Abs(latDeg);
        var poleward = latDeg >= 0 ? 1 : -1;
        return absLat switch
        {
            <= 30 => Cell(15, -TRADE_WIND, -0.3),
            <= 60 => Cell(45, WESTERLY_WIND, 0.1),
            _ => Cell(75, -POLAR_WIND, -0.2),
        };

        (double, double) Cell(double centre, double peak, double polewardShare)
        {
            var shape = Math.Cos((absLat - centre) * Math.PI / 30);
            return (peak * shape, poleward * polewardShare * Math.Abs(peak) * shape);
        }
    }

    /// <summary>Global warming or cooling (C) from the mean surface albedo; bounded.</summary>
    public static double AlbedoTemperatureChange(double surfaceAlbedo)
    {
        var forcing = -S0 / 4 * SURFACE_ALBEDO_WEIGHT * (surfaceAlbedo - ALBEDO_REFERENCE);
        return Math.Clamp(forcing * WarmingPerWatt, MAX_ALBEDO_COOLING, MAX_ALBEDO_WARMING);
    }

    /// <summary>Area-weighted surface albedo. Ice cover grows smoothly between 0 and -10 C.</summary>
    private double MeanSurfaceAlbedo(SimulationState state)
    {
        double sum = 0, weightSum = 0;
        for (var row = 0; row < gridSize; row++)
        {
            double rowSum = 0;
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
            {
                var ground = state.HeightMap[i] < 0
                    ? ALBEDO_OCEAN
                    : ALBEDO_LAND - VEGETATION_DARKENING * Math.Min(1, state.BiomassMap[i] / VegetationEngine.MAX_BIOMASS);
                var ice = Math.Clamp(-state.TemperatureMap[i] / 10.0, 0, 1);
                rowSum += ground + (ALBEDO_ICE - ground) * ice;
            }
            var w = GridGeometry.RowWeight(row, gridSize);
            sum += w * rowSum;
            weightSum += w * gridSize;
        }
        return sum / weightSum;
    }

    /// <summary>
    /// Apply one pass of 5-point Laplacian heat diffusion to smooth temperature gradients.
    /// Uses ILGPU kernel when a <see cref="GpuComputeService"/> is injected; otherwise
    /// falls back to a thread-safe Parallel.For copy-then-write approach.
    /// </summary>
    private void DiffuseTemperature(float[] temp)
    {
        if (gpu != null)
        {
            try
            {
                gpu.DiffuseTemperature(temp, gridSize, DiffusionAlpha);
                return;
            }
            catch (Exception ex)
            {
                // GPU diffusion failed — fall through to CPU path
                System.Diagnostics.Debug.WriteLine($"[ClimateEngine] GPU diffusion failed: {ex.Message}");
            }
        }

        // CPU path: read-only pass into scratch buffer, write back.
        // Longitude wraps; the poles are edges that no heat crosses.
        var scratch = _diffusionScratch ??= new float[temp.Length];
        var gs = gridSize;
        Parallel.For(0, gs, row =>
        {
            for (var col = 0; col < gs; col++)
            {
                var i     = row * gs + col;
                var up    = Math.Max(row - 1, 0) * gs + col;
                var down  = Math.Min(row + 1, gs - 1) * gs + col;
                var left  = row * gs + (col - 1 + gs) % gs;
                var right = row * gs + (col + 1) % gs;
                var lap   = temp[up] + temp[down] + temp[left] + temp[right] - 4f * temp[i];
                scratch[i] = temp[i] + DiffusionAlpha * lap;
            }
        });
        Array.Copy(scratch, temp, temp.Length);
    }
}

public sealed class ClimateResult
{
    public double MeanTemperature { get; set; }
    public double EquatorialTemperature { get; set; }
    public double CO2Ppm { get; set; }
    /// <summary>Fraction of the planet's area below -5 C.</summary>
    public double IceAlbedoFeedback { get; set; }
    /// <summary>Temperature change (C) applied by the ice-albedo feedback.</summary>
    public double AlbedoTemperatureChange { get; set; }
    public bool SnowballTriggered { get; set; }
    public int IceCells { get; set; }
}

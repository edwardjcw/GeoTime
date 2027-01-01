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
    private const double LAMBDA = 3.0;
    private const double CO2_DOUBLING_FORCING = 3.7; // W/m2
    private const double CO2_REF = 280;
    private const double LAPSE_RATE = 6.5;
    private const double ALBEDO_OCEAN = 0.06;
    private const double ALBEDO_LAND = 0.30;
    private const double ALBEDO_ICE = 0.85;
    private const double SNOWBALL_THRESHOLD = -10;

    // Sea-level temperature profile: equator 28 C, poles -22 C, area mean about 11 C.
    private const double EQUATOR_TEMP = 28;
    private const double POLE_COOLING = 50;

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
        var dT_ghg = co2Ppm > 0 ? LAMBDA * Math.Log(co2Ppm / CO2_REF) / Math.Log(2) : 0;
        var dT_milan = 2 * Math.Sin(timeMa * 2 * Math.PI / 100);
        var alpha = Math.Min(1, deltaMa * 0.5);
        // Uses the ice left by the previous tick, so the feedback acts through time.
        var dT_albedo = AlbedoTemperatureChange(MeanSurfaceAlbedo(state));

        Parallel.For(0, gridSize, row =>
        {
            var latDeg = GridGeometry.RowLatDeg(row, gridSize);
            var T_row = SeaLevelTemperature(latDeg) + dT_ghg + dT_milan + dT_albedo;
            // The circulation is zonal, so the wind is the same for the whole row.
            var (u, v) = ZonalWind(latDeg);
            for (var col = 0; col < gridSize; col++)
            {
                var i = row * gridSize + col;
                var hKm = Math.Max(0, state.HeightMap[i] / 1000.0);
                var T_final = T_row - hKm * LAPSE_RATE;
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
        return Math.Clamp(forcing * LAMBDA / CO2_DOUBLING_FORCING, MAX_ALBEDO_COOLING, MAX_ALBEDO_WARMING);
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

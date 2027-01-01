using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Aeolian and chemical weathering engine.</summary>
public sealed class WeatheringEngine(int gridSize)
{
    private const double CHEM_BASE = 0.005;
    private const double CHEM_TEMP_FACTOR = 0.07;
    private const double CHEM_PRECIP_FACTOR = 0.001;
    private const double CHEM_MIN_TEMP = -10;
    /// <summary>
    /// Long-term mean wind speed (m/s) above which gusts lift sediment. Entrainment needs roughly
    /// 6 m/s, which gusts reach at about half that mean speed.
    /// </summary>
    public const double WIND_THRESHOLD = 3;
    /// <summary>Deflation rate, m/Ma per m/s above the threshold.</summary>
    private const double AEOLIAN_RATE = 0.01;
    private const double LOESS_RATE = 0.005;
    private const double MAX_WEATHERING = 10;
    private const double ARID_PRECIP = 250;
    private const double TROPICAL_TEMP = 20;
    private const double PRODUCT_DENSITY = 0.3;
    private const double LOESS_FRACTION = 0.5;

    private readonly double[] _chemical = new double[gridSize * gridSize];
    private readonly double[] _windborne = new double[gridSize * gridSize];
    private readonly double[] _loess = new double[gridSize * gridSize];

    public static RockType GetWeatheringProduct(RockType parent, double temp, double precip)
    {
        if (temp > TROPICAL_TEMP && precip > 1000) return RockType.SED_LATERITE;
        return precip < ARID_PRECIP ? RockType.SED_CALICHE : RockType.SED_REGOLITH;
    }

    public static double ChemicalWeatheringRate(double temp, double precip)
    {
        if (temp < CHEM_MIN_TEMP) return 0;
        return CHEM_BASE * Math.Exp(CHEM_TEMP_FACTOR * (temp - 15)) * (1 + precip * CHEM_PRECIP_FACTOR);
    }

    /// <param name="swept">Cells whose soil film rivers have just removed or buried.</param>
    public WeatheringResult Tick(double timeMa, double deltaMa, SimulationState state,
        StratigraphyStack strat, Xoshiro256ss rng, bool[]? swept = null)
    {
        // Losses only touch the cell itself, so rows run in parallel.
        Parallel.For(0, gridSize, row =>
        {
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
                Weather(i, timeMa, deltaMa, state, strat, swept?[i] ?? false);
        });

        // Dust lands on neighbouring cells, so that part runs in order.
        double chemW = 0, aeolW = 0, totalDepo = 0;
        var affected = 0;
        for (var i = 0; i < _chemical.Length; i++)
        {
            if (_chemical[i] > 0) { chemW += _chemical[i]; totalDepo += _chemical[i] * PRODUCT_DENSITY; affected++; }
            if (!(_windborne[i] > 0)) continue;
            aeolW += _windborne[i]; affected++;

            double wu = state.WindUMap[i], wv = state.WindVMap[i];
            var windSpeed = Math.Sqrt(wu * wu + wv * wv);
            int row = i / gridSize, col = i % gridSize;
            // U is eastward and V northward; rows count southward.
            var dr = Math.Clamp(row - (int)Math.Round(wv / windSpeed), 0, gridSize - 1);
            var dc = (col + (int)Math.Round(wu / windSpeed) + gridSize) % gridSize;
            var di = dr * gridSize + dc;
            if (di == i) continue;
            var loess = Math.Min(_windborne[i] * LOESS_FRACTION, LOESS_RATE * deltaMa);
            if (!(loess > 0.001)) continue;
            state.HeightMap[di] += (float)loess;
            state.CrustThicknessMap[di] += (float)(loess / 1000);
            totalDepo += loess;
            _loess[di] += loess;
        }

        Parallel.For(0, gridSize, row =>
        {
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
            {
                if (!(_loess[i] > 0)) continue;
                AddBed(strat, i, RockType.SED_LOESS, timeMa, _loess[i]);
                _loess[i] = 0;
            }
        });
        return new WeatheringResult { ChemicalWeathered = chemW, AeolianEroded = aeolW, TotalDeposited = totalDepo, CellsAffected = affected };
    }

    private static void AddBed(StratigraphyStack strat, int cell, RockType rock, double timeMa, double thickness)
    {
        if (SedimentDeposition.TryThicken(strat, cell, rock, timeMa, thickness)) return;
        strat.PushLayer(cell, new StratigraphicLayer
        {
            RockType = rock, AgeDeposited = timeMa, Thickness = thickness,
            Deformation = DeformationType.UNDEFORMED,
        });
    }

    /// <summary>Weathers one cell in place and records what it lost to chemistry and to wind.</summary>
    private void Weather(int i, double timeMa, double deltaMa, SimulationState state, StratigraphyStack strat, bool swept)
    {
        _chemical[i] = 0;
        _windborne[i] = 0;
        if (state.HeightMap[i] <= 0) return;
        double temp = state.TemperatureMap[i], precip = state.PrecipitationMap[i];

        var chemAmt = Math.Min(ChemicalWeatheringRate(temp, precip) * deltaMa, MAX_WEATHERING);
        if (chemAmt > 0.001)
        {
            // The product depends on climate alone, so the parent rock is not looked up.
            var product = GetWeatheringProduct(RockType.IGN_GRANITE, temp, precip);
            var renewed = !swept && SedimentDeposition.TryRenewFilm(strat, i, product, timeMa, chemAmt, chemAmt * PRODUCT_DENSITY);
            var eroded = renewed ? chemAmt : strat.ErodeTop(i, chemAmt);
            if (eroded > 0)
            {
                if (!renewed && !swept) AddBed(strat, i, product, timeMa, eroded * PRODUCT_DENSITY);
                // Without a film to keep the residue, all of it goes, but the height change is the same
                // as the thickness taken off the column.
                var lost = swept ? eroded : eroded * (1 - PRODUCT_DENSITY);
                state.HeightMap[i] -= (float)lost;
                state.CrustThicknessMap[i] -= (float)(lost / 1000);
                _chemical[i] = eroded;
            }
        }

        if (!(precip < ARID_PRECIP)) return;
        double wu = state.WindUMap[i], wv = state.WindVMap[i];
        var excess = Math.Sqrt(wu * wu + wv * wv) - WIND_THRESHOLD;
        var aeolAmt = Math.Min(AEOLIAN_RATE * excess * deltaMa, MAX_WEATHERING);
        if (!(aeolAmt > 0.001)) return;
        _windborne[i] = strat.ErodeTop(i, aeolAmt);
        state.HeightMap[i] -= (float)_windborne[i];
        state.CrustThicknessMap[i] -= (float)(_windborne[i] / 1000);
    }
}

public sealed class WeatheringResult
{
    public double ChemicalWeathered { get; set; }
    public double AeolianEroded { get; set; }
    public double TotalDeposited { get; set; }
    public int CellsAffected { get; set; }
}

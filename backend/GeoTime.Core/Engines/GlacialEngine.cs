using GeoTime.Core.Compute;
using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Glacial extent, ice accumulation/ablation, erosion, moraine deposition.</summary>
public sealed class GlacialEngine(int gridSize, GpuComputeService? gpu = null)
{
    private const double GLACIATION_TEMP = -5;
    /// <summary>Erosion (m/Ma) per metre of ice on flat ground; relief multiplies it.</summary>
    private const double GLACIAL_EROSION_RATE = 0.002;
    private const double RELIEF_EROSION_FACTOR = 0.01;
    private const double MAX_GLACIAL_EROSION = 30;
    /// <summary>Ice sheets flow outward under their own weight, which limits their thickness (m).</summary>
    public const float MAX_ICE_THICKNESS = 3500;
    /// <summary>Loss rate (1/Ma) of cold ice below the equilibrium line, which no longer gains snow.</summary>
    private const double STARVED_ICE_DECAY = 1.0;
    private const double ICE_ACCUMULATION_RATE = 0.5;
    private const double ICE_ABLATION_RATE = 1.0;
    private const double MORAINE_DEPOSITION_RATE = 5;
    private const double MORAINE_FRACTION = 0.5;

    public float[] IceThickness { get; } = new float[gridSize * gridSize];

    /// <summary>Rubble (m) from the latest tick that no moraine kept; rivers carry it on.</summary>
    public float[] MeltwaterLoad { get; } = new float[gridSize * gridSize];

    public void Clear() => Array.Fill(IceThickness, 0f);

    public double ComputeELA(float[] temperatureMap)
    {
        var polarBand = Math.Max(1, (int)(gridSize * 0.15));
        double sum = 0, weight = 0;
        for (var row = 0; row < polarBand; row++)
            AddRow(row);
        for (var row = gridSize - polarBand; row < gridSize; row++)
            AddRow(row);
        var mean = weight > 0 ? sum / weight : 0;
        return Math.Max(0, 3000 + mean * 150);

        void AddRow(int row)
        {
            var w = GridGeometry.RowWeight(row, gridSize);
            for (var col = 0; col < gridSize; col++) sum += w * temperatureMap[row * gridSize + col];
            weight += w * gridSize;
        }
    }

    public GlacialResult Tick(double timeMa, double deltaMa, SimulationState state,
        StratigraphyStack strat, Xoshiro256ss rng)
    {
        var hm = state.HeightMap;
        var tm = state.TemperatureMap;
        var ela = ComputeELA(tm);
        var glaciated = 0; double totalEroded = 0, totalDepo = 0;
        var cc = gridSize * gridSize;
        Span<int> neighborBuffer = stackalloc int[4];

        // ── Phase 1: per-cell ice accumulation/ablation (GPU or CPU) ──────────
        bool gpuIceDone = false;
        if (gpu != null)
        {
            try
            {
                gpu.UpdateIceThickness(IceThickness, hm, tm,
                    (float)ela, (float)deltaMa, (float)GLACIATION_TEMP,
                    (float)ICE_ACCUMULATION_RATE, (float)ICE_ABLATION_RATE);
                gpuIceDone = true;
            }
            catch (Exception ex)
            {
                // GPU ice thickness update failed — fall through to CPU path
                System.Diagnostics.Debug.WriteLine($"[GlacialEngine] GPU ice thickness update failed: {ex.Message}");
            }
        }

        if (!gpuIceDone)
        {
            Parallel.For(0, cc, i =>
            {
                double h = hm[i], temp = tm[i];
                if (h > ela && temp < GLACIATION_TEMP)
                    IceThickness[i] += (float)(ICE_ACCUMULATION_RATE * (GLACIATION_TEMP - temp) * deltaMa);
                else if (IceThickness[i] > 0)
                {
                    IceThickness[i] -= (float)(ICE_ABLATION_RATE * Math.Max(0, temp - GLACIATION_TEMP) * deltaMa);
                    if (IceThickness[i] < 0) IceThickness[i] = 0;
                }
            });
        }

        // ── Phase 2: erosion/moraine (sequential, neighbor-dependent, stays on CPU)
        Array.Clear(MeltwaterLoad);
        var starvedKeep = (float)Math.Exp(-STARVED_ICE_DECAY * deltaMa);
        for (var i = 0; i < cc; i++)
        {
            if (IceThickness[i] <= 0) continue;
            // Bound the ice: none on open sea, a maximum sheet thickness, and slow loss
            // where it is cold but too low to accumulate (ablation alone never removes it).
            if (hm[i] <= 0) IceThickness[i] = 0;
            else if (hm[i] <= ela && tm[i] <= GLACIATION_TEMP) IceThickness[i] *= starvedKeep;
            IceThickness[i] = Math.Min(IceThickness[i], MAX_ICE_THICKNESS);
            if (IceThickness[i] < 0.01f) IceThickness[i] = 0;
            if (IceThickness[i] <= 0) continue;
            glaciated++;

            double maxSlope = 0;
            var neighbors = neighborBuffer[..GridGeometry.Neighbors4(i, gridSize, neighborBuffer)];
            foreach (var n in neighbors)
            {
                double dh = Math.Abs(hm[i] - hm[n]);
                if (dh > maxSlope) maxSlope = dh;
            }

            var erosion = Math.Min(GLACIAL_EROSION_RATE * IceThickness[i] * (1 + maxSlope * RELIEF_EROSION_FACTOR) * deltaMa, MAX_GLACIAL_EROSION);
            erosion = Math.Min(erosion, hm[i]); // do not carve land below sea level
            if (!(erosion > 0.01)) continue;
            var actual = erosion;
            ErosionEngine.Wear(i, actual, state, strat, timeMa);
            totalEroded += actual;
            MeltwaterLoad[i] = (float)actual;

            foreach (var n in neighbors)
            {
                if (!(IceThickness[n] <= 0) || !(hm[n] < hm[i])) continue;
                var moraine = Math.Min(MORAINE_DEPOSITION_RATE * deltaMa, actual * MORAINE_FRACTION);
                if (moraine > 0.01)
                {
                    hm[n] += (float)moraine;
                    state.CrustThicknessMap[n] += (float)(moraine / 1000);
                    // Cells shrink towards the poles, so compare volumes.
                    MeltwaterLoad[i] = (float)Math.Max(0, actual - moraine
                        * GridGeometry.RowWeight(n / gridSize, gridSize) / GridGeometry.RowWeight(i / gridSize, gridSize));
                    totalDepo += moraine;
                    SedimentDeposition.Deposit(strat, n, new StratigraphicLayer
                    {
                        RockType = RockType.SED_TILLITE, AgeDeposited = timeMa,
                        Thickness = moraine, DipAngle = rng.Next() * 5,
                        DipDirection = rng.NextFloat(0, 360), Unconformity = true,
                        Deformation = DeformationType.UNDEFORMED,
                    });
                }
                break;
            }
        }
        return new GlacialResult { GlaciatedCells = glaciated, EquilibriumLineAltitude = ela, TotalEroded = totalEroded, TotalDeposited = totalDepo };
    }
}

public sealed class GlacialResult
{
    public int GlaciatedCells { get; set; }
    public double EquilibriumLineAltitude { get; set; }
    public double TotalEroded { get; set; }
    public double TotalDeposited { get; set; }
}

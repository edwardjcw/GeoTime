using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Glacial extent, ice accumulation/ablation, erosion, moraine deposition.</summary>
public sealed class GlacialEngine(int gridSize)
{
    private const double GLACIATION_TEMP = -5;
    /// <summary>Erosion (m/Ma) per metre of ice on flat ground, where sheets are frozen to their bed; relief multiplies it.</summary>
    private const double GLACIAL_EROSION_RATE = 0.0005;
    private const double RELIEF_EROSION_FACTOR = 0.01;
    private const double MAX_GLACIAL_EROSION = 30;
    /// <summary>Thickest ice (m); deeper down, the Earth's warmth melts it from below.</summary>
    public const float MAX_ICE_THICKNESS = 4500;
    /// <summary>
    /// Ice spreads under its own weight until its surface is a parabola: √(2τ/ρg) m high per √m from the
    /// margin, with a yield stress τ of 100 kPa (Nye, 1957). Sheets reach that within some 10,000
    /// years, so every step finds them there.
    /// </summary>
    private const double ICE_PROFILE = 4.7;
    private const double MORAINE_DEPOSITION_RATE = 5;
    private const double MORAINE_FRACTION = 0.5;

    public float[] IceThickness { get; } = new float[gridSize * gridSize];

    /// <summary>Rubble (m) from the latest tick that no moraine kept; rivers carry it on.</summary>
    public float[] MeltwaterLoad { get; } = new float[gridSize * gridSize];

    public void Clear() => Array.Fill(IceThickness, 0f);

    /// <summary>All ice on land as water, spread over the whole planet (m). The sea is lower by this much.</summary>
    public double MeltedLayerM()
    {
        const double IceDensity = 0.917;
        double sum = 0, weight = 0;
        for (var row = 0; row < gridSize; row++)
        {
            var w = GridGeometry.RowWeight(row, gridSize);
            double ice = 0;
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++) ice += IceThickness[i];
            sum += w * ice;
            weight += w * gridSize;
        }
        return IceDensity * sum / weight;
    }

    /// <summary>
    /// Cover all land that is cold enough to keep its snow, and high enough to lie above the snow line.
    /// Each sheet is as thick as its distance to the margin allows.
    /// </summary>
    private void GrowSheets(SimulationState state, double ela)
    {
        var gs = gridSize;
        var distance = _marginKm;
        for (var i = 0; i < distance.Length; i++)
        {
            var frozen = state.HeightMap[i] > 0 && state.HeightMap[i] >= ela && state.TemperatureMap[i] < GLACIATION_TEMP;
            distance[i] = frozen ? float.MaxValue : 0;
        }
        // Distance to the nearest ground without ice: two sweeps down and up, each looking back at the
        // cells already done. Rows close on themselves, so each is run over twice.
        var northKm = (float)(Math.PI * GridGeometry.EarthRadiusKm / gs);
        for (var sweep = 0; sweep < 2; sweep++)
            for (var r = 0; r < gs; r++)
            {
                var row = sweep == 0 ? r : gs - 1 - r;
                var before = sweep == 0 ? row - 1 : row + 1;
                var eastKm = 2 * northKm * (float)GridGeometry.RowWeight(row, gs);
                var slantKm = MathF.Sqrt(eastKm * eastKm + northKm * northKm);
                int at = row * gs, behind = before * gs;
                var any = false;
                for (var col = 0; col < gs; col++)
                {
                    if (distance[at + col] == 0) continue;
                    any = true;
                    if (before < 0 || before >= gs) continue;
                    var least = Math.Min(distance[behind + col] + northKm, Math.Min(
                        distance[behind + (col == 0 ? gs - 1 : col - 1)], distance[behind + (col == gs - 1 ? 0 : col + 1)]) + slantKm);
                    if (least < distance[at + col]) distance[at + col] = least;
                }
                if (!any) continue;
                var near = float.MaxValue;
                for (var k = 0; k < 2 * gs; k++) distance[at + k % gs] = near = Math.Min(distance[at + k % gs], near + eastKm);
                near = float.MaxValue;
                for (var k = 2 * gs - 1; k >= 0; k--) distance[at + k % gs] = near = Math.Min(distance[at + k % gs], near + eastKm);
            }
        // The margin lies on average half a cell outside the first frozen one.
        Parallel.For(0, distance.Length, i => IceThickness[i] = distance[i] <= 0 ? 0
            : (float)Math.Min(MAX_ICE_THICKNESS, ICE_PROFILE * Math.Sqrt(1000 * Math.Max(1, distance[i] - northKm / 2))));
    }

    private readonly float[] _marginKm = new float[gridSize * gridSize];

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

        GrowSheets(state, ela);

        // ── Erosion and moraines (in order, since cells affect their neighbours) ──
        Array.Clear(MeltwaterLoad);
        for (var i = 0; i < cc; i++)
        {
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

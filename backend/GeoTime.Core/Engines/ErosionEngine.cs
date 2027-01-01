using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Fluvial erosion using D4 steepest-descent flow routing and stream power law.</summary>
public sealed class ErosionEngine(int gridSize)
{
    private const double K_EROSION = 1e-4;
    private const double M_AREA = 0.5;
    private const double N_SLOPE = 1.0;
    private const double MAX_EROSION = 50;
    private const int MIN_RIVER_CELLS = 16;
    private const double DEPOSITION_RATE = 0.3;
    private const double MIN_SLOPE = 1e-6;
    private const double DEPO_SLOPE_THRESHOLD = 0.3;

    /// <summary>
    /// Multiplier applied to K_EROSION for cells identified as river channels
    /// (i.e., RiverChannelMap[i] ≥ <see cref="RiverChannelErodeThreshold"/>).
    /// Enhanced channel erosion deepens river valleys over geological time.
    /// </summary>
    private const double RiverChannelErosionBoost = 3.0;

    /// <summary>
    /// Minimum flow-accumulation value (from
    /// <see cref="SimulationState.RiverChannelMap"/>) for a cell to receive the
    /// river-channel erosion boost.
    /// </summary>
    private const float RiverChannelErodeThreshold = 500f;

    // Scratch buffers, reused between ticks.
    private readonly int[] _downstream = new int[gridSize * gridSize];
    private readonly float[] _slope = new float[gridSize * gridSize];
    private readonly float[] _area = new float[gridSize * gridSize];
    private readonly float[] _sedLoad = new float[gridSize * gridSize];
    private readonly float[] _deposited = new float[gridSize * gridSize];
    private readonly bool[] _needsNewLayer = new bool[gridSize * gridSize];
    private readonly int[] _upstreamLeft = new int[gridSize * gridSize];
    private readonly int[] _order = new int[gridSize * gridSize]; // every cell after all cells upstream of it

    public ErosionResult Tick(double timeMa, double deltaMa, SimulationState state,
        StratigraphyStack strat, Xoshiro256ss rng)
    {
        var cc = gridSize * gridSize;
        var hm = state.HeightMap;
        ComputeFlowGraph(hm);
        OrderDownstream();
        ComputeDrainageArea(hm);

        // ── 1. Cut the land. Cells do not affect each other, so rows run in parallel. ──
        Parallel.For(0, gridSize, row =>
        {
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
            {
                _sedLoad[i] = 0;
                _deposited[i] = 0;
                if (hm[i] < 0) continue; // rivers only cut land
                // Apply a river-channel erosion boost when the cell lies in a recognised
                // river channel (high flow accumulation populated by HydroDetectorService).
                double channelBoost = state.RiverChannelMap[i] >= RiverChannelErodeThreshold
                    ? RiverChannelErosionBoost : 1.0;
                var erode = Math.Min(K_EROSION * channelBoost * Math.Pow(_area[i], M_AREA)
                                               * Math.Pow(_slope[i], N_SLOPE) * deltaMa, MAX_EROSION);
                if (!(erode > 0.01)) continue;
                var actual = (float)strat.ErodeTop(i, erode);
                hm[i] -= actual;
                _sedLoad[i] = actual;
            }
        });

        // ── 2. Carry the sediment downstream, dropping part of it where the slope eases. ──
        double totalEroded = 0, totalDepo = 0;
        var affected = 0;
        var rivers = new List<int>();
        foreach (var load in _sedLoad)
        {
            totalEroded += load;
            if (load > 0) affected++;
        }
        foreach (var i in _order)
        {
            if (_area[i] >= MIN_RIVER_CELLS && hm[i] >= 0) rivers.Add(i);
            if (_sedLoad[i] <= 0) continue;

            var ds = _downstream[i];
            if (ds < 0)
            {
                // Closed depression: fill it, but never above its rim.
                totalDepo += Drop(i, Math.Min(_sedLoad[i], RimHeight(i, hm) - hm[i]), hm);
                continue;
            }
            if (_slope[ds] < _slope[i] * DEPO_SLOPE_THRESHOLD || hm[ds] < 0)
            {
                var dropped = Drop(ds, (float)(_sedLoad[i] * DEPOSITION_RATE), hm);
                _sedLoad[i] -= dropped;
                totalDepo += dropped;
            }
            _sedLoad[ds] += _sedLoad[i];
        }

        // ── 3. Record the deposits as rock. New layers need the RNG, so they go in order. ──
        Parallel.For(0, gridSize, row =>
        {
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
                _needsNewLayer[i] = _deposited[i] > 0
                    && !SedimentDeposition.TryThicken(strat, i, DepositRock(hm[i]), timeMa, _deposited[i]);
        });
        for (var i = 0; i < cc; i++)
        {
            if (!_needsNewLayer[i]) continue;
            strat.PushLayer(i, new StratigraphicLayer
            {
                RockType = DepositRock(hm[i]),
                AgeDeposited = timeMa, Thickness = _deposited[i],
                DipAngle = 1 + rng.Next() * 3,
                DipDirection = rng.NextFloat(0, 360),
                Deformation = DeformationType.UNDEFORMED,
            });
        }

        return new ErosionResult
        {
            TotalEroded = totalEroded, TotalDeposited = totalDepo,
            CellsAffected = affected, RiverCells = rivers,
        };
    }

    private static RockType DepositRock(float height) => height < 0 ? RockType.SED_MUDSTONE : RockType.SED_SANDSTONE;

    private float Drop(int cell, float thickness, float[] hm)
    {
        if (!(thickness > 0.01f)) return 0;
        hm[cell] += thickness;
        _deposited[cell] += thickness;
        return thickness;
    }

    /// <summary>
    /// Lists the cells so that each comes after everything that drains into it. Water only flows to
    /// lower ground, so there are no cycles, and this gives the same result as sorting by height
    /// at a fraction of the cost.
    /// </summary>
    private void OrderDownstream()
    {
        Array.Clear(_upstreamLeft);
        foreach (var ds in _downstream)
            if (ds >= 0) _upstreamLeft[ds]++;

        var count = 0;
        for (var i = 0; i < _order.Length; i++)
        {
            if (_upstreamLeft[i] != 0) continue;
            // Follow the stream until it needs another tributary first.
            for (var cell = i; ;)
            {
                _order[count++] = cell;
                _upstreamLeft[cell] = -1; // listed
                cell = _downstream[cell];
                if (cell < 0 || --_upstreamLeft[cell] != 0) break;
            }
        }
    }

    private float RimHeight(int cell, float[] hm)
    {
        Span<int> neighbors = stackalloc int[4];
        var count = GridGeometry.Neighbors4(cell, gridSize, neighbors);
        var rim = float.MaxValue;
        for (var k = 0; k < count; k++) rim = Math.Min(rim, hm[neighbors[k]]);
        return rim;
    }

    private void ComputeFlowGraph(float[] hm)
    {
        Parallel.For(0, gridSize, row =>
        {
            Span<int> neighbors = stackalloc int[4];
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
            {
                double h = hm[i];
                var bestIdx = -1;
                var bestSlope = MIN_SLOPE;
                var count = GridGeometry.Neighbors4(i, gridSize, neighbors);
                for (var k = 0; k < count; k++)
                {
                    var dh = h - hm[neighbors[k]];
                    if (!(dh > bestSlope)) continue;
                    bestSlope = dh; bestIdx = neighbors[k];
                }
                _downstream[i] = bestIdx;
                _slope[i] = (float)bestSlope;
            }
        });
    }

    /// <summary>
    /// Upstream land cells draining through each cell. Each cell is complete before it passes its
    /// total on.
    /// </summary>
    private void ComputeDrainageArea(float[] hm)
    {
        Array.Fill(_area, 1f);
        foreach (var i in _order)
            if (hm[i] >= 0 && _downstream[i] >= 0) _area[_downstream[i]] += _area[i];
    }

    /// <summary>Drainage area (in cells) for a height map; exposed for tests.</summary>
    public float[] ComputeDrainageAreaFor(float[] heightMap)
    {
        ComputeFlowGraph(heightMap);
        OrderDownstream();
        ComputeDrainageArea(heightMap);
        return (float[])_area.Clone();
    }
}

public sealed class ErosionResult
{
    public double TotalEroded { get; set; }
    public double TotalDeposited { get; set; }
    public int CellsAffected { get; set; }
    public List<int> RiverCells { get; set; } = [];
}

using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>
/// Rivers: cut the land by the stream power law, carry the rubble downstream through lakes to the
/// sea, and build it into plains, deltas and shelves. Erosion thins the crust and deposits thicken
/// it, so worn-down mountains stay down instead of floating back up.
/// </summary>
public sealed class ErosionEngine(int gridSize)
{
    /// <summary>
    /// Cutting rate E (m/Ma) = K × (√discharge area × slope)², lengths in metres. A slope exponent
    /// above 1 fits measured rates worldwide (Harel and others, 2016). It gives hundreds of m/Ma in
    /// high ranges and about 1 m/Ma on flat shields, which is how those survive for billions of years.
    /// </summary>
    /// <remarks>For rock of average strength; <see cref="RockStrength"/> gives each rock's own.</remarks>
    private const double Erodibility = 2e-4 / MeanRockErodibility;
    /// <summary>Mean of <see cref="RockStrength.At"/> over land.</summary>
    private const double MeanRockErodibility = 1.3;
    /// <summary>Runoff (mm/yr) at which a drainage basin counts at its true area; about Earth's mean.</summary>
    private const double ReferenceRunoffMm = 300;
    /// <summary>Largest part of the drop to the next cell that one tick may cut away.</summary>
    private const double MaxCutShare = 0.25;
    private const int MIN_RIVER_CELLS = 16;
    /// <summary>Part of the load a river drops where its slope eases.</summary>
    private const double DEPOSITION_RATE = 0.3;
    private const double DEPO_SLOPE_THRESHOLD = 0.3;
    /// <summary>Part of the load that settles in each lake or sea cell it crosses.</summary>
    private const double StillWaterDeposition = 0.5;
    /// <summary>Fastest growth (m/Ma) of the fan at the end of a river system.</summary>
    private const double MaxFanGrowthMPerMa = 50;
    /// <summary>Waves keep shelves from building up above this height (m).</summary>
    private const float WaveBaseM = -20;
    /// <summary>
    /// Ocean swell dies out over some hundred km of shallow water (Irwin, 1965). Further in than this
    /// from water deeper than <see cref="ShelfEdgeM"/>, rivers outpace the waves and turn sea into land.
    /// </summary>
    private const double SwellReachKm = 300;
    private const float ShelfEdgeM = -200;
    /// <summary>Height (m) of the plain that a delta builds there.</summary>
    private const float DeltaPlainM = 1;
    private const int Levels = 12000; // one-metre steps used to order the land by height

    /// <summary>
    /// Multiplier on <see cref="Erodibility"/> for river channels, i.e. cells whose flow in
    /// <see cref="SimulationState.RiverChannelMap"/> reaches <see cref="RiverChannelErodeThreshold"/>.
    /// </summary>
    private const double RiverChannelErosionBoost = 2.0;
    private const float RiverChannelErodeThreshold = 500f;

    // Scratch buffers, reused between ticks.
    private readonly int[] _downstream = new int[gridSize * gridSize];
    private readonly float[] _slope = new float[gridSize * gridSize]; // metres per metre
    private readonly float[] _dropM = new float[gridSize * gridSize]; // metres to the next cell
    private readonly float[] _area = new float[gridSize * gridSize];
    private readonly float[] _areaKm2 = new float[gridSize * gridSize];
    private readonly float[] _sedLoad = new float[gridSize * gridSize];
    private readonly float[] _cut = new float[gridSize * gridSize];
    private readonly float[] _deposited = new float[gridSize * gridSize];
    private readonly bool[] _needsNewLayer = new bool[gridSize * gridSize];
    private readonly int[] _upstreamLeft = new int[gridSize * gridSize];
    private readonly int[] _order = new int[gridSize * gridSize]; // every cell after all cells upstream of it
    private readonly float[] _water = new float[gridSize * gridSize]; // land height with every lake full
    private readonly int[] _outlet = new int[gridSize * gridSize]; // way to the sea across lakes
    private readonly int[] _nextAtLevel = new int[gridSize * gridSize];
    private readonly int[] _firstAtLevel = new int[Levels];
    private readonly float[] _rowWidth = [.. Enumerable.Range(0, gridSize).Select(r => (float)GridGeometry.RowWeight(r, gridSize))];
    private readonly bool[] _mouth = new bool[gridSize * gridSize]; // sea cells that a river enters
    private readonly bool[] _swell = new bool[gridSize * gridSize]; // within reach of ocean waves
    private readonly bool[] _swept = new bool[gridSize * gridSize];

    /// <summary>Cells where the latest tick cut or buried the surface, so no soil film can lie there.</summary>
    public bool[] Swept => _swept;

    /// <param name="meltwaterLoad">Rubble (m) that glaciers hand over to rivers, per cell.</param>
    public ErosionResult Tick(double timeMa, double deltaMa, SimulationState state,
        StratigraphyStack strat, Xoshiro256ss rng, float[]? meltwaterLoad = null)
    {
        var cc = gridSize * gridSize;
        var hm = state.HeightMap;
        var crust = state.CrustThicknessMap;
        ComputeFlowGraph(hm);
        OrderDownstream();
        ComputeDrainageArea(hm, state);
        Parallel.For(0, cc, i => _swell[i] = hm[i] < ShelfEdgeM);
        GridGeometry.Widen(_swell, gridSize, SwellReachKm);

        // ── 1. Cut the land. Cells do not affect each other, so rows run in parallel. ──
        Parallel.For(0, gridSize, row =>
        {
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
            {
                _sedLoad[i] = meltwaterLoad?[i] ?? 0;
                _deposited[i] = 0;
                _cut[i] = 0;
                _mouth[i] = false;
                if (hm[i] < 0 || _dropM[i] <= 0) continue; // rivers only cut land
                double boost = state.RiverChannelMap[i] >= RiverChannelErodeThreshold
                    ? RiverChannelErosionBoost : 1.0;
                var average = Erodibility * boost * _areaKm2[i] * 1e6 * _slope[i] * _slope[i] * deltaMa;
                if (!(average > 0.0003)) continue; // too little on any rock
                var erode = Math.Min(average * RockStrength.At(strat, i, (RockType)state.RockTypeMap[i]),
                    _dropM[i] * MaxCutShare);
                // Keep the sea out: a river cannot cut below its mouth.
                erode = Math.Min(erode, hm[i]);
                if (!(erode > 0.001)) continue;
                _cut[i] = (float)erode;
                _sedLoad[i] += (float)erode;
            }
        });

        // ── 2. Carry the sediment downstream, dropping part of it where the water slows. ──
        // Loads are volumes: a thickness spreads out or piles up where cells change width.
        double totalEroded = 0, totalDepo = 0, clay = 0;
        var affected = 0;
        var rivers = new List<int>();
        for (var i = 0; i < cc; i++)
        {
            if (_sedLoad[i] <= 0) continue;
            totalEroded += _sedLoad[i];
            affected++;
            _sedLoad[i] *= RowWidth(i);
        }
        foreach (var i in _order)
        {
            if (_area[i] >= MIN_RIVER_CELLS && hm[i] >= 0) rivers.Add(i);
            if (_sedLoad[i] <= 0) continue;

            var width = RowWidth(i);
            var thickness = _sedLoad[i] / width;
            var ds = _downstream[i];
            if (ds >= 0 && hm[i] >= 0 && hm[ds] < 0) _mouth[ds] = true;
            var room = Math.Max(0, (_mouth[i] && !_swell[i] ? DeltaPlainM : WaveBaseM) - hm[i]);
            float drop;
            if (ds < 0) // the bottom of the sea, or of a planet without one
            {
                drop = (float)Math.Min(thickness, MaxFanGrowthMPerMa * deltaMa);
                if (hm[i] < 0) drop = Math.Min(drop, room);
            }
            else if (hm[i] < 0)
                drop = Math.Min(thickness * (float)StillWaterDeposition, room);
            else if (_water[i] > hm[i])
                drop = Math.Min(thickness * (float)StillWaterDeposition, _water[i] - hm[i]);
            else drop = 0;
            if (drop > 0)
            {
                _deposited[i] += drop;
                totalDepo += drop;
                _sedLoad[i] -= drop * width;
            }
            if (ds < 0)
            {
                clay += _sedLoad[i];
                continue;
            }
            // Where the slope eases the river builds a plain, but never a dam.
            if (hm[ds] >= 0 && _slope[ds] < _slope[i] * DEPO_SLOPE_THRESHOLD)
            {
                var dsWidth = RowWidth(ds);
                var plain = Math.Min((float)DEPOSITION_RATE * _sedLoad[i] / dsWidth,
                    Math.Max(0, (hm[i] - hm[ds]) / 2 - _deposited[ds]));
                _deposited[ds] += plain;
                totalDepo += plain;
                _sedLoad[i] -= plain * dsWidth;
            }
            _sedLoad[ds] += _sedLoad[i];
        }

        // ── 3. Apply the changes to the ground and record the deposits as rock. New layers need the RNG, so they go in order. ──
        Parallel.For(0, gridSize, row =>
        {
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
            {
                _needsNewLayer[i] = false;
                // Only the difference reaches the rock column: a bed laid and cut in one tick leaves no trace.
                var net = _deposited[i] -= _cut[i];
                _swept[i] = net != 0;
                if (net < 0) Wear(i, -net, state, strat, timeMa);
                if (net <= 0) continue;
                hm[i] += net;
                crust[i] += net / 1000;
                _needsNewLayer[i] = net > 0.01f
                    && !SedimentDeposition.TryThicken(strat, i, DepositRock(hm[i]), timeMa, net);
            }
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

        totalDepo += SettleClay(clay, timeMa, deltaMa, state, strat);

        return new ErosionResult
        {
            TotalEroded = totalEroded, TotalDeposited = totalDepo,
            CellsAffected = affected, RiverCells = rivers,
        };
    }

    /// <summary>
    /// Spread the finest sediment, which no fan could hold, evenly over the deep sea (or over all
    /// cells of a planet without one). Returns the sum of the thicknesses added.
    /// </summary>
    private double SettleClay(double volume, double timeMa, double deltaMa, SimulationState state, StratigraphyStack strat)
    {
        if (volume <= 0) return 0;
        const float deep = -1000;
        var hm = state.HeightMap;
        double area = 0;
        for (var i = 0; i < hm.Length; i++) if (hm[i] < deep) area += RowWidth(i);
        var anywhere = area <= 0;
        if (anywhere) area = _rowWidth.Sum(w => (double)w) * gridSize;
        var thickness = (float)(volume / area);
        // A tick adds little, so each one records the clay of eight ticks in an eighth of the rock
        // columns, in turn, and leaves the others alone.
        var turn = (int)((long)Math.Floor(timeMa / deltaMa + 0.5) & 7);
        var cells = new int[gridSize];
        Parallel.For(0, gridSize, row =>
        {
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
            {
                if (!anywhere && hm[i] >= deep) continue;
                hm[i] += thickness;
                state.CrustThicknessMap[i] += thickness / 1000;
                cells[row]++;
                if (((i + 3 * row) & 7) != turn || thickness * 8 < 0.01f) continue;
                if (SedimentDeposition.TryThicken(strat, i, DepositRock(hm[i]), timeMa, thickness * 8)) continue;
                strat.PushLayer(i, new StratigraphicLayer
                {
                    RockType = DepositRock(hm[i]), AgeDeposited = timeMa, Thickness = thickness * 8,
                    Deformation = DeformationType.UNDEFORMED,
                });
            }
        });
        return (double)thickness * cells.Sum();
    }

    /// <summary>Take <paramref name="metres"/> of rock off a cell: height, crust and rock column.</summary>
    internal static void Wear(int cell, double metres, SimulationState state, StratigraphyStack strat, double timeMa)
    {
        state.HeightMap[cell] -= (float)metres;
        state.CrustThicknessMap[cell] -= (float)(metres / 1000);
        // Columns are shallower than a mountain's roots: when one is worn through, deeper crust follows.
        if (strat.ErodeTop(cell, metres) < metres * 0.999)
            strat.InitializeBasement(cell, !TectonicEngine.IsContinental(state, cell), timeMa);
    }

    private float RowWidth(int cell) => _rowWidth[cell / gridSize];

    private static RockType DepositRock(float height) => height < 0 ? RockType.SED_MUDSTONE : RockType.SED_SANDSTONE;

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

    /// <summary>
    /// Find where the water in each cell goes next. Land drains to its steepest lower neighbour;
    /// water in a hollow fills it and leaves over the lowest point of the rim, so every river
    /// reaches the sea.
    /// </summary>
    private void ComputeFlowGraph(float[] hm)
    {
        FillLakes(hm);
        var northM = Math.PI * GridGeometry.EarthRadiusKm * 1000 / gridSize;
        Parallel.For(0, gridSize, row =>
        {
            var eastM = 2 * northM * GridGeometry.RowWeight(row, gridSize);
            var diagonalM = Math.Sqrt(northM * northM + eastM * eastM);
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++)
            {
                var land = _outlet[i] != Sea;
                var best = land ? _outlet[i] : -1;
                double bestSlope = 0;
                for (var dr = -1; dr <= 1; dr++)
                {
                    if (row + dr < 0 || row + dr >= gridSize) continue;
                    for (var dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0) continue;
                        var n = (row + dr) * gridSize + (i % gridSize + dc + gridSize) % gridSize;
                        // Comparing full lakes, not their beds, keeps the graph free of loops.
                        if (land ? _water[n] >= _water[i] : _outlet[n] != Sea || hm[n] >= hm[i]) continue;
                        var slope = (hm[i] - hm[n]) / (dr == 0 ? eastM : dc == 0 ? northM : diagonalM);
                        if (!(slope > bestSlope)) continue;
                        bestSlope = slope;
                        best = n;
                    }
                }
                _downstream[i] = best;
                _slope[i] = (float)bestSlope;
                _dropM[i] = bestSlope > 0 ? hm[i] - hm[best] : 0;
            }
        });
    }

    /// <summary>Marks sea cells in <see cref="_outlet"/>.</summary>
    private const int Sea = -2;
    private const int Unvisited = -3;

    /// <summary>
    /// Flood the land from the sea upward ("priority flood"): sets the level each hollow fills to
    /// and the neighbour its water leaves through. Visiting cells in one-metre steps instead of
    /// exact order saves a sorted queue and only affects which way water crosses a flat.
    /// </summary>
    private void FillLakes(float[] hm)
    {
        Array.Fill(_firstAtLevel, -1);
        var lowest = float.MaxValue;
        foreach (var h in hm) lowest = Math.Min(lowest, h);
        var seaLevel = Math.Max(0, MathF.BitIncrement(lowest)); // without a sea, drain to the lowest ground
        var bottom = lowest < 0 ? Sea : -1;
        Parallel.For(0, gridSize, row =>
        {
            for (var col = 0; col < gridSize; col++)
            {
                var i = row * gridSize + col;
                _water[i] = hm[i];
                _outlet[i] = bottom;
                if (hm[i] < seaLevel) continue;
                // Land on the coast drains straight into the sea.
                _outlet[i] = Unvisited;
                for (var r = Math.Max(0, row - 1); r <= Math.Min(gridSize - 1, row + 1) && _outlet[i] == Unvisited; r++)
                    for (var dc = -1; dc <= 1; dc++)
                    {
                        var n = r * gridSize + (col + dc + gridSize) % gridSize;
                        if (!(hm[n] < seaLevel)) continue;
                        _outlet[i] = n;
                        break;
                    }
            }
        });
        for (var i = 0; i < hm.Length; i++)
            if (_outlet[i] >= 0) Enqueue(i);
        for (var level = 0; level < Levels; level++)
            while (_firstAtLevel[level] is >= 0 and var cell)
            {
                _firstAtLevel[level] = _nextAtLevel[cell];
                Spill(cell);
            }

        void Spill(int cell)
        {
            int row = cell / gridSize, col = cell % gridSize;
            for (var dr = -1; dr <= 1; dr++)
            {
                if (row + dr < 0 || row + dr >= gridSize) continue;
                for (var dc = -1; dc <= 1; dc++)
                {
                    var c = col + dc;
                    var n = (row + dr) * gridSize + (c < 0 ? gridSize - 1 : c == gridSize ? 0 : c);
                    if (_outlet[n] != Unvisited) continue;
                    _outlet[n] = cell;
                    _water[n] = Math.Max(hm[n], Math.Max(_water[cell], 0));
                    Enqueue(n);
                }
            }
        }

        void Enqueue(int cell)
        {
            var level = Math.Clamp((int)_water[cell], 0, Levels - 1);
            _nextAtLevel[cell] = _firstAtLevel[level];
            _firstAtLevel[level] = cell;
        }
    }

    /// <summary>Most water (mm/yr) that the air can take up (Turc, 1954).</summary>
    private static double MostEvaporation(double tempC)
    {
        var t = Math.Max(0, tempC);
        return 300 + 25 * t + 0.05 * t * t * t;
    }

    /// <summary>
    /// Water (mm/yr) left to run off after evaporation, from Turc's (1954) annual balance: deserts
    /// shed almost nothing, cold and rainy land most of what falls.
    /// </summary>
    internal static double Runoff(double tempC, double precipMm)
    {
        if (precipMm <= 0) return 0;
        var ratio = precipMm / MostEvaporation(tempC);
        return ratio * ratio < 0.1 ? 0 : precipMm - precipMm / Math.Sqrt(0.9 + ratio * ratio);
    }

    /// <summary>
    /// Upstream land draining through each cell, in cells and as discharge (km² at the reference
    /// runoff). Each cell is complete before it passes its total on.
    /// </summary>
    private void ComputeDrainageArea(float[] hm, SimulationState? climate = null)
    {
        Array.Fill(_area, 1f);
        for (var row = 0; row < gridSize; row++)
            Array.Fill(_areaKm2, (float)GridGeometry.CellAreaKm2(row * gridSize, gridSize), row * gridSize, gridSize);
        if (climate != null)
            Parallel.For(0, _areaKm2.Length, i => _areaKm2[i] *=
                (float)(Runoff(climate.TemperatureMap[i], climate.PrecipitationMap[i]) / ReferenceRunoffMm));
        foreach (var i in _order)
        {
            if (hm[i] < 0 || _downstream[i] < 0) continue;
            _area[_downstream[i]] += _area[i];
            _areaKm2[_downstream[i]] += _areaKm2[i];
        }
    }

    /// <summary>
    /// Rivers and lakes on the current surface. A hollow holds a lake only when at least as much water
    /// flows in as evaporates from it; otherwise it is a dry basin.
    /// </summary>
    public WaterMaps FindWater(SimulationState state)
    {
        const double SecondsPerYear = 3.156e7;
        var hm = state.HeightMap;
        ComputeFlowGraph(hm);
        OrderDownstream();
        ComputeDrainageArea(hm, state);
        var maps = new WaterMaps(new float[hm.Length], new sbyte[hm.Length], new float[hm.Length]);

        // Each lake's area and thirst, summed on the way down to its outlet and handed back up.
        var thirst = new double[hm.Length];
        var holds = new bool[hm.Length];
        foreach (var i in _order)
        {
            if (hm[i] < 0) continue;
            maps.Discharge[i] = (float)(_areaKm2[i] * 1000 * ReferenceRunoffMm / SecondsPerYear);
            if (!(_water[i] > hm[i])) continue;
            thirst[i] += GridGeometry.CellAreaKm2(i, gridSize)
                * (MostEvaporation(state.TemperatureMap[i]) - state.PrecipitationMap[i]) / ReferenceRunoffMm;
            if (SameLake(i)) thirst[_downstream[i]] += thirst[i];
        }
        for (var k = _order.Length - 1; k >= 0; k--)
        {
            var i = _order[k];
            var ds = _downstream[i];
            maps.Downstream[i] = (sbyte)(hm[i] < 0 || ds < 0 ? -1 : Neighbour(i, ds));
            if (hm[i] < 0 || !(_water[i] > hm[i])) continue;
            holds[i] = SameLake(i) ? holds[ds] : _areaKm2[i] >= thirst[i];
            if (holds[i]) maps.LakeDepth[i] = _water[i] - hm[i];
        }
        return maps;

        bool SameLake(int i) => _downstream[i] is >= 0 and var ds && _water[ds] > hm[ds] && _water[ds] == _water[i];

        int Neighbour(int from, int to)
        {
            var dr = to / gridSize - from / gridSize;
            var dc = (to - from) % gridSize;
            if (dc > 1) dc -= gridSize;
            if (dc < -1) dc += gridSize;
            return (dr + 1) * 3 + dc + 1;
        }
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

/// <summary>
/// River discharge (m³/s), the neighbour each land cell drains to (3 per row from the north-west, 0 to 8;
/// -1 for none), and lake depth (m).
/// </summary>
public sealed record WaterMaps(float[] Discharge, sbyte[] Downstream, float[] LakeDepth);

public sealed class ErosionResult
{
    public double TotalEroded { get; set; }
    public double TotalDeposited { get; set; }
    public int CellsAffected { get; set; }
    public List<int> RiverCells { get; set; } = [];
}

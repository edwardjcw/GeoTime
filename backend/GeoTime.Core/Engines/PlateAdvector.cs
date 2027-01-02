using System.Numerics;
using System.Runtime.InteropServices;
using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

/// <summary>
/// Moves rigid plates over the grid without wearing them down.
/// </summary>
/// <remarks>
/// A plate keeps its shape however far it travels. Copying cells to the nearest place again and
/// again does not: each copy is up to half a cell off, and over thousands of steps that shreds a
/// continent that should not change at all. So nothing here builds on an earlier rounding. Each plate
/// has its outline in a frame that turns with it, and each cell knows the true position of the
/// rock it shows; both are only rounded to be drawn.
/// </remarks>
internal sealed class PlateAdvector
{
    private const double TWO_PI = 2 * Math.PI;
    private const ushort None = ushort.MaxValue;

    /// <summary>Crust at least this thick (km) is treated as continental.</summary>
    public const float ContinentalCrustKm = 20f;

    /// <summary>Crust thicker than this (km), such as an island arc, is too buoyant to sink (Cloos, 1993).</summary>
    public const float BuoyantCrustKm = 15f;

    internal sealed class Result
    {
        /// <summary>Per destination cell: the cell its surface rock came from, or −1 for a rift gap.</summary>
        public required int[] SourceOf { get; init; }
        /// <summary>Per destination cell: the best-placed cell overridden there, or −1 when nothing was.</summary>
        public required int[] OverriddenOf { get; init; }
    }

    private readonly int _gs;
    private readonly Vector3[] _centre;
    /// <summary>Exact position of the rock each cell shows.</summary>
    private Vector3[] _rockAt;
    /// <summary>The plate map the outlines describe; <see cref="None"/> where a rift had just opened.</summary>
    private readonly ushort[] _known;
    /// <summary>Rotation of each plate's frame since the frame was made; null for plates without one.</summary>
    private double[]?[] _turn = [];
    /// <summary>Which cells of its own frame each plate covers.</summary>
    private bool[]?[] _covers = [];

    public PlateAdvector(int gridSize)
    {
        _gs = gridSize;
        _centre = new Vector3[gridSize * gridSize];
        Parallel.For(0, _centre.Length, i => _centre[i] = Centre(i, _gs));
        _rockAt = (Vector3[])_centre.Clone();
        _known = new ushort[_centre.Length];
        Array.Fill(_known, None);
    }

    /// <summary>Write the outlines and positions, so a restored planet moves on exactly as this one would.</summary>
    public void Save(BinaryWriter w)
    {
        w.Write(MemoryMarshal.AsBytes<Vector3>(_rockAt));
        w.Write(MemoryMarshal.AsBytes<ushort>(_known));
        w.Write(_turn.Length);
        for (var p = 0; p < _turn.Length; p++)
        {
            w.Write(_turn[p] != null);
            if (_turn[p] == null) continue;
            w.Write(MemoryMarshal.AsBytes<double>(_turn[p]!));
            var bits = new byte[(_known.Length + 7) / 8];
            for (var i = 0; i < _known.Length; i++) if (_covers[p]![i]) bits[i >> 3] |= (byte)(1 << (i & 7));
            w.Write(bits);
        }
    }

    /// <summary>Read what <see cref="Save"/> wrote, on the same grid size.</summary>
    public static PlateAdvector Load(BinaryReader r, int gridSize)
    {
        var a = new PlateAdvector(gridSize);
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(a._rockAt.AsSpan()));
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(a._known.AsSpan()));
        var plates = r.ReadInt32();
        if (plates is < 0 or > ushort.MaxValue) throw new InvalidDataException("Snapshot has an impossible number of plates.");
        a._turn = new double[plates][];
        a._covers = new bool[plates][];
        for (var p = 0; p < plates; p++)
        {
            if (!r.ReadBoolean()) continue;
            a._turn[p] = new double[9];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(a._turn[p].AsSpan()));
            var bits = new byte[(a._known.Length + 7) / 8];
            r.BaseStream.ReadExactly(bits);
            var covers = a._covers[p] = new bool[a._known.Length];
            for (var i = 0; i < covers.Length; i++) covers[i] = (bits[i >> 3] >> (i & 7) & 1) != 0;
        }
        return a;
    }

    /// <summary>Turn every plate about its Euler pole and work out what each cell now shows.</summary>
    /// <param name="angles">Rotation of each plate about its Euler pole, in radians.</param>
    public Result Move(SimulationState state, IReadOnlyList<PlateInfo> plates, double[] angles)
    {
        var cc = state.CellCount;
        var plateMap = state.PlateMap;
        var crust = state.CrustThicknessMap;
        UpdateOutlines(plateMap, plates.Count);

        var active = Enumerable.Range(0, plates.Count).Where(p => _covers[p] != null).ToArray();
        var forward = new double[plates.Count][]; // this step
        var toFrame = new double[plates.Count][];
        var toRock = new double[plates.Count][];
        foreach (var p in active)
        {
            forward[p] = RotationMatrix(plates[p].AngularVelocity, angles[p]);
            _turn[p] = Multiply(forward[p], _turn[p]!);
            toFrame[p] = Transpose(_turn[p]!);
            toRock[p] = Transpose(forward[p]);
        }
        var oceanFloorAge = MeanOceanicRockAge(state, plates.Count);

        var sourceOf = new int[cc];
        var overridden = new int[cc];
        Parallel.For(0, _gs, row =>
        {
            for (var dest = row * _gs; dest < (row + 1) * _gs; dest++)
            {
                int best = -1, loser = -1, coveredBy = -1;
                foreach (var p in active)
                {
                    if (!_covers[p]![CellAt(Turn(toFrame[p], _centre[dest]))]) continue;
                    coveredBy = p;
                    var src = NearestRock(Turn(toRock[p], _centre[dest]), p, plateMap);
                    if (src < 0) continue;
                    if (best < 0) { best = src; continue; }
                    if (Overrides(src, best, dest)) { loser = best; best = src; }
                    else if (loser < 0) loser = src;
                }
                // No plate covers the middle of this cell, but one may still cover part of it.
                if (best < 0)
                    foreach (var p in active)
                        if (FrameCells(dest, p, toFrame[p], covered: true).Any()
                            && NearestRock(Turn(toRock[p], _centre[dest]), p, plateMap) is >= 0 and var src
                            && (best < 0 || Overrides(src, best, dest))) best = src;
                // A sliver too narrow to have been on the map: there is rock here, so no rift opens.
                if (best < 0 && coveredBy >= 0) best = CellAt(Turn(toRock[coveredBy], _centre[dest]));
                sourceOf[dest] = best;
                overridden[dest] = loser;
            }
        });

        var rockAt = new Vector3[cc];
        Parallel.For(0, cc, i =>
        {
            var src = sourceOf[i];
            _known[i] = src < 0 ? None : plateMap[src];
            rockAt[i] = src < 0 ? _centre[i] : Vector3.Normalize(Turn(forward[plateMap[src]], _rockAt[src]));
        });
        _rockAt = rockAt;
        RemoveOverridden(overridden, active, toFrame, plateMap);
        return new Result { SourceOf = sourceOf, OverriddenOf = overridden };

        // Which of two overlapping plates ends up on top. Continents and island arcs are buoyant and
        // always override ocean floor; between two ocean floors the older, denser one sinks; otherwise the
        // plate already in place stays. All plate-level or positional, so margins stay coherent.
        bool Overrides(int challenger, int holder, int dest)
        {
            var c = crust[challenger] >= BuoyantCrustKm;
            var h = crust[holder] >= BuoyantCrustKm;
            if (c != h) return c;
            int cp = plateMap[challenger], hp = plateMap[holder];
            if (!c && oceanFloorAge[cp] != oceanFloorAge[hp]) return oceanFloorAge[cp] > oceanFloorAge[hp];
            return plateMap[dest] == cp;
        }
    }

    /// <summary>
    /// Bring the outlines up to date with cells that changed plate since the last move: floor added
    /// at rifts, and plates that merged, split or lost fragments.
    /// </summary>
    private void UpdateOutlines(ushort[] plateMap, int plateCount)
    {
        if (_turn.Length < plateCount)
        {
            Array.Resize(ref _turn, plateCount);
            Array.Resize(ref _covers, plateCount);
        }
        var had = new bool[plateCount];
        var has = new bool[plateCount];
        for (var i = 0; i < plateMap.Length; i++)
        {
            if (_known[i] < plateCount) had[_known[i]] = true;
            has[plateMap[i]] = true;
        }
        for (var p = 0; p < plateCount; p++)
        {
            if (had[p] && has[p] && _covers[p] != null) continue;
            _turn[p] = has[p] ? [1, 0, 0, 0, 1, 0, 0, 0, 1] : null;
            _covers[p] = has[p] ? new bool[plateMap.Length] : null;
        }

        var toFrame = Array.ConvertAll(_turn, t => t == null ? null : Transpose(t));
        // All removals first: a cell may pass between plates whose outlines touch.
        for (var pass = 0; pass < 2; pass++)
            for (var i = 0; i < plateMap.Length; i++)
            {
                if (_known[i] == plateMap[i]) continue;
                int p = pass == 0 ? _known[i] : plateMap[i];
                if (p >= plateCount || _covers[p] == null) continue;
                foreach (var k in FrameCells(i, p, toFrame[p]!, covered: pass == 0)) _covers[p]![k] = pass == 1;
                if (pass == 1) _covers[p]![CellAt(Turn(toFrame[p]!, _centre[i]))] = true;
            }
        Array.Copy(plateMap, _known, plateMap.Length);
    }

    /// <summary>Cut away the parts of plates that now lie under another plate.</summary>
    private void RemoveOverridden(int[] overridden, int[] active, double[][] toFrame, ushort[] plateBefore)
    {
        var sunk = new List<(int plate, int cell)>[16];
        Parallel.For(0, sunk.Length, block =>
        {
            var list = sunk[block] = [];
            for (var i = (int)((long)block * overridden.Length / sunk.Length); i < (int)((long)(block + 1) * overridden.Length / sunk.Length); i++)
            {
                if (overridden[i] < 0) continue;
                int top = _known[i];
                foreach (var p in active)
                {
                    if (p == top) continue;
                    foreach (var k in FrameCells(i, p, toFrame[p], covered: true))
                        if (_covers[top]![CellAt(Turn(toFrame[top], Turn(_turn[p]!, _centre[k])))]) list.Add((p, k));
                }
            }
        });
        foreach (var list in sunk) foreach (var (p, k) in list) _covers[p]![k] = false;
    }

    /// <summary>Cells of a plate's frame whose middle lies in the given cell of the map.</summary>
    private IEnumerable<int> FrameCells(int cell, int plate, double[] toFrame, bool covered)
    {
        var covers = _covers[plate]!;
        var turn = _turn[plate]!;
        var at = CellAt(Turn(toFrame, _centre[cell]));
        int row = at / _gs, col = at % _gs;
        for (var r = Math.Max(0, row - 1); r <= Math.Min(_gs - 1, row + 1); r++)
        {
            // Frame cells get narrow towards the frame's own poles.
            var reach = Math.Min(_gs / 2 - 1, (int)Math.Ceiling(GridGeometry.RowWeight(cell / _gs, _gs) / GridGeometry.RowWeight(r, _gs)));
            for (var dc = -reach; dc <= reach; dc++)
            {
                var k = r * _gs + (col + dc + _gs) % _gs;
                if (covers[k] == covered && CellAt(Turn(turn, _centre[k])) == cell) yield return k;
            }
        }
    }

    /// <summary>The cell showing the rock of this plate nearest to a point, or −1 when there is none close by.</summary>
    private int NearestRock(Vector3 point, int plate, ushort[] plateMap)
    {
        var at = CellAt(point);
        // The cell itself first: where neighbours show the same rock, each keeps what has happened to it.
        var best = plateMap[at] == plate ? at : -1;
        var nearest = best < 0 ? float.MaxValue : (_rockAt[at] - point).LengthSquared();
        int row = at / _gs, col = at % _gs;
        for (var r = Math.Max(0, row - 1); r <= Math.Min(_gs - 1, row + 1); r++)
            for (var dc = -1; dc <= 1; dc++)
            {
                var i = r * _gs + (col + dc + _gs) % _gs;
                if (plateMap[i] != plate) continue;
                var d = (_rockAt[i] - point).LengthSquared();
                if (d < nearest) { nearest = d; best = i; }
            }
        return best;
    }

    private static Vector3 Centre(int i, int gs)
    {
        double lat = Math.PI / 2 - (i / gs + 0.5) / gs * Math.PI, lon = (i % gs + 0.5) / gs * TWO_PI - Math.PI;
        return new((float)(Math.Cos(lat) * Math.Cos(lon)), (float)(Math.Cos(lat) * Math.Sin(lon)), (float)Math.Sin(lat));
    }

    private int CellAt(Vector3 v)
    {
        var row = (int)Math.Floor((Math.PI / 2 - Math.Asin(Math.Clamp(v.Z, -1, 1))) / Math.PI * _gs);
        var col = (int)Math.Floor((Math.Atan2(v.Y, v.X) + Math.PI) / TWO_PI * _gs);
        return Math.Clamp(row, 0, _gs - 1) * _gs + (col % _gs + _gs) % _gs;
    }

    private static Vector3 Turn(double[] m, Vector3 v) => new(
        (float)(m[0] * v.X + m[1] * v.Y + m[2] * v.Z),
        (float)(m[3] * v.X + m[4] * v.Y + m[5] * v.Z),
        (float)(m[6] * v.X + m[7] * v.Y + m[8] * v.Z));

    private static double[] Transpose(double[] m) => [m[0], m[3], m[6], m[1], m[4], m[7], m[2], m[5], m[8]];

    private static double[] Multiply(double[] a, double[] b)
    {
        var c = new double[9];
        for (var r = 0; r < 3; r++)
            for (var k = 0; k < 3; k++)
                c[3 * r + k] = a[3 * r] * b[k] + a[3 * r + 1] * b[3 + k] + a[3 * r + 2] * b[6 + k];
        return c;
    }

    private static double[] RotationMatrix(AngularVelocity pole, double angle)
    {
        double lat = pole.Lat * Math.PI / 180, lon = pole.Lon * Math.PI / 180;
        double kx = Math.Cos(lat) * Math.Cos(lon), ky = Math.Cos(lat) * Math.Sin(lon), kz = Math.Sin(lat);
        double c = Math.Cos(angle), s = Math.Sin(angle), t = 1 - c;
        return
        [
            t * kx * kx + c,      t * kx * ky - s * kz, t * kx * kz + s * ky,
            t * kx * ky + s * kz, t * ky * ky + c,      t * ky * kz - s * kx,
            t * kx * kz - s * ky, t * ky * kz + s * kx, t * kz * kz + c,
        ];
    }

    /// <summary>Mean deposition time (Ma, larger = younger) of each plate's oceanic crust.</summary>
    private static double[] MeanOceanicRockAge(SimulationState state, int plateCount)
    {
        var sum = new double[plateCount];
        var n = new int[plateCount];
        for (var i = 0; i < state.CellCount; i++)
        {
            int p = state.PlateMap[i];
            if (p >= plateCount || state.CrustThicknessMap[i] >= ContinentalCrustKm) continue;
            sum[p] += state.RockAgeMap[i];
            n[p]++;
        }
        for (var p = 0; p < plateCount; p++) if (n[p] > 0) sum[p] /= n[p];
        return sum;
    }
}

using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

internal readonly record struct Vector3D(double X, double Y, double Z)
{
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public static double Dot(Vector3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vector3D Cross(Vector3D a, Vector3D b)
        => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static Vector3D operator +(Vector3D a, Vector3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3D operator -(Vector3D a, Vector3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3D operator *(Vector3D a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static Vector3D operator /(Vector3D a, double k) => a * (1 / k);
}

/// <summary>
/// The forces that move plates (Forsyth and Uyeda, 1975). Plates are carried mostly by their own
/// sinking edges: old, cold floor pulls hardest. Ridges push gently, a sinking slab also draws in
/// the plate above it, and the mantle drags on the whole base, more so under continents. Inertia
/// is negligible, so the forces on a plate balance and set its rotation directly.
/// </summary>
internal static class PlateForces
{
    /// <summary>Pull per unit length of trench for floor 100 Ma old; other forces are relative to it.</summary>
    private const double SlabPull = 1.0;
    /// <summary>Floor older than this (Ma) is as thick and heavy as it will get.</summary>
    private const double SlabPullMaxAgeMa = 140;
    private const double RidgePush = 0.1;
    /// <summary>
    /// Pull of the same slab on the plate above it. Flow around sinking slabs supplies about 40% of
    /// all the force on today's plates (Conrad and Lithgow-Bertelloni, 2002).
    /// </summary>
    private const double SlabSuction = 0.65;
    /// <summary>
    /// Drag per unit area and speed (°/Ma), set so that a plate like the Pacific, pulled along a
    /// third of its edge, moves at 0.6-0.9°/Ma.
    /// </summary>
    private const double OceanDrag = 1.6;
    private const double ContinentDrag = 3.2;

    /// <summary>
    /// The rotation (°/Ma as a vector along its pole) at which each plate's forces balance, or null
    /// for plates that nothing pulls or pushes.
    /// </summary>
    public static Vector3D?[] BalancedRotations(SimulationState state, int plateCount,
        List<BoundaryCell> boundaries, double timeMa)
    {
        var gs = state.GridSize;
        var torque = new Vector3D[plateCount];
        var driven = new bool[plateCount];
        foreach (var b in boundaries)
        {
            if (b.Type == BoundaryType.TRANSFORM || b.NeighborIndex < 0) continue;
            var here = Position(b.CellIndex, gs);
            var outward = Position(b.NeighborIndex, gs) - here;
            // Length of boundary this cell stands for, in planet radii.
            var eastWest = b.NeighborIndex / gs == b.CellIndex / gs;
            var width = Math.PI / gs * (eastWest ? 1 : 2 * GridGeometry.RowWeight(b.CellIndex / gs, gs));
            outward = outward / Math.Max(outward.Length, 1e-12);
            double force;
            if (b.Type == BoundaryType.DIVERGENT)
                force = TectonicEngine.IsContinental(state, b.CellIndex) ? 0 : -RidgePush;
            else if (TectonicEngine.IsSubducting(state, b))
                force = SlabPull * Weight(b.CellIndex);
            else if (!TectonicEngine.IsContinental(state, b.NeighborIndex))
                force = SlabSuction * Weight(b.NeighborIndex);
            else force = 0; // colliding continents: see BrakeCollision
            if (force == 0) continue;
            torque[b.Plate1] += Vector3D.Cross(here, outward) * (force * width);
            driven[b.Plate1] = true;
        }

        // Floor grows heavier with the square root of its age.
        double Weight(int cell) => Math.Sqrt(Math.Clamp(timeMa - state.RockAgeMap[cell], 0, SlabPullMaxAgeMa) / 100);

        // Drag tensor of each plate: the integral of (1 − r rᵀ) × drag over its area.
        var drag = new double[plateCount, 6];
        // Rows are summed in order, so the result does not depend on how threads were scheduled.
        var rows = new double[gs][,];
        Parallel.For(0, gs, row =>
        {
            var local = rows[row] = new double[plateCount, 6];
            var area = 2 * Math.PI * Math.PI / ((double)gs * gs) * GridGeometry.RowWeight(row, gs);
            for (var i = row * gs; i < (row + 1) * gs; i++)
            {
                int p = state.PlateMap[i];
                if (p >= plateCount || !driven[p]) continue;
                var r = Position(i, gs);
                var d = area * (TectonicEngine.IsContinental(state, i) ? ContinentDrag : OceanDrag);
                local[p, 0] += d * (1 - r.X * r.X);
                local[p, 1] += d * (1 - r.Y * r.Y);
                local[p, 2] += d * (1 - r.Z * r.Z);
                local[p, 3] -= d * r.X * r.Y;
                local[p, 4] -= d * r.X * r.Z;
                local[p, 5] -= d * r.Y * r.Z;
            }
        });
        foreach (var local in rows)
            for (var p = 0; p < plateCount; p++)
                for (var k = 0; k < 6; k++) drag[p, k] += local[p, k];

        var result = new Vector3D?[plateCount];
        for (var p = 0; p < plateCount; p++)
            if (driven[p]) result[p] = Solve(drag, p, torque[p]);
        return result;
    }

    private static Vector3D? Solve(double[,] m, int p, Vector3D t)
    {
        double xx = m[p, 0], yy = m[p, 1], zz = m[p, 2], xy = m[p, 3], xz = m[p, 4], yz = m[p, 5];
        Vector3D a = new(xx, xy, xz), b = new(xy, yy, yz), c = new(xz, yz, zz);
        var det = Vector3D.Dot(a, Vector3D.Cross(b, c));
        if (!(Math.Abs(det) > 1e-12)) return null;
        return (Vector3D.Cross(b, c) * t.X + Vector3D.Cross(c, a) * t.Y + Vector3D.Cross(a, b) * t.Z) / det;
    }

    private static Vector3D Position(int cell, int gs)
    {
        double lat = GridGeometry.RowLatDeg(cell / gs, gs) * Math.PI / 180,
               lon = GridGeometry.ColLonDeg(cell % gs, gs) * Math.PI / 180;
        return new(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
    }
}

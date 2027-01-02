using GeoTime.Core.Models;

namespace GeoTime.Core.Proc;

/// <summary>
/// Reconciles antimeridian neighbors (column 0 vs column gs-1) so the periodic
/// longitude wrap does not leave a hard HeightMap / plate cliff at the UV seam.
/// </summary>
/// <remarks>
/// Strategy (per row):
/// <list type="bullet">
/// <item>Different plate IDs: leave both cells unchanged (preserve intentional
/// subduction / rift trenches that happen to sit on the antimeridian).</item>
/// <item>Same plate, shelf next to ocean crust: leave both unchanged.</item>
/// <item>Same plate, otherwise both land or both ocean: average height and crust thickness;
/// unify rock age; keep rock type / terrane from the higher-|height| cell when they differ.</item>
/// <item>Same plate, land/ocean cliff: prefer land continuity — copy height and
/// crust/rock/terrane attributes from the land cell onto the ocean cell.</item>
/// </list>
/// Used only on freshly generated terrain. Once plates move, columns 0 and gs-1 are neighbours like
/// any other pair; syncing them every tick copies land into the sea whenever a coast drifts past.
/// Climate temperature is not written here; it follows HeightMap on the next climate tick.
/// </remarks>
public static class GridSeamSync
{
    /// <summary>Sea-level threshold separating land from ocean (metres).</summary>
    public const float SeaLevelM = 0f;

    /// <summary>
    /// Soften antimeridian seam pairs on <paramref name="state"/> in place.
    /// </summary>
    public static void SyncAntimeridian(SimulationState state)
    {
        var gs = state.GridSize;
        if (gs < 2) return;

        var lastCol = gs - 1;
        for (var row = 0; row < gs; row++)
        {
            var i0 = row * gs;
            var i1 = row * gs + lastCol;
            ReconcilePair(state, i0, i1);
        }
    }

    private static void ReconcilePair(SimulationState state, int a, int b)
    {
        if (state.PlateMap[a] != state.PlateMap[b])
            return;

        var ha = state.HeightMap[a];
        var hb = state.HeightMap[b];
        var landA = ha > SeaLevelM;
        var landB = hb > SeaLevelM;

        if (landA == landB)
        {
            // A shelf ending at deep sea is a real edge: averaging would mix two kinds of crust.
            if (Engines.TectonicEngine.IsContinental(state, a) != Engines.TectonicEngine.IsContinental(state, b)) return;
            AverageSameDomain(state, a, b);
            return;
        }

        // Same plate, land/ocean cliff → prefer land continuity.
        var land = landA ? a : b;
        var ocean = landA ? b : a;
        if (TouchesOtherPlate(state, ocean) && !TouchesOtherPlate(state, land))
        {
            // The sea is a plate margin and must stay one, so the coast steps back instead.
            CopyColumn(state, ocean, land);
            return;
        }
        CopyColumn(state, land, ocean);
    }

    private static bool TouchesOtherPlate(SimulationState state, int cell)
    {
        var plate = state.PlateMap[cell];
        foreach (var ni in Engines.BoundaryClassifier.GetNeighborIndices(
                     cell / state.GridSize, cell % state.GridSize, state.GridSize))
            if (state.PlateMap[ni] != plate) return true;
        return false;
    }

    private static void AverageSameDomain(SimulationState state, int a, int b)
    {
        // Capture donor before averaging heights (both become equal afterward).
        var donor = Math.Abs(state.HeightMap[a]) >= Math.Abs(state.HeightMap[b]) ? a : b;

        var avgH = 0.5f * (state.HeightMap[a] + state.HeightMap[b]);
        state.HeightMap[a] = avgH;
        state.HeightMap[b] = avgH;

        var avgCrust = 0.5f * (state.CrustThicknessMap[a] + state.CrustThicknessMap[b]);
        state.CrustThicknessMap[a] = avgCrust;
        state.CrustThicknessMap[b] = avgCrust;

        var avgAge = 0.5f * (state.RockAgeMap[a] + state.RockAgeMap[b]);
        state.RockAgeMap[a] = avgAge;
        state.RockAgeMap[b] = avgAge;

        if (state.RockTypeMap[a] != state.RockTypeMap[b])
        {
            state.RockTypeMap[a] = state.RockTypeMap[donor];
            state.RockTypeMap[b] = state.RockTypeMap[donor];
        }

        if (state.TerraneMap[a] != state.TerraneMap[b])
        {
            // Prefer non-zero terrane when one side has provenance.
            var terrane = state.TerraneMap[a] != 0 ? state.TerraneMap[a]
                : state.TerraneMap[b] != 0 ? state.TerraneMap[b]
                : state.TerraneMap[donor];
            state.TerraneMap[a] = terrane;
            state.TerraneMap[b] = terrane;
        }
    }

    private static void CopyColumn(SimulationState state, int from, int to)
    {
        state.HeightMap[to] = state.HeightMap[from];
        state.CrustThicknessMap[to] = state.CrustThicknessMap[from];
        state.RockTypeMap[to] = state.RockTypeMap[from];
        state.RockAgeMap[to] = state.RockAgeMap[from];
        state.TerraneMap[to] = state.TerraneMap[from];
        // PlateMap already matches; SutureMap left alone (weld markers are intentional).
    }
}

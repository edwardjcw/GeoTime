using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

/// <summary>
/// Adds slow, continuous deposits to a column. Each surface engine deposits on every sub-tick, so
/// pushing a new layer each time would fill the 64-layer budget with millimetre films and squeeze
/// out the real geology. A deposit that continues a recent bed of the same rock thickens that bed.
/// </summary>
internal static class SedimentDeposition
{
    /// <summary>Longest time span (Ma) that one accumulating bed represents.</summary>
    private const double MaxBedDurationMa = 25;

    /// <summary>How many beds to look through, so interbedded deposits still merge.</summary>
    private const int MaxBedsSearched = 4;

    /// <summary>
    /// Adds to a recent bed of the same rock if there is one. Returns false if a new layer is needed.
    /// Safe to call in parallel for different cells.
    /// </summary>
    public static bool TryThicken(StratigraphyStack strat, int cell, RockType rock, double ageDeposited, double thickness)
        => strat.Access(cell, (rock, ageDeposited, thickness),
            static (layers, a) => TryThicken(layers, a.rock, a.ageDeposited, a.thickness));

    private static bool TryThicken(List<StratigraphicLayer> layers, RockType rock, double ageDeposited, double thickness)
    {
        for (var k = layers.Count - 1; k >= Math.Max(0, layers.Count - MaxBedsSearched); k--)
        {
            var bed = layers[k];
            if (bed.EventType != LayerEventType.Normal) break; // never merge across an event horizon
            if (bed.RockType != rock || bed.Deformation != DeformationType.UNDEFORMED) continue;
            var span = ageDeposited - bed.AgeDeposited;
            if (span < 0 || span > MaxBedDurationMa) continue;
            bed.Thickness += thickness;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Weathers through a thin film of <paramref name="product"/> into the rock below and leaves a
    /// new film, without removing and re-creating the layer. Most land has such a film, so this
    /// saves an allocation per cell on every sub-tick. Returns false if the column is not in that state.
    /// </summary>
    public static bool TryRenewFilm(StratigraphyStack strat, int cell, RockType product, double timeMa,
        double weathered, double filmThickness)
        => strat.Access(cell, (product, timeMa, weathered, filmThickness),
            static (layers, a) => TryRenewFilm(layers, a.product, a.timeMa, a.weathered, a.filmThickness));

    private static bool TryRenewFilm(List<StratigraphicLayer> layers, RockType product, double timeMa,
        double weathered, double filmThickness)
    {
        if (layers.Count < 2) return false;
        StratigraphicLayer film = layers[^1], rock = layers[^2];
        var fromRock = weathered - film.Thickness;
        if (film.RockType != product || film.EventType != LayerEventType.Normal
            || film.Deformation != DeformationType.UNDEFORMED
            || timeMa - film.AgeDeposited is < 0 or > MaxBedDurationMa
            || fromRock < 0 || fromRock >= rock.Thickness) return false;
        rock.Thickness -= fromRock;
        film.Thickness = filmThickness;
        return true;
    }

    public static void Deposit(StratigraphyStack strat, int cell, StratigraphicLayer layer)
    {
        if (layer.Deformation != DeformationType.UNDEFORMED
            || !TryThicken(strat, cell, layer.RockType, layer.AgeDeposited, layer.Thickness))
            strat.PushLayer(cell, layer);
    }
}

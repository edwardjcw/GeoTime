using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

/// <summary>
/// How readily rock wears away, against granite, from hillslopes worldwide (Moosdorf, Cohen and von
/// Hagke, 2018). Basins of soft beds wear down while old hard shields stand.
/// </summary>
public static class RockStrength
{
    /// <summary>Beds thinner than this (m) in all do not hold a river up.</summary>
    private const double CoverM = 20;

    public static double Erodibility(RockType rock) => rock switch
    {
        RockType.SED_LOESS or RockType.SED_REGOLITH or RockType.SED_LATERITE or RockType.SED_PEAT => 3.2,
        RockType.SED_LIMESTONE or RockType.SED_DOLOSTONE or RockType.SED_CHALK or RockType.SED_CHERT
            or RockType.SED_CALICHE => 1.0,
        >= RockType.SED_SANDSTONE and <= RockType.SED_OIL_SHALE => 1.5,
        RockType.IGN_BASALT or RockType.IGN_PILLOW_BASALT or RockType.IGN_KOMATIITE => 1.4,
        RockType.IGN_GABBRO or RockType.IGN_PERIDOTITE => 1.5,
        RockType.IGN_RHYOLITE or RockType.IGN_ANDESITE or RockType.IGN_DACITE => 1.1,
        RockType.IGN_TUFF or RockType.IGN_PUMICE or RockType.IGN_PYROCLASTIC => 2.0,
        _ => 1.0, // granite, gneiss and other hard rock
    };

    /// <summary>The rock a river cuts at a cell: the uppermost bed, past any skin of soil or ash.</summary>
    public static RockType Outcrop(StratigraphyStack strat, int cell, RockType basement)
        => strat.Access(cell, basement, static (layers, basement) =>
        {
            double above = 0;
            for (var k = layers.Count - 1; k >= 0; k--)
            {
                above += layers[k].Thickness;
                if (above >= CoverM) return layers[k].RockType;
            }
            return basement;
        });

    /// <summary>Erodibility of a cell's surface.</summary>
    public static double At(StratigraphyStack strat, int cell, RockType basement)
        => Erodibility(Outcrop(strat, cell, basement));
}

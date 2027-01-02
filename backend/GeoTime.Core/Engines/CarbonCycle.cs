using GeoTime.Core.Kernel;
using GeoTime.Core.Models;

namespace GeoTime.Core.Engines;

/// <summary>
/// The thermostat of a rocky planet. Volcanoes give out CO₂; rain and warmth dissolve rock, which takes
/// it back. A colder planet dissolves less rock, so CO₂ builds up until it is warm enough again (Walker,
/// Hays and Kasting, 1981). Sinks are counted in units of today's outgassing on Earth.
/// </summary>
public static class CarbonCycle
{
    /// <summary>CO₂ (bar) before industry, at which the sinks below are defined.</summary>
    private const double ReferenceCo2 = 280e-6;
    /// <summary>
    /// CO₂ (bar) that today's volcanoes would add in a Ma if no rock dissolved. A frozen planet gathers
    /// the 0.1 bar it takes to thaw in about ten Ma (Hoffman and others, 1998).
    /// </summary>
    private const double SupplyBarPerMa = 0.01;

    /// <summary>Outgassing beyond today's, as a multiple, when the planet was new and hot, and how fast it fades.</summary>
    private const double EarlyExcess = 3;
    public const double CoolingMa = 1500;

    // Constants of both sinks lie in the ranges that Krissansen-Totton and others (2018) tested.
    /// <summary>Share of today's sink that is rock on land; the rest, 2-11%, is the sea floor.</summary>
    private const double LandShare = 0.93;
    private const double LandCo2Exponent = 0.3;
    /// <summary>Warming (°C) that makes rock on land dissolve e times faster.</summary>
    private const double WarmingPerFold = 14;
    /// <summary>CO₂ reaches the rock under the sea only by making its water more acid.</summary>
    private const double SeaFloorCo2Exponent = 0.15;
    /// <summary>The same warming for sea-floor basalt, from an activation energy of 80 kJ/mol.</summary>
    private const double SeaFloorWarmingPerFold = 8.4;
    /// <summary>A hotter planet gives out more gas and also spreads faster, which offers fresh basalt.</summary>
    private const double SpreadingExponent = 0.67;
    private const double ReferenceTemp = 15;
    /// <summary>Share of today's land surface that is land, which gives a land sink of 1.</summary>
    public const double ReferenceLand = 0.29;
    private const double ReferenceRunoffMm = 300;
    /// <summary>Speed of weathering without roots and soil acids, against that under forest: 0.1 to 1, unsettled.</summary>
    private const double BareWeathering = 0.5;
    /// <summary>Plants (kg/m²) that bring it up to speed.</summary>
    private const double RootedBiomass = 5;

    public const double MinCo2 = 1e-5, MaxCo2 = 2;

    /// <summary>CO₂ from volcanoes at a time, against today's.</summary>
    public static double Supply(double timeMa)
        => 1 + EarlyExcess * Math.Exp(-(timeMa - SimClock.INITIAL_TIME) / CoolingMa);

    /// <summary>How fast the rock of one land cell dissolves, against warm, wet, forested land.</summary>
    public static double RockWeathering(double tempC, double precipMm, double biomass)
        => Math.Pow(ErosionEngine.Runoff(tempC, precipMm) / ReferenceRunoffMm, 0.65)
           * Math.Exp((tempC - ReferenceTemp) / WarmingPerFold)
           * (BareWeathering + (1 - BareWeathering) * Math.Min(1, biomass / RootedBiomass));

    /// <summary>The land sink of a planet whose cells average <paramref name="meanRockWeathering"/> over land and sea.</summary>
    public static double LandSink(double meanRockWeathering) => meanRockWeathering / ReferenceLand;

    /// <summary>
    /// CO₂ (bar) after a step. The new level counts with the warming it brings, which keeps long steps
    /// from swinging past the balance.
    /// </summary>
    /// <param name="supply">Outgassing against today's.</param>
    /// <param name="landSink">From <see cref="LandSink"/>, at the present temperatures.</param>
    /// <param name="ch4">Methane in the air, whose haze thins when CO₂ builds up.</param>
    /// <param name="climateCo2">CO₂ that the present temperatures belong to, when that is not <paramref name="co2"/>.</param>
    public static double Step(double co2, double supply, double landSink, double meanTempC, double deltaMa,
        double? climateCo2 = null, double ch4 = 0)
    {
        co2 = Math.Clamp(co2, MinCo2, MaxCo2);
        var warmthNow = Warmth(climateCo2 ?? co2);
        var spreading = Math.Pow(Math.Max(0, supply), SpreadingExponent);
        double low = Math.Log(MinCo2), high = Math.Log(MaxCo2);
        for (var i = 0; i < 40; i++)
        {
            var middle = (low + high) / 2;
            var next = Math.Exp(middle);
            var warming = (Warmth(next) - warmthNow) * ClimateEngine.WarmingPerWatt;
            var excess = (next - co2) / (SupplyBarPerMa * deltaMa) + Sink(next, landSink, spreading, meanTempC, warming) - supply;
            if (excess > 0) high = middle; else low = middle;
        }
        return Math.Exp((low + high) / 2);

        double Warmth(double x) => ClimateEngine.Co2Forcing(x) + ClimateEngine.HazeForcing(x, ch4);
    }

    /// <summary>CO₂ (bar) of a new planet that has had time to find its balance.</summary>
    public static double Balanced(double timeMa, double landFraction)
    {
        var temp = ReferenceTemp;
        var co2 = ReferenceCo2;
        // Temperature and CO₂ in turn, half a step at a time.
        for (var i = 0; i < 60; i++)
        {
            var target = ClimateEngine.MeanSeaLevelTemperature + ClimateEngine.GlobalWarming(timeMa, co2, 0);
            temp += (target - temp) / 2;
            var land = LandSink(landFraction * RockWeathering(temp, 1000, 0));
            co2 = Step(co2, Supply(timeMa), land, temp, 1);
        }
        return co2;
    }

    private static double Sink(double co2, double landSink, double spreading, double meanTempC, double warming)
    {
        var ratio = co2 / ReferenceCo2;
        return LandShare * landSink * Math.Pow(ratio, LandCo2Exponent) * Math.Exp(warming / WarmingPerFold)
             + (1 - LandShare) * spreading * Math.Pow(ratio, SeaFloorCo2Exponent)
               * Math.Exp((meanTempC + warming - ReferenceTemp) / SeaFloorWarmingPerFold);
    }
}

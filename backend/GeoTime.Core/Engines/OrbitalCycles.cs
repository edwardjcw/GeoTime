namespace GeoTime.Core.Engines;

/// <summary>
/// The slow wobbles of an orbit and a spin axis that make summers warmer and cooler (Milankovitch, 1941).
/// They last 0.02 to 0.4 Ma. The strongest terms follow Laskar and others (2004). Beyond 50 Ma their timing
/// is unknowable, since the planets' orbits are chaotic; their size and rhythm are not.
/// </summary>
public static class OrbitalCycles
{
    private const double ArcsecPerTurn = 1296000;
    /// <summary>Turning of the spin axis today (arcseconds a year), and the Moon's part in it; the Sun does the rest.</summary>
    private const double AxisRate = 50.5, MoonShare = 0.69;
    /// <summary>Slow turning of the orbit itself and of its plane, which adds to and takes from that of the axis.</summary>
    private const double OrbitRate = 7.45, PlaneRate = 18.85;
    private const double MeanTilt = 23.3, TiltSwing = 0.9, TodaysTilt = 23.44;

    /// <summary>
    /// How fast the spin axis turns (arcseconds a year). A planet that spins faster bulges more, and a closer
    /// Moon pulls harder on the bulge, so the cycles were shorter long ago.
    /// </summary>
    public static double AxisTurning(double timeMa)
        => AxisRate * ClimateEngine.DAY_HOURS / ClimateEngine.DayHours(timeMa)
           * (MoonShare / Math.Pow(ClimateEngine.MoonDistance(timeMa), 3) + 1 - MoonShare);

    /// <summary>How far the orbit is from a circle.</summary>
    public static double Eccentricity(double timeMa)
        => 0.0275 + 0.0107 * Wave(timeMa, 405.1, 170.7) + 0.0081 * Wave(timeMa, 94.9, 109.9) + 0.0062 * Wave(timeMa, 123.9, -60);

    /// <summary>Tilt of the axis (degrees).</summary>
    public static double Tilt(double timeMa) => MeanTilt + TiltSwing * Math.Cos(Turned(timeMa, -PlaneRate) + 1.415);

    /// <summary>
    /// Strength of the summer at a latitude, against that of a circular orbit and today's tilt: sunlight at midsummer
    /// above the mean of the year. More tilt makes both halves harsher; closeness to the Sun in one half's summer
    /// makes it harsher there and milder across.
    /// </summary>
    public static double SeasonStrength(double timeMa, double latDeg)
    {
        // Near the equator the height of the Sun hardly makes seasons, and there is no ice to care.
        var lat = Math.Max(Math.Abs(latDeg), 35) * Math.PI / 180;
        // Today the south has its summer closest to the Sun.
        var near = Eccentricity(timeMa) * Math.Cos(Turned(timeMa, OrbitRate) + 0.225) * (latDeg >= 0 ? -1 : 1);
        double yearly = 0;
        const int days = 72;
        for (var d = 0; d < days; d++)
            yearly += DailySunlight(lat, Math.Asin(Math.Sin(TodaysTilt * Math.PI / 180) * Math.Sin(2 * Math.PI * (d + 0.5) / days))) / days;
        var usual = DailySunlight(lat, TodaysTilt * Math.PI / 180);
        // Sunlight goes with the square of distance.
        var now = DailySunlight(lat, Tilt(timeMa) * Math.PI / 180) * (1 + near) * (1 + near);
        return (now - yearly) / (usual - yearly);
    }

    /// <summary>Sunlight of a day at the top of the air, as a share of that from a Sun that always stands overhead.</summary>
    private static double DailySunlight(double lat, double sunLat)
    {
        var halfDay = Math.Acos(Math.Clamp(-Math.Tan(lat) * Math.Tan(sunLat), -1, 1));
        return (halfDay * Math.Sin(lat) * Math.Sin(sunLat) + Math.Cos(lat) * Math.Cos(sunLat) * Math.Sin(halfDay)) / Math.PI;
    }

    private static double Wave(double timeMa, double periodKa, double phaseDeg)
        => Math.Cos(2 * Math.PI * timeMa * 1000 / periodKa + phaseDeg * Math.PI / 180);

    /// <summary>Angle turned between a time and today: the rate changes, so it is summed over the way (Simpson).</summary>
    private static double Turned(double timeMa, double extraRate)
    {
        const int parts = 16;
        double sum = 0;
        for (var i = 0; i <= parts; i++)
            sum += (i is 0 or parts ? 1 : i % 2 == 1 ? 4 : 2) * (AxisTurning(timeMa * i / parts) + extraRate);
        return 2 * Math.PI * sum / (3 * parts) * timeMa * 1e6 / ArcsecPerTurn;
    }
}

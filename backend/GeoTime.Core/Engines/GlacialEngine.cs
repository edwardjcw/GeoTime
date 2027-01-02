using GeoTime.Core.Models;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>Glacial extent, ice accumulation/ablation, erosion, moraine deposition.</summary>
public sealed class GlacialEngine(int gridSize)
{
    // ── Snow against melt over a year ────────────────────────────────────────
    /// <summary>Ice (mm of water) that melts per day for each °C above freezing: 3 for snow to 8 for ice.</summary>
    private const double MELT_PER_DEGREE_DAY = 6;
    /// <summary>Spread (°C) of single days around the season's mean (Reeh, 1991): warm spells melt ice too.</summary>
    private const double DAILY_SPREAD = 4.5;
    /// <summary>Distance (km) from the sea over which seasons grow from mild to harsh.</summary>
    private const double CONTINENTAL_REACH_KM = 1200;
    /// <summary>Summers on ice stay within this many °C of the yearly mean, since it reflects the Sun.</summary>
    private const double ICE_SEASON = 17;
    /// <summary>Cooling (°C) per km of height.</summary>
    public const float LAPSE_RATE = 6.5f;
    /// <summary>Ice sinks the rock under it by this share of its thickness: its density against the mantle's.</summary>
    private const double BED_SINKING = 0.917 / 3.3;
    /// <summary>Height (m) of ice 100 km inside its margin, which is how it stands when it moves onto new land.</summary>
    private const double ADVANCING_ICE = ICE_PROFILE * 316;

    // ── Ice ages shorter than a step ─────────────────────────────────────────
    /// <summary>
    /// Cooling (°C) of the planet when ice spreads over all of it. At the last glacial maximum some 5% more of the
    /// Earth was under ice; that and the fall of CO₂ that came with it took away 6 W/m² (IPCC, 2007).
    /// </summary>
    private const double COOLING_PER_ICE = 6 / 0.05 * ClimateEngine.WarmingPerWatt;
    private const double MAX_ICE_AGE_COOLING = 8;
    /// <summary>Time (Ma) over which land and sea floor settle after the sea changes; as in the isostasy of the plates.</summary>
    private const double SETTLING_MA = 10;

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

    /// <summary>Cells under ice at the average point of the orbital cycles.</summary>
    public int LastingCells { get; private set; }
    /// <summary>Ice (m of water over the planet) averaged over many cycles, to which the height of the sea has settled.</summary>
    public double SettledLayerM { get; internal set; }
    /// <summary>How much colder or warmer (°C) the planet is now than the average of its cycles.</summary>
    public double IceAgeWarming { get; internal set; }
    /// <summary>How far (m) the sea stands now below its settled height.</summary>
    public double SeaFallM { get; internal set; }

    public void Clear()
    {
        Array.Fill(IceThickness, 0f);
        LastingCells = 0;
        SettledLayerM = IceAgeWarming = SeaFallM = 0;
    }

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
    /// Bring the ice to where it stands at a moment of the orbital cycles. Sheets come and go within some
    /// 10,000 years, far inside a step, so each moment has its own. A step of 1 Ma thus meets the cycles at
    /// any point, and many steps see all of them.
    /// </summary>
    public void Update(double timeMa, SimulationState state)
    {
        var gs = gridSize;
        var distance = _distanceKm;
        var height = state.HeightMap;
        Array.Clear(IceThickness);
        LastingCells = 0;
        IceAgeWarming = SeaFallM = 0;
        double weights = 0, sea = 0, heat = 0;
        var coldest = double.MaxValue;
        for (var row = 0; row < gs; row++)
        {
            var w = GridGeometry.RowWeight(row, gs);
            for (var i = row * gs; i < (row + 1) * gs; i++)
            {
                var land = height[i] > 0;
                distance[i] = land ? float.MaxValue : 0;
                weights += w;
                heat += w * state.TemperatureMap[i];
                if (!land) sea += w;
                else if (state.TemperatureMap[i] < coldest) coldest = state.TemperatureMap[i];
            }
        }
        if (coldest < MAX_ICE_AGE_COOLING * 2)
        {
            MeasureDistance(distance);
            Array.Copy(distance, _seaKm, distance.Length);
            double[] share = new double[gs], strength = new double[gs];
            Array.Fill(strength, 1);
            for (var row = 0; row < gs; row++)
                share[row] = ClimateEngine.WarmingShare(GridGeometry.RowLatDeg(row, gs), timeMa, heat / weights);

            var usual = CoverWithIce(state, strength, 0, share, out var lasting);
            LastingCells = lasting;
            for (var row = 0; row < gs; row++)
                strength[row] = OrbitalCycles.SeasonStrength(timeMa, GridGeometry.RowLatDeg(row, gs));
            // Ice cools the planet, which makes more ice: take both in turn until they agree.
            for (var round = 0; round < 6; round++)
            {
                var covered = CoverWithIce(state, strength, IceAgeWarming, share, out _);
                var warming = Math.Clamp(COOLING_PER_ICE * (usual - covered) / weights, -MAX_ICE_AGE_COOLING, MAX_ICE_AGE_COOLING);
                var change = Math.Abs(warming - IceAgeWarming);
                IceAgeWarming = warming;
                if (change < 0.1) break;
            }

            for (var i = 0; i < distance.Length; i++) distance[i] = _cover[i] == Ice ? float.MaxValue : 0;
            MeasureDistance(distance); // to the margin
            var northKm = (float)(Math.PI * GridGeometry.EarthRadiusKm / gs);
            // The margin lies on average half a cell outside the first frozen one.
            Parallel.For(0, distance.Length, i => IceThickness[i] = distance[i] <= 0 ? 0
                : (float)Math.Min(MAX_ICE_THICKNESS, ICE_PROFILE * Math.Sqrt(1000 * Math.Max(1, distance[i] - northKm / 2))));
        }
        SeaFallM = (MeltedLayerM() - SettledLayerM) * weights / Math.Max(sea, 0.2 * weights);
    }

    /// <summary>How much (°C) the ice age of the moment changes each row of the map.</summary>
    public double[] RowWarming(double timeMa, SimulationState state)
    {
        double heat = 0, weights = 0;
        for (var row = 0; row < gridSize; row++)
        {
            var w = GridGeometry.RowWeight(row, gridSize);
            weights += w * gridSize;
            for (var i = row * gridSize; i < (row + 1) * gridSize; i++) heat += w * state.TemperatureMap[i];
        }
        var warming = new double[gridSize];
        for (var row = 0; row < gridSize; row++)
            warming[row] = IceAgeWarming * ClimateEngine.WarmingShare(GridGeometry.RowLatDeg(row, gridSize), timeMa, heat / weights);
        return warming;
    }

    private const byte Bare = 0, MayKeepIce = 1, Ice = 2;

    /// <summary>
    /// Mark the cells under ice, and add up their area. Ice starts on land where a year's snow outlasts the
    /// summer, and spreads from there over ground that would keep it once it is high and white.
    /// </summary>
    /// <param name="strength">Strength of the summer in each row.</param>
    /// <param name="warming">Change (°C) of the planet's mean, of which each row gets its <paramref name="share"/>.</param>
    private double CoverWithIce(SimulationState state, double[] strength, double warming, double[] share, out int cells)
    {
        var gs = gridSize;
        float[] height = state.HeightMap, temp = state.TemperatureMap, rain = state.PrecipitationMap;
        Parallel.For(0, gs, row =>
        {
            var latDeg = GridGeometry.RowLatDeg(row, gs);
            var warmer = warming * share[row];
            for (var i = row * gs; i < (row + 1) * gs; i++)
            {
                _cover[i] = Bare;
                var mean = temp[i] + warmer;
                if (height[i] <= 0 || mean >= 0) continue;
                var season = strength[row] * SeasonRange(latDeg, _seaKm[i]);
                if (YearlyBalance(mean, season, rain[i]) > 0) _cover[i] = Ice;
                else if (YearlyBalance(mean - LAPSE_RATE * IceSurface(ADVANCING_ICE) / 1000, Math.Min(season, strength[row] * ICE_SEASON), rain[i]) > 0)
                    _cover[i] = MayKeepIce;
            }
        });
        for (var i = 0; i < _cover.Length; i++)
            if (_cover[i] == Ice) _spreading.Push(i);
        Span<int> around = stackalloc int[4];
        double area = 0;
        cells = 0;
        while (_spreading.TryPop(out var at))
        {
            cells++;
            area += GridGeometry.RowWeight(at / gs, gs);
            foreach (var n in around[..GridGeometry.Neighbors4(at, gs, around)])
                if (_cover[n] == MayKeepIce) { _cover[n] = Ice; _spreading.Push(n); }
        }
        return area;
    }

    /// <summary>Turn a map of zeros and MaxValue into the distance (km) of each cell to the nearest zero.</summary>
    private void MeasureDistance(float[] distance)
    {
        var gs = gridSize;
        // Two sweeps down and up, each looking back at the cells already done. Rows close on themselves,
        // so each is run over twice.
        var northKm = (float)(Math.PI * GridGeometry.EarthRadiusKm / gs);
        for (var sweep = 0; sweep < 2; sweep++)
            for (var r = 0; r < gs; r++)
            {
                var row = sweep == 0 ? r : gs - 1 - r;
                var before = sweep == 0 ? row - 1 : row + 1;
                var eastKm = 2 * northKm * (float)GridGeometry.RowWeight(row, gs);
                var slantKm = MathF.Sqrt(eastKm * eastKm + northKm * northKm);
                var behind = before >= 0 && before < gs ? distance.AsSpan(before * gs, gs) : default;
                var here = distance.AsSpan(row * gs, gs);
                var any = false;
                for (var col = 0; col < gs; col++)
                {
                    if (here[col] == 0) continue;
                    any = true;
                    if (behind.IsEmpty) continue;
                    here[col] = Math.Min(here[col], Math.Min(behind[col] + northKm,
                        Math.Min(behind[col == 0 ? gs - 1 : col - 1], behind[col == gs - 1 ? 0 : col + 1]) + slantKm));
                }
                if (!any) continue;
                var near = float.MaxValue;
                for (var lap = 0; lap < 2; lap++)
                    for (var col = 0; col < gs; col++) here[col] = near = Math.Min(here[col], near + eastKm);
                near = float.MaxValue;
                for (var lap = 0; lap < 2; lap++)
                    for (var col = gs - 1; col >= 0; col--) here[col] = near = Math.Min(here[col], near + eastKm);
            }
    }

    private readonly float[] _distanceKm = new float[gridSize * gridSize];
    private readonly float[] _seaKm = new float[gridSize * gridSize];
    private readonly byte[] _cover = new byte[gridSize * gridSize];
    private readonly Stack<int> _spreading = new();

    /// <summary>How far (m) the top of an ice sheet stands above ground that carries none. The rest sinks.</summary>
    public static double IceSurface(double thickness) => thickness * (1 - BED_SINKING);

    /// <summary>
    /// How much (°C) the warmest time of the year differs from the yearly mean, after Conrad (1946): it grows
    /// with latitude and with distance from the sea, from 4 on a cool coast to 30 in Siberia.
    /// </summary>
    public static double SeasonRange(double latDeg, double seaKm)
        => (14 + 100 * (1 - Math.Exp(-seaKm / CONTINENTAL_REACH_KM))) * Math.Sin((Math.Min(80, Math.Abs(latDeg)) + 10) * Math.PI / 180) / 3.4;

    /// <summary>
    /// Snow that falls in a year less what the warmth of the same year could melt (mm of water). Cold
    /// winters do not make ice sheets; cool summers do.
    /// </summary>
    public static double YearlyBalance(double meanTemp, double season, double precipMm)
    {
        // One wave through the year with the same variance as the seasons and the weather together.
        season = Math.Sqrt(season * season + 2 * DAILY_SPREAD * DAILY_SPREAD);
        if (meanTemp >= season) return -MELT_PER_DEGREE_DAY * 365 * meanTemp;
        if (meanTemp <= -season) return precipMm;
        var thaw = Math.Acos(-meanTemp / season); // half the thaw, as an angle of the year
        return precipMm * (1 - thaw / Math.PI)
            - MELT_PER_DEGREE_DAY * 365 / Math.PI * (season * Math.Sin(thaw) + meanTemp * thaw);
    }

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

        Update(timeMa, state);
        SettledLayerM += (MeltedLayerM() - SettledLayerM) * (1 - Math.Exp(-deltaMa / SETTLING_MA));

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
        return new GlacialResult { GlaciatedCells = glaciated, LastingCells = LastingCells, EquilibriumLineAltitude = ela, TotalEroded = totalEroded, TotalDeposited = totalDepo };
    }
}

public sealed class GlacialResult
{
    public int GlaciatedCells { get; set; }
    public int LastingCells { get; set; }
    public double EquilibriumLineAltitude { get; set; }
    public double TotalEroded { get; set; }
    public double TotalDeposited { get; set; }
}

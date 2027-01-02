using GeoTime.Core.Models;
using GeoTime.Core.Kernel;
using GeoTime.Core.Proc;

namespace GeoTime.Core.Engines;

/// <summary>
/// Phase 7: Biomatter system — microbes, plankton, reef organisms, fungi.
/// Drives ocean chemistry, biogenic sedimentation, atmosphere O₂/CH₄ feedback,
/// and petroleum source-rock formation. Feature-flagged.
/// </summary>
public sealed class BiomatterEngine(
    EventBus bus,
    EventLog log,
    uint seed,
    int gridSize,
    double minTick = 1.0,
    bool enabled = true)
{
    // ── Constants ──────────────────────────────────────────────────────────────

    /// <summary>Maximum marine biomatter density (kg C/m²).</summary>
    public const double MAX_MARINE_BIOMATTER = 5.0;

    /// <summary>Maximum terrestrial non-plant biomatter (kg C/m²).</summary>
    public const double MAX_TERRESTRIAL_BIOMATTER = 2.0;

    /// <summary>Optimal temperature for tropical marine plankton (°C).</summary>
    public const double PLANKTON_OPTIMAL_TEMP = 20.0;

    /// <summary>Standard deviation for plankton temperature bell curve.</summary>
    public const double PLANKTON_TEMP_SIGMA = 10.0;

    /// <summary>Minimum temperature for reef organisms (°C).</summary>
    public const double REEF_MIN_TEMP = 18.0;

    /// <summary>Maximum temperature for reef organisms (°C).</summary>
    public const double REEF_MAX_TEMP = 30.0;

    /// <summary>Maximum depth for reef organisms (m, negative = below sea level).</summary>
    public const double REEF_MAX_DEPTH = -50.0;

    /// <summary>Minimum temperature for cyanobacteria/microbial mats (°C).</summary>
    public const double CYANO_MIN_TEMP = 10.0;

    /// <summary>Minimum temperature for fungi/decomposers (°C).</summary>
    public const double FUNGI_MIN_TEMP = 0.0;

    /// <summary>Minimum soil depth for fungi (m).</summary>
    public const double FUNGI_MIN_SOIL = 0.1;

    /// <summary>Fungi productivity = this fraction × vegetation biomass.</summary>
    public const double FUNGI_BIOMASS_FRACTION = 0.2;

    /// <summary>Pedogenesis rate boost from fungi (fractional, 20–40% → use 0.3).</summary>
    public const double FUNGI_PEDOGENESIS_BOOST = 0.3;

    /// <summary>Base marine productivity rate (kg C/m²/Myr).</summary>
    public const double BASE_MARINE_RATE = 0.5;

    /// <summary>
    /// CH₄ share of an air without oxygen over a sea full of microbes. Estimates for the early Earth
    /// run from 100 to 35,000 ppm (Kharecha and others, 2005).
    /// </summary>
    public const double CH4_ANOXIC = 1e-3;
    /// <summary>
    /// O₂ at which oxidation halves CH₄, and how steeply it falls beyond. This leaves about 9 ppm at 0.5% O₂
    /// (Reinhard and others, 2020, find 10) and today's 0.8 ppm at 21%.
    /// </summary>
    private const double CH4_OXIDATION_O2 = 1e-5, CH4_OXIDATION_EXPONENT = 0.72;
    /// <summary>
    /// CH₄ share of the air that microbial mats on wet, warm land add while there is little oxygen. No
    /// sulphate eats it there, as it does at sea, and a thin ozone layer already guards it: 28 to 140 ppm with
    /// mats on a tenth of the land (Zhao and others, 2018).
    /// </summary>
    private const double CH4_MATS = 63e-6;
    /// <summary>O₂ that stops half of that, a tenth of today's, and how steeply.</summary>
    private const double MATS_O2 = 0.02, MATS_EXPONENT = 3;

    // ── Oxygen budget ─────────────────────────────────────────────────────────
    // dO₂/dt = burial source − reductant sink(t) − k·√O₂. All inputs are area means, so the
    // result does not depend on the number of cells. While volcanic and mantle reductants
    // outweigh the source, O₂ stays at trace level; as the planet cools they fade and O₂ rises.

    /// <summary>O₂ released by organic burial at reference productivity (fraction/Myr).</summary>
    public const double O2_SOURCE_RATE = 0.004;

    /// <summary>Time (Ma) at which the reductant sink has faded to the reference O₂ source of a planet without land plants.</summary>
    public const double REDUCTANT_CROSSOVER_MA = -2400;

    /// <summary>E-folding time (Myr) of the reductant supply as the mantle cools; outgassing fades as fast.</summary>
    public const double REDUCTANT_DECAY_MYR = CarbonCycle.CoolingMa;

    /// <summary>
    /// Share of the source that is life at sea. Plants on land, whose remains hold far more carbon for the
    /// same phosphorus, bury the other half (Lenton and others, 2016). Without them O₂ stays near a quarter
    /// of today's.
    /// </summary>
    public const double MARINE_SOURCE_SHARE = 0.5;
    /// <summary>Plant mass (kg/m²) of today's land, averaged over the whole planet (Whittaker and Likens, 1975).</summary>
    private const double PLANTS_REFERENCE = 3.6;

    /// <summary>O₂ level reached at reference productivity once the reductants are gone.</summary>
    public const double O2_EQUILIBRIUM = 0.23;

    /// <summary>Hard upper bound on O₂; wildfires prevent higher levels.</summary>
    public const double O2_MAX = 0.35;

    /// <summary>Trace O₂ kept up by photochemistry on an anoxic planet.</summary>
    public const double O2_TRACE = 1e-6;

    /// <summary>Planet-mean cyanobacteria productivity (kg C/m²/Myr) that gives the reference source.</summary>
    private const double CYANO_REFERENCE = 0.004;

    /// <summary>Planet-mean plankton productivity that gives the full plankton bonus.</summary>
    private const double PLANKTON_REFERENCE = 0.04;
    private const double PLANKTON_SOURCE_SHARE = 0.2;

    /// <summary>Open-ocean cyanobacteria relative to shallow microbial mats.</summary>
    private const double PELAGIC_CYANO_SHARE = 0.05;

    /// <summary>
    /// Outgassing, against today's, per unit of CO₂ that eruptions leave in the air per Myr. The rest of the
    /// carbon budget is in <see cref="CarbonCycle"/>.
    /// </summary>
    private const double ERUPTED_SHARE = EXPLOSIVE_SHARE / 2.1e-6; // the simulation's eruptions average 2.1e-6 per Ma
    /// <summary>Part of today's outgassing that comes from erupting volcanoes. The rest seeps out everywhere, all the time.</summary>
    private const double EXPLOSIVE_SHARE = 0.5;
    /// <summary>Time (Ma) to average eruptions over: a few volcanoes here stand for the thousands of a real planet.</summary>
    private const double ERUPTION_MEMORY_MA = 10;

    /// <summary>Lifetime (Myr) of marine biomatter once production stops.</summary>
    private const double MARINE_TURNOVER_MYR = 10;

    /// <summary>Organic carbon accumulation rate in anoxic basins (kg C/m²/Myr).</summary>
    public const double ORGANIC_CARBON_RATE = 0.02;

    /// <summary>Oil window minimum temperature (°C).</summary>
    public const double OIL_WINDOW_MIN_TEMP = 60.0;

    /// <summary>Oil window maximum temperature (°C).</summary>
    public const double OIL_WINDOW_MAX_TEMP = 120.0;

    /// <summary>Minimum burial depth for kerogen formation (m).</summary>
    public const double OIL_WINDOW_MIN_DEPTH = 2000.0;

    /// <summary>O₂ threshold for oxygenation event (fraction): 1% of today's, where an ozone layer closes.</summary>
    public const double OXYGENATION_THRESHOLD = 0.002;

    /// <summary>O₂ threshold for aerobic marine life (fraction).</summary>
    public const double AEROBIC_MARINE_O2 = 0.001;

    /// <summary>O₂ threshold for terrestrial decomposers (fraction).</summary>
    public const double TERRESTRIAL_O2 = 0.02;

    /// <summary>Shallow marine depth threshold (m, heights below 0 and above this).</summary>
    public const double SHALLOW_MARINE_DEPTH = -200.0;

    /// <summary>Reef height increase per Myr (m).</summary>
    public const double REEF_GROWTH_RATE = 3.0;

    // ── Biogenic sedimentation rates (m/Myr) ─────────────────────────────────

    public const double CHALK_DEPOSITION_RATE = 0.03;
    public const double CHERT_DEPOSITION_RATE = 0.01;
    public const double DIATOMITE_DEPOSITION_RATE = 0.02;
    public const double REEF_LIMESTONE_RATE = 0.5;
    public const double STROMATOLITE_RATE = 0.05;
    public const double PHOSPHORITE_RATE = 0.005;
    public const double BIF_RATE = 0.03;

    // ── Fields ────────────────────────────────────────────────────────────────

    private readonly Xoshiro256ss _rng = new(seed);

    private SimulationState? _state;
    private AtmosphericComposition? _atmo;
    private StratigraphyStack? _strat;
    private double _accumulator;
    /// <summary>True while O₂ is above the oxygenation threshold, so only an upward crossing fires the event.</summary>
    private bool _oxygenated;
    /// <summary>CO₂ that the temperature map was worked out for. Long steps run many rounds on one map.</summary>
    private double _climateCo2;
    /// <summary>CO₂ at the end of the last step, before eruptions added more.</summary>
    private double _settledCo2;
    /// <summary>CO₂ from eruptions lately, per Ma.</summary>
    private double _erupted;
    private double _eruptedThisStep;

    public bool Enabled { get; } = enabled;

    // ── Constructor ───────────────────────────────────────────────────────────

    public void Initialize(SimulationState state, AtmosphericComposition atmo, StratigraphyStack strat)
    {
        _state = state;
        _atmo = atmo;
        _strat = strat;
        _accumulator = 0;
        _oxygenated = atmo.O2 >= OXYGENATION_THRESHOLD;
        _settledCo2 = atmo.CO2;
        _erupted = EXPLOSIVE_SHARE / ERUPTED_SHARE;
    }

    // ── Main tick ─────────────────────────────────────────────────────────────

    public BiomatterTickResult? Tick(double timeMa, double deltaMa)
    {
        if (!Enabled || _state == null || _atmo == null || deltaMa <= 0) return null;
        _accumulator += deltaMa;
        _climateCo2 = _atmo!.CO2;
        BiomatterTickResult? last = null;
        // Eruptions have added their CO₂ to the air since the last round; here it counts as outgassing.
        var due = Math.Floor((_accumulator + SurfaceEngine.TickEpsilon) / minTick) * minTick;
        if (due > 0) _eruptedThisStep = Math.Max(0, _atmo.CO2 - _settledCo2) / due;
        while (_accumulator >= minTick - SurfaceEngine.TickEpsilon)
        {
            _accumulator = Math.Max(0, _accumulator - minTick);
            last = Process(timeMa - _accumulator, minTick);
        }
        return last;
    }

    /// <summary>Cross-tick state: [accumulator, oxygenated, RNG (8), settled CO₂, eruptions].</summary>
    public double[] CaptureTickState()
    {
        var s = new double[4 + Xoshiro256ss.StateDoubles];
        s[0] = _accumulator;
        s[1] = _oxygenated ? 1 : 0;
        _rng.CopyStateTo(s.AsSpan(2));
        s[^2] = _settledCo2;
        s[^1] = _erupted;
        return s;
    }

    /// <summary>Restore <see cref="CaptureTickState"/> output; missing trailing values are left alone.</summary>
    public void RestoreTickState(double[]? s)
    {
        if (s == null) return;
        if (s.Length > 0) _accumulator = s[0];
        if (s.Length > 1) _oxygenated = s[1] != 0;
        if (s.Length > 2) _rng.RestoreStateFrom(s.AsSpan(2));
        var known = s.Length >= 4 + Xoshiro256ss.StateDoubles; // older saves end before these
        _settledCo2 = known ? s[^2] : _atmo?.CO2 ?? 0;
        _erupted = known ? s[^1] : EXPLOSIVE_SHARE / ERUPTED_SHARE;
    }

    // ── Static productivity helpers (public for unit testing) ─────────────────

    /// <summary>Temperature factor: Gaussian bell curve centered on optimal temp.</summary>
    public static double TemperatureFactor(double tempC, double optimal, double sigma)
    {
        var d = tempC - optimal;
        return Math.Exp(-(d * d) / (2 * sigma * sigma));
    }

    /// <summary>Light factor: 1.0 in photic zone (depth less than 200m), decreases deeper.</summary>
    public static double LightFactor(double heightM)
    {
        if (heightM >= 0) return 0; // land cell
        var depth = -heightM;
        if (depth <= 200) return 1.0;
        return Math.Max(0, 1.0 - (depth - 200) / 4800); // tapers to 0 at 5000m
    }

    /// <summary>Reef suitability: 1.0 for warm shallow marine, 0 otherwise.</summary>
    public static double ReefFactor(double tempC, double heightM)
    {
        if (heightM >= 0) return 0; // land
        if (heightM < REEF_MAX_DEPTH) return 0; // too deep
        if (tempC is < REEF_MIN_TEMP or > REEF_MAX_TEMP) return 0;
        // Peak at 24°C
        var tOpt = (REEF_MIN_TEMP + REEF_MAX_TEMP) / 2;
        var tRange = (REEF_MAX_TEMP - REEF_MIN_TEMP) / 2;
        var tFactor = 1.0 - Math.Abs(tempC - tOpt) / tRange;
        return Math.Max(0, tFactor);
    }

    /// <summary>Marine biomatter productivity (kg C/m²/Myr).</summary>
    public static double MarineProductivity(double tempC, double heightM, double o2Level)
    {
        if (heightM >= 0) return 0; // land
        if (o2Level < AEROBIC_MARINE_O2) return 0; // below aerobic threshold
        var tFactor = TemperatureFactor(tempC, PLANKTON_OPTIMAL_TEMP, PLANKTON_TEMP_SIGMA);
        var lFactor = LightFactor(heightM);
        return BASE_MARINE_RATE * tFactor * lFactor;
    }

    /// <summary>Cyanobacteria productivity: shallow marine, > min temp. Active even at very low O₂.</summary>
    public static double CyanobacteriaProductivity(double tempC, double heightM)
    {
        if (heightM >= 0) return 0; // land
        if (-heightM > 200) return 0; // not shallow
        if (tempC < CYANO_MIN_TEMP) return 0;
        return BASE_MARINE_RATE * 0.3 * Math.Min(1.0, (tempC - CYANO_MIN_TEMP) / 20.0);
    }

    /// <summary>Fungi/decomposer productivity (kg C/m²/Myr).</summary>
    public static double FungiProductivity(double tempC, double soilDepth, double vegetationBiomass, double o2Level)
    {
        if (o2Level < TERRESTRIAL_O2) return 0;
        if (tempC < FUNGI_MIN_TEMP) return 0;
        if (soilDepth < FUNGI_MIN_SOIL) return 0;
        return FUNGI_BIOMASS_FRACTION * vegetationBiomass;
    }

    // ── Process one sub-tick ──────────────────────────────────────────────────

    private BiomatterTickResult Process(double timeMa, double deltaMa)
    {
        var sv = _state!;
        var atmo = _atmo!;
        var cc = gridSize * gridSize;

        double totalBiomatter = 0;
        double totalOrgCarbon = 0;
        var marineCells = 0;
        var reefCells = 0;
        var cyanoCells = 0;
        var fungiCells = 0;
        var oilShaleLayers = 0;
        var biogenicLayers = 0;

        // Area-weighted sums, turned into planet means below.
        double cyanoSum = 0, planktonSum = 0, tempSum = 0, biomatterSum = 0, weatheringSum = 0, plantSum = 0, matSum = 0;
        double weightSum = 0;

        double weight = 0;
        for (var i = 0; i < cc; i++)
        {
            double h = sv.HeightMap[i];
            double temp = sv.TemperatureMap[i];
            double biomatter = sv.BiomatterMap[i];
            double orgCarbon = sv.OrganicCarbonMap[i];

            if (i % gridSize == 0) weight = GridGeometry.RowWeight(i / gridSize, gridSize);
            weightSum += weight;
            tempSum += weight * temp;

            var isOcean = h < 0;
            var isShallow = isOcean && -h <= 200;

            if (isOcean)
            {
                // ── Marine biomatter ──────────────────────────────────────
                var marineP = MarineProductivity(temp, h, atmo.O2);
                var cyanoP = CyanobacteriaProductivity(temp, h);
                var reef = ReefFactor(temp, h);

                var totalP = marineP + cyanoP;
                biomatter = Math.Min(MAX_MARINE_BIOMATTER,
                    (biomatter + totalP * deltaMa) / (1 + deltaMa / MARINE_TURNOVER_MYR));

                if (marineP > 0) marineCells++;
                if (cyanoP > 0) cyanoCells++;

                // O₂ sources: microbial mats plus a sparse open-ocean population
                cyanoSum += weight * (isShallow ? cyanoP : PELAGIC_CYANO_SHARE * CyanobacteriaProductivity(temp, -1));
                planktonSum += weight * marineP;

                // ── Organic carbon burial (anoxic basins) ─────────────────
                if (!isShallow && biomatter > 0.5)
                {
                    var burial = ORGANIC_CARBON_RATE * biomatter * deltaMa;
                    orgCarbon = Math.Min(50.0, orgCarbon + burial);
                }

                // ── Reef growth ───────────────────────────────────────────
                if (reef > 0.1)
                {
                    reefCells++;
                    var heightBump = reef * REEF_GROWTH_RATE * deltaMa;
                    sv.HeightMap[i] = (float)Math.Max(h, Math.Min(-1, h + heightBump));
                }

                // ── Biogenic sedimentation ────────────────────────────────
                if (_strat != null)
                    biogenicLayers += DepositBiogenicSediment(i, timeMa, deltaMa, temp, h,
                        marineP, cyanoP, reef, isShallow, atmo.O2);
            }
            else
            {
                // ── Terrestrial biomatter (fungi & decomposers) ───────────
                double soilD = sv.SoilDepthMap[i];
                double vegBio = sv.BiomassMap[i];
                weatheringSum += weight * CarbonCycle.RockWeathering(temp, sv.PrecipitationMap[i], vegBio);
                plantSum += weight * vegBio;
                matSum += weight * Math.Clamp(temp / 10, 0, 1) * Math.Min(1, sv.PrecipitationMap[i] / 1000);
                var fungiP = FungiProductivity(temp, soilD, vegBio, atmo.O2);

                if (fungiP > 0)
                {
                    biomatter = Math.Min(MAX_TERRESTRIAL_BIOMATTER,
                        biomatter + fungiP * deltaMa);
                    fungiCells++;
                }
                else
                {
                    biomatter = Math.Max(0, biomatter - 0.01 * deltaMa);
                }
            }

            sv.BiomatterMap[i] = (float)Math.Max(0, biomatter);
            sv.OrganicCarbonMap[i] = (float)Math.Max(0, orgCarbon);
            totalBiomatter += sv.BiomatterMap[i];
            totalOrgCarbon += sv.OrganicCarbonMap[i];
            biomatterSum += weight * sv.BiomatterMap[i];
        }

        // ── Petroleum source-rock conversion ──────────────────────────────────
        if (_strat != null)
            oilShaleLayers = ProcessPetroleumConversion(timeMa, cc);

        // ── Atmosphere feedback ───────────────────────────────────────────────
        atmo.O2 = StepOxygen(atmo.O2, timeMa, deltaMa, cyanoSum / weightSum, planktonSum / weightSum,
            plantSum / weightSum);
        _erupted += (_eruptedThisStep - _erupted) * (1 - Math.Exp(-deltaMa / ERUPTION_MEMORY_MA));
        var supply = CarbonCycle.Supply(timeMa) - EXPLOSIVE_SHARE + _erupted * ERUPTED_SHARE;
        atmo.CO2 = _settledCo2 = CarbonCycle.Step(_settledCo2, supply,
            CarbonCycle.LandSink(weatheringSum / weightSum), tempSum / weightSum, deltaMa, _climateCo2, atmo.CH4);
        atmo.CH4 = Methane(atmo.O2, LifeActivity(cyanoSum / weightSum, planktonSum / weightSum), matSum / weightSum);

        // ── Events ────────────────────────────────────────────────────────────
        var meanProductivity = biomatterSum / weightSum;
        bus.Emit("BIOMATTER_UPDATE", new { totalBiomatter, meanProductivity });

        if (_oxygenated)
        {
            // Re-arm only after a clear fall, so noise around the threshold cannot repeat the event.
            _oxygenated = atmo.O2 >= OXYGENATION_THRESHOLD / 2;
        }
        else if (atmo.O2 >= OXYGENATION_THRESHOLD)
        {
            _oxygenated = true;
            bus.Emit("OXYGENATION_EVENT", new { o2Level = atmo.O2 });
            log.Record(new GeoLogEntry
            {
                TimeMa = timeMa, Type = "OXYGENATION_EVENT",
                Description = $"Atmospheric O₂ reached {atmo.O2 * 100:F2}%"
            });
        }

        return new BiomatterTickResult
        {
            TotalBiomatter = totalBiomatter,
            TotalOrganicCarbon = totalOrgCarbon,
            MarineCells = marineCells,
            ReefCells = reefCells,
            CyanobacteriaCells = cyanoCells,
            FungiCells = fungiCells,
            OilShaleLayers = oilShaleLayers,
            BiogenicLayers = biogenicLayers,
            AtmosphericO2 = atmo.O2,
            AtmosphericCH4 = atmo.CH4,
        };
    }

    // ── Biogenic sedimentation ────────────────────────────────────────────────

    private int DepositBiogenicSediment(int cellIndex, double timeMa, double deltaMa,
        double temp, double height, double marineP, double cyanoP, double reef,
        bool isShallow, double o2Level)
    {
        var deposited = 0;

        // Coccolith ooze → SED_CHALK (deep marine, high plankton productivity)
        if (!isShallow && marineP > 0.2)
        {
            var thickness = CHALK_DEPOSITION_RATE * marineP * deltaMa;
            if (thickness > 0.001)
            {
                SedimentDeposition.Deposit(_strat!, cellIndex, new StratigraphicLayer
                {
                    RockType = RockType.SED_CHALK,
                    AgeDeposited = timeMa,
                    Thickness = thickness,
                });
                deposited++;
            }
        }

        // Radiolarian/diatom ooze → SED_CHERT or SED_DIATOMITE (cold nutrient-rich)
        if (temp < 10 && marineP > 0.1)
        {
            var rate = temp < 5 ? DIATOMITE_DEPOSITION_RATE : CHERT_DEPOSITION_RATE;
            var thickness = rate * marineP * deltaMa;
            if (thickness > 0.001)
            {
                SedimentDeposition.Deposit(_strat!, cellIndex, new StratigraphicLayer
                {
                    RockType = temp < 5 ? RockType.SED_DIATOMITE : RockType.SED_CHERT,
                    AgeDeposited = timeMa,
                    Thickness = thickness,
                    Deformation = DeformationType.UNDEFORMED,
                });
                deposited++;
            }
        }

        // Reef limestone → SED_LIMESTONE (warm shallow marine with reef)
        if (reef > 0.1)
        {
            var thickness = REEF_LIMESTONE_RATE * reef * deltaMa;
            if (thickness > 0.001)
            {
                SedimentDeposition.Deposit(_strat!, cellIndex, new StratigraphicLayer
                {
                    RockType = RockType.SED_LIMESTONE,
                    AgeDeposited = timeMa,
                    Thickness = thickness,
                    Deformation = DeformationType.UNDEFORMED,
                });
                deposited++;
            }
        }

        switch (isShallow)
        {
            // Stromatolite carbonate → SED_LIMESTONE (shallow tidal, microbial mats)
            case true when cyanoP > 0.05:
            {
                var thickness = STROMATOLITE_RATE * cyanoP * deltaMa;
                if (thickness > 0.001)
                {
                    SedimentDeposition.Deposit(_strat!, cellIndex, new StratigraphicLayer
                    {
                        RockType = RockType.SED_LIMESTONE,
                        AgeDeposited = timeMa,
                        Thickness = thickness,
                        Deformation = DeformationType.UNDEFORMED,
                    });
                    deposited++;
                }

                break;
            }
            // Phosphorite → SED_PHOSPHORITE (high biomatter, moderate depth)
            case false when marineP > 0.3:
            {
                var thickness = PHOSPHORITE_RATE * marineP * deltaMa;
                if (thickness > 0.001)
                {
                    SedimentDeposition.Deposit(_strat!, cellIndex, new StratigraphicLayer
                    {
                        RockType = RockType.SED_PHOSPHORITE,
                        AgeDeposited = timeMa,
                        Thickness = thickness,
                        Deformation = DeformationType.UNDEFORMED,
                    });
                    deposited++;
                }

                break;
            }
        }

        // Banded iron formation → SED_IRONSTONE (low O₂, cyanobacteria active)
        if (!(o2Level < OXYGENATION_THRESHOLD) || !(cyanoP > 0.02)) return deposited;
        var thickness1 = BIF_RATE * cyanoP * deltaMa;
        if (!(thickness1 > 0.001)) return deposited;
        SedimentDeposition.Deposit(_strat!, cellIndex, new StratigraphicLayer
        {
            RockType = RockType.SED_IRONSTONE,
            AgeDeposited = timeMa,
            Thickness = thickness1,
            Deformation = DeformationType.UNDEFORMED,
        });
        deposited++;

        return deposited;
    }

    // ── Petroleum source-rock pipeline ────────────────────────────────────────

    private int ProcessPetroleumConversion(double timeMa, int cellCount)
    {
        var conversions = 0;

        for (var i = 0; i < cellCount; i++)
        {
            double orgCarbon = _state!.OrganicCarbonMap[i];
            if (orgCarbon < 1.0) continue;

            // Burial depth is the sediment pile, not the crystalline crust below it
            var burialDepth = _strat!.Access(i, 0, static (layers, _) => SedimentThickness(layers));
            if (burialDepth < OIL_WINDOW_MIN_DEPTH) continue;

            // Estimate temperature from burial depth (geothermal gradient ~25°C/km)
            var burialTemp = 15 + burialDepth / 1000 * 25;
            if (burialTemp is < OIL_WINDOW_MIN_TEMP or > OIL_WINDOW_MAX_TEMP) continue;

            // Convert organic carbon to oil shale
            SedimentDeposition.Deposit(_strat, i, new StratigraphicLayer
            {
                RockType = RockType.SED_OIL_SHALE,
                AgeDeposited = timeMa,
                Thickness = orgCarbon * 0.1, // thickness proportional to organic carbon
            });

            // Consume some organic carbon
            _state.OrganicCarbonMap[i] = (float)(orgCarbon * 0.8);
            conversions++;

            if (conversions != 1) continue; // Log first conversion per tick
            bus.Emit("PETROLEUM_DEPOSIT", new { cellIndex = i, burialDepth, burialTemp });
            log.Record(new GeoLogEntry
            {
                TimeMa = timeMa, Type = "PETROLEUM_DEPOSIT",
                Description = $"Oil shale at depth {burialDepth:F0}m, {burialTemp:F0}°C"
            });
        }

        return conversions;
    }

    /// <summary>Thickness (m) of the sediment above the first igneous or metamorphic layer.</summary>
    private static double SedimentThickness(IReadOnlyList<StratigraphicLayer> layers)
    {
        double total = 0;
        for (var k = layers.Count - 1; k >= 0; k--)
        {
            if (layers[k].RockType is < RockType.SED_SANDSTONE or > RockType.SED_OIL_SHALE) break;
            total += layers[k].Thickness;
        }
        return total;
    }

    // ── Atmosphere feedback ───────────────────────────────────────────────────

    /// <summary>
    /// How much living matter the sea turns over, against the reference. Nutrients limit it, so extra
    /// productivity gives diminishing returns.
    /// </summary>
    public static double LifeActivity(double cyanoMean, double planktonMean)
        => Math.Min(1, Math.Sqrt(Math.Max(0, cyanoMean) / CYANO_REFERENCE))
           + PLANKTON_SOURCE_SHARE * Math.Min(1, Math.Max(0, planktonMean) / PLANKTON_REFERENCE);

    /// <summary>
    /// Advance atmospheric O₂. Inputs are planet-mean productivities (kg C/m²/Myr) and plants (kg/m²).
    /// Solved implicitly, so any step size is stable.
    /// </summary>
    public static double StepOxygen(double o2, double timeMa, double deltaMa, double cyanoMean, double planktonMean,
        double plantMean = 0)
    {
        var source = O2_SOURCE_RATE * (MARINE_SOURCE_SHARE * LifeActivity(cyanoMean, planktonMean)
            + (1 - MARINE_SOURCE_SHARE) * Math.Min(1, plantMean / PLANTS_REFERENCE));
        var reductants = O2_SOURCE_RATE * MARINE_SOURCE_SHARE * Math.Exp(-(timeMa - REDUCTANT_CROSSOVER_MA) / REDUCTANT_DECAY_MYR);

        // x + dt·k·√x = c, a quadratic in √x
        var c = o2 + deltaMa * (source - reductants);
        if (c <= 0) return O2_TRACE;
        var b = deltaMa * O2_SOURCE_RATE / Math.Sqrt(O2_EQUILIBRIUM);
        var root = (-b + Math.Sqrt(b * b + 4 * c)) / 2;
        return Math.Clamp(root * root, O2_TRACE, O2_MAX);
    }

    /// <summary>
    /// Share of CH₄ in the air. It lives about ten years, so on these timescales it always stands where
    /// what microbes make balances what oxygen and sunlight destroy.
    /// </summary>
    /// <param name="activity">From <see cref="LifeActivity"/>: methane comes from what rots.</param>
    /// <param name="matShare">Share of the planet that is warm, wet land.</param>
    public static double Methane(double o2, double activity, double matShare = 0)
        => CH4_ANOXIC * activity / (1 + Math.Pow(Math.Max(0, o2) / CH4_OXIDATION_O2, CH4_OXIDATION_EXPONENT))
           + CH4_MATS * matShare / CarbonCycle.ReferenceLand / (1 + Math.Pow(Math.Max(0, o2) / MATS_O2, MATS_EXPONENT));
}

/// <summary>Result of a biomatter engine tick.</summary>
public sealed class BiomatterTickResult
{
    public double TotalBiomatter { get; set; }
    public double TotalOrganicCarbon { get; set; }
    public int MarineCells { get; set; }
    public int ReefCells { get; set; }
    public int CyanobacteriaCells { get; set; }
    public int FungiCells { get; set; }
    public int OilShaleLayers { get; set; }
    public int BiogenicLayers { get; set; }
    public double AtmosphericO2 { get; set; }
    public double AtmosphericCH4 { get; set; }
}

using GeoTime.Core.Engines;
using GeoTime.Core.Kernel;
using GeoTime.Core.Models;

namespace GeoTime.Core.Proc;

/// <summary>
/// Generates initial conditions for a terrestrial planet: tectonic plates,
/// heightfield, crust properties, mantle plume hotspots, and atmosphere.
/// </summary>
public sealed class PlanetGenerator(uint seed)
{
    private const double TWO_PI = 2 * Math.PI;
    private const double DEG2RAD = Math.PI / 180.0;

    public PlanetGeneratorResult Generate(SimulationState state, SimulationPlanetConfig? config = null)
    {
        var planetConfig = config ?? new SimulationPlanetConfig();
        var rng = new Xoshiro256ss(seed);
        var noise = new SimplexNoise(rng);

        var numPlates = rng.NextInt(10, 16);
        var plates = GeneratePlates(rng, noise, numPlates, state);
        var continental = planetConfig.IsPlateTectonicsActive(SimClock.INITIAL_TIME)
            ? BuildContinentalMask(rng, noise, plates, state)
            : BuildNoiseMask(noise, state);
        ContinentShaper.Apply(state, continental, noise);
        // Rock ages are deposition times in Ma; everything starts with the planet.
        Array.Fill(state.RockAgeMap, (float)SimClock.INITIAL_TIME);
        ConsolidateLandPlateCoherence(state);
        // Soften col-0 / col-(gs-1) cliffs so the periodic lon wrap matches UV seam.
        GridSeamSync.SyncAntimeridian(state);
        PlateProperties.Update(state, plates);
        var hotspots = GenerateHotspots(rng);

        var atmosphere = new AtmosphericComposition
        {
            N2 = 0.78, O2 = BiomatterEngine.O2_TRACE, H2O = 0.01,
            CO2 = CarbonCycle.Balanced(SimClock.INITIAL_TIME, LandFraction(state)),
        };

        return new PlanetGeneratorResult
        {
            Plates = plates,
            Hotspots = hotspots,
            Atmosphere = atmosphere,
            Seed = seed,
        };
    }

    private static double LandFraction(SimulationState state)
    {
        double land = 0, all = 0;
        for (var i = 0; i < state.CellCount; i++)
        {
            var w = GridGeometry.RowWeight(i / state.GridSize, state.GridSize);
            all += w;
            if (state.HeightMap[i] >= 0) land += w;
        }
        return land / all;
    }

    private static double RowToLat(int row, int gs) => Math.PI / 2 - (row + 0.5) / gs * Math.PI;
    private static double ColToLon(int col, int gs) => (col + 0.5) / gs * TWO_PI - Math.PI;

    private static (double x, double y, double z) LatLonToXYZ(double lat, double lon)
    {
        var cosLat = Math.Cos(lat);
        return (cosLat * Math.Cos(lon), cosLat * Math.Sin(lon), Math.Sin(lat));
    }

    /// <summary>
    /// Give each cell to the plate whose centre is nearest on the sphere. Noise, when given, bends
    /// the otherwise straight borders.
    /// </summary>
    private static void AssignNearestPlate(
        double[] centersLat, double[] centersLon, SimulationState state, SimplexNoise? borderNoise = null)
    {
        var gs = state.GridSize;
        var centers = centersLat.Zip(centersLon, LatLonToXYZ).ToArray();
        Parallel.For(0, gs, row =>
        {
            var lat = RowToLat(row, gs);
            for (var col = 0; col < gs; col++)
            {
                var (x, y, z) = LatLonToXYZ(lat, ColToLon(col, gs));
                if (borderNoise != null) (x, y, z) = ContinentShaper.Warp(borderNoise, x, y, z);
                var best = 0;
                var bestDot = double.NegativeInfinity;
                for (var p = 0; p < centers.Length; p++)
                {
                    var c = centers[p];
                    var dot = x * c.x + y * c.y + z * c.z; // larger = nearer
                    if (dot > bestDot) { bestDot = dot; best = p; }
                }
                state.PlateMap[row * gs + col] = (ushort)best;
            }
        });
    }

    private static double GreatCircleDist(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = lat2 - lat1, dLon = lon2 - lon1;
        var a = Math.Pow(Math.Sin(dLat / 2), 2)
                + Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    private static List<PlateInfo> GeneratePlates(Xoshiro256ss rng, SimplexNoise noise, int numPlates, SimulationState state)
    {
        var gs = state.GridSize;
        var cellCount = gs * gs;
        var centersLat = new double[numPlates];
        var centersLon = new double[numPlates];

        for (var p = 0; p < numPlates; p++)
        {
            centersLat[p] = Math.Asin(rng.NextFloat(-1, 1));
            centersLon[p] = rng.NextFloat(-Math.PI, Math.PI);
        }

        // Lloyd relaxation — 3 iterations
        for (var iter = 0; iter < 3; iter++)
        {
            AssignNearestPlate(centersLat, centersLon, state);

            var sumX = new double[numPlates];
            var sumY = new double[numPlates];
            var sumZ = new double[numPlates];
            var count = new double[numPlates];

            for (var row = 0; row < gs; row++)
            {
                var lat = RowToLat(row, gs);
                for (var col = 0; col < gs; col++)
                {
                    var lon = ColToLon(col, gs);
                    int p = state.PlateMap[row * gs + col];
                    var (cx, cy, cz) = LatLonToXYZ(lat, lon);
                    sumX[p] += cx; sumY[p] += cy; sumZ[p] += cz;
                    count[p]++;
                }
            }

            for (var p = 0; p < numPlates; p++)
            {
                if (count[p] == 0) continue;
                var mx = sumX[p] / count[p];
                var my = sumY[p] / count[p];
                var mz = sumZ[p] / count[p];
                var r = Math.Sqrt(mx * mx + my * my + mz * mz);
                if (r < 1e-12) continue;
                centersLat[p] = Math.Asin(Math.Clamp(mz / r, -1, 1));
                centersLon[p] = Math.Atan2(my, mx);
            }
        }

        // Final plate assignment
        AssignNearestPlate(centersLat, centersLon, state, noise);

        var areaCount = new double[numPlates];
        for (var i = 0; i < cellCount; i++) areaCount[state.PlateMap[i]]++;

        var plates = new List<PlateInfo>();
        for (var p = 0; p < numPlates; p++)
        {
            plates.Add(new PlateInfo
            {
                Id = p,
                CenterLat = centersLat[p] / DEG2RAD,
                CenterLon = centersLon[p] / DEG2RAD,
                AngularVelocity = TectonicEngine.RandomEulerPole(
                    rng, TectonicEngine.MIN_PLATE_RATE, TectonicEngine.MAX_PLATE_RATE),
                IsOceanic = false,
                Area = areaCount[p] / cellCount,
            });
        }
        return plates;
    }

    /// <summary>
    /// Before plate tectonics: crust scattered by noise, ignoring plates. The edges of each patch
    /// are under water, so the patches cover more than the land they produce.
    /// </summary>
    private static bool[] BuildNoiseMask(SimplexNoise noise, SimulationState state)
    {
        const double scale = 2.0;
        const double oceanicFraction = 0.55;
        var gs = state.GridSize;
        var values = new float[state.CellCount];
        Parallel.For(0, gs, row =>
        {
            var lat = RowToLat(row, gs);
            for (var col = 0; col < gs; col++)
            {
                var (x, y, z) = LatLonToXYZ(lat, ColToLon(col, gs));
                values[row * gs + col] = (float)noise.Fbm(x * scale, y * scale, z * scale, 6);
            }
        });
        var level = FindSeaLevel(values, oceanicFraction);
        var continental = Array.ConvertAll(values, v => v > level);
        ContinentShaper.FillSmallSeas(state, continental);
        return continental;
    }

    /// <summary>
    /// BF-2: Fraction of plates skipped when planting continental seeds (was 0.30).
    /// Lower → more plates host continental crust.
    /// </summary>
    internal const float ContinentalPlateSkipFraction = 0.12f;

    /// <summary>Minimum continental area as a fraction of the plate, including submerged margins.</summary>
    internal const float ContinentalAreaFractionMin = 0.28f;

    /// <summary>Maximum continental area as a fraction of the plate, including submerged margins.</summary>
    internal const float ContinentalAreaFractionMax = 0.55f;

    /// <summary>
    /// Plates at or above this share of the globe may receive a second continental seed.
    /// </summary>
    internal const double LargePlateAreaThreshold = 0.08;

    /// <summary>
    /// Plate-tectonic-era continental mask: seeds in plate interiors, grown within plate ID.
    /// Large plates may receive two terranes.
    /// </summary>
    private static bool[] BuildContinentalMask(
        Xoshiro256ss rng, SimplexNoise noise, List<PlateInfo> plates, SimulationState state)
    {
        var gs = state.GridSize;
        var cellCount = state.CellCount;
        Array.Clear(state.TerraneMap);
        Array.Clear(state.SutureMap);
        var isBoundary = ComputePlateBoundaryMask(state.PlateMap, gs);
        var isContinental = new bool[cellCount];
        var plateArea = new double[plates.Count];
        for (var i = 0; i < cellCount; i++)
            plateArea[state.PlateMap[i]] += GridGeometry.RowWeight(i / gs, gs);

        ushort nextTerraneId = 1;
        foreach (var plate in plates)
        {
            if (rng.NextFloat(0, 1) < ContinentalPlateSkipFraction) continue;

            var seedCount = plate.Area >= LargePlateAreaThreshold ? 2 : 1;
            for (var s = 0; s < seedCount; s++)
            {
                var seed = s == 0
                    ? FindPlateInteriorSeed(plate, state, isBoundary)
                    : FindSecondaryPlateInteriorSeed(plate, state, isBoundary, isContinental);
                if (seed < 0) continue;

                var areaFraction = rng.NextFloat(ContinentalAreaFractionMin, ContinentalAreaFractionMax);
                // Second seed on a large plate is smaller so the two terranes do not fuse at gen.
                if (s > 0) areaFraction *= 0.55f;
                var domain = ContinentShaper.Grow(
                    seed, plateArea[plate.Id] * areaFraction, gs, noise,
                    i => state.PlateMap[i] == plate.Id && !isBoundary[i] && !isContinental[i]);
                if (domain.Count == 0) continue;

                var terraneId = nextTerraneId++;
                foreach (var cell in domain)
                {
                    isContinental[cell] = true;
                    state.TerraneMap[cell] = terraneId;
                }
            }
        }

        ContinentShaper.FillSmallSeas(state, isContinental);
        return isContinental;
    }

    /// <summary>
    /// One-time Hadean→plate-tectonic transition: repartition cross-plate Simplex crust into
    /// plate-interior continental terranes. Preserves P1 stagnant-lid
    /// generation, then couples crust before advection can shred it.
    /// </summary>
    internal static void ApplyPlateTectonicsOnsetTransition(
        SimulationState state, List<PlateInfo> plates, uint seed,
        double timeMa = SimulationPlanetConfig.DefaultPlateTectonicsOnsetMa)
    {
        var rng = new Xoshiro256ss(seed ^ 0x0BF2_0001u);
        var noise = new SimplexNoise(rng);
        var mask = BuildContinentalMask(rng, noise, plates, state);
        for (var i = 0; i < state.CellCount; i++)
            if (mask[i] != TectonicEngine.IsContinental(state, i)) state.RockAgeMap[i] = (float)timeMa;
        ContinentShaper.Apply(state, mask, noise);

        ConsolidateLandPlateCoherence(state);
        GridSeamSync.SyncAntimeridian(state);
        PlateProperties.Update(state, plates);
    }

    private static bool[] ComputePlateBoundaryMask(ushort[] plateMap, int gs)
    {
        var mask = new bool[plateMap.Length];
        for (var row = 0; row < gs; row++)
        {
            for (var col = 0; col < gs; col++)
            {
                var i = row * gs + col;
                var plateId = plateMap[i];
                foreach (var ni in GetNeighborIndices(row, col, gs))
                {
                    if (plateMap[ni] != plateId)
                    {
                        mask[i] = true;
                        break;
                    }
                }
            }
        }
        return mask;
    }

    private static int[] GetNeighborIndices(int row, int col, int gs)
    {
        var n = new List<int>(4);
        if (row > 0) n.Add((row - 1) * gs + col);
        if (row < gs - 1) n.Add((row + 1) * gs + col);
        n.Add(row * gs + (col - 1 + gs) % gs);
        n.Add(row * gs + (col + 1) % gs);
        return n.ToArray();
    }

    private static int FindPlateInteriorSeed(PlateInfo plate, SimulationState state, bool[] isBoundary)
    {
        var gs = state.GridSize;
        var centerLat = plate.CenterLat * DEG2RAD;
        var centerLon = plate.CenterLon * DEG2RAD;
        var bestCell = -1;
        var bestDist = double.PositiveInfinity;

        for (var i = 0; i < state.CellCount; i++)
        {
            if (state.PlateMap[i] != plate.Id || isBoundary[i]) continue;
            var row = i / gs;
            var col = i % gs;
            var lat = RowToLat(row, gs);
            var lon = ColToLon(col, gs);
            var d = GreatCircleDist(lat, lon, centerLat, centerLon);
            if (d < bestDist)
            {
                bestDist = d;
                bestCell = i;
            }
        }

        return bestCell;
    }

    /// <summary>
    /// Second seed on a large plate: interior cell farthest from the plate center
    /// (and not already continental), so the two terranes start separated.
    /// </summary>
    private static int FindSecondaryPlateInteriorSeed(
        PlateInfo plate, SimulationState state, bool[] isBoundary, bool[] isContinental)
    {
        var gs = state.GridSize;
        var centerLat = plate.CenterLat * DEG2RAD;
        var centerLon = plate.CenterLon * DEG2RAD;
        var bestCell = -1;
        var bestDist = double.NegativeInfinity;

        for (var i = 0; i < state.CellCount; i++)
        {
            if (state.PlateMap[i] != plate.Id || isBoundary[i] || isContinental[i]) continue;
            var row = i / gs;
            var col = i % gs;
            var d = GreatCircleDist(RowToLat(row, gs), ColToLon(col, gs), centerLat, centerLon);
            if (d > bestDist)
            {
                bestDist = d;
                bestCell = i;
            }
        }

        return bestCell;
    }

    private static double FindSeaLevel(float[] heightMap, double targetFraction)
    {
        double lo = -1, hi = 1;
        var total = heightMap.Length;
        for (var i = 0; i < 32; i++)
        {
            var mid = (lo + hi) / 2;
            var below = 0;
            for (var j = 0; j < total; j++) if (heightMap[j] <= mid) below++;
            if ((double)below / total < targetFraction) lo = mid; else hi = mid;
        }
        return (lo + hi) / 2;
    }

    /// <summary>
    /// Post-generation safety net: for each elevation-connected land component, if a
    /// dominant plate holds more than <see cref="LandCoherenceDominantFraction"/> of
    /// cells, reassign outlier plates to that dominant plate. Coastal outliers
    /// (touching ocean) are lowered to lowland transition elevation.
    /// Mirrors <c>TectonicEngine.ConsolidatePlateFragments</c> but keyed on land
    /// components rather than plate fragments.
    /// </summary>
    internal const double LandCoherenceDominantFraction = 0.70;

    internal static void ConsolidateLandPlateCoherence(SimulationState state)
    {
        var gs = state.GridSize;
        var cc = state.CellCount;
        var plateMap = state.PlateMap;
        var heightMap = state.HeightMap;

        var visited = new bool[cc];
        var component = new List<int>(256);
        var plateCounts = new Dictionary<ushort, int>();
        var queue = new Queue<int>();

        for (var start = 0; start < cc; start++)
        {
            if (visited[start] || heightMap[start] <= 0) continue;

            component.Clear();
            plateCounts.Clear();
            queue.Clear();
            queue.Enqueue(start);
            visited[start] = true;

            while (queue.Count > 0)
            {
                var cell = queue.Dequeue();
                component.Add(cell);

                var plate = plateMap[cell];
                plateCounts.TryGetValue(plate, out var count);
                plateCounts[plate] = count + 1;

                var row = cell / gs;
                var col = cell % gs;
                EnqueueLandNeighbor(row - 1, col);
                EnqueueLandNeighbor(row + 1, col);
                EnqueueLandNeighbor(row, (col - 1 + gs) % gs);
                EnqueueLandNeighbor(row, (col + 1) % gs);
            }

            if (component.Count == 0) continue;

            ushort dominantPlate = 0;
            var dominantCount = 0;
            foreach (var (plate, n) in plateCounts)
            {
                if (n <= dominantCount) continue;
                dominantCount = n;
                dominantPlate = plate;
            }

            if ((double)dominantCount / component.Count < LandCoherenceDominantFraction)
                continue;

            foreach (var cell in component)
            {
                if (plateMap[cell] == dominantPlate) continue;

                if (TouchesOcean(cell, gs, heightMap))
                    heightMap[cell] = 50f;

                plateMap[cell] = dominantPlate;
            }
        }

        void EnqueueLandNeighbor(int row, int col)
        {
            if (row < 0 || row >= gs) return;
            var i = row * gs + col;
            if (visited[i] || heightMap[i] <= 0) return;
            visited[i] = true;
            queue.Enqueue(i);
        }
    }

    private static bool TouchesOcean(int cell, int gs, float[] heightMap)
    {
        var row = cell / gs;
        var col = cell % gs;

        if (row > 0 && heightMap[(row - 1) * gs + col] <= 0) return true;
        if (row < gs - 1 && heightMap[(row + 1) * gs + col] <= 0) return true;
        if (heightMap[row * gs + (col - 1 + gs) % gs] <= 0) return true;
        if (heightMap[row * gs + (col + 1) % gs] <= 0) return true;
        return false;
    }

    /// <summary>
    /// Mantle plumes. Together they carry some 2 TW of heat, which makes about 40 of average size; King
    /// and Adam (2014) list 54 on Earth.
    /// </summary>
    private static List<HotspotInfo> GenerateHotspots(Xoshiro256ss rng)
    {
        var count = rng.NextInt(35, 45);
        var hotspots = new List<HotspotInfo>();
        for (var i = 0; i < count; i++)
            hotspots.Add(NewHotspot(rng));
        return hotspots;
    }

    /// <summary>A plume anywhere below the planet. Most are weak: strengths spread evenly over their logarithm.</summary>
    internal static HotspotInfo NewHotspot(Xoshiro256ss rng) => new()
    {
        Lat = Math.Asin(rng.NextFloat(-1, 1)) / DEG2RAD,
        Lon = rng.NextFloat(-180, 180),
        Strength = Math.Pow(0.02, rng.Next()),
    };
}

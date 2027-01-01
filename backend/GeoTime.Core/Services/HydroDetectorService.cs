using GeoTime.Core.Engines;
using GeoTime.Core.Models;

namespace GeoTime.Core.Services;

/// <summary>
/// Phase L3: Detects hydrological features (rivers, lakes, inland seas) and
/// atmospheric circulation features (ITCZ, jet streams, monsoon belts, hurricane
/// corridors) from the simulation state.
/// <para>
/// River detection uses a D8 flow-routing algorithm on the elevation grid.
/// Detected river channels are written to <see cref="SimulationState.RiverChannelMap"/>
/// so that <see cref="ErosionEngine"/> can apply enhanced channel erosion each tick.
/// </para>
/// </summary>
public sealed class HydroDetectorService
{
    // ── D8 constants ──────────────────────────────────────────────────────────

    /// <summary>
    /// Minimum flow accumulation (number of upstream land cells) for a cell to
    /// be considered part of a named river channel.
    /// </summary>
    private const float RiverAccumulationThreshold = 500f;

    /// <summary>
    /// Minimum river main-stem length in cells to be registered as a named
    /// feature (filters tiny rills).
    /// </summary>
    private const int MinRiverStemCells = 8;

    // ── Lake / inland-sea thresholds (km²) ────────────────────────────────────

    private const float LakeMinKm2      =    1_000f;
    private const float InlandSeaMinKm2 =  100_000f;

    /// <summary>Share of precipitation that runs off the land into rivers and lakes.</summary>
    private const float RunoffFraction = 0.35f;

    /// <summary>Highest latitude (absolute) of a monsoon climate; rain beyond it comes from storm tracks.</summary>
    private const double MonsoonLatMax = 30;

    /// <summary>Half-width (degrees) of the belt covered by a jet stream.</summary>
    private const double JetHalfWidthDeg = 3;

    // ── Atmospheric-feature constants ─────────────────────────────────────────

    /// <summary>Latitude belt half-width (degrees) for the ITCZ search.</summary>
    private const float ItczSearchBelt = 30f;

    /// <summary>Latitude range (absolute) for hurricane corridor genesis zones.</summary>
    private const float HurricaneLatMin = 5f;
    private const float HurricaneLatMax = 20f;

    /// <summary>Sea-surface temperature threshold (°C) for hurricane genesis.</summary>
    private const float HurricaneSstThreshold = 26f;

    /// <summary>Latitude range (absolute) for jet-stream detection.</summary>
    private const float JetStreamLatMin = 30f;
    private const float JetStreamLatMax = 70f;

    /// <summary>
    /// Precipitation threshold (mm/yr) to qualify a region as monsoon-influenced.
    /// </summary>
    private const float MonsoonPrecipThreshold = 500f;

    // ─────────────────────────────────────────────────────────────────────────

    private uint _planetSeed;

    // ── Public entry point ────────────────────────────────────────────────────

    /// <summary>
    /// Run D8 flow routing, detect rivers / lakes / atmospheric features, and
    /// append results to <paramref name="registry"/>.  Also writes the computed
    /// flow-accumulation array into <see cref="SimulationState.RiverChannelMap"/>
    /// so that <see cref="ErosionEngine"/> can use it on the next erosion tick.
    /// </summary>
    public void Detect(
        SimulationState state,
        FeatureRegistry registry,
        uint planetSeed,
        long currentTick)
    {
        _planetSeed = planetSeed;
        var gs = state.GridSize;

        // ── D8 flow routing ──────────────────────────────────────────────────
        var flowDir  = ComputeFlowDirection(state.HeightMap, gs);
        var accumulation = ComputeFlowAccumulation(flowDir, gs);

        // Persist flow accumulation so ErosionEngine can boost channel erosion.
        Array.Copy(accumulation, state.RiverChannelMap, state.CellCount);

        // Catchment area (km²) and the rain falling on it (km² · mm/yr) for every cell.
        var cellArea = new float[state.CellCount];
        var cellRain = new float[state.CellCount];
        for (var i = 0; i < state.CellCount; i++)
        {
            cellArea[i] = (float)GridGeometry.CellAreaKm2(i, gs);
            cellRain[i] = cellArea[i] * state.PrecipitationMap[i];
        }
        var catchmentKm2 = Accumulate(flowDir, cellArea);
        var catchmentRain = Accumulate(flowDir, cellRain);

        // ── River features ───────────────────────────────────────────────────
        DetectRivers(state, flowDir, accumulation, catchmentKm2, catchmentRain, registry, currentTick);

        // ── Lake / inland-sea features ───────────────────────────────────────
        DetectLakes(state, flowDir, catchmentKm2, catchmentRain, registry, currentTick);

        // ── Atmospheric features ─────────────────────────────────────────────
        DetectItcz(state, registry, currentTick);
        DetectJetStreams(state, registry, currentTick);
        DetectMonsoonBelts(state, registry, currentTick);
        DetectHurricaneCorridors(state, registry, currentTick);
        DetectOceanCurrents(state, registry, currentTick);
    }

    // ── D8 flow direction ─────────────────────────────────────────────────────

    /// <summary>
    /// Returns the D8 flow-direction array.  Each element is the index of the
    /// steepest-descent neighbour (8-connected), or -1 for pit/ocean cells.
    /// Land cells only; ocean cells (height &lt; 0) are assigned -1.
    /// </summary>
    public static int[] ComputeFlowDirection(float[] heightMap, int gs)
    {
        var cc  = gs * gs;
        var dir = new int[cc];
        Array.Fill(dir, -1);

        for (var i = 0; i < cc; i++)
        {
            double h   = heightMap[i];
            if (h < 0) continue; // rivers end at the sea
            // Water flows from land into sea or to lower land cells.
            int row = i / gs, col = i % gs;
            var best   = -1;
            var bestDh = 0.0; // must be positive (flowing downhill)

            for (int dr = -1; dr <= 1; dr++)
            for (int dc = -1; dc <= 1; dc++)
            {
                if (dr == 0 && dc == 0) continue;
                int nr = row + dr;
                if (nr < 0 || nr >= gs) continue;
                int nc = (col + dc + gs) % gs;
                int ni = nr * gs + nc;
                var dh = h - heightMap[ni]; // positive = downhill
                if (dr != 0 && dc != 0) dh /= Math.Sqrt(2); // diagonal neighbours are farther away
                if (dh > bestDh) { bestDh = dh; best = ni; }
            }
            dir[i] = best;
        }
        return dir;
    }

    /// <summary>
    /// Computes flow accumulation (number of upstream cells that drain through
    /// each cell) using a topological upstream-to-downstream sweep.
    /// </summary>
    public static float[] ComputeFlowAccumulation(int[] flowDir, int gs)
    {
        var ones = new float[gs * gs];
        Array.Fill(ones, 1f); // every cell contributes at least itself
        return Accumulate(flowDir, ones);
    }

    /// <summary>Sums a per-cell amount over everything upstream of, and including, each cell.</summary>
    private static float[] Accumulate(int[] flowDir, float[] amount)
    {
        var cc    = flowDir.Length;
        var accum = (float[])amount.Clone();

        // Count in-degrees so we can do a proper topological sort.
        var inDeg = new int[cc];
        for (var i = 0; i < cc; i++)
            if (flowDir[i] >= 0) inDeg[flowDir[i]]++;

        // Enqueue cells with no upstream cells (sources).
        var queue = new Queue<int>();
        for (var i = 0; i < cc; i++)
            if (inDeg[i] == 0) queue.Enqueue(i);

        while (queue.Count > 0)
        {
            var ci = queue.Dequeue();
            var ds = flowDir[ci];
            if (ds < 0) continue;
            accum[ds] += accum[ci];
            if (--inDeg[ds] == 0) queue.Enqueue(ds);
        }
        return accum;
    }

    // ── River detection ───────────────────────────────────────────────────────

    private void DetectRivers(
        SimulationState state,
        int[] flowDir,
        float[] accumulation,
        float[] catchmentKm2,
        float[] catchmentRain,
        FeatureRegistry registry,
        long tick)
    {
        var gs = state.GridSize;
        var cc = state.CellCount;

        // Find all river outlet cells: land cells with accumulation above threshold
        // that drain into the sea (their downstream neighbour is ocean or -1/edge).
        var isOutlet = new bool[cc];
        for (var i = 0; i < cc; i++)
        {
            if (accumulation[i] < RiverAccumulationThreshold) continue;
            var ds = flowDir[i];
            // An outlet drains directly into the ocean (next cell is ocean) or has no outflow.
            bool drainsToSea = ds < 0 || state.HeightMap[ds] < 0f;
            if (drainsToSea && state.HeightMap[i] >= 0f)
                isOutlet[i] = true;
        }

        // Also treat cells as outlets if their downstream is ocean even if they
        // don't meet the full accumulation threshold but DO have high accumulation
        // (handles river mouths that span coastal cells).
        var visited = new bool[cc];
        int riverIdx = 0;

        foreach (var outlet in Enumerable.Range(0, cc).Where(i => isOutlet[i]))
        {
            if (visited[outlet]) continue;

            // Trace the main stem upstream: always follow the highest-accumulation upstream cell.
            var stem = TraceStem(outlet, flowDir, accumulation, visited, gs);
            if (stem.Count < MinRiverStemCells) continue;

            var (cLat, cLon) = GridGeometry.Centroid(stem, gs);
            var lengthKm     = ComputePathLengthKm(stem, gs);

            // Discharge at the mouth: runoff from the whole catchment. km²·mm/yr = 1000 m³/yr.
            const float SecondsPerYear = 3.156e7f;
            float meanPrecip = (float)stem.Average(i => state.PrecipitationMap[i]);
            float discharge  = catchmentRain[outlet] * 1000f * RunoffFraction / SecondsPerYear;

            // Delta classification at the outlet (first element of the stem list).
            int outletCell = stem[0];
            float gradient = lengthKm > 0f // m per km
                ? MathF.Abs(state.HeightMap[stem[^1]] - state.HeightMap[outletCell]) / lengthKm
                : 0f;
            string deltaType = gradient > 5f ? "fan_delta"
                             : meanPrecip > 800f ? "birdfoot_delta"
                             : "estuarine";

            var id   = FeatureDetectorService.MakeId(FeatureType.River, riverIdx);
            var name = FeatureNameGenerator.Generate(_planetSeed, FeatureType.River, riverIdx);
            var snap = new FeatureSnapshot(tick, long.MaxValue, name, cLat, cLon,
                0f, FeatureStatus.Active, null, null, null);
            var feature = new DetectedFeature
            {
                Id         = id,
                Type       = FeatureType.River,
                CellIndices = [.. stem],
            };
            feature.History.Add(snap);
            feature.Metrics["river_length_km"] = lengthKm;
            feature.Metrics["discharge_m3s"]   = discharge;
            feature.Metrics["catchment_km2"]   = catchmentKm2[outlet];
            feature.Metrics["gradient"]        = gradient;
            feature.Metrics[deltaType]         = 1f;

            registry.Features[id] = feature;
            riverIdx++;
        }
    }

    /// <summary>
    /// Traces the main stem of a river upstream from <paramref name="outlet"/>
    /// by always following the upstream cell with the highest flow accumulation.
    /// </summary>
    private static List<int> TraceStem(int outlet, int[] flowDir, float[] accumulation,
        bool[] visited, int gs)
    {
        var cc   = gs * gs;
        var stem = new List<int> { outlet };
        visited[outlet] = true;

        // Build reverse-flow map: for each cell, which cells drain into it?
        // This is O(N) and reusable per outlet via a local scan.
        var current = outlet;
        while (true)
        {
            // Find the unvisited upstream neighbour with the highest accumulation.
            int row = current / gs, col = current % gs;
            var best    = -1;
            var bestAcc = 0f;

            for (int dr = -1; dr <= 1; dr++)
            for (int dc = -1; dc <= 1; dc++)
            {
                if (dr == 0 && dc == 0) continue;
                int nr = row + dr;
                if (nr < 0 || nr >= gs) continue;
                int nc  = (col + dc + gs) % gs;
                int ni  = nr * gs + nc;
                if (visited[ni]) continue;
                if (flowDir[ni] != current) continue; // must actually drain here
                if (accumulation[ni] > bestAcc) { bestAcc = accumulation[ni]; best = ni; }
            }

            if (best < 0) break; // no more upstream cells
            visited[best] = true;
            stem.Add(best);
            current = best;
        }
        return stem;
    }

    // ── Lake / Inland Sea detection ───────────────────────────────────────────

    private void DetectLakes(
        SimulationState state,
        int[] flowDir,
        float[] catchmentKm2,
        float[] catchmentRain,
        FeatureRegistry registry,
        long tick)
    {
        var gs      = state.GridSize;
        var cc      = state.CellCount;
        var flooded = new bool[cc];

        // Endorheic basin sinks: land cells with no outflow (flowDir == -1).
        int lakeIdx = 0;
        for (var sink = 0; sink < cc; sink++)
        {
            if (flooded[sink]) continue;
            if (flowDir[sink] != -1) continue;
            if (state.HeightMap[sink] < 0f) continue; // skip the sea

            var (cells, basinKm2, isFull) = FillDepression(sink, state, flowDir, catchmentKm2, catchmentRain, flooded);
            if (cells.Count == 0) continue;
            foreach (var ci in cells) flooded[ci] = true;

            var areaKm2 = GridGeometry.AreaKm2(cells, gs);
            if (areaKm2 < LakeMinKm2) continue;

            var (cLat, cLon) = GridGeometry.Centroid(cells, gs);
            float meanPrecip = (float)cells.Average(i => state.PrecipitationMap[i]);

            var type = areaKm2 >= InlandSeaMinKm2 ? FeatureType.InlandSea : FeatureType.Lake;
            var id   = FeatureDetectorService.MakeId(type, lakeIdx);
            var name = FeatureNameGenerator.Generate(_planetSeed, type, lakeIdx);
            var snap = new FeatureSnapshot(tick, long.MaxValue, name, cLat, cLon,
                areaKm2, FeatureStatus.Active, null, null, null);
            var feature = new DetectedFeature
            {
                Id          = id,
                Type        = type,
                CellIndices = cells,
            };
            feature.History.Add(snap);
            feature.Metrics["area_km2"]      = areaKm2;
            feature.Metrics["catchment_km2"] = basinKm2;
            // A lake that never overflows keeps every salt its rivers bring in.
            feature.Metrics["is_saline"]     = isFull ? 0f : 1f;
            feature.Metrics["mean_precip_mm"] = meanPrecip;

            registry.Features[id] = feature;
            lakeIdx++;
        }
    }

    /// <summary>
    /// Floods the depression around <paramref name="sink"/>, lowest ground first, until the water
    /// reaches a pass and spills out, or until evaporation from the surface balances the inflow.
    /// Returns the lake's own cells, its catchment, and whether it is full to the pass.
    /// </summary>
    private static (List<int> cells, float basinKm2, bool isFull) FillDepression(
        int sink, SimulationState state, int[] flowDir,
        float[] catchmentKm2, float[] catchmentRain, bool[] flooded)
    {
        var gs = state.GridSize;
        var hm = state.HeightMap;
        var cells = new List<int>();
        var seen = new HashSet<int> { sink };
        var frontier = new PriorityQueue<int, float>();
        frontier.Enqueue(sink, hm[sink]);

        float level = hm[sink], areaKm2 = 0f, basinKm2 = 0f, inflow = 0f;
        // Open-water evaporation (mm/yr), rising with temperature; some always occurs.
        var evaporation = Math.Max(100f, 500f + 40f * state.TemperatureMap[sink]);
        Span<int> neighbors = stackalloc int[8];

        while (frontier.TryDequeue(out var ci, out var h))
        {
            if (h < level || flooded[ci])
            {
                // Found lower ground, or another lake, beyond the pass: the water spills there.
                cells.RemoveAll(i => hm[i] >= level && i != sink);
                return (cells, basinKm2, true);
            }
            level = h;
            if (flowDir[ci] < 0) // flat floors have several sinks that share one lake
            {
                basinKm2 += catchmentKm2[ci];
                inflow += catchmentRain[ci] * RunoffFraction;
            }

            var cellKm2 = (float)GridGeometry.CellAreaKm2(ci, gs);
            if (cells.Count > 0 && (areaKm2 + cellKm2) * evaporation > inflow) return (cells, basinKm2, false);
            cells.Add(ci);
            areaKm2 += cellKm2;

            foreach (var ni in neighbors[..GridGeometry.Neighbors8(ci, gs, neighbors)])
                if (seen.Add(ni)) frontier.Enqueue(ni, hm[ni]);
        }
        return (cells, basinKm2, false);
    }

    /// <summary>
    /// The cells water passes through from <paramref name="cell"/> downhill, continuing over the
    /// sea floor to the first cell with no lower neighbour.
    /// </summary>
    public static List<int> TraceDownhill(float[] heightMap, int gs, int cell)
    {
        var path = new List<int> { cell };
        Span<int> neighbors = stackalloc int[8];
        while (true)
        {
            var next = -1;
            var steepest = 0.0;
            foreach (var ni in neighbors[..GridGeometry.Neighbors8(cell, gs, neighbors)])
            {
                double drop = heightMap[cell] - heightMap[ni];
                if (ni / gs != cell / gs && ni % gs != cell % gs) drop /= Math.Sqrt(2); // as in the flow directions
                if (drop > steepest) { steepest = drop; next = ni; }
            }
            if (next < 0) return path;
            path.Add(next);
            cell = next;
        }
    }

    // ── Atmospheric features ──────────────────────────────────────────────────

    /// <summary>
    /// Detects the Inter-Tropical Convergence Zone (ITCZ): the latitude band with
    /// highest surface precipitation within ±30° of the equator.
    /// </summary>
    private void DetectItcz(SimulationState state, FeatureRegistry registry, long tick)
    {
        var gs = state.GridSize;

        // Compute mean precipitation per latitude row.
        var rowPrecip = new float[gs];
        for (int row = 0; row < gs; row++)
        {
            float sum = 0f;
            for (int col = 0; col < gs; col++)
                sum += state.PrecipitationMap[row * gs + col];
            rowPrecip[row] = sum / gs;
        }

        // Restrict to the equatorial belt (±ItczSearchBelt degrees).
        // Row mapping: row = (90 - lat) / 180 * gs  (row 0 = north pole, row gs/2 = equator).
        // lat = +(ItczSearchBelt) → rowMin = (90 - ItczSearchBelt) / 180 * gs
        // lat = -(ItczSearchBelt) → rowMax = (90 + ItczSearchBelt) / 180 * gs
        int rowMin = (int)((90f - ItczSearchBelt) / 180f * gs);
        int rowMax = (int)((90f + ItczSearchBelt) / 180f * gs);
        rowMin = Math.Clamp(rowMin, 0, gs - 1);
        rowMax = Math.Clamp(rowMax, 0, gs - 1);

        int   bestRow   = rowMin;
        float bestPrecip = rowPrecip[rowMin];
        for (int r = rowMin + 1; r <= rowMax; r++)
        {
            if (rowPrecip[r] > bestPrecip)
            {
                bestPrecip = rowPrecip[r];
                bestRow    = r;
            }
        }

        float itczLat = (float)GridGeometry.RowLatDeg(bestRow, gs);

        var id   = FeatureDetectorService.MakeId(FeatureType.ITCZ, 0);
        var name = FeatureNameGenerator.Generate(_planetSeed, FeatureType.ITCZ, 0);
        var snap = new FeatureSnapshot(tick, long.MaxValue, name, itczLat, 0f,
            0f, FeatureStatus.Active, null, null, null);
        var feature = new DetectedFeature { Id = id, Type = FeatureType.ITCZ };
        feature.History.Add(snap);
        feature.Metrics["latitude"]        = itczLat;
        feature.Metrics["mean_precip_mm"]  = bestPrecip;

        registry.Features[id] = feature;
    }

    /// <summary>
    /// Detects polar and subtropical jet streams as latitude bands with maximal
    /// zonal (east-west) wind speed at mid-latitudes (30°–70°).
    /// </summary>
    private void DetectJetStreams(SimulationState state, FeatureRegistry registry, long tick)
    {
        var gs = state.GridSize;

        // Compute mean |windU| per latitude row in the 30–70° bands (both hemispheres).
        // North hemisphere rows have row < gs/2; south hemisphere rows > gs/2.
        int jetIdx = 0;
        foreach (int hemisphere in new[] { 1, -1 }) // north, south
        {
            int rStart = hemisphere > 0
                ? (int)((90f - JetStreamLatMax) / 180f * gs)
                : (int)((90f + JetStreamLatMin) / 180f * gs);
            int rEnd = hemisphere > 0
                ? (int)((90f - JetStreamLatMin) / 180f * gs)
                : (int)((90f + JetStreamLatMax) / 180f * gs);

            rStart = Math.Clamp(rStart, 0, gs - 1);
            rEnd   = Math.Clamp(rEnd,   0, gs - 1);
            if (rStart > rEnd) (rStart, rEnd) = (rEnd, rStart);

            int bestRow = rStart;
            float bestWind = 0f;
            for (int row = rStart; row <= rEnd; row++)
            {
                float windRow = 0f;
                for (int col = 0; col < gs; col++)
                    windRow += MathF.Abs(state.WindUMap[row * gs + col]);
                windRow /= gs;
                if (windRow > bestWind) { bestWind = windRow; bestRow = row; }
            }

            float jetLat = (float)GridGeometry.RowLatDeg(bestRow, gs);
            var id   = FeatureDetectorService.MakeId(FeatureType.JetStream, jetIdx);
            var name = FeatureNameGenerator.Generate(_planetSeed, FeatureType.JetStream, jetIdx);
            var snap = new FeatureSnapshot(tick, long.MaxValue, name, jetLat, 0f,
                0f, FeatureStatus.Active, null, null, null);
            var feature = new DetectedFeature { Id = id, Type = FeatureType.JetStream };
            for (int row = 0; row < gs; row++)
            {
                if (Math.Abs(GridGeometry.RowLatDeg(row, gs) - jetLat) > JetHalfWidthDeg && row != bestRow) continue;
                for (int col = 0; col < gs; col++) feature.CellIndices.Add(row * gs + col);
            }
            feature.History.Add(snap);
            feature.Metrics["latitude"]       = jetLat;
            feature.Metrics["mean_wind_ms"]   = bestWind;

            registry.Features[id] = feature;
            jetIdx++;
        }
    }

    /// <summary>
    /// Detects monsoon belts: land regions with high mean annual precipitation
    /// (proxy for strong seasonal moisture delivery by prevailing winds).
    /// </summary>
    private void DetectMonsoonBelts(SimulationState state, FeatureRegistry registry, long tick)
    {
        var gs = state.GridSize;
        var cc = state.CellCount;

        // Collect land cells exceeding the monsoon precipitation threshold.
        var monsoonCells = new List<int>();
        for (var i = 0; i < cc; i++)
        {
            if (state.HeightMap[i] < 0f) continue;
            if (Math.Abs(GridGeometry.RowLatDeg(i / gs, gs)) > MonsoonLatMax) continue;
            if (state.PrecipitationMap[i] >= MonsoonPrecipThreshold)
                monsoonCells.Add(i);
        }

        if (monsoonCells.Count == 0) return;

        var (cLat, cLon) = GridGeometry.Centroid(monsoonCells, gs);
        float meanPrecip = (float)monsoonCells.Average(i => state.PrecipitationMap[i]);

        var id   = FeatureDetectorService.MakeId(FeatureType.MonsoonBelt, 0);
        var name = FeatureNameGenerator.Generate(_planetSeed, FeatureType.MonsoonBelt, 0);
        var snap = new FeatureSnapshot(tick, long.MaxValue, name, cLat, cLon,
            0f, FeatureStatus.Active, null, null, null);
        var feature = new DetectedFeature { Id = id, Type = FeatureType.MonsoonBelt, CellIndices = monsoonCells };
        feature.History.Add(snap);
        feature.Metrics["cell_count"]      = monsoonCells.Count;
        feature.Metrics["mean_precip_mm"]  = meanPrecip;

        registry.Features[id] = feature;
    }

    /// <summary>
    /// Detects hurricane corridors: ocean regions with SST > 26 °C at latitudes
    /// 5°–20° (both hemispheres) where Coriolis force is non-negligible.
    /// </summary>
    private void DetectHurricaneCorridors(SimulationState state, FeatureRegistry registry, long tick)
    {
        var gs = state.GridSize;
        var cc = state.CellCount;

        int corrIdx = 0;
        // Check both hemispheres.
        foreach (int hemisphere in new[] { 1, -1 })
        {
            var corridorCells = new List<int>();
            for (var i = 0; i < cc; i++)
            {
                if (state.HeightMap[i] >= 0f) continue; // ocean only
                float lat = (float)GridGeometry.RowLatDeg(i / gs, gs);
                float absLat = MathF.Abs(lat);
                if (absLat < HurricaneLatMin || absLat > HurricaneLatMax) continue;
                if (hemisphere > 0 && lat < 0) continue;
                if (hemisphere < 0 && lat > 0) continue;
                if (state.TemperatureMap[i] < HurricaneSstThreshold) continue;
                corridorCells.Add(i);
            }

            if (corridorCells.Count == 0) continue;

            var (cLat, cLon) = GridGeometry.Centroid(corridorCells, gs);
            float meanSst    = (float)corridorCells.Average(i => state.TemperatureMap[i]);

            var id   = FeatureDetectorService.MakeId(FeatureType.HurricaneCorridor, corrIdx);
            var name = FeatureNameGenerator.Generate(_planetSeed, FeatureType.HurricaneCorridor, corrIdx);
            var snap = new FeatureSnapshot(tick, long.MaxValue, name, cLat, cLon,
                0f, FeatureStatus.Active, null, null, null);
            var feature = new DetectedFeature { Id = id, Type = FeatureType.HurricaneCorridor, CellIndices = corridorCells };
            feature.History.Add(snap);
            feature.Metrics["cell_count"]  = corridorCells.Count;
            feature.Metrics["mean_sst_c"]  = meanSst;

            registry.Features[id] = feature;
            corrIdx++;
        }
    }

    /// <summary>Registers the warm boundary currents that this planet's coastlines produce.</summary>
    private void DetectOceanCurrents(SimulationState state, FeatureRegistry registry, long tick)
    {
        var index = 0;
        foreach (var current in OceanCurrents.FindBoundaryCurrents(state.HeightMap, state.GridSize))
        {
            var id   = FeatureDetectorService.MakeId(FeatureType.OceanCurrentSystem, index);
            var name = FeatureNameGenerator.Generate(_planetSeed, FeatureType.OceanCurrentSystem, index);
            var feature = new DetectedFeature
            {
                Id = id, Type = FeatureType.OceanCurrentSystem, CellIndices = current.CellIndices,
            };
            feature.History.Add(new FeatureSnapshot(tick, long.MaxValue, name,
                (float)current.CenterLat, (float)current.CenterLon, 0f, FeatureStatus.Active, null, null, null));
            feature.Metrics["cell_count"] = current.CellIndices.Count;
            feature.Metrics["mean_sst_c"] = (float)current.CellIndices.Average(i => state.TemperatureMap[i]);
            registry.Features[id] = feature;
            index++;
        }
    }

    // ── Geometry helpers ──────────────────────────────────────────────────────

    /// <summary>Approximate path length in km along a list of grid-cell indices.</summary>
    private static float ComputePathLengthKm(List<int> stem, int gs)
    {
        if (stem.Count < 2) return 0f;
        double totalKm = 0;
        for (int k = 1; k < stem.Count; k++)
        {
            var (lat1, lon1) = GridGeometry.CellToLatLon(stem[k - 1], gs);
            var (lat2, lon2) = GridGeometry.CellToLatLon(stem[k],     gs);
            totalKm += CrossSectionEngine.CentralAngle(lat1, lon1, lat2, lon2) * GridGeometry.EarthRadiusKm;
        }
        return (float)totalKm;
    }
}

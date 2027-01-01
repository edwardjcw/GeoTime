using System.Globalization;
using GeoTime.Core.Engines;
using GeoTime.Core.Models;

namespace GeoTime.Core.Services;

/// <summary>
/// Phase L4: Tracks feature changes between detections and maintains a full temporal
/// biography for every <see cref="DetectedFeature"/> in the
/// <see cref="FeatureRegistry"/>.
/// <para>
/// The detector numbers features in scan order, so its IDs mean nothing from one detection to the
/// next. This class gives features their identity: each new detection is matched to the previous
/// one by type and cell overlap, and a matched feature keeps its ID, name and history.
/// The result is one of:
/// </para>
/// <list type="table">
/// <item><term>FEATURE_BORN</term><description>Nothing matches: a new ID that was never used before.</description></item>
/// <item><term>FEATURE_EXTINCT</term><description>Component no longer present; closed exactly once.</description></item>
/// <item><term>FEATURE_SPLIT</term><description>The largest part keeps the identity; other parts are new and record SplitFromId.</description></item>
/// <item><term>FEATURE_MERGE</term><description>The best match keeps the identity; the others close with MergedIntoId.</description></item>
/// <item><term>AREA_SHIFT_MAJOR</term><description>Area changed by &gt; 20 %.</description></item>
/// <item><term>SUBMERGENCE</term><description>Continental region dropped below sea level.</description></item>
/// <item><term>EXPOSURE</term><description>Oceanic region rose above sea level.</description></item>
/// </list>
/// </summary>
public sealed class FeatureEvolutionTracker
{
    // ── Thresholds ─────────────────────────────────────────────────────────────

    /// <summary>Minimum fractional area change to trigger AREA_SHIFT_MAJOR.</summary>
    private const float AreaShiftThreshold = 0.20f;

    /// <summary>Centroid movement (great-circle degrees) that is worth a new snapshot.</summary>
    private const double CentroidShiftDeg = 5.0;

    /// <summary>
    /// Shared cells, as a fraction of the smaller feature, needed to call two features the same.
    /// Also the fraction of a vanished feature that must lie inside another to call it a merge.
    /// </summary>
    private const double CellOverlapFraction = 0.30;

    /// <summary>Fraction of a new feature that must come from one parent to call it a split.</summary>
    private const double SplitOverlapFraction = 0.50;

    /// <summary>An absorbed feature at least this large relative to the survivor renames it.</summary>
    private const float MergeRenameFraction = 0.50f;

    /// <summary>Tick interval at which an age-honorific suffix may be appended.</summary>
    private const long AgeMilestoneTicks = 500L;

    /// <summary>Extinct features kept in the registry. Older, short-lived ones are dropped first.</summary>
    public const int MaxExtinctFeatures = 200;

    /// <summary>Snapshots kept per feature: the first (its origin) and the most recent ones.</summary>
    public const int MaxHistorySnapshots = 64;

    private const int MaxFormerNames = 32;

    // ── Entry point ────────────────────────────────────────────────────────────

    /// <summary>
    /// Merge <paramref name="currentRegistry"/> (freshly detected) with
    /// <paramref name="previousRegistry"/> (the persistent registry), recording change events and
    /// evolving names as appropriate. The merged registry is built separately and then replaces
    /// <paramref name="state"/>.FeatureRegistry, so concurrent readers never see it half-done.
    /// </summary>
    public void Track(
        SimulationState state,
        FeatureRegistry previousRegistry,
        FeatureRegistry currentRegistry,
        long currentTick)
    {
        var merged = new FeatureRegistry
        {
            LastUpdatedTick = currentTick,
            PlanetSeed = currentRegistry.PlanetSeed != 0 ? currentRegistry.PlanetSeed : previousRegistry.PlanetSeed,
            NextFeatureIndex = CollectNextIndices(previousRegistry),
        };

        var previousLive = previousRegistry.Features.Values.Where(IsLive).ToList();
        var extinct = previousRegistry.Features.Values.Where(f => f.History.Count > 0 && !IsLive(f)).ToList();
        var current = currentRegistry.Features.Values.Where(f => f.History.Count > 0).ToList();

        var usedNames = new HashSet<string>(previousLive.Select(f => f.Current.Name));
        var tracked = new Dictionary<DetectedFeature, DetectedFeature>(ReferenceEqualityComparer.Instance);

        foreach (var kind in current.Concat(previousLive).Select(f => KindOf(f.Type)).Distinct().ToList())
        {
            var prev = previousLive.Where(f => KindOf(f.Type) == kind).ToList();
            var curr = current.Where(f => KindOf(f.Type) == kind).ToList();
            var overlaps = CountOverlaps(prev, curr, state.CellCount);
            var parentOf = Match(kind, prev, curr, overlaps); // curr index → prev index, or -1

            for (var c = 0; c < curr.Count; c++)
            {
                if (parentOf[c] >= 0)
                {
                    tracked[curr[c]] = Continue(prev[parentOf[c]], curr[c], currentTick, merged.PlanetSeed);
                    continue;
                }
                var parent = IsTerritorial(kind) ? FindSplitParent(c, prev, curr, overlaps) : null;
                tracked[curr[c]] = Begin(curr[c], parent, currentTick, merged, usedNames);
            }

            foreach (var p in Enumerable.Range(0, prev.Count).Except(parentOf))
            {
                var absorber = IsTerritorial(kind) ? FindAbsorber(p, prev, curr, overlaps) : null;
                if (absorber == null)
                {
                    extinct.Add(Close(prev[p], currentTick, null));
                    continue;
                }
                var survivor = tracked[absorber];
                extinct.Add(Close(prev[p], currentTick, survivor.Id));
                Absorb(survivor, prev[p], absorber, currentTick, merged.PlanetSeed);
            }
        }

        // Keep the detector's order for live features; extinct ones follow.
        foreach (var feature in current) merged.Features[tracked[feature].Id] = tracked[feature];
        foreach (var feature in RetainExtinct(extinct, merged.Features.Values))
            merged.Features.TryAdd(feature.Id, feature);

        state.FeatureRegistry = merged;
    }

    private static bool IsLive(DetectedFeature f)
        => f.History.Count > 0 && f.Current.Status != FeatureStatus.Extinct;

    // ── Type groups ───────────────────────────────────────────────────────────

    /// <summary>
    /// Types that can turn into one another as a feature grows or shrinks share a kind
    /// (an island can become a continent), so they are matched together.
    /// </summary>
    private static FeatureType KindOf(FeatureType type) => type switch
    {
        FeatureType.Island or FeatureType.IslandChain => FeatureType.Continent,
        FeatureType.Sea => FeatureType.Ocean,
        FeatureType.InlandSea => FeatureType.Lake,
        _ => type,
    };

    /// <summary>Kinds that cover area, for which splitting and merging are meaningful.</summary>
    private static bool IsTerritorial(FeatureType kind) => kind
        is FeatureType.Continent or FeatureType.Ocean or FeatureType.Lake
        or FeatureType.MountainRange or FeatureType.TectonicPlate or FeatureType.Craton;

    /// <summary>
    /// How far (degrees) a feature of this kind may move between detections and still be recognised
    /// by position alone. Only for thin or point-like features, whose cells may not overlap at all.
    /// </summary>
    private static double PositionToleranceDeg(FeatureType kind) => kind switch
    {
        FeatureType.ImpactBasin => 2,
        FeatureType.River or FeatureType.Lake or FeatureType.Suture or FeatureType.Orogen => 5,
        FeatureType.HotspotChain or FeatureType.OceanCurrentSystem => 10,
        _ => 0,
    };

    // ── Matching ──────────────────────────────────────────────────────────────

    /// <summary>Shared cell counts for every overlapping (previous, current) pair of one kind.</summary>
    private static Dictionary<(int prev, int curr), int> CountOverlaps(
        List<DetectedFeature> prev, List<DetectedFeature> curr, int cellCount)
    {
        var overlaps = new Dictionary<(int, int), int>();
        if (prev.Count == 0 || curr.Count == 0) return overlaps;

        // Features of one kind do not share cells, so one owner per cell is enough.
        var owner = new int[cellCount];
        for (var p = 0; p < prev.Count; p++)
            foreach (var ci in prev[p].CellIndices)
                if ((uint)ci < (uint)cellCount) owner[ci] = p + 1;

        for (var c = 0; c < curr.Count; c++)
            foreach (var ci in curr[c].CellIndices)
            {
                if ((uint)ci >= (uint)cellCount || owner[ci] == 0) continue;
                var key = (owner[ci] - 1, c);
                overlaps[key] = overlaps.GetValueOrDefault(key) + 1;
            }
        return overlaps;
    }

    private static int[] Match(FeatureType kind, List<DetectedFeature> prev, List<DetectedFeature> curr,
        Dictionary<(int prev, int curr), int> overlaps)
    {
        var parentOf = new int[curr.Count];
        Array.Fill(parentOf, -1);
        var taken = new bool[prev.Count];

        void Pair(int p, int c)
        {
            if (taken[p] || parentOf[c] >= 0) return;
            taken[p] = true;
            parentOf[c] = p;
        }

        // A plate carries its own number, which is better evidence than where it is now.
        if (kind == FeatureType.TectonicPlate)
            for (var c = 0; c < curr.Count; c++)
            {
                if (curr[c].AssociatedPlateIds.Count == 0) continue;
                var plateId = curr[c].AssociatedPlateIds[0];
                var p = prev.FindIndex(f => f.AssociatedPlateIds.Contains(plateId));
                if (p >= 0) Pair(p, c);
            }

        // Best overlap first (Jaccard index), so the largest part of a split keeps the identity.
        foreach (var ((p, c), _) in overlaps
                     .Where(o => o.Value >= CellOverlapFraction
                         * Math.Min(prev[o.Key.prev].CellIndices.Count, curr[o.Key.curr].CellIndices.Count))
                     .OrderByDescending(o => (double)o.Value
                         / (prev[o.Key.prev].CellIndices.Count + curr[o.Key.curr].CellIndices.Count - o.Value))
                     .ThenBy(o => o.Key.prev).ThenBy(o => o.Key.curr))
            Pair(p, c);

        switch (kind)
        {
            // At most one of each exists.
            case FeatureType.ITCZ or FeatureType.MonsoonBelt or FeatureType.Rift or FeatureType.SubductionZone:
                if (prev.Count == 1 && curr.Count == 1) Pair(0, 0);
                break;
            // One per hemisphere.
            case FeatureType.JetStream or FeatureType.HurricaneCorridor:
                for (var c = 0; c < curr.Count; c++)
                {
                    var north = curr[c].Current.CenterLat >= 0;
                    var p = prev.FindIndex(f => f.Current.CenterLat >= 0 == north);
                    if (p >= 0) Pair(p, c);
                }
                break;
        }

        var tolerance = PositionToleranceDeg(kind);
        if (tolerance > 0)
        {
            var near = new List<(double distance, int p, int c)>();
            for (var c = 0; c < curr.Count; c++)
            {
                if (parentOf[c] >= 0) continue;
                for (var p = 0; p < prev.Count; p++)
                {
                    if (taken[p]) continue;
                    var distance = DistanceDeg(prev[p].Current, curr[c].Current);
                    if (distance <= tolerance) near.Add((distance, p, c));
                }
            }
            near.Sort();
            foreach (var (_, p, c) in near) Pair(p, c);
        }
        return parentOf;
    }

    private static DetectedFeature? FindSplitParent(int c, List<DetectedFeature> prev, List<DetectedFeature> curr,
        Dictionary<(int prev, int curr), int> overlaps)
    {
        for (var p = 0; p < prev.Count; p++)
            if (overlaps.TryGetValue((p, c), out var shared)
                && shared >= SplitOverlapFraction * curr[c].CellIndices.Count)
                return prev[p];
        return null;
    }

    private static DetectedFeature? FindAbsorber(int p, List<DetectedFeature> prev, List<DetectedFeature> curr,
        Dictionary<(int prev, int curr), int> overlaps)
    {
        var best = -1;
        var bestShared = 0;
        for (var c = 0; c < curr.Count; c++)
            if (overlaps.TryGetValue((p, c), out var shared) && shared > bestShared)
                (best, bestShared) = (c, shared);
        return best >= 0 && bestShared >= CellOverlapFraction * prev[p].CellIndices.Count ? curr[best] : null;
    }

    private static double DistanceDeg(FeatureSnapshot a, FeatureSnapshot b)
        => GridGeometry.GreatCircleDeg(a.CenterLat, a.CenterLon, b.CenterLat, b.CenterLon);

    // ── IDs ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Next unused index per type. Stored in the registry so an ID is never reused, even after the
    /// extinct feature that owned it has been dropped. Older saves without it fall back to the IDs.
    /// </summary>
    private static Dictionary<string, int> CollectNextIndices(FeatureRegistry registry)
    {
        var next = new Dictionary<string, int>(registry.NextFeatureIndex);
        foreach (var id in registry.Features.Keys)
        {
            var split = id.LastIndexOf('_');
            if (split < 0 || !int.TryParse(id.AsSpan(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                continue;
            var prefix = id[..split];
            next[prefix] = Math.Max(next.GetValueOrDefault(prefix), index + 1);
        }
        return next;
    }

    private static int AllocateIndex(FeatureRegistry registry, FeatureType type)
    {
        var prefix = FeatureDetectorService.IdPrefix(type);
        var index = registry.NextFeatureIndex.GetValueOrDefault(prefix);
        registry.NextFeatureIndex[prefix] = index + 1;
        return index;
    }

    // ── Feature transitions ───────────────────────────────────────────────────

    /// <summary>A copy of a detection under another ID, with empty history and names.</summary>
    private static DetectedFeature WithIdentity(DetectedFeature detected, string id) => new()
    {
        Id = id,
        Type = detected.Type,
        AssociatedPlateIds = detected.AssociatedPlateIds,
        CellIndices = detected.CellIndices,
        Metrics = detected.Metrics,
    };

    /// <summary>A new feature, either born or split from <paramref name="parent"/>.</summary>
    private static DetectedFeature Begin(DetectedFeature detected, DetectedFeature? parent, long currentTick,
        FeatureRegistry registry, HashSet<string> usedNames)
    {
        var index = AllocateIndex(registry, detected.Type);
        var feature = WithIdentity(detected, FeatureDetectorService.MakeId(detected.Type, index));

        var name = "";
        // "North Kar" is a good name for a part of Kar; "Lesser North Kar" is not, so parts of
        // parts get a name of their own.
        if (parent != null && !FeatureNameGenerator.HasDirectionalPrefix(parent.Current.Name))
            name = FirstUnused(k => FeatureNameGenerator.Evolve(parent.Current.Name,
                NameChangeReason.Split, registry.PlanetSeed, detected.Type, index + k), usedNames);
        if (name == "")
            name = FirstUnused(k => FeatureNameGenerator.Generate(
                registry.PlanetSeed, detected.Type, index + k * 100_000), usedNames);
        if (name == "") name = detected.Current.Name;
        usedNames.Add(name);

        feature.History.Add(detected.Current with
        {
            SimTickCreated = currentTick,
            Name = name,
            SplitFromId = parent?.Id,
        });
        if (parent != null) InheritFormerNames(feature, parent);
        return feature;
    }

    private static string FirstUnused(Func<int, string> candidate, HashSet<string> usedNames)
    {
        for (var k = 0; k < 20; k++)
        {
            var name = candidate(k);
            if (!usedNames.Contains(name)) return name;
        }
        return "";
    }

    /// <summary>
    /// The same feature in a new detection: keeps ID, name and history, and gains a snapshot only
    /// when it has meaningfully changed.
    /// </summary>
    private static DetectedFeature Continue(DetectedFeature prev, DetectedFeature detected, long currentTick, uint seed)
    {
        var feature = WithIdentity(detected, prev.Id);
        feature.History.AddRange(prev.History);
        feature.FormerNames.AddRange(prev.FormerNames);

        var prevSnap = prev.Current;
        var currSnap = detected.Current;
        var (changed, newStatus, nameReason) = ClassifyChange(prevSnap, currSnap);
        if (!changed) return feature;

        var name = prevSnap.Name;
        if (nameReason.HasValue)
        {
            AddFormerName(feature, name);
            name = FeatureNameGenerator.Evolve(name, nameReason.Value, seed, prev.Type, prev.History.Count);
        }

        // Age milestone honorific.
        long age = currentTick - prev.History[0].SimTickCreated;
        if (age > 0 && age % AgeMilestoneTicks == 0)
        {
            AddFormerName(feature, name);
            name = FeatureNameGenerator.Evolve(name, NameChangeReason.RenameByAge, seed, prev.Type, (int)(age / AgeMilestoneTicks));
        }

        AddSnapshot(feature, currSnap with { SimTickCreated = currentTick, Name = name, Status = newStatus });
        return feature;
    }

    /// <summary>
    /// Analyses the transition between <paramref name="prev"/> and
    /// <paramref name="curr"/> snapshots and returns whether a meaningful
    /// change occurred.
    /// </summary>
    private static (bool changed, FeatureStatus status, NameChangeReason? reason)
        ClassifyChange(FeatureSnapshot prev, FeatureSnapshot curr)
    {
        // Submergence: feature was above sea level, area has shrunk dramatically.
        if (prev.Status is FeatureStatus.Active or FeatureStatus.Nascent
         && curr.Status == FeatureStatus.Submerged)
            return (true, FeatureStatus.Submerged, NameChangeReason.Submergence);

        // Exposure: feature was submerged, now above sea level.
        if (prev.Status == FeatureStatus.Submerged
         && curr.Status is FeatureStatus.Active or FeatureStatus.Exposed)
            return (true, FeatureStatus.Exposed, NameChangeReason.Exposure);

        // Major area shift (> 20%).
        if (prev.AreaKm2 > 0f
         && MathF.Abs(curr.AreaKm2 - prev.AreaKm2) / prev.AreaKm2 > AreaShiftThreshold)
            return (true, curr.Status, null);

        // Significant centroid movement; great-circle, so crossing 180° is not a jump.
        if (DistanceDeg(prev, curr) > CentroidShiftDeg)
            return (true, curr.Status, null);

        return (false, curr.Status, null);
    }

    /// <summary>Record that <paramref name="absorbed"/> has become part of <paramref name="survivor"/>.</summary>
    private static void Absorb(DetectedFeature survivor, DetectedFeature absorbed, DetectedFeature detected,
        long currentTick, uint seed)
    {
        InheritFormerNames(survivor, absorbed);

        // Only a union of comparable partners earns a new name; a continent that sweeps up an
        // island keeps its own.
        var survivorArea = survivor.History.LastOrDefault(s => s.SimTickCreated < currentTick)?.AreaKm2 ?? 0f;
        if (survivorArea <= 0f || absorbed.Current.AreaKm2 < MergeRenameFraction * survivorArea) return;

        var oldName = survivor.Current.Name;
        AddFormerName(survivor, oldName);
        var snapshot = detected.Current with
        {
            SimTickCreated = currentTick,
            Name = FeatureNameGenerator.Evolve(oldName, NameChangeReason.Merge, seed, survivor.Type, survivor.History.Count),
        };
        if (survivor.Current.SimTickCreated == currentTick) survivor.History[^1] = snapshot;
        else AddSnapshot(survivor, snapshot);
    }

    /// <summary>
    /// The closed form of a feature that has just disappeared. Its cells are dropped: they now
    /// belong to other features, and keeping them would report it as still being there.
    /// </summary>
    private static DetectedFeature Close(DetectedFeature feature, long currentTick, string? mergedIntoId)
    {
        var closed = new DetectedFeature { Id = feature.Id, Type = feature.Type };
        closed.History.AddRange(feature.History);
        closed.AssociatedPlateIds.AddRange(feature.AssociatedPlateIds);
        closed.FormerNames.AddRange(feature.FormerNames);
        foreach (var (key, value) in feature.Metrics) closed.Metrics[key] = value;
        closed.Metrics["final_cell_count"] = feature.CellIndices.Count;
        closed.Metrics[mergedIntoId != null ? "event_merge_tick" : "event_extinct_tick"] = currentTick;

        closed.History[^1] = feature.Current with
        {
            SimTickExtinct = currentTick,
            Status = FeatureStatus.Extinct,
            MergedIntoId = mergedIntoId,
        };
        return closed;
    }

    private static void AddSnapshot(DetectedFeature feature, FeatureSnapshot snapshot)
    {
        feature.History.Add(snapshot);
        // The first snapshot holds the feature's origin, so trim from the second.
        if (feature.History.Count > MaxHistorySnapshots)
            feature.History.RemoveRange(1, feature.History.Count - MaxHistorySnapshots);
    }

    // ── Former names ──────────────────────────────────────────────────────────

    private static void AddFormerName(DetectedFeature feature, string name)
    {
        if (string.IsNullOrEmpty(name) || feature.FormerNames.Contains(name)) return;
        feature.FormerNames.Add(name);
        if (feature.FormerNames.Count > MaxFormerNames) feature.FormerNames.RemoveAt(0);
    }

    /// <summary>
    /// Copies the <paramref name="ancestor"/>'s former names and current name into
    /// <paramref name="descendant"/>'s FormerNames list, deduplicating entries.
    /// </summary>
    private static void InheritFormerNames(DetectedFeature descendant, DetectedFeature ancestor)
    {
        foreach (var name in ancestor.FormerNames) AddFormerName(descendant, name);
        AddFormerName(descendant, ancestor.Current.Name);
    }

    // ── Extinct retention ─────────────────────────────────────────────────────

    /// <summary>
    /// Limits extinct features to <see cref="MaxExtinctFeatures"/>. Direct ancestors of live
    /// features go first, then half of the rest by recency and half by lifetime.
    /// </summary>
    private static IEnumerable<DetectedFeature> RetainExtinct(
        List<DetectedFeature> extinct, IEnumerable<DetectedFeature> live)
    {
        if (extinct.Count <= MaxExtinctFeatures) return extinct;

        var liveIds = new HashSet<string>();
        var parents = new HashSet<string>();
        foreach (var feature in live)
        {
            liveIds.Add(feature.Id);
            if (feature.History[0].SplitFromId is { } parentId) parents.Add(parentId);
        }

        var byRecency = extinct.OrderByDescending(f => f.Current.SimTickExtinct).ThenBy(f => f.Id, StringComparer.Ordinal).ToList();
        var byLifetime = byRecency.OrderByDescending(f => f.Current.SimTickExtinct - f.History[0].SimTickCreated).ToList();

        var kept = byRecency
            .Where(f => parents.Contains(f.Id) || (f.Current.MergedIntoId is { } into && liveIds.Contains(into)))
            .Take(MaxExtinctFeatures / 2)
            .ToHashSet();
        var recentTarget = kept.Count + (MaxExtinctFeatures - kept.Count) / 2;
        foreach (var f in byRecency.TakeWhile(_ => kept.Count < recentTarget)) kept.Add(f);
        foreach (var f in byLifetime.TakeWhile(_ => kept.Count < MaxExtinctFeatures)) kept.Add(f);
        return extinct.Where(kept.Contains);
    }
}

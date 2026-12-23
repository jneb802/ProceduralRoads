using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Deterministic, post-generation selection of bridge jobs over committed <see cref="RoadCrossing"/> sites.
/// Never runs during pathfinding, crossing detection, or island workers:
/// enabling or disabling bridge jobs produces bit-identical planned roads, stairs, and crossings.
/// The one owner of choosing which crossings become bridge jobs (docs/OWNERS.md).
/// </summary>
public static class BridgeJobSelector
{
    /// <summary>Prefix shared by every bridge job id and topology toggle link key owned by Bridge Jobs.</summary>
    internal const string JobIdPrefix = "bridge_";

    /// <summary>Whether a topology toggle key is owned by Bridge Jobs.</summary>
    internal static bool IsJobToggleKey(string? key) =>
        !string.IsNullOrEmpty(key) && key!.StartsWith(JobIdPrefix, StringComparison.Ordinal);

    /// <summary>Crossing type token for Tier 1 river bridges.</summary>
    public const string TypeRiverBridge = "river_bridge";
    /// <summary>Crossing type token for Tier 2 spanned creeks/fords.</summary>
    public const string TypeFordSpan = "ford_span";
    /// <summary>Crossing type token for Tier 3 shallow standing-pool spans.</summary>
    public const string TypePoolSpan = "pool_span";

    internal const int PriorityRiverBridgeBase = 1000;
    internal const int PriorityFordSpanBase = 500;
    internal const int PriorityPoolSpanBase = 100;
    internal const int PriorityViaductBase = 50;
    internal const int BonusFairway = 200;
    internal const int BonusSailableFairway = 100;
    internal const int BonusBuildableSpan = 150;
    internal const int BonusImportantLink = 250;
    internal const int BonusPortLink = 250;
    internal const int BonusStarterCreek = 100;

    internal const float SweetSpotMinSpan = 12f;
    internal const float SweetSpotMaxSpan = 32f;
    internal const float StarterCreekMaxSpan = 16f;

    /// <summary>
    /// Canonical stable job id from world seed and bank midpoint (order-independent of FromBank/ToBank):
    /// <c>bridge_&lt;seedHex&gt;_&lt;qx&gt;_&lt;qz&gt;</c>.
    /// </summary>
    public static string MakeJobId(int worldSeed, Vector2 fromBank, Vector2 toBank)
    {
        Vector2 mid = (fromBank + toBank) * 0.5f;
        int qx = Mathf.RoundToInt(mid.x);
        int qz = Mathf.RoundToInt(mid.y);
        string seedHex = unchecked((uint)worldSeed).ToString("x8", CultureInfo.InvariantCulture);
        return string.Format(CultureInfo.InvariantCulture, "{0}{1}_{2}_{3}", JobIdPrefix, seedHex, qx, qz);
    }

    /// <summary>
    /// Deterministic 64-bit FNV-1a hash of a crossing site from world seed and canonicalized bank endpoints.
    /// Swapping FromBank and ToBank produces the exact same hash.
    /// </summary>
    public static ulong SiteHash(int worldSeed, Vector2 fromBank, Vector2 toBank)
    {
        int ax = Mathf.RoundToInt(fromBank.x * 10f);
        int az = Mathf.RoundToInt(fromBank.y * 10f);
        int bx = Mathf.RoundToInt(toBank.x * 10f);
        int bz = Mathf.RoundToInt(toBank.y * 10f);
        if (ax > bx || (ax == bx && az > bz))
        {
            (ax, bx) = (bx, ax);
            (az, bz) = (bz, az);
        }

        unchecked
        {
            ulong h = 14695981039346656037UL;
            h = MixInt(h, worldSeed);
            h = MixInt(h, ax);
            h = MixInt(h, az);
            h = MixInt(h, bx);
            h = MixInt(h, bz);
            // Final avalanche for uniform bit distribution.
            h ^= h >> 33;
            h *= 0xff51afd7ed558ccdUL;
            h ^= h >> 33;
            h *= 0xc4ceb9fe1a85ec53UL;
            h ^= h >> 33;
            return h;
        }
    }

    private static ulong MixInt(ulong hash, int value)
    {
        unchecked
        {
            uint v = (uint)value;
            hash ^= v & 0xffu; hash *= 1099511628211UL;
            hash ^= (v >> 8) & 0xffu; hash *= 1099511628211UL;
            hash ^= (v >> 16) & 0xffu; hash *= 1099511628211UL;
            hash ^= (v >> 24) & 0xffu; hash *= 1099511628211UL;
            return hash;
        }
    }

    /// <summary>Canonical lowercase crossing type token for the API.</summary>
    public static string CrossingTypeOf(RoadCrossing crossing)
    {
        if (crossing.Shallow) return TypePoolSpan;
        return crossing.Kind == CrossingKind.Bridge ? TypeRiverBridge : TypeFordSpan;
    }

    /// <summary>Whether either bank end of <paramref name="crossing"/> carries stairs or a deck flight.</summary>
    public static bool HasEndStairs(RoadCrossing crossing)
    {
        if (crossing.FromEnd is StructureEnds.End from && (from.Flight != null || from.Steps != 0 || from.RowStairs))
            return true;
        if (crossing.ToEnd is StructureEnds.End to && (to.Flight != null || to.Steps != 0 || to.RowStairs))
            return true;
        return crossing.FromRowStairs || crossing.ToRowStairs;
    }

    /// <summary>
    /// Whether <paramref name="locationName"/> identifies a port location. Delegates to the one port classifier
    /// in <see cref="LocationRules.IsPortLocation"/>.
    /// </summary>
    public static bool IsPortLocationName(string? locationName) => LocationRules.IsPortLocation(locationName);

    /// <summary>
    /// Identifies crossings that are graph cut-edges (the only road link) to port locations vs non-port required locations,
    /// using <see cref="RoadTopology.BuildComponents"/> and a single O(V+E) iterative Tarjan bridge + subtree-count pass.
    /// Crossings with an alternate bypass route (cycles) or unrelated dead-end spurs off a hub holding a port are excluded.
    /// </summary>
    public static (HashSet<RoadCrossing> portOnlyLinks, HashSet<RoadCrossing> requiredOnlyLinks) AnalyzeLinkImportance(
        IEnumerable<RoadTopology.SourcePoint> roadPoints,
        IEnumerable<RoadCrossing> crossings,
        IEnumerable<RoadTopology.SourceLink> stairLinks,
        IEnumerable<(string name, Vector2 position, float radius)> locations,
        RoadRules rules,
        float reach = 0f,
        Vector2? spawnPosition = null)
    {
        float joinReach = reach > 0f ? reach : RoadRide.Reach;
        var portOnly = new HashSet<RoadCrossing>();
        var requiredOnly = new HashSet<RoadCrossing>();

        var allCrossings = new List<RoadCrossing>();
        foreach (RoadCrossing c in crossings)
            if (c != null && !c.Invalid) allCrossings.Add(c);
        if (allCrossings.Count == 0) return (portOnly, requiredOnly);

        var deckSites = new List<RoadCrossing>();
        foreach (RoadCrossing c in BridgeLayout.DistinctSites(allCrossings))
            if (BridgeStructures.HasDeck(c)) deckSites.Add(c);
        if (deckSites.Count == 0) return (portOnly, requiredOnly);

        var locationList = new List<(string name, Vector2 position, float radius, bool isPort, bool isRequired, bool isSpawn)>();
        bool anyPort = false, anyRequired = false;
        foreach (var loc in locations)
        {
            if (string.IsNullOrWhiteSpace(loc.name)) continue;
            bool isPort = IsPortLocationName(loc.name);
            bool isRequired = !isPort && RoadNetworkGenerator.IsRequiredLocation(loc.name, rules);
            bool isSpawn = string.Equals(loc.name, "StartTemple", StringComparison.OrdinalIgnoreCase);
            if (isPort) anyPort = true;
            if (isRequired) anyRequired = true;
            locationList.Add((loc.name, loc.position, loc.radius, isPort, isRequired, isSpawn));
        }
        if (!anyPort && !anyRequired) return (portOnly, requiredOnly);

        var sourceLocations = new List<RoadTopology.SourceLocation>(locationList.Count);
        for (int i = 0; i < locationList.Count; i++)
        {
            var loc = locationList[i];
            float yardReach = RoadNetworkGenerator.ArrivalReach(loc.position, loc.radius);
            sourceLocations.Add(new RoadTopology.SourceLocation(loc.position, yardReach, offered: false));
        }

        RoadTopology.ComponentMap baseMap = RoadTopology.BuildComponents(joinReach, roadPoints, stairLinks, sourceLocations);
        if (baseMap.PointCount == 0) return (portOnly, requiredOnly);

        // Map each active baseMap component touched by at least one crossing bank to a dense node index 0..V-1.
        float fallbackReach = joinReach + RoadConstants.RoadWidth * 0.5f;
        var compToNode = new Dictionary<int, int>();
        var edges = new (int u, int v)[deckSites.Count];
        var adj = new List<List<(int to, int edgeIndex)>>();

        int GetOrAddNode(int comp)
        {
            if (compToNode.TryGetValue(comp, out int node)) return node;
            node = adj.Count;
            compToNode[comp] = node;
            adj.Add(new List<(int, int)>());
            return node;
        }

        for (int e = 0; e < deckSites.Count; e++)
        {
            RoadCrossing site = deckSites[e];
            int cu = baseMap.ComponentOf(site.FromBank, joinReach, walkedOnly: false);
            if (cu < 0) cu = baseMap.ComponentOf(site.FromBank, fallbackReach, walkedOnly: false);
            int cv = baseMap.ComponentOf(site.ToBank, joinReach, walkedOnly: false);
            if (cv < 0) cv = baseMap.ComponentOf(site.ToBank, fallbackReach, walkedOnly: false);
            if (cu < 0 || cv < 0 || cu == cv)
            {
                edges[e] = (-1, -1);
                continue;
            }
            int u = GetOrAddNode(cu);
            int v = GetOrAddNode(cv);
            edges[e] = (u, v);
            adj[u].Add((v, e));
            adj[v].Add((u, e));
        }

        int nodeCount = adj.Count;
        if (nodeCount < 2) return (portOnly, requiredOnly);

        // Attribute locations and spawn to dense nodes.
        var nodePorts = new int[nodeCount];
        var nodeReq = new int[nodeCount];
        var nodeDests = new int[nodeCount];
        var nodeSpawn = new int[nodeCount];
        bool anyMappedPort = false, anyMappedReq = false;

        for (int i = 0; i < locationList.Count; i++)
        {
            var loc = locationList[i];
            HashSet<int> comps = baseMap.ComponentsAtLevel(sourceLocations[i]);
            if (comps.Count == 0)
            {
                int near = baseMap.ComponentOf(loc.position, Mathf.Max(sourceLocations[i].Reach, joinReach), walkedOnly: false);
                if (near >= 0) comps.Add(near);
            }
            foreach (int comp in comps)
            {
                if (!compToNode.TryGetValue(comp, out int node)) continue;
                nodeDests[node]++;
                if (loc.isPort) { nodePorts[node]++; anyMappedPort = true; }
                else if (loc.isRequired) { nodeReq[node]++; anyMappedReq = true; }
                if (loc.isSpawn) nodeSpawn[node]++;
            }
        }
        if (!anyMappedPort && !anyMappedReq) return (portOnly, requiredOnly);

        if (spawnPosition is Vector2 sp)
        {
            int spComp = baseMap.ComponentOf(sp, joinReach, walkedOnly: false);
            if (spComp < 0) spComp = baseMap.ComponentOf(sp, fallbackReach * 2f, walkedOnly: false);
            if (spComp >= 0 && compToNode.TryGetValue(spComp, out int spNode))
                nodeSpawn[spNode]++;
        }

        // Spatial 2 m bucket index over allCrossings so matching duplicate sites is O(1) instead of O(E * N).
        const float bucketSize = 2f;
        var crossingBuckets = new Dictionary<(int bx, int bz), List<RoadCrossing>>(allCrossings.Count);
        for (int i = 0; i < allCrossings.Count; i++)
        {
            RoadCrossing c = allCrossings[i];
            var key = (Mathf.FloorToInt(c.Center.x / bucketSize), Mathf.FloorToInt(c.Center.y / bucketSize));
            if (!crossingBuckets.TryGetValue(key, out List<RoadCrossing>? bucket))
                crossingBuckets[key] = bucket = new List<RoadCrossing>(1);
            bucket.Add(c);
        }

        // Single iterative Tarjan bridge-finding + DFS subtree-count pass over the bridge graph: O(V + E).
        var disc = new int[nodeCount];
        var low = new int[nodeCount];
        var parentNode = new int[nodeCount];
        var parentEdge = new int[nodeCount];
        var cursor = new int[nodeCount];
        var subPorts = new int[nodeCount];
        var subReq = new int[nodeCount];
        var subDests = new int[nodeCount];
        var subNodes = new int[nodeCount];
        var subSpawn = new int[nodeCount];
        var stack = new List<int>(Math.Min(nodeCount, 256));
        var compBridges = new List<(int childNode, int edgeIndex)>();
        int timer = 0;

        static bool IsCutImportant(
            int markA, int markB,
            int destsA, int destsB,
            int nodesA, int nodesB,
            bool spawnA, bool spawnB)
        {
            if (markA > 0 && markB > 0) return true;
            if (markA == 0 && markB == 0) return false;
            bool aIsMarked = markA > 0;
            int destsP = aIsMarked ? destsA : destsB;
            int destsO = aIsMarked ? destsB : destsA;
            int nodesP = aIsMarked ? nodesA : nodesB;
            int nodesO = aIsMarked ? nodesB : nodesA;
            bool spawnP = aIsMarked ? spawnA : spawnB;
            bool spawnO = aIsMarked ? spawnB : spawnA;
            if (spawnO) return true;
            return !spawnP && destsO > 0 && (destsO > destsP || (destsO == destsP && nodesO >= nodesP));
        }

        for (int root = 0; root < nodeCount; root++)
        {
            if (disc[root] != 0) continue;
            compBridges.Clear();
            stack.Clear();

            disc[root] = low[root] = ++timer;
            parentNode[root] = -1;
            parentEdge[root] = -1;
            subPorts[root] = nodePorts[root];
            subReq[root] = nodeReq[root];
            subDests[root] = nodeDests[root];
            subNodes[root] = 1;
            subSpawn[root] = nodeSpawn[root];
            stack.Add(root);

            while (stack.Count > 0)
            {
                int u = stack[stack.Count - 1];
                List<(int to, int edgeIndex)> neighbors = adj[u];
                if (cursor[u] < neighbors.Count)
                {
                    (int v, int e) = neighbors[cursor[u]++];
                    if (e == parentEdge[u]) continue;
                    if (disc[v] == 0)
                    {
                        parentNode[v] = u;
                        parentEdge[v] = e;
                        disc[v] = low[v] = ++timer;
                        subPorts[v] = nodePorts[v];
                        subReq[v] = nodeReq[v];
                        subDests[v] = nodeDests[v];
                        subNodes[v] = 1;
                        subSpawn[v] = nodeSpawn[v];
                        stack.Add(v);
                    }
                    else if (disc[v] < low[u])
                    {
                        low[u] = disc[v];
                    }
                }
                else
                {
                    stack.RemoveAt(stack.Count - 1);
                    int p = parentNode[u];
                    if (p >= 0)
                    {
                        subPorts[p] += subPorts[u];
                        subReq[p] += subReq[u];
                        subDests[p] += subDests[u];
                        subNodes[p] += subNodes[u];
                        subSpawn[p] += subSpawn[u];
                        if (low[u] < low[p]) low[p] = low[u];
                        if (low[u] > disc[p]) compBridges.Add((u, parentEdge[u]));
                    }
                }
            }

            int totPorts = subPorts[root];
            int totReq = subReq[root];
            if (totPorts == 0 && totReq == 0) continue;
            int totDests = subDests[root];
            int totNodes = subNodes[root];
            int totSpawn = subSpawn[root];

            for (int b = 0; b < compBridges.Count; b++)
            {
                (int child, int edgeIdx) = compBridges[b];
                int aPorts = subPorts[child], bPorts = totPorts - aPorts;
                int aReq = subReq[child], bReq = totReq - aReq;
                int aDests = subDests[child], bDests = totDests - aDests;
                int aNodes = subNodes[child], bNodes = totNodes - aNodes;
                bool aSpawn = subSpawn[child] > 0, bSpawn = (totSpawn - subSpawn[child]) > 0;

                bool cutsPort = IsCutImportant(aPorts, bPorts, aDests, bDests, aNodes, bNodes, aSpawn, bSpawn);
                bool cutsRequired = IsCutImportant(aReq, bReq, aDests, bDests, aNodes, bNodes, aSpawn, bSpawn);
                if (!cutsPort && !cutsRequired) continue;

                RoadCrossing site = deckSites[edgeIdx];
                int bx = Mathf.FloorToInt(site.Center.x / bucketSize);
                int bz = Mathf.FloorToInt(site.Center.y / bucketSize);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!crossingBuckets.TryGetValue((bx + dx, bz + dz), out List<RoadCrossing>? bucket)) continue;
                        for (int i = 0; i < bucket.Count; i++)
                        {
                            RoadCrossing candidate = bucket[i];
                            if (!ReferenceEquals(candidate, site) && !RoadCrossing.SameBanks(candidate, site, BridgeLayout.SameSiteRadius))
                                continue;
                            if (cutsPort) portOnly.Add(candidate);
                            if (cutsRequired) requiredOnly.Add(candidate);
                        }
                    }
                }
            }
        }

        return (portOnly, requiredOnly);
    }

    /// <summary>Whether <paramref name="crossing"/> is hard-excluded from bridge job selection under <paramref name="config"/>.</summary>
    public static bool IsExcluded(RoadCrossing crossing, BridgeJobConfig config, WorldGenerator? world, RoadRules rules,
        Func<Vector2s, bool>? isZoneExcluded = null, Func<RoadCrossing, bool>? isAlreadyBuilt = null,
        bool isPortOnlyLink = false)
    {
        if (crossing == null || crossing.Invalid) return true;
        if (!BridgeStructures.HasDeck(crossing)) return true;

        if (config.CutPortLinks == BridgeJobPortLinkPolicy.Never && isPortOnlyLink)
            return true;

        bool isViaduct = crossing.ValleyJump
            || crossing.Kit == BridgeStructures.Kit.DvergrViaduct
            || (world != null && BridgeStructures.IsViaduct(crossing, world, rules));
        if (isViaduct && !config.AllowViaducts) return true;

        if (crossing.Shallow && !config.IncludeShallowPools) return true;

        float span = crossing.Width;
        if (float.IsNaN(span) || float.IsInfinity(span) || span < config.MinSpanMeters || span > config.MaxSpanMeters)
            return true;

        if (HasEndStairs(crossing)) return true;

        Func<RoadCrossing, bool> builtCheck = isAlreadyBuilt ?? (c => BuiltBridges.Of(c) != null);
        if (builtCheck(crossing)) return true;

        Func<Vector2s, bool> zoneExcluded = isZoneExcluded ?? NetworkCutoff.Excludes;
        if (zoneExcluded(ZoneSystem.GetZone(new Vector3(crossing.FromBank.x, 0f, crossing.FromBank.y)))
            || zoneExcluded(ZoneSystem.GetZone(new Vector3(crossing.ToBank.x, 0f, crossing.ToBank.y)))
            || zoneExcluded(ZoneSystem.GetZone(new Vector3(crossing.Center.x, 0f, crossing.Center.y))))
            return true;

        return false;
    }

    /// <summary>
    /// Priority score for an eligible crossing: rivers first (with fairway, buildable-span, required-location and optional port-link bonuses),
    /// then spanned creeks, then shallow pools (when enabled), then viaducts (when enabled).
    /// </summary>
    public static int Score(RoadCrossing crossing, Heightmap.Biome biome, bool importantLink = false,
        bool isPortOnlyLink = false, BridgeJobPortLinkPolicy cutPortLinks = BridgeJobPortLinkPolicy.Allow)
    {
        bool isViaduct = crossing.ValleyJump || crossing.Kit == BridgeStructures.Kit.DvergrViaduct;
        int score;
        if (isViaduct)
        {
            score = PriorityViaductBase;
        }
        else if (crossing.Shallow)
        {
            score = PriorityPoolSpanBase;
        }
        else if (crossing.Kind == CrossingKind.Bridge)
        {
            score = PriorityRiverBridgeBase;
            if (crossing.FairwayWidth > 0f)
            {
                score += BonusFairway;
                if (crossing.FairwayWidth >= RoadRules.PotholeFairway)
                    score += BonusSailableFairway;
            }
            if (crossing.Width >= SweetSpotMinSpan && crossing.Width <= SweetSpotMaxSpan && RoadRules.For(biome).BridgeJobBuildableBiome)
                score += BonusBuildableSpan;
        }
        else
        {
            score = PriorityFordSpanBase;
            if (crossing.Width <= StarterCreekMaxSpan && RoadRules.For(biome).BridgeJobStarterCreek)
                score += BonusStarterCreek;
        }

        if (importantLink)
            score += BonusImportantLink;
        if (isPortOnlyLink && cutPortLinks == BridgeJobPortLinkPolicy.Prefer)
            score += BonusPortLink;

        return score;
    }

    /// <summary>
    /// Deterministically selects bridge jobs over <paramref name="crossings"/> grouped independently by island,
    /// so selection on each island is invariant to island publish order.
    /// </summary>
    public static List<BridgeJobRecord> Select(
        IEnumerable<RoadCrossing> crossings,
        int worldSeed,
        BridgeJobConfig config,
        WorldGenerator? world,
        RoadRules rules,
        Func<RoadCrossing, int>? islandOf = null,
        int starterIslandId = -1,
        Func<RoadCrossing, Heightmap.Biome>? biomeOf = null,
        Func<RoadCrossing, bool>? isImportantLink = null,
        Func<Vector2s, bool>? isZoneExcluded = null,
        Func<RoadCrossing, bool>? isAlreadyBuilt = null,
        double worldTime = 0.0,
        Func<RoadCrossing, bool>? isPortOnlyLink = null)
    {
        var result = new List<BridgeJobRecord>();
        if (!config.Enabled || config.TargetShare <= 0f || config.MaxPerIsland <= 0)
            return result;

        List<RoadCrossing> distinct = BridgeLayout.DistinctSites(crossings);
        if (distinct.Count == 0) return result;

        Func<RoadCrossing, int> getIsland = islandOf ?? (c => c.Island);
        Func<RoadCrossing, Heightmap.Biome> getBiome = biomeOf ?? (c =>
            world != null ? RoadBiome.At(world, c.Center.x, c.Center.y) : Heightmap.Biome.None);

        var byIsland = new Dictionary<int, List<Candidate>>();
        foreach (RoadCrossing c in distinct)
        {
            bool portOnly = isPortOnlyLink != null && isPortOnlyLink(c);
            if (IsExcluded(c, config, world, rules, isZoneExcluded, isAlreadyBuilt, isPortOnlyLink: portOnly))
                continue;
            Heightmap.Biome biome = getBiome(c);
            bool important = isImportantLink != null && isImportantLink(c);
            int priority = Score(c, biome, important, portOnly, config.CutPortLinks);
            ulong hash = SiteHash(worldSeed, c.FromBank, c.ToBank);
            int islandId = getIsland(c);
            if (!byIsland.TryGetValue(islandId, out List<Candidate>? list))
                byIsland[islandId] = list = new List<Candidate>();
            list.Add(new Candidate(c, biome, priority, hash, islandId));
        }

        // Process islands in ascending islandId order; each island is fully independent of every other island.
        var islandIds = new List<int>(byIsland.Keys);
        islandIds.Sort();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (int islandId in islandIds)
        {
            List<Candidate> candidates = byIsland[islandId];
            candidates.Sort(CompareCandidates);

            bool isStarter = starterIslandId >= 0 && islandId == starterIslandId;
            int cap = isStarter ? Math.Min(config.MaxPerIsland, Math.Max(0, config.StarterIslandCap)) : config.MaxPerIsland;
            if (cap <= 0) continue;

            int targetCount = ComputeIslandTargetCount(candidates.Count, config.TargetShare, cap, candidates[0].Hash);
            if (targetCount <= 0) continue;

            var chosenOnIsland = new List<Candidate>(targetCount);
            float minSpacingSq = config.MinSpacingMeters > 0f ? config.MinSpacingMeters * config.MinSpacingMeters : 0f;

            foreach (Candidate cand in candidates)
            {
                if (chosenOnIsland.Count >= targetCount) break;
                if (minSpacingSq > 0f && TooCloseToAny(cand.Crossing.Center, chosenOnIsland, minSpacingSq))
                    continue;
                chosenOnIsland.Add(cand);
            }

            foreach (Candidate cand in chosenOnIsland)
            {
                string jobId = MakeUniqueJobId(worldSeed, cand.Crossing, cand.Hash, usedIds);
                result.Add(BuildRecord(jobId, cand.Crossing, cand.Biome, cand.Priority, cand.IslandId, config, world, rules, worldTime));
            }
        }

        result.Sort(BridgeJobRecord.CompareCanonical);
        return result;
    }

    /// <summary>
    /// Selects bridge jobs for a single newly published island (staged generation).
    /// Produces the exact same selection for that island as full-world <see cref="Select"/>.
    /// </summary>
    public static List<BridgeJobRecord> SelectForIsland(
        int islandId,
        bool isStarterIsland,
        IEnumerable<RoadCrossing> islandCrossings,
        int worldSeed,
        BridgeJobConfig config,
        WorldGenerator? world,
        RoadRules rules,
        Func<RoadCrossing, Heightmap.Biome>? biomeOf = null,
        Func<RoadCrossing, bool>? isImportantLink = null,
        Func<Vector2s, bool>? isZoneExcluded = null,
        Func<RoadCrossing, bool>? isAlreadyBuilt = null,
        double worldTime = 0.0,
        Func<RoadCrossing, bool>? isPortOnlyLink = null)
    {
        return Select(
            islandCrossings,
            worldSeed,
            config,
            world,
            rules,
            islandOf: _ => islandId,
            starterIslandId: isStarterIsland ? islandId : -1,
            biomeOf: biomeOf,
            isImportantLink: isImportantLink,
            isZoneExcluded: isZoneExcluded,
            isAlreadyBuilt: isAlreadyBuilt,
            worldTime: worldTime,
            isPortOnlyLink: isPortOnlyLink);
    }

    internal static BridgeJobRecord BuildRecord(
        string jobId,
        RoadCrossing crossing,
        Heightmap.Biome biome,
        int priority,
        int islandId,
        BridgeJobConfig config,
        WorldGenerator? world,
        RoadRules rules,
        double worldTime)
    {
        float deckHeight = world != null
            ? BridgeStructures.DeckHeight(crossing, world, rules)
            : crossing.WaterLevel + BridgeLayout.DeckFreeboard;
        float fromY = crossing.FromEnd is StructureEnds.End fe ? fe.Height : deckHeight;
        float toY = crossing.ToEnd is StructureEnds.End te ? te.Height : deckHeight;
        string kit = ResolveKitName(crossing, world, rules);
        return new BridgeJobRecord(
            jobId: jobId,
            center: new Vector3(crossing.Center.x, deckHeight, crossing.Center.y),
            fromBank: new Vector3(crossing.FromBank.x, fromY, crossing.FromBank.y),
            toBank: new Vector3(crossing.ToBank.x, toY, crossing.ToBank.y),
            spanMeters: crossing.Width,
            deckHeight: deckHeight,
            waterLevel: crossing.WaterLevel,
            biome: (int)biome,
            crossingType: CrossingTypeOf(crossing),
            kit: kit,
            priority: priority,
            islandId: islandId,
            ruinTier: config.RuinTier,
            leaveAbutments: config.LeaveAbutments,
            status: BridgeJobStatus.Open,
            ownerModGuid: "",
            assigneeId: "",
            changedWorldTime: worldTime);
    }

    private static string ResolveKitName(RoadCrossing crossing, WorldGenerator? world, RoadRules rules)
    {
        if (BridgeStructures.Chosen(crossing.Kit))
            return crossing.Kit!.Value.ToString();
        if (world != null && BridgeStructures.Drawn(crossing, world, rules) is BridgeStructures.Kit drawn)
            return drawn.ToString();
        return crossing.Kit?.ToString() ?? BridgeStructures.Kit.Undecided.ToString();
    }

    private static int ComputeIslandTargetCount(int eligibleCount, float targetShare, int cap, ulong islandSeedHash)
    {
        float clamped = Mathf.Clamp01(targetShare);
        if (clamped <= 0f || eligibleCount <= 0 || cap <= 0) return 0;
        if (clamped >= 1f) return Math.Min(cap, eligibleCount);

        double exact = eligibleCount * (double)clamped;
        int whole = (int)Math.Floor(exact);
        double frac = exact - whole;
        if (frac > 1e-6)
        {
            double roll = (islandSeedHash % 100000UL) / 100000.0;
            if (roll < frac) whole++;
        }
        return Math.Min(cap, Math.Min(eligibleCount, whole));
    }

    private static bool TooCloseToAny(Vector2 center, List<Candidate> chosen, float minSpacingSq)
    {
        for (int i = 0; i < chosen.Count; i++)
        {
            if ((chosen[i].Crossing.Center - center).sqrMagnitude < minSpacingSq)
                return true;
        }
        return false;
    }

    private static string MakeUniqueJobId(int worldSeed, RoadCrossing crossing, ulong hash, HashSet<string> usedIds)
    {
        string baseId = MakeJobId(worldSeed, crossing.FromBank, crossing.ToBank);
        if (usedIds.Add(baseId)) return baseId;
        string disambiguated = string.Format(CultureInfo.InvariantCulture, "{0}_{1:x4}", baseId, (ushort)(hash & 0xffffUL));
        if (usedIds.Add(disambiguated)) return disambiguated;
        for (int n = 2; ; n++)
        {
            string candidate = string.Format(CultureInfo.InvariantCulture, "{0}_{1}", disambiguated, n);
            if (usedIds.Add(candidate)) return candidate;
        }
    }

    private static int CompareCandidates(Candidate a, Candidate b)
    {
        int c = b.Priority.CompareTo(a.Priority);
        if (c != 0) return c;
        c = a.Hash.CompareTo(b.Hash);
        if (c != 0) return c;
        return CompareCanonicalBanks(a.Crossing, b.Crossing);
    }

    private static int CompareCanonicalBanks(RoadCrossing a, RoadCrossing b)
    {
        (Vector2 a0, Vector2 a1) = CanonicalPair(a.FromBank, a.ToBank);
        (Vector2 b0, Vector2 b1) = CanonicalPair(b.FromBank, b.ToBank);
        int c = a0.x.CompareTo(b0.x); if (c != 0) return c;
        c = a0.y.CompareTo(b0.y); if (c != 0) return c;
        c = a1.x.CompareTo(b1.x); if (c != 0) return c;
        return a1.y.CompareTo(b1.y);
    }

    internal static (Vector2 first, Vector2 second) CanonicalPair(Vector2 a, Vector2 b) =>
        (a.x < b.x || (a.x == b.x && a.y <= b.y)) ? (a, b) : (b, a);

    private readonly struct Candidate
    {
        public readonly RoadCrossing Crossing;
        public readonly Heightmap.Biome Biome;
        public readonly int Priority;
        public readonly ulong Hash;
        public readonly int IslandId;

        public Candidate(RoadCrossing crossing, Heightmap.Biome biome, int priority, ulong hash, int islandId)
        {
            Crossing = crossing;
            Biome = biome;
            Priority = priority;
            Hash = hash;
            IslandId = islandId;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Inventory &amp; nearby unlocked/permitted container (<see cref="PlayerRoadPolicy.NearbyContainerReach"/> = 15 m)
/// material checker and cached HUD summary builder for player road extensions.
/// </summary>
public static class PlayerRoadFunding
{
    /// <summary>TTL (seconds) for the cached single-pass nearby inventory summary used by the HUD (4 Hz max refresh).</summary>
    public const float SummaryCacheTtlSeconds = 0.25f;

    private static readonly Dictionary<string, int> s_cachedSummary = new(StringComparer.OrdinalIgnoreCase);
    private static long s_cachedPlayerUid;
    private static float s_cachedSummaryTime = -10f;
    private static bool s_cachedSummaryValid;

    /// <summary>Invalidates the cached nearby container inventory summary (on consume, refund, or world unload).</summary>
    internal static void InvalidateInventoryCache()
    {
        s_cachedSummary.Clear();
        s_cachedPlayerUid = 0L;
        s_cachedSummaryTime = -10f;
        s_cachedSummaryValid = false;
    }

    /// <summary>Returns true when Valheim's Free Build / Hammer world modifier (<c>NoBuildCost</c>) or debug <c>nocost</c> (<c>B</c>) is active.</summary>
    public static bool IsFreeBuild(Player? player)
    {
        if (player != null && player.NoCostCheat()) return true;
        return ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoBuildCost);
    }

    /// <summary>
    /// Checks whether <paramref name="player"/> (plus nearby unlocked/permitted containers) can fund <paramref name="cost"/>
    /// using a single-pass container summary cached for <see cref="SummaryCacheTtlSeconds"/> (0.25 s / 4 Hz) so
    /// <c>OnGUI</c> never rescans scene containers per cost item per event.
    /// </summary>
    public static bool HasMaterialsCached(Player player, PlayerRoadCostBreakdown cost, out string missingSummary)
    {
        if (cost.IsFree || IsFreeBuild(player)) { missingSummary = string.Empty; return true; }
        long uid = player.GetPlayerID();
        float now = Time.unscaledTime;
        if (!s_cachedSummaryValid || s_cachedPlayerUid != uid || (now - s_cachedSummaryTime) >= SummaryCacheTtlSeconds)
        {
            BuildInventorySummary(player, s_cachedSummary);
            s_cachedPlayerUid = uid;
            s_cachedSummaryTime = now;
            s_cachedSummaryValid = true;
        }
        return EvaluateCostAgainstSummary(s_cachedSummary, cost, out missingSummary);
    }

    internal static void GiveOrDrop(Player player, string prefabName, int count)
    {
        if (count <= 0 || ZNetScene.instance == null) return;
        GameObject? prefab = ZNetScene.instance.GetPrefab(prefabName);
        if (prefab == null) return;
        ItemDrop? drop = prefab.GetComponent<ItemDrop>();
        if (drop == null) return;
        Inventory inv = player.GetInventory();
        int remaining = count;
        int maxStack = Math.Max(1, drop.m_itemData.m_shared.m_maxStackSize);
        while (remaining > 0)
        {
            int batch = Math.Min(remaining, maxStack);
            if (!inv.AddItem(prefab, batch))
            {
                GameObject spawned = UnityEngine.Object.Instantiate(prefab, player.transform.position + Vector3.up * 0.7f, Quaternion.identity);
                if (spawned.TryGetComponent(out ItemDrop spawnedDrop))
                    spawnedDrop.SetStack(batch);
            }
            remaining -= batch;
        }
        InvalidateInventoryCache();
    }

    /// <summary>Spawns dropped item stacks at <paramref name="worldPos"/>.</summary>
    internal static void DropAtPosition(Vector3 worldPos, string prefabName, int count)
    {
        if (count <= 0 || ZNetScene.instance == null) return;
        GameObject? prefab = ZNetScene.instance.GetPrefab(prefabName);
        if (prefab == null) return;
        ItemDrop? drop = prefab.GetComponent<ItemDrop>();
        if (drop == null) return;
        int remaining = count;
        int maxStack = Math.Max(1, drop.m_itemData.m_shared.m_maxStackSize);
        while (remaining > 0)
        {
            int batch = Math.Min(remaining, maxStack);
            GameObject spawned = UnityEngine.Object.Instantiate(prefab, worldPos + Vector3.up * 0.7f, Quaternion.identity);
            if (spawned.TryGetComponent(out ItemDrop spawnedDrop))
                spawnedDrop.SetStack(batch);
            remaining -= batch;
        }
    }

    /// <summary>Drops an item from an inventory as it is (its quality, durability and maker kept).</summary>
    internal static void DropItem(Vector3 worldPos, ItemDrop.ItemData item)
    {
        if (item?.m_dropPrefab == null || item.m_stack <= 0) return;
        ItemDrop.DropItem(item, item.m_stack, worldPos + Vector3.up * 0.7f, Quaternion.identity);
    }

    internal static int CountInInventory(Inventory? inv, string prefabName)
    {
        if (inv == null) return 0;
        int sum = 0;
        foreach (ItemDrop.ItemData item in inv.GetAllItems())
            if (MatchesPrefab(item, prefabName)) sum += item.m_stack;
        return sum;
    }

    internal static int RemoveFromInventory(Inventory? inv, string prefabName, int amount)
    {
        if (inv == null || amount <= 0) return 0;
        int removed = 0;
        var items = new List<ItemDrop.ItemData>(inv.GetAllItems());
        for (int i = 0; i < items.Count && removed < amount; i++)
        {
            ItemDrop.ItemData item = items[i];
            if (!MatchesPrefab(item, prefabName)) continue;
            int take = Math.Min(amount - removed, item.m_stack);
            inv.RemoveItem(item, take);
            removed += take;
        }
        return removed;
    }

    private static bool MatchesPrefab(ItemDrop.ItemData item, string prefabName)
    {
        if (item.m_dropPrefab != null && string.Equals(item.m_dropPrefab.name, prefabName, StringComparison.OrdinalIgnoreCase))
            return true;
        return string.Equals(item.m_shared.m_name, prefabName, StringComparison.OrdinalIgnoreCase);
    }

    private static void BuildInventorySummary(Player player, Dictionary<string, int> counts)
    {
        counts.Clear();
        AddInventoryToSummary(player.GetInventory(), counts);
        foreach (Container c in FindPermittedContainersNear(player.transform.position, player.GetPlayerID()))
            AddInventoryToSummary(c.GetInventory(), counts);
    }

    /// <summary>Whether this game may change the chest's contents: not open for anyone, and its ZDO ours, taken over if it is
    /// not (a change by a peer that does not own it is overwritten by the owner's).</summary>
    internal static bool TakeOwnership(Container container)
    {
        if (container.IsInUse() || !container.TryGetComponent(out ZNetView nview) || !nview.IsValid()) return false;
        if (!nview.IsOwner()) nview.ClaimOwnership();
        return nview.IsOwner();
    }

    private static void AddInventoryToSummary(Inventory? inv, Dictionary<string, int> counts)
    {
        if (inv == null) return;
        List<ItemDrop.ItemData> items = inv.GetAllItems();
        for (int i = 0; i < items.Count; i++)
        {
            ItemDrop.ItemData item = items[i];
            if (item == null || item.m_stack <= 0) continue;
            string? prefab = item.m_dropPrefab != null ? item.m_dropPrefab.name : null;
            if (!string.IsNullOrEmpty(prefab))
            {
                counts.TryGetValue(prefab!, out int prev);
                counts[prefab!] = prev + item.m_stack;
            }
            string? shared = item.m_shared?.m_name;
            if (!string.IsNullOrEmpty(shared) && !string.Equals(shared, prefab, StringComparison.OrdinalIgnoreCase))
            {
                counts.TryGetValue(shared!, out int prev);
                counts[shared!] = prev + item.m_stack;
            }
        }
    }

    private static bool EvaluateCostAgainstSummary(Dictionary<string, int> summary, PlayerRoadCostBreakdown cost, out string missingSummary)
    {
        List<string>? missing = null;
        for (int i = 0; i < cost.Items.Count; i++)
        {
            PlayerRoadMaterial req = cost.Items[i];
            summary.TryGetValue(req.PrefabName, out int have);
            if (have < req.Count)
            {
                missing ??= new List<string>();
                missing.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1}", req.Count - have, req.DisplayName));
            }
        }
        if (missing == null)
        {
            missingSummary = string.Empty;
            return true;
        }
        missingSummary = string.Join(", ", missing);
        return false;
    }

    internal static List<Container> FindPermittedContainersNear(Vector3 pos, long uid)
    {
        var list = new List<Container>();
        float rSq = PlayerRoadPolicy.NearbyContainerReach * PlayerRoadPolicy.NearbyContainerReach;
        foreach (Container c in UnityEngine.Object.FindObjectsByType<Container>(FindObjectsSortMode.None))
        {
            if (c == null || c.GetInventory() == null) continue;
            if (c.GetComponent<PlayerRoadConstructionYardComponent>() != null) continue;
            if ((c.transform.position - pos).sqrMagnitude > rSq) continue;
            if (!PrivateArea.CheckAccess(c.transform.position, 0f, flash: false)) continue;
            if (!c.CheckAccess(uid)) continue;
            list.Add(c);
        }
        return list;
    }
}

/// <summary>
/// The Construction Yard (<c>ProceduralRoads_ConstructionYard</c>): a chest like any other, put down beside a planned road, whose
/// ZDO keeps the planned route (<see cref="PlayerRoadCommitRequest"/>) and its price. Anyone may fill it; once it holds the price the
/// road can be built from it. Cancelled or past its time, everything in it is stacked or dropped where it stood.
/// The one owner of player road construction yards (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadConstructionYard
{
    public const string PrefabName = "ProceduralRoads_ConstructionYard";
    public static readonly int PrefabHash = PrefabName.GetStableHashCode();
    /// <summary>Maximum distance (metres) from an active Construction Yard within which nearby teammates see its planned route dots.</summary>
    public const float YardPreviewRadius = 140f;

    internal static readonly int ReqBytesHash = "PR_YardReq".GetStableHashCode();
    internal static readonly int RequiredHash = "PR_YardRequired".GetStableHashCode();
    internal static readonly int DepositedHash = "PR_YardDeposited".GetStableHashCode();
    internal static readonly int SettledHash = "PR_YardSettled".GetStableHashCode();
    internal static readonly int CreatorIdHash = "PR_YardCreatorId".GetStableHashCode();
    internal static readonly int CreatorUidHash = "PR_YardCreatorUid".GetStableHashCode();
    internal static readonly int LengthHash = "PR_YardLength".GetStableHashCode();
    internal static readonly int CreatedUtcHash = "PR_YardCreatedUtc".GetStableHashCode();
    /// <summary>On a terrain compiler made for a yard's dirt: nothing else changed its zone. Taken off with the dirt.</summary>
    internal static readonly int YardDirtOnlyHash = "PR_YardDirtOnly".GetStableHashCode();
    internal static readonly int YardOrigPaintHash = "PR_YardOrigPaint".GetStableHashCode();
    internal static int YardRefundPileHash => PlayerRoadVerifier.YardRefundPileHash;

    private static bool s_registered;
    private static long s_cachedPlayerYardUid;
    private static ZDOID s_cachedPlayerYardId;
    /// <summary>The search for the player's yard in the world's ZDOs: its place, and the yards found so far.</summary>
    private static int s_yardSearchIndex;
    private static readonly List<ZDO> s_searchedYards = new();

    internal static void InvalidateActivePlayerYardCache()
    {
        s_cachedPlayerYardId = ZDOID.None;
        s_yardSearchIndex = 0;
        s_searchedYards.Clear();
    }

    /// <summary>
    /// Finds an active (unsettled) Construction Yard belonging to <paramref name="playerUid"/> / <paramref name="playerId"/>
    /// across loaded yards and (optionally) distant <see cref="ZDOMan"/> records so players are limited to one active
    /// construction site at a time even across islands or relogs.
    /// </summary>
    internal static bool TryFindActiveYardForPlayer(
        long playerUid,
        string? playerId,
        out ZDO? yardZdo,
        out PlayerRoadConstructionYardComponent? loadedYard,
        bool useCache = false)
    {
        yardZdo = null;
        loadedYard = null;

        bool MatchesOwner(ZDO z)
        {
            if (z.GetBool(SettledHash, false)) return false;
            long zUid = z.GetLong(CreatorUidHash, 0L);
            if (playerUid != 0L && zUid == playerUid) return true;
            if (!string.IsNullOrEmpty(playerId))
            {
                string zId = z.GetString(CreatorIdHash, string.Empty);
                if (string.Equals(zId, playerId, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        IReadOnlyList<PlayerRoadConstructionYardComponent> active = PlayerRoadConstructionYardComponent.ActiveYards;
        for (int i = active.Count - 1; i >= 0; i--)
        {
            PlayerRoadConstructionYardComponent comp = active[i];
            if (comp == null || !comp.isActiveAndEnabled) continue;
            ZNetView? nv = comp.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) continue;
            ZDO z = nv.GetZDO();
            if (MatchesOwner(z))
            {
                yardZdo = z;
                loadedYard = comp;
                s_cachedPlayerYardId = z.m_uid;
                s_cachedPlayerYardUid = playerUid;
                return true;
            }
        }

        if (ZDOMan.instance == null) return false;
        if (useCache)
        {
            if (s_cachedPlayerYardUid != playerUid || s_cachedPlayerYardId.IsNone())
            {
                // Asked each frame while surveying: a yard outside the loaded zones is looked for a slice of the world's ZDOs at a
                // time. Placing one asks the server, which looks at them all.
                if (!ZDOMan.instance.GetAllZDOsWithPrefabIterative(PrefabName, s_searchedYards, ref s_yardSearchIndex)) return false;
                s_yardSearchIndex = 0;
                s_cachedPlayerYardUid = playerUid;
                s_cachedPlayerYardId = s_searchedYards.Find(MatchesOwner)?.m_uid ?? ZDOID.None;
                s_searchedYards.Clear();
                if (s_cachedPlayerYardId.IsNone()) return false;
            }
            ZDO? cached = ZDOMan.instance.GetZDO(s_cachedPlayerYardId);
            if (cached != null && cached.GetPrefab() == PrefabHash && MatchesOwner(cached))
            {
                yardZdo = cached;
                return true;
            }
            s_cachedPlayerYardId = ZDOID.None;
            return false;
        }

        s_cachedPlayerYardUid = playerUid;
        s_cachedPlayerYardId = ZDOID.None;
        foreach (ZDO z in ZDOMan.instance.m_objectsByID.Values)
        {
            if (z == null || z.GetPrefab() != PrefabHash) continue;
            if (MatchesOwner(z))
            {
                yardZdo = z;
                s_cachedPlayerYardId = z.m_uid;
                return true;
            }
        }
        return false;
    }

    internal static string FormatYardWhere(Vector3 fromPos, Vector3 yardPos)
    {
        float dx = yardPos.x - fromPos.x;
        float dz = yardPos.z - fromPos.z;
        float dist = Mathf.Sqrt(dx * dx + dz * dz);
        if (dist < 4f) return "right here";
        float angle = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
        if (angle < 0f) angle += 360f;
        string[] dirs = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        string dir = dirs[Mathf.RoundToInt(angle / 45f) & 7];
        return string.Format(CultureInfo.InvariantCulture, "{0:F0} m {1}", dist, dir);
    }

    internal static void RequestCancelActiveYard(ZDO yardZdo, PlayerRoadConstructionYardComponent? loadedYard, Player player)
    {
        InvalidateActivePlayerYardCache();
        if (loadedYard != null)
        {
            loadedYard.RequestCancelYard(player);
            return;
        }
        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            PlayerRoadSync.HandleYardCancelOnServer(yardZdo, player.GetPlayerID(), isAdmin: true,
                msg => player.Message(MessageHud.MessageType.Center, msg));
        }
        else
        {
            PlayerRoadSync.SendYardCancel(yardZdo.m_uid);
        }
    }

    internal static void RegisterPrefab()
    {
        if (s_registered) return;
        s_registered = true;

        var root = new GameObject(PrefabName);
        root.SetActive(false);
        int pieceLayer = LayerMask.NameToLayer("piece");
        if (pieceLayer >= 0) root.layer = pieceLayer;

        // Compact central wooden fallback post with warm lantern/beacon cap (shown only if vanilla Cart prefab fails).
        GameObject post = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        post.name = "YardFallbackPost";
        post.transform.SetParent(root.transform, false);
        post.transform.localScale = new Vector3(0.11f, 0.72f, 0.11f);
        post.transform.localPosition = new Vector3(0f, 0.72f, 0f);
        if (pieceLayer >= 0) post.layer = pieceLayer;
        SetTint(post, new Color(0.46f, 0.31f, 0.17f));

        GameObject cap = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        cap.name = "YardFallbackBeacon";
        cap.transform.SetParent(root.transform, false);
        cap.transform.localScale = new Vector3(0.22f, 0.22f, 0.22f);
        cap.transform.localPosition = new Vector3(0f, 1.52f, 0f);
        if (pieceLayer >= 0) cap.layer = pieceLayer;
        SetTint(cap, new Color(1.0f, 0.82f, 0.22f));

        var nview = root.AddComponent<ZNetView>();
        nview.m_persistent = true;

        var piece = root.AddComponent<Piece>();
        piece.m_name = "Construction Yard";
        piece.m_description = "A roped-off yard that gathers the materials for a new road.";

        // Add PlayerRoadConstructionYardComponent BEFORE Container so hovering or interacting with any child post/pile hits our hover HUD & Shift+E cancel first,
        // and normal [E] delegates directly to Valheim's Container inventory UI.
        root.AddComponent<PlayerRoadConstructionYardComponent>();

        var container = root.AddComponent<Container>();
        container.m_name = "Construction Yard";
        container.m_width = 8;
        container.m_height = 4;
        container.m_privacy = Container.PrivacySetting.Public;
        container.m_checkGuardStone = true;
        container.m_autoDestroyEmpty = false;

        PrefabManager.Instance.AddPrefab(new CustomPrefab(root, false));
        root.SetActive(true);
    }

    internal static bool TrySpawnYard(
        PlayerRoadCommitRequest request,
        PlayerRoadVerificationResult verified,
        string islandKey,
        long creatorUid,
        out string message)
    {
        message = string.Empty;
        if (ZNetScene.instance == null || verified.Cost == null || verified.Plan == null)
        {
            message = "The world is not ready yet. Try again in a moment.";
            return false;
        }
        if (PlayerRoadConstructionYardComponent.HasActiveYardForRoute(verified.Plan.Start, verified.Plan.End))
        {
            message = "This route already has a Construction Yard.";
            return false;
        }
        if (TryFindActiveYardForPlayer(creatorUid, request.PlayerId, out ZDO? existingYard, out _, useCache: false) && existingYard != null)
        {
            Vector2 ref2 = request.YardPosition ?? verified.Plan.Start;
            string where = FormatYardWhere(new Vector3(ref2.x, 0f, ref2.y), existingYard.GetPosition());
            message = $"You already have a Construction Yard {where}. Build its road or take it down first.";
            return false;
        }
        GameObject? prefab = ZNetScene.instance.GetPrefab(PrefabName);
        if (prefab == null)
        {
            message = "The Construction Yard cannot be placed. Is every mod up to date?";
            return false;
        }

        Vector2 spawn2 = request.YardPosition ?? verified.Plan.Start;
        float y = WorldGenerator.instance != null
            ? RoadNetworkGenerator.GroundBeforeRoads(spawn2.x, spawn2.y, WorldGenerator.instance)
            : 0f;
        if (RoadSpatialGrid.TryGetRoadHeightWithin(spawn2, RoadConstants.RoadWidth, out float rh))
            y = Mathf.Max(y, rh);
        Vector3 pos = new(spawn2.x, y, spawn2.y);
        float yaw = PlayerRoadYardLayout.ComputeYawTowardRoad(spawn2, request.CoarsePath);
        GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.Euler(0f, yaw, 0f));
        ZNetView? nview = go.GetComponent<ZNetView>();
        if (nview == null || nview.GetZDO() == null)
        {
            UnityEngine.Object.Destroy(go);
            message = "The Construction Yard cannot be placed here. Try again.";
            return false;
        }

        ZDO zdo = nview.GetZDO();
        Dictionary<string, int> reqDict = verified.Cost.Items.ToDictionary(i => i.PrefabName, i => i.Count);
        zdo.Set(ReqBytesHash, request.Serialize());
        zdo.Set(RequiredHash, EncodeDict(reqDict));
        zdo.Set(DepositedHash, string.Empty);
        zdo.Set(SettledHash, false);
        zdo.Set(CreatorIdHash, request.PlayerId);
        zdo.Set(CreatorUidHash, creatorUid);
        zdo.Set(LengthHash, verified.LengthMeters);
        zdo.Set(CreatedUtcHash, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        zdo.Set(ZDOVars.s_creator, creatorUid);

        PlayerRoadYardPlan yardPlan = PlayerRoadYardLayout.Compute(reqDict, null);
        ApplyYardDirtPaint(zdo, pos, yardPlan.Radius);
        InvalidateActivePlayerYardCache();

        message = $"Construction Yard placed ({verified.LengthMeters:F0} m). Bring its materials: {verified.Cost.FormatSummary()}.";
        return true;
    }

    /// <summary>
    /// Paints the ground inside the yard radius to Valheim dirt (clearing tall grass), saving each vertex's original
    /// <c>m_modifiedPaint</c> and <c>m_paintMask</c> on the yard ZDO so <see cref="RestoreYardDirtPaint"/> returns it cleanly.
    /// </summary>
    internal static void ApplyYardDirtPaint(ZDO zdo, Vector3 center, float yardRadius)
    {
        if (zdo == null || yardRadius <= 0.1f) return;
        byte[]? existing = zdo.GetByteArray(YardOrigPaintHash, null);
        bool recordOriginal = existing == null || existing.Length == 0;

        float innerFullRadius = yardRadius + 0.70f;
        float paintRadius = yardRadius + 1.35f;
        float paintRadiusSq = paintRadius * paintRadius;

        var savedEntries = recordOriginal ? new List<(short zx, short zz, int idx, bool wasMod, Color orig)>() : null;

        foreach (Heightmap hmap in Heightmap.GetAllHeightmaps())
        {
            if (hmap == null || hmap.IsDistantLod) continue;
            Vector3 zonePos = hmap.transform.position;
            // Exact circle-vs-zone-AABB test so we never create stray TerrainComps in neighboring untouched zones.
            float halfZone = RoadConstants.ZoneSize * 0.5f;
            float clampedX = Mathf.Clamp(center.x, zonePos.x - halfZone, zonePos.x + halfZone);
            float clampedZ = Mathf.Clamp(center.z, zonePos.z - halfZone, zonePos.z + halfZone);
            float edgeDx = center.x - clampedX;
            float edgeDz = center.z - clampedZ;
            if (edgeDx * edgeDx + edgeDz * edgeDz > paintRadiusSq)
                continue;

            TerrainComp? existingTc = TerrainComp.FindTerrainCompiler(zonePos);
            bool createdForYard = existingTc == null;
            TerrainComp? tc = existingTc ?? hmap.GetAndCreateTerrainCompiler();
            if (tc == null || tc.m_nview == null || !tc.m_nview.IsOwner())
                continue;
            if (createdForYard && tc.m_nview.IsValid())
                tc.m_nview.GetZDO().Set(YardDirtOnlyHash, true);
            if (!tc.m_initialized)
                tc.Initialize();
            if (tc.m_paintMask == null || tc.m_modifiedPaint == null || tc.m_width <= 0)
                continue;

            int gridSize = tc.m_width + 1;
            if (tc.m_paintMask.Length < gridSize * gridSize || tc.m_modifiedPaint.Length < gridSize * gridSize)
                continue;

            float spacing = RoadConstants.ZoneSize / tc.m_width;
            int half = tc.m_width / 2;
            Vector2s zone = ZoneSystem.GetZone(zonePos);
            bool touched = false;

            for (int vz = 0; vz < gridSize; vz++)
            {
                float wz = zonePos.z + (vz - half) * spacing;
                float dz = wz - center.z;
                if (dz * dz > paintRadiusSq) continue;
                for (int vx = 0; vx < gridSize; vx++)
                {
                    float wx = zonePos.x + (vx - half) * spacing;
                    float dx = wx - center.x;
                    float dSq = dx * dx + dz * dz;
                    if (dSq > paintRadiusSq) continue;

                    int idx = vz * gridSize + vx;
                    if (savedEntries != null)
                        savedEntries.Add((zone.x, zone.y, idx, tc.m_modifiedPaint[idx], tc.m_paintMask[idx]));

                    float dist = Mathf.Sqrt(dSq);
                    float blend = dist <= innerFullRadius
                        ? 1f
                        : Mathf.Clamp01(1f - (dist - innerFullRadius) / Math.Max(0.1f, paintRadius - innerFullRadius));
                    Color cur = tc.m_modifiedPaint[idx] ? tc.m_paintMask[idx] : new Color(0f, 0f, 0f, 0f);
                    Color dirtClear = Heightmap.m_paintMaskDirt;
                    dirtClear.a = Math.Max(dirtClear.a, Heightmap.m_paintMaskClearVegetation.a);
                    tc.m_paintMask[idx] = Color.Lerp(cur, dirtClear, blend);
                    tc.m_modifiedPaint[idx] = true;
                    touched = true;
                }
            }

            if (touched)
            {
                tc.Save();
                hmap.Poke(1);
            }
        }

        ClutterSystem.instance?.ResetGrass(center, paintRadius + 3f);

        if (savedEntries != null && savedEntries.Count > 0)
        {
            using var ms = new System.IO.MemoryStream();
            using var w = new System.IO.BinaryWriter(ms);
            w.Write(1); // format version
            w.Write(savedEntries.Count);
            for (int i = 0; i < savedEntries.Count; i++)
            {
                var e = savedEntries[i];
                w.Write(e.zx);
                w.Write(e.zz);
                w.Write(e.idx);
                w.Write(e.wasMod);
                w.Write(e.orig.r);
                w.Write(e.orig.g);
                w.Write(e.orig.b);
                w.Write(e.orig.a);
            }
            zdo.Set(YardOrigPaintHash, ms.ToArray());
        }
    }

    /// <summary>Restores the exact original ground paint saved on <paramref name="zdo"/> before the Construction Yard is destroyed.
    /// A zone not loaded here is owed its paint: kept on its saved terrain compiler, put back as that comes alive
    /// (<see cref="RestoreOwedPaint"/>).</summary>
    internal static void RestoreYardDirtPaint(ZDO? zdo)
    {
        if (zdo == null) return;
        byte[]? raw = zdo.GetByteArray(YardOrigPaintHash, null);
        if (ReadPaint(raw) is not { } byZone) return;

        foreach (Heightmap hmap in Heightmap.GetAllHeightmaps())
        {
            if (hmap == null || hmap.IsDistantLod) continue;
            Vector2s zone = ZoneSystem.GetZone(hmap.transform.position);
            if (!byZone.TryGetValue(zone, out var entries)) continue;
            TerrainComp? tc = TerrainComp.FindTerrainCompiler(hmap.transform.position);
            if (tc == null || !PutPaintBack(tc, entries)) continue;
            byZone.Remove(zone);
            if (!HasAnyTerrainModification(tc) && ZNetScene.instance != null)
            {
                // Remove the now-empty TerrainComp so the zone returns to pristine vanilla state.
                ZNetScene.instance.Destroy(tc.gameObject);
            }
            else
            {
                KeepPaint(tc);
            }
            hmap.Poke(1);
        }
        foreach (Vector2s zone in byZone.Keys)
            foreach (ZDO compiler in RoadTerrainModifier.SavedTerrainCompilers(zone))
            {
                compiler.SetOwner(ZDOMan.GetSessionID());
                compiler.Set(YardOrigPaintHash, raw);
            }

        ClutterSystem.instance?.ResetGrass(zdo.GetPosition(), PlayerRoadYardLayout.LargeDiameter + 4f);
    }

    /// <summary>A terrain compiler came alive: the paint a yard removed meanwhile owes its zone is put back.</summary>
    internal static void RestoreOwedPaint(TerrainComp tc)
    {
        if (tc.m_nview == null || !tc.m_nview.IsValid()) return;
        byte[]? raw = tc.m_nview.GetZDO().GetByteArray(YardOrigPaintHash, null);
        if (raw == null || raw.Length == 0 || !RoadTerrainModifier.CanWriteRevertCompiler(tc.m_nview)) return;
        tc.m_nview.GetZDO().Set(YardOrigPaintHash, Array.Empty<byte>());
        if (ReadPaint(raw) is { } byZone && byZone.TryGetValue(ZoneSystem.GetZone(tc.transform.position), out var entries) && PutPaintBack(tc, entries))
            KeepPaint(tc);
    }

    private static bool PutPaintBack(TerrainComp tc, List<(int idx, bool wasMod, Color orig)> entries)
    {
        if (tc.m_paintMask == null || tc.m_modifiedPaint == null) return false;
        bool restored = false;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.idx < 0 || e.idx >= tc.m_paintMask.Length || e.idx >= tc.m_modifiedPaint.Length) continue;
            tc.m_modifiedPaint[e.idx] = e.wasMod;
            tc.m_paintMask[e.idx] = e.wasMod ? e.orig : new Color(0f, 0f, 0f, 0f);
            restored = true;
        }
        return restored;
    }

    private static void KeepPaint(TerrainComp tc)
    {
        if (tc.m_nview != null && tc.m_nview.IsValid()) tc.m_nview.GetZDO().Set(YardDirtOnlyHash, false);
        tc.Save();
    }

    /// <summary>The original paint <see cref="ApplyYardDirtPaint"/> saved, by zone; null where there is none or it does not read.</summary>
    private static Dictionary<Vector2s, List<(int idx, bool wasMod, Color orig)>>? ReadPaint(byte[]? raw)
    {
        if (raw == null || raw.Length == 0) return null;
        var byZone = new Dictionary<Vector2s, List<(int idx, bool wasMod, Color orig)>>();
        try
        {
            using var ms = new System.IO.MemoryStream(raw);
            using var r = new System.IO.BinaryReader(ms);
            int fmt = r.ReadInt32();
            if (fmt != 1) return null;
            int count = r.ReadInt32();
            if (count <= 0 || count > 8192) return null;
            for (int i = 0; i < count; i++)
            {
                short zx = r.ReadInt16();
                short zz = r.ReadInt16();
                int idx = r.ReadInt32();
                bool wasMod = r.ReadBoolean();
                Color orig = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var z = new Vector2s(zx, zz);
                if (!byZone.TryGetValue(z, out var list))
                {
                    list = new List<(int, bool, Color)>();
                    byZone[z] = list;
                }
                list.Add((idx, wasMod, orig));
            }
            return byZone;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"[PlayerRoadConstructionYard] Failed to decode saved yard paint: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Returns true if a <see cref="TerrainComp"/> ZDO was created solely for a Construction Yard's temporary dirt
    /// apron or currently holds zero height/paint edits (works for both loaded and unloaded zones), so it never
    /// masquerades as another player's terrain build.
    /// </summary>
    internal static bool IsYardOnlyOrEmptyTerrainComp(ZDO zdo)
    {
        if (zdo.GetBool(YardDirtOnlyHash, false))
            return true;
        byte[]? data = zdo.GetByteArray(ZDOVars.s_TCData, null);
        if (data == null || data.Length == 0)
            return true;
        try
        {
            byte[] raw = Utils.Decompress(data);
            if (TerrainFingerprint.TryRead(raw, out TerrainFingerprint.Summary summary, out _)
                && summary.Operations == 0
                && summary.ModifiedHeights == 0
                && summary.ModifiedPaint == 0)
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall through to live instance check.
        }
        if (ZNetScene.instance != null)
        {
            ZNetView? inst = ZNetScene.instance.FindInstance(zdo);
            if (inst != null && inst.TryGetComponent(out TerrainComp tc) && (!tc.m_initialized || !HasAnyTerrainModification(tc)))
                return true;
        }
        return false;
    }

    private static bool HasAnyTerrainModification(TerrainComp tc)
    {
        if (tc.m_modifiedHeight != null)
        {
            for (int i = 0; i < tc.m_modifiedHeight.Length; i++)
                if (tc.m_modifiedHeight[i]) return true;
        }
        if (tc.m_modifiedPaint != null)
        {
            for (int i = 0; i < tc.m_modifiedPaint.Length; i++)
                if (tc.m_modifiedPaint[i]) return true;
        }
        return false;
    }

    internal static bool IsExpired(ZDO zdo, PlayerRoadSettings settings, out long remainingSeconds)
    {
        remainingSeconds = -1L;
        int expirySeconds = settings.Sanitized().ConstructionYardExpirySeconds;
        if (expirySeconds <= 0) return false;
        long created = zdo.GetLong(CreatedUtcHash, 0L);
        if (created <= 0L) return false;
        long age = Math.Max(0L, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - created);
        remainingSeconds = Math.Max(0L, expirySeconds - age);
        return age >= expirySeconds;
    }

    internal static string FormatExpiryRemaining(long remainingSeconds) =>
        PlayerRoadYardLayout.FormatExpiryRemaining(remainingSeconds);

    /// <summary>What a yard's chest holds: the loaded chest's own inventory, else the one its ZDO keeps (a yard outside the zones
    /// this game has loaded, as nearly every one is on a dedicated server). False where it cannot be read.</summary>
    internal static bool TryReadChest(ZDO zdo, Container? liveContainer, out Inventory inventory)
    {
        if (liveContainer != null && liveContainer.GetInventory() is Inventory live) { inventory = live; return true; }
        PlayerRoadYardPlan plan = PlayerRoadYardLayout.Compute(DecodeDict(zdo.GetString(RequiredHash, string.Empty)), null);
        inventory = new Inventory("Construction Yard", null, plan.ContainerWidth, plan.ContainerHeight);
        byte[]? items = zdo.GetByteArray(ZDOVars.s_items, null);
        if (items == null || items.Length == 0) return true;
        try
        {
            inventory.Load(new ZPackage(items));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadConstructionYard] Could not read the chest of yard {zdo.m_uid}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Keeps <paramref name="inventory"/> as the chest of a yard that is not loaded.</summary>
    private static void WriteChest(ZDO zdo, Inventory inventory)
    {
        var package = new ZPackage();
        inventory.Save(package);
        zdo.Set(ZDOVars.s_items, package.GetArray());
    }

    /// <summary>
    /// Releases all materials stored inside a Construction Yard chest by stacking full vanilla pile quantities
    /// (<c>stone_pile</c>, <c>wood_stack</c>, <c>wood_core_stack</c>, <c>wood_fine_stack</c>, <c>blackmarble_pile</c>,
    /// <c>iron_pile</c>, etc., reading each prefab's exact <see cref="Piece.m_resources"/> recipe count at runtime)
    /// into real persistent vanilla piles arranged cleanly on the ground, and dropping only partial remainders or
    /// non-pile items safely at the yard.
    /// </summary>
    internal static bool TryReleaseYardMaterialsAsRealPiles(
        ZDO zdo,
        Container? liveContainer,
        out int pilesPlaced,
        out int looseItemsDropped)
    {
        pilesPlaced = 0;
        looseItemsDropped = 0;
        if (ZNetScene.instance == null || !TryReadChest(zdo, liveContainer, out Inventory inv)) return false;

        List<ItemDrop.ItemData> allItems = inv.GetAllItems();
        if (allItems.Count == 0) return true;

        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        var unmapped = new List<ItemDrop.ItemData>();
        for (int i = 0; i < allItems.Count; i++)
        {
            ItemDrop.ItemData item = allItems[i];
            if (item == null || item.m_stack <= 0) continue;
            string? prefab = item.m_dropPrefab != null ? item.m_dropPrefab.name : null;
            if (string.IsNullOrEmpty(prefab)) continue;
            if (TryResolveRealPilePrefab(prefab!, out _, out _))
            {
                totals.TryGetValue(prefab!, out int prev);
                totals[prefab!] = prev + item.m_stack;
            }
            else
            {
                unmapped.Add(item);
            }
        }

        // Empty the container first and persist so destroying the yard ZDO never double-drops items.
        inv.RemoveAll();
        if (liveContainer != null)
            liveContainer.Save();
        else
            WriteChest(zdo, inv);

        Vector3 center = zdo.GetPosition();
        long creatorUid = zdo.GetLong(CreatorUidHash, 0L);
        var pilePrefabsToSpawn = new List<GameObject>();
        var remainders = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var kv in totals)
        {
            if (TryResolveRealPilePrefab(kv.Key, out GameObject? pilePrefab, out int unitAmount) && pilePrefab != null && unitAmount > 0)
            {
                int fullPiles = kv.Value / unitAmount;
                int rem = kv.Value % unitAmount;
                for (int p = 0; p < fullPiles; p++)
                    pilePrefabsToSpawn.Add(pilePrefab);
                if (rem > 0)
                    remainders[kv.Key] = rem;
            }
            else
            {
                remainders[kv.Key] = kv.Value;
            }
        }

        // Place real persistent vanilla piles neatly around the cleared yard footprint.
        for (int i = 0; i < pilePrefabsToSpawn.Count; i++)
        {
            int ring = i / 8;
            int idxInRing = i % 8;
            int countInRing = Math.Min(8, pilePrefabsToSpawn.Count - ring * 8);
            float radius = countInRing == 1 && ring == 0 ? 0f : (1.55f + ring * 1.45f);
            float angle = countInRing > 0 ? (idxInRing / (float)countInRing) * Mathf.PI * 2f + ring * 0.4f : 0f;
            float wx = center.x + Mathf.Cos(angle) * radius;
            float wz = center.z + Mathf.Sin(angle) * radius;
            float wy = center.y;
            if (WorldGenerator.instance != null)
                wy = RoadNetworkGenerator.GroundBeforeRoads(wx, wz, WorldGenerator.instance);

            float yaw = (i * 53.7f) % 360f;
            GameObject spawned = UnityEngine.Object.Instantiate(
                pilePrefabsToSpawn[i],
                new Vector3(wx, wy, wz),
                Quaternion.Euler(0f, yaw, 0f));
            if (spawned.TryGetComponent(out ZNetView pnv) && pnv.IsValid())
            {
                ZDO pileZdo = pnv.GetZDO();
                pileZdo.Set(YardRefundPileHash, true);
                if (creatorUid != 0L)
                    pileZdo.Set(ZDOVars.s_creator, creatorUid);
            }
            pilesPlaced++;
        }

        foreach (var kv in remainders)
        {
            PlayerRoadFunding.DropAtPosition(center, kv.Key, kv.Value);
            looseItemsDropped += kv.Value;
        }
        for (int i = 0; i < unmapped.Count; i++)
        {
            PlayerRoadFunding.DropItem(center, unmapped[i]);
            looseItemsDropped += unmapped[i].m_stack;
        }
        return true;
    }

    private static bool TryResolveRealPilePrefab(string itemPrefabName, out GameObject? pilePrefab, out int unitAmount)
    {
        pilePrefab = null;
        unitAmount = 0;
        if (ZNetScene.instance == null) return false;
        string pileName = PlayerRoadYardLayout.PilePrefabForMaterial(itemPrefabName);
        if (string.IsNullOrEmpty(pileName) || pileName == "piece_chest_wood") return false;
        GameObject? go = ZNetScene.instance.GetPrefab(pileName);
        if (go == null || !go.TryGetComponent(out Piece piece)) return false;
        if (piece.m_resources == null || piece.m_resources.Length != 1) return false;
        Piece.Requirement req = piece.m_resources[0];
        if (req?.m_resItem == null || req.m_amount <= 0) return false;
        if (!string.Equals(req.m_resItem.gameObject.name, itemPrefabName, StringComparison.OrdinalIgnoreCase))
            return false;
        pilePrefab = go;
        unitAmount = req.m_amount;
        return true;
    }

    internal static string EncodeDict(IDictionary<string, int> counts) =>
        string.Join(",", counts.Where(kv => kv.Value > 0).Select(kv => string.Format(CultureInfo.InvariantCulture, "{0}:{1}", kv.Key, kv.Value)));

    internal static Dictionary<string, int> DecodeDict(string? raw)
    {
        var dict = new Dictionary<string, int>(StringComparer.Ordinal);
        PlayerRoadCost.MergeExtraCostSpec(raw, dict);
        return dict;
    }

    private static void SetTint(GameObject go, Color color)
    {
        if (go.TryGetComponent(out Renderer rend))
        {
            Material? mat = PlayerRoadPreview.MakeGlowMaterial(color);
            if (mat != null) rend.sharedMaterial = mat;
        }
    }
}

/// <summary>Interactable component on <see cref="PlayerRoadConstructionYard.PrefabName"/> forwarding deposits and cancellations to server authority.</summary>
public sealed class PlayerRoadConstructionYardComponent : MonoBehaviour, Interactable, Hoverable
{
    internal readonly struct YardPreviewDot
    {
        public readonly Vector3 Position;
        public readonly bool OverWater;
        public YardPreviewDot(Vector3 position, bool overWater) { Position = position; OverWater = overWater; }
    }

    private static readonly List<PlayerRoadConstructionYardComponent> s_activeYards = new();
    internal static IReadOnlyList<PlayerRoadConstructionYardComponent> ActiveYards => s_activeYards;
    private static readonly Dictionary<ZDOID, List<YardPreviewDot>> s_cachedRouteDots = new();
    private static Dictionary<ZDOID, List<Vector2>>? s_cachedRouteMarks;
    private static GameObject? s_verifyingYardObj;
    private static PlayerRoadConstructionYardComponent? s_verifyingYardComp;
    private static float s_verifyingLengthMeters;
    private static Material? s_ropeMaterial;
    private static bool s_ropeUvAlongU = true;
    private static float s_ropeCrossMin;
    private static float s_ropeCrossMax = 1f;
    private static float s_ropeTilePerMeter = 1.65f;
    private static Texture2D? s_ropeTexture;
    private static readonly FieldInfo? s_invWidthField =
        typeof(Inventory).GetField("m_width", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private static readonly FieldInfo? s_invHeightField =
        typeof(Inventory).GetField("m_height", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private const float VisualSyncInterval = 0.25f;
    private const float PostTopHeight = 1.18f;
    private const float RopeHeight = 1.04f;
    private const float RopeSag = 0.14f;
    private const float RopeWidth = 0.105f;
    private const int RopeSegments = 6;

    private ZNetView? _nview;
    private Container? _container;
    private ZDOID _cachedZdoId;
    private GameObject? _perimeterVisuals;
    private GameObject? _pileVisuals;
    private string? _renderedRequired;
    private string? _renderedDeposited;
    private float _nextVisualCheckTime;
    private bool _settleRequested;
    private bool _grassResetDone;
    private float _spawnTime;
    private int _appliedContainerW;
    private int _appliedContainerH;

    private bool IsLocalVerifying => ReferenceEquals(this, s_verifyingYardComp);

    /// <summary>
    /// Immediately spawns a local optimistic Construction Yard (real posts, crane, ropes, and parked Cart)
    /// when the player clicks to place it, showing "Measuring the ground..." on hover/interact until the
    /// server either replaces it with the real persistent yard or removes it on refusal.
    /// </summary>
    internal static void SpawnLocalVerifyingYard(Vector2 pos2, float yaw, PlayerRoadYardPlan? plan, float lengthMeters)
    {
        ClearLocalVerifyingYard();
        plan ??= PlayerRoadYardLayout.Compute(null, null);

        float y = SampleYardGroundY(pos2.x, pos2.y, Player.m_localPlayer != null ? Player.m_localPlayer.transform.position.y : 0f);
        Vector3 pos = new(pos2.x, y, pos2.y);

        int pieceLayer = LayerMask.NameToLayer("piece");
        if (pieceLayer < 0) pieceLayer = 0;

        var root = new GameObject("ProceduralRoads_VerifyingYard");
        root.transform.position = pos;
        root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        root.layer = pieceLayer;

        s_verifyingYardObj = root;
        s_verifyingLengthMeters = lengthMeters;
        PlayerRoadConstructionYardComponent comp = root.AddComponent<PlayerRoadConstructionYardComponent>();
        s_verifyingYardComp = comp;
        s_activeYards.Remove(comp);
        comp.BuildOptimisticVisuals(plan, pieceLayer);

        PlayVanillaPlaceEffect(pos, root.transform.rotation);
    }

    internal static void ClearLocalVerifyingYard()
    {
        s_verifyingYardComp = null;
        s_verifyingLengthMeters = 0f;
        if (s_verifyingYardObj != null)
        {
            UnityEngine.Object.Destroy(s_verifyingYardObj);
            s_verifyingYardObj = null;
        }
    }

    /// <summary>
    /// Builds a collider-free 3D model of the real Construction Yard (posts, Viking hoist crane, 3D catenary ropes,
    /// and parked Cart) for the vanilla Hammer-style translucent placement ghost.
    /// </summary>
    internal static GameObject BuildHammerGhostModel(Transform parent, PlayerRoadYardPlan plan)
    {
        int ignoreRaycast = LayerMask.NameToLayer("Ignore Raycast");
        if (ignoreRaycast < 0) ignoreRaycast = 2;

        var model = new GameObject("YardHammerGhostModel");
        model.transform.SetParent(parent, false);
        model.layer = ignoreRaycast;

        BuildPerimeterVisualsInto(model.transform, plan, parent.position, ignoreRaycast, conformToWorldGround: false, out _);
        SpawnParkedCart(model.transform, fillFraction: 0f, ignoreRaycast);

        foreach (Collider col in model.GetComponentsInChildren<Collider>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(col);
        foreach (Renderer r in model.GetComponentsInChildren<Renderer>(includeInactive: true))
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
        SetLayerRecursive(model, ignoreRaycast);
        return model;
    }

    /// <summary>
    /// Builds a collider-free Viking surveyor post marker in the same Core Wood + Longship rope + crate/barrel style
    /// as the Construction Yard: tall mast (~crane height for road end, slightly shorter for checkpoints), two small
    /// ground stakes along the local +/-Z road line with taut 3D catenary guy-wire ropes, and a barrel/crate accent.
    /// </summary>
    internal static GameObject BuildSurveyorPostVisuals(Transform parent, bool isDestination)
    {
        int ignoreRaycast = LayerMask.NameToLayer("Ignore Raycast");
        if (ignoreRaycast < 0) ignoreRaycast = 2;

        var postRoot = new GameObject(isDestination ? "SurveyorEndPostVisuals" : "SurveyorMarkPostVisuals");
        postRoot.transform.SetParent(parent, false);
        postRoot.layer = ignoreRaycast;

        float mastHeight = 2.65f;
        float mastThick = 0.40f;
        float stakeDist = 1.15f;
        float ropeTieY = mastHeight - 0.30f;

        // 1. Tall thin Core Wood mast (matching our Construction Yard crane style) with uniform size across all stakes.
        SpawnCraneBeam(postRoot.transform, "SurveyorMast", new Vector3(0f, -0.30f, 0f), new Vector3(0f, mastHeight, 0f), mastThick, ignoreRaycast);

        // Short crossbar near the top of the mast (classic Viking surveyor / trail marker silhouette).
        SpawnCraneBeam(
            postRoot.transform,
            "SurveyorCrossbar",
            new Vector3(-0.32f, mastHeight - 0.24f, 0f),
            new Vector3(0.32f, mastHeight - 0.24f, 0f),
            0.22f,
            ignoreRaycast);

        // 2. Two small angled Core Wood ground stakes along the local +/-Z road line with Longship rope guy-wires.
        Material? ropeMat = GetOrCreateRopeMaterial();
        for (int s = 0; s < 2; s++)
        {
            float sign = s == 0 ? 1f : -1f;
            Vector3 stakeFoot = new(0f, -0.18f, sign * stakeDist);
            Vector3 stakeTop = new(0f, 0.36f, sign * (stakeDist + 0.14f));
            SpawnCraneBeam(postRoot.transform, $"SurveyorStake_{s}", stakeFoot, stakeTop, 0.20f, ignoreRaycast);

            Vector3 ropeTop = new(0f, ropeTieY, sign * 0.05f);
            Vector3 ropeBot = new(0f, 0.28f, sign * (stakeDist + 0.09f));
            AddCatenaryRopeMesh(
                postRoot.transform,
                $"SurveyorGuyWire_{s}",
                ropeTop,
                ropeBot,
                sag: 0.04f,
                radius: 0.024f,
                lengthSegments: 5,
                ropeMat: ropeMat,
                pieceLayer: ignoreRaycast);
        }

        // 3. Restrained vanilla barrel/crate accents tucked neatly beside the base of the surveyor post.
        string[] barrelCandidates = { "piece_barrel", "barrell", "dvergrprops_barrel" };
        string[] crateCandidates = { "CargoCrate", "dvergrprops_crate", "piece_chest_wood" };

        GameObject? barrel = null;
        for (int i = 0; i < barrelCandidates.Length && barrel == null; i++)
            barrel = SpawnVisualClone(barrelCandidates[i], postRoot.transform, new Vector3(0.54f, 0f, 0.20f), Quaternion.Euler(0f, 31f, 0f), Vector3.one * 0.78f, ignoreRaycast);
        if (barrel != null) AlignBottomToGround(barrel, 0f);

        GameObject? crate = null;
        for (int i = 0; i < crateCandidates.Length && crate == null; i++)
            crate = SpawnVisualClone(crateCandidates[i], postRoot.transform, new Vector3(-0.56f, 0f, -0.22f), Quaternion.Euler(0f, -18f, 0f), Vector3.one * 0.50f, ignoreRaycast);
        if (crate != null) AlignBottomToGround(crate, 0f);

        // Strip colliders so players can run/aim right through survey markers freely while keeping authentic sunlit shadows.
        foreach (Collider col in postRoot.GetComponentsInChildren<Collider>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(col);
        SetLayerRecursive(postRoot, ignoreRaycast);
        return postRoot;
    }

    internal static void PlayVanillaPlaceEffect(Vector3 pos, Quaternion rot)
    {
        if (ZNetScene.instance == null) return;
        GameObject? refPrefab = ZNetScene.instance.GetPrefab("wood_pole_log")
            ?? ZNetScene.instance.GetPrefab("piece_workbench")
            ?? ZNetScene.instance.GetPrefab("wood_pole2");
        if (refPrefab != null && refPrefab.TryGetComponent(out Piece piece) && piece.m_placeEffect != null)
            piece.m_placeEffect.Create(pos, rot);
    }

    private void BuildOptimisticVisuals(PlayerRoadYardPlan plan, int pieceLayer)
    {
        var perim = new GameObject("YardPerimeter");
        perim.transform.SetParent(transform, false);
        perim.layer = pieceLayer;
        _perimeterVisuals = perim;
        BuildPerimeterVisualsInto(perim.transform, plan, transform.position, pieceLayer, conformToWorldGround: true, out _);

        var piles = new GameObject("YardPiles");
        piles.transform.SetParent(transform, false);
        piles.layer = pieceLayer;
        _pileVisuals = piles;
        SpawnParkedCart(piles.transform, fillFraction: 0f, pieceLayer);
    }

    private static void BuildPerimeterVisualsInto(
        Transform parent,
        PlayerRoadYardPlan plan,
        Vector3 rootPos,
        int targetLayer,
        bool conformToWorldGround,
        out Vector3[] postTops)
    {
        postTops = new Vector3[plan.PostOffsets.Count];
        Vector3 postScale = new(0.42f, 0.68f, 0.42f);
        int craneIndex = plan.PostOffsets.Count > 2 ? 1 : -1;

        for (int i = 0; i < plan.PostOffsets.Count; i++)
        {
            Vector2 off = plan.PostOffsets[i];
            Vector3 localBase;
            if (conformToWorldGround)
            {
                Vector3 worldSample = parent.TransformPoint(new Vector3(off.x, 0f, off.y));
                Vector3 worldPos = new(worldSample.x, SampleYardGroundY(worldSample.x, worldSample.z, rootPos.y), worldSample.z);
                localBase = parent.InverseTransformPoint(worldPos);
            }
            else
            {
                localBase = new Vector3(off.x, 0f, off.y);
            }

            if (i == craneIndex)
            {
                BuildWoodenCrane(parent, localBase, targetLayer);
            }
            else
            {
                GameObject? postObj = SpawnVisualClone("wood_pole_log", parent, localBase, Quaternion.identity, postScale, targetLayer)
                    ?? SpawnVisualClone("wood_pole2", parent, localBase, Quaternion.identity, postScale, targetLayer);
                if (postObj != null)
                {
                    AlignPostTopToHeight(postObj, localBase.y, PostTopHeight);
                }
                else
                {
                    postObj = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    postObj.name = $"YardPost_{i}";
                    postObj.transform.SetParent(parent, false);
                    postObj.transform.localPosition = localBase + new Vector3(0f, PostTopHeight * 0.5f, 0f);
                    postObj.transform.localScale = new Vector3(0.11f, (PostTopHeight + 0.18f) * 0.5f, 0.11f);
                    SetLayerRecursive(postObj, targetLayer);
                }
            }
            postTops[i] = localBase + new Vector3(0f, RopeHeight, 0f);
        }

        Material? ropeMat = GetOrCreateRopeMaterial();
        for (int i = 0; i < postTops.Length - 1; i++)
        {
            AddCatenaryRopeMesh(
                parent,
                $"YardRope_{i}",
                postTops[i],
                postTops[i + 1],
                sag: RopeSag,
                radius: RopeWidth * 0.45f,
                lengthSegments: RopeSegments,
                ropeMat: ropeMat,
                pieceLayer: targetLayer);
        }
    }

    private void Awake()
    {
        _nview = GetComponent<ZNetView>();
        _container = GetComponent<Container>();
        _spawnTime = Time.unscaledTime;
    }

    private void Start()
    {
        if (IsLocalVerifying) return;
        RefreshYardVisuals(force: true);
    }

    private void Update()
    {
        if (IsLocalVerifying) return;
        if (!_grassResetDone && Time.unscaledTime - _spawnTime >= 0.35f)
        {
            _grassResetDone = true;
            ClutterSystem.instance?.ResetGrass(transform.position, PlayerRoadYardLayout.LargeDiameter + 4f);
        }
        if (Time.unscaledTime < _nextVisualCheckTime) return;
        _nextVisualCheckTime = Time.unscaledTime + VisualSyncInterval;
        SyncContainerToZdoAndCheckSettle();
        RefreshYardVisuals(force: false);
    }

    internal static bool HasActiveYardForRoute(Vector2 start, Vector2 end)
    {
        const float tolSq = 64f; // 8 m endpoint match
        for (int i = s_activeYards.Count - 1; i >= 0; i--)
        {
            PlayerRoadConstructionYardComponent y = s_activeYards[i];
            if (y == null || y._nview == null || !y._nview.IsValid()) continue;
            ZDO zdo = y._nview.GetZDO();
            if (zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false)) continue;
            byte[]? reqBytes = zdo.GetByteArray(PlayerRoadConstructionYard.ReqBytesHash, null);
            if (reqBytes == null || reqBytes.Length == 0) continue;
            try
            {
                PlayerRoadCommitRequest req = PlayerRoadCommitRequest.Deserialize(reqBytes, string.Empty, 0L);
                if (req.CoarsePath == null || req.CoarsePath.Count < 2) continue;
                Vector2 a = req.CoarsePath[0];
                Vector2 b = req.CoarsePath[req.CoarsePath.Count - 1];
                bool same = ((a - start).sqrMagnitude <= tolSq && (b - end).sqrMagnitude <= tolSq)
                    || ((a - end).sqrMagnitude <= tolSq && (b - start).sqrMagnitude <= tolSq);
                if (same) return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Ignore unreadable ZDO during duplicate check.
            }
        }
        return false;
    }

    /// <summary>Counts required road materials currently inside the yard's Valheim <see cref="Container"/> inventory.</summary>
    internal Dictionary<string, int> ReadContainerCounts(Dictionary<string, int> required)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        Inventory? inv = _container != null ? _container.GetInventory() : null;
        if (inv == null) return counts;
        foreach (var kv in required)
        {
            int have = PlayerRoadFunding.CountInInventory(inv, kv.Key);
            if (have > 0) counts[kv.Key] = have;
        }
        return counts;
    }

    private void SyncContainerToZdoAndCheckSettle()
    {
        if (_nview == null || !_nview.IsValid() || _container == null) return;
        ZDO zdo = _nview.GetZDO();
        if (zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false)) return;

        Dictionary<string, int> required = PlayerRoadConstructionYard.DecodeDict(zdo.GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty));
        if (required.Count == 0) return;

        Dictionary<string, int> liveCounts = ReadContainerCounts(required);
        string encoded = PlayerRoadConstructionYard.EncodeDict(liveCounts);
        if (_nview.IsOwner() && !string.Equals(zdo.GetString(PlayerRoadConstructionYard.DepositedHash, string.Empty), encoded, StringComparison.Ordinal))
            zdo.Set(PlayerRoadConstructionYard.DepositedHash, encoded);
    }

    /// <summary>Returns remaining seconds until this Construction Yard expires, or -1 if expiry is disabled.</summary>
    internal bool TryGetExpiryRemainingSeconds(out long remainingSeconds)
    {
        remainingSeconds = -1L;
        if (_nview == null || !_nview.IsValid()) return false;
        PlayerRoadConstructionYard.IsExpired(_nview.GetZDO(), PlayerRoadSettings.Current, out remainingSeconds);
        return remainingSeconds >= 0L;
    }

    /// <summary>Returns live material progress for the Road Construction Yard container UI panel.</summary>
    internal bool TryGetMaterialProgress(
        out float lengthMeters,
        out Dictionary<string, int> required,
        out Dictionary<string, int> deposited,
        out bool isFunded,
        out bool isSettling)
    {
        lengthMeters = 0f;
        required = new Dictionary<string, int>(StringComparer.Ordinal);
        deposited = new Dictionary<string, int>(StringComparer.Ordinal);
        isFunded = false;
        isSettling = false;
        if (_nview == null || !_nview.IsValid()) return false;
        ZDO zdo = _nview.GetZDO();
        lengthMeters = zdo.GetFloat(PlayerRoadConstructionYard.LengthHash, 0f);
        isSettling = _settleRequested || zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false);
        required = PlayerRoadConstructionYard.DecodeDict(zdo.GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty));
        deposited = _container != null && _container.GetInventory() != null
            ? ReadContainerCounts(required)
            : PlayerRoadConstructionYard.DecodeDict(zdo.GetString(PlayerRoadConstructionYard.DepositedHash, string.Empty));
        isFunded = required.Count > 0 && PlayerRoadYardLedger.IsFullyFunded(required, deposited);
        return true;
    }

    /// <summary>Triggered explicitly by the player clicking "Build Road" in the Road Construction Yard UI.</summary>
    internal void RequestBuildRoad(Player? player)
    {
        if (_nview == null || !_nview.IsValid() || _container == null) return;
        ZDO zdo = _nview.GetZDO();
        if (_settleRequested || zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false)) return;

        Dictionary<string, int> required = PlayerRoadConstructionYard.DecodeDict(zdo.GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty));
        Dictionary<string, int> liveCounts = ReadContainerCounts(required);
        if (!PlayerRoadYardLedger.IsFullyFunded(required, liveCounts))
        {
            player?.Message(MessageHud.MessageType.Center, "The Construction Yard needs more materials.");
            return;
        }

        _settleRequested = true;
        if (InventoryGui.instance != null)
            InventoryGui.instance.Hide();

        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            PlayerRoadSync.HandleContainerYardFundedOnServer(
                zdo, _container, player ?? Player.m_localPlayer,
                onRefused: () => { _settleRequested = false; });
        }
        else
        {
            _container.Save();
            PlayerRoadSync.SendYardBuild(zdo.m_uid);
            _settleRequested = false;
        }
    }

    /// <summary>Triggered explicitly by the player clicking "Cancel Road" in the Road Construction Yard UI.</summary>
    internal void RequestCancelYard(Player? player)
    {
        if (_nview == null || !_nview.IsValid()) return;
        ZDO zdo = _nview.GetZDO();
        if (_settleRequested || zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false)) return;

        if (InventoryGui.instance != null)
            InventoryGui.instance.Hide();

        Player? actor = player ?? Player.m_localPlayer;
        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            long uid = actor != null ? actor.GetPlayerID() : 0L;
            PlayerRoadSync.HandleYardCancelOnServer(zdo, uid, isAdmin: true, msg => actor?.Message(MessageHud.MessageType.Center, msg));
        }
        else
        {
            PlayerRoadSync.SendYardCancel(zdo.m_uid);
        }
    }

    /// <summary>
    /// Pulls still-needed road materials from the player's inventory, nearby permitted containers/carts, and nearby
    /// placed vanilla material piles (<c>stone_pile</c>, <c>wood_stack</c>, <c>blackmarble_pile</c>, etc.) within
    /// <see cref="PlayerRoadPolicy.NearbyContainerReach"/> metres of the Construction Yard directly into its chest.
    /// </summary>
    internal int PullNearbyMaterials(Player? player, out string summary)
    {
        summary = string.Empty;
        if (_nview == null || !_nview.IsValid() || _container == null || ZNetScene.instance == null)
            return 0;
        ZDO zdo = _nview.GetZDO();
        if (_settleRequested || zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false))
            return 0;

        Inventory? yardInv = _container.GetInventory();
        if (yardInv == null) return 0;

        Dictionary<string, int> required = PlayerRoadConstructionYard.DecodeDict(zdo.GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty));
        if (required.Count == 0) return 0;

        Dictionary<string, int> current = ReadContainerCounts(required);
        var needed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var kv in required)
        {
            int have = current.TryGetValue(kv.Key, out int h) ? h : 0;
            if (have < kv.Value) needed[kv.Key] = kv.Value - have;
        }
        if (needed.Count == 0)
        {
            summary = "Construction Yard already has all needed materials.";
            return 0;
        }

        var pulled = new Dictionary<string, int>(StringComparer.Ordinal);
        int totalPulled = 0;

        int TryPutIntoYard(string prefabName, int count)
        {
            if (count <= 0) return 0;
            GameObject? prefab = ZNetScene.instance.GetPrefab(prefabName);
            if (prefab == null || !prefab.TryGetComponent(out ItemDrop drop)) return 0;
            int maxStack = Math.Max(1, drop.m_itemData.m_shared.m_maxStackSize);
            int added = 0;
            int left = count;
            while (left > 0)
            {
                int batch = Math.Min(left, maxStack);
                if (!yardInv.CanAddItem(prefab, batch))
                {
                    if (batch > 1 && yardInv.CanAddItem(prefab, 1))
                    {
                        // Top up a partial existing stack one unit at a time when chest is nearly full.
                        while (left > 0 && yardInv.CanAddItem(prefab, 1) && yardInv.AddItem(prefab, 1))
                        {
                            added++;
                            left--;
                        }
                    }
                    break;
                }
                if (!yardInv.AddItem(prefab, batch))
                    break;
                added += batch;
                left -= batch;
            }
            if (added > 0)
            {
                pulled.TryGetValue(prefabName, out int prev);
                pulled[prefabName] = prev + added;
                totalPulled += added;
            }
            return added;
        }

        void PullFromInventory(Inventory? srcInv, Container? srcContainer)
        {
            if (srcInv == null) return;
            bool touched = false;
            var keys = new List<string>(needed.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                string mat = keys[i];
                int want = needed[mat];
                if (want <= 0) continue;
                int avail = PlayerRoadFunding.CountInInventory(srcInv, mat);
                if (avail <= 0) continue;
                int toMove = Math.Min(want, avail);
                int put = TryPutIntoYard(mat, toMove);
                if (put > 0)
                {
                    int removed = PlayerRoadFunding.RemoveFromInventory(srcInv, mat, put);
                    if (removed < put)
                        PlayerRoadFunding.RemoveFromInventory(yardInv, mat, put - removed);
                    needed[mat] = Math.Max(0, want - removed);
                    touched = true;
                }
            }
            if (touched && srcContainer != null)
                srcContainer.Save();
        }

        // 1. Player's own inventory first.
        if (player != null)
            PullFromInventory(player.GetInventory(), null);

        // 2. Nearby permitted containers & carts within NearbyContainerReach (skipping other Construction Yards).
        Vector3 yardPos = transform.position;
        float rSq = PlayerRoadPolicy.NearbyContainerReach * PlayerRoadPolicy.NearbyContainerReach;
        long uid = player != null ? player.GetPlayerID() : 0L;
        bool StillNeedsAny()
        {
            foreach (var kv in needed)
                if (kv.Value > 0) return true;
            return false;
        }

        if (StillNeedsAny())
        {
            foreach (Container c in PlayerRoadFunding.FindPermittedContainersNear(yardPos, uid))
            {
                if (!StillNeedsAny()) break;
                if (!PlayerRoadFunding.TakeOwnership(c)) continue;
                PullFromInventory(c.GetInventory(), c);
            }
        }

        // 3. Nearby placed vanilla material piles (stone_pile, wood_stack, wood_core_stack, wood_fine_stack, blackmarble_pile, etc.).
        if (StillNeedsAny())
        {
            foreach (Piece p in UnityEngine.Object.FindObjectsByType<Piece>(FindObjectsSortMode.None))
            {
                if (!StillNeedsAny()) break;
                if (p == null || p.m_resources == null || p.m_resources.Length != 1) continue;
                if (p.GetComponentInParent<PlayerRoadConstructionYardComponent>() != null) continue;
                if ((p.transform.position - yardPos).sqrMagnitude > rSq) continue;

                string rawName = p.gameObject.name;
                int cloneIdx = rawName.IndexOf('(');
                string prefabName = cloneIdx > 0 ? rawName.Substring(0, cloneIdx).Trim() : rawName.Trim();
                Piece.Requirement res = p.m_resources[0];
                if (res?.m_resItem == null || res.m_amount <= 0) continue;
                string matName = res.m_resItem.gameObject.name;
                if (prefabName != PlayerRoadYardLayout.PilePrefabForMaterial(matName)) continue;
                if (!needed.TryGetValue(matName, out int want) || want <= 0) continue;
                if (!PrivateArea.CheckAccess(p.transform.position, 0f, flash: false)) continue;

                ZNetView? pn = p.GetComponent<ZNetView>();
                if (pn == null || !pn.IsValid()) continue;
                if (!pn.IsOwner()) pn.ClaimOwnership();
                if (!pn.IsOwner()) continue;

                int pileAmt = res.m_amount;
                int putIntoYard = TryPutIntoYard(matName, Math.Min(want, pileAmt));
                if (putIntoYard <= 0) continue;

                int leftover = pileAmt - putIntoYard;
                if (leftover > 0)
                {
                    // Put any excess from a partially needed pile into the yard if room, else return to player / drop safely.
                    int extraInYard = TryPutIntoYard(matName, leftover);
                    int rem = leftover - extraInYard;
                    if (rem > 0)
                    {
                        if (player != null)
                            PlayerRoadFunding.GiveOrDrop(player, matName, rem);
                        else
                            PlayerRoadFunding.DropAtPosition(p.transform.position, matName, rem);
                    }
                }
                needed[matName] = Math.Max(0, want - putIntoYard);
                ZNetScene.instance.Destroy(p.gameObject);
            }
        }

        if (totalPulled > 0)
        {
            _container.Save();
            PlayerRoadFunding.InvalidateInventoryCache();
            SyncContainerToZdoAndCheckSettle();
            RefreshYardVisuals(force: false);
            var parts = new List<string>();
            foreach (var kv in pulled)
                parts.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1}", kv.Value, PlayerRoadCost.DisplayNameFor(kv.Key)));
            summary = $"Moved {string.Join(", ", parts)} into the Construction Yard.";
        }
        else
        {
            summary = "Nothing the road needs is in your pack or the chests and piles nearby.";
        }
        return totalPulled;
    }

    private void OnEnable()
    {
        if (IsLocalVerifying) return;
        if (!s_activeYards.Contains(this))
            s_activeYards.Add(this);
    }

    private void OnDisable()
    {
        if (IsLocalVerifying) return;
        s_activeYards.Remove(this);
        if (!_cachedZdoId.IsNone())
        {
            s_cachedRouteDots.Remove(_cachedZdoId);
            s_cachedRouteMarks?.Remove(_cachedZdoId);
            _cachedZdoId = ZDOID.None;
        }
    }

    private void OnDestroy()
    {
        if (_perimeterVisuals != null)
        {
            UnityEngine.Object.Destroy(_perimeterVisuals);
            _perimeterVisuals = null;
        }
        if (_pileVisuals != null)
        {
            UnityEngine.Object.Destroy(_pileVisuals);
            _pileVisuals = null;
        }
    }

    /// <summary>
    /// Rebuilds the visual-only perimeter posts and ropes when required materials initialize, and refreshes
    /// only the inner vanilla material piles whenever deposited quantities change. Every spawned child keeps
    /// its colliders on the <c>piece</c> layer with gameplay components stripped so hovering or pressing
    /// <c>[E]</c>/<c>[Shift+E]</c> on any post or pile routes directly to this root component.
    /// </summary>
    internal void RefreshYardVisuals(bool force)
    {
        if (_nview == null || !_nview.IsValid()) return;
        ZDO zdo = _nview.GetZDO();
        string reqRaw = zdo.GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty);
        string depRaw = zdo.GetString(PlayerRoadConstructionYard.DepositedHash, string.Empty);
        bool reqChanged = force || _perimeterVisuals == null || !string.Equals(reqRaw, _renderedRequired, StringComparison.Ordinal);
        bool depChanged = reqChanged || _pileVisuals == null || !string.Equals(depRaw, _renderedDeposited, StringComparison.Ordinal);
        if (!reqChanged && !depChanged)
            return;

        _renderedRequired = reqRaw;
        _renderedDeposited = depRaw;

        Dictionary<string, int> required = PlayerRoadConstructionYard.DecodeDict(reqRaw);
        Dictionary<string, int> deposited = _container != null && _container.GetInventory() != null
            ? ReadContainerCounts(required)
            : PlayerRoadConstructionYard.DecodeDict(depRaw);
        PlayerRoadYardPlan plan = PlayerRoadYardLayout.Compute(required, deposited);
        ApplyDynamicContainerSize(plan);

        int pieceLayer = LayerMask.NameToLayer("piece");
        if (pieceLayer < 0) pieceLayer = gameObject.layer;

        Vector3 rootPos = transform.position;

        if (reqChanged)
        {
            if (_perimeterVisuals != null)
            {
                UnityEngine.Object.Destroy(_perimeterVisuals);
                _perimeterVisuals = null;
            }
            var perim = new GameObject("YardPerimeter");
            perim.transform.SetParent(transform, false);
            perim.layer = pieceLayer;
            _perimeterVisuals = perim;
            BuildPerimeterVisualsInto(perim.transform, plan, rootPos, pieceLayer, conformToWorldGround: true, out _);
        }

        // 3. Parked vanilla Valheim Cart in the center of the yard (replacing the un-vanilla glowing fallback post)
        // with its built-in cargo crates filling up cleanly as materials are added, surrounded by vanilla material piles.
        if (depChanged)
        {
            if (_pileVisuals != null)
            {
                UnityEngine.Object.Destroy(_pileVisuals);
                _pileVisuals = null;
            }
            var piles = new GameObject("YardPiles");
            piles.transform.SetParent(transform, false);
            piles.layer = pieceLayer;
            _pileVisuals = piles;

            float totalFill = ComputeOverallFillFraction(required, deposited);
            GameObject? cartObj = SpawnParkedCart(piles.transform, totalFill, pieceLayer);
            SetFallbackBeaconVisible(cartObj == null);

            for (int i = 0; i < plan.PileSlots.Count; i++)
            {
                YardPileSlot slot = plan.PileSlots[i];
                if (!slot.IsVisible) continue;
                Vector3 worldSample = transform.TransformPoint(new Vector3(slot.LocalOffset.x, 0f, slot.LocalOffset.y));
                Vector3 worldPos = new(
                    worldSample.x,
                    SampleYardGroundY(worldSample.x, worldSample.z, rootPos.y),
                    worldSample.z);
                Vector3 localPos = transform.InverseTransformPoint(worldPos);
                Quaternion rot = Quaternion.Euler(0f, slot.YawDegrees, 0f);
                Vector3 scale = Vector3.one * slot.Scale;

                GameObject? pileObj = SpawnVisualClone(slot.VisualPrefab, piles.transform, localPos, rot, scale, pieceLayer)
                    ?? SpawnVisualClone("piece_chest_wood", piles.transform, localPos, rot, scale, pieceLayer);
                if (pileObj == null)
                {
                    pileObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    pileObj.name = $"YardPile_{i}_{slot.MaterialPrefab}";
                    pileObj.transform.SetParent(piles.transform, false);
                    pileObj.transform.localPosition = localPos + new Vector3(0f, 0.35f * slot.Scale, 0f);
                    pileObj.transform.localRotation = rot;
                    pileObj.transform.localScale = new Vector3(0.95f, 0.65f, 0.95f) * slot.Scale;
                    SetLayerRecursive(pileObj, pieceLayer);
                }
            }

            // 4. Restrained, strictly non-clipping barrel/crate accents around the prioritized material piles (no chests).
            var stagingProps = PlayerRoadYardLayout.ComputeStagingProps(plan, totalFill);
            for (int i = 0; i < stagingProps.Count; i++)
            {
                var prop = stagingProps[i];
                Vector3 worldSample = transform.TransformPoint(new Vector3(prop.LocalOffset.x, 0f, prop.LocalOffset.y));
                Vector3 worldPos = new(
                    worldSample.x,
                    SampleYardGroundY(worldSample.x, worldSample.z, rootPos.y),
                    worldSample.z);
                Vector3 localPos = transform.InverseTransformPoint(worldPos);
                Quaternion rot = Quaternion.Euler(0f, prop.YawDegrees, 0f);
                Vector3 scale = Vector3.one * prop.Scale;
                GameObject? propObj = null;
                for (int c = 0; c < prop.PrefabCandidates.Length && propObj == null; c++)
                    propObj = SpawnVisualClone(prop.PrefabCandidates[c], piles.transform, localPos, rot, scale, pieceLayer);
                if (propObj != null)
                    AlignBottomToGround(propObj, localPos.y);
            }

            // 5. Once materials start arriving, hang a compact sling crate from the crane's hoist rope above the Cart.
            if (totalFill > 0.05f && plan.PostOffsets.Count > 2)
            {
                Vector2 cOff = plan.PostOffsets[1];
                Vector3 cWorldSample = transform.TransformPoint(new Vector3(cOff.x, 0f, cOff.y));
                Vector3 cWorldPos = new(cWorldSample.x, SampleYardGroundY(cWorldSample.x, cWorldSample.z, rootPos.y), cWorldSample.z);
                Vector3 cBase = transform.InverseTransformPoint(cWorldPos);
                ComputeCraneGeometry(cBase, out _, out _, out _, out Vector3 hoistEnd);
                GameObject? slungCrate = SpawnVisualClone("CargoCrate", piles.transform, hoistEnd, Quaternion.Euler(0f, 25f, 0f), Vector3.one * 0.42f, pieceLayer)
                    ?? SpawnVisualClone("dvergrprops_crate", piles.transform, hoistEnd, Quaternion.Euler(0f, 25f, 0f), Vector3.one * 0.42f, pieceLayer);
                if (slungCrate != null)
                {
                    // Align the top of the slung crate right onto the end of the hoist rope.
                    AlignTopToLocalY(slungCrate, hoistEnd.y + 0.04f);
                }
                }
        }
    }

    private static void ComputeCraneGeometry(Vector3 mastBase, out Vector3 mastTop, out Vector3 boomPivot, out Vector3 boomTip, out Vector3 hoistEnd)
    {
        Vector3 cartTarget = new(0f, mastBase.y, -0.15f);
        Vector3 inward = cartTarget - mastBase;
        inward.y = 0f;
        float distToCart = inward.magnitude;
        Vector3 dir = distToCart > 0.01f ? inward / distToCart : Vector3.right;

        float reach = Mathf.Clamp(distToCart * 0.72f, 1.45f, 2.35f);
        mastTop = mastBase + new Vector3(0f, 2.75f, 0f);
        boomPivot = mastBase + new Vector3(0f, 1.55f, 0f);
        boomTip = mastBase + dir * reach + new Vector3(0f, 2.68f, 0f);
        hoistEnd = boomTip - new Vector3(0f, 0.92f, 0f);
    }

    /// <summary>
    /// Builds a simple Viking wooden hoist crane out of thin scaled Core Wood (<c>wood_pole_log</c>) and braided hemp
    /// rope: upright mast (anchored into the ground, tying into the perimeter fence rope), angled boom reaching over
    /// the Cart, diagonal compression strut, taut top stay rope, and vertical hoist drop rope.
    /// </summary>
    private static void BuildWoodenCrane(Transform parent, Vector3 mastBase, int pieceLayer)
    {
        var crane = new GameObject("YardCrane");
        crane.transform.SetParent(parent, false);
        crane.layer = pieceLayer;

        ComputeCraneGeometry(mastBase, out Vector3 mastTop, out Vector3 boomPivot, out Vector3 boomTip, out Vector3 hoistEnd);
        Vector3 mastFoot = mastBase - new Vector3(0f, 0.25f, 0f);
        Vector3 braceBottom = mastBase + new Vector3(0f, 0.92f, 0f);
        Vector3 braceTop = Vector3.Lerp(boomPivot, boomTip, 0.45f);

        SpawnCraneBeam(crane.transform, "CraneMast", mastFoot, mastTop, thicknessScale: 0.46f, pieceLayer);
        SpawnCraneBeam(crane.transform, "CraneBoom", boomPivot, boomTip, thicknessScale: 0.36f, pieceLayer);
        SpawnCraneBeam(crane.transform, "CraneStrut", braceBottom, braceTop, thicknessScale: 0.28f, pieceLayer);

        Material? ropeMat = GetOrCreateRopeMaterial();
        // Top stay rope from mast peak to boom tip + vertical hoist drop rope (real lit 3D rope meshes).
        AddCatenaryRopeMesh(crane.transform, "CraneStayRope", mastTop - new Vector3(0f, 0.10f, 0f), boomTip, sag: 0.03f, radius: 0.034f, lengthSegments: 5, ropeMat: ropeMat, pieceLayer: pieceLayer);
        AddCatenaryRopeMesh(crane.transform, "CraneHoistRope", boomTip, hoistEnd, sag: 0f, radius: 0.032f, lengthSegments: 2, ropeMat: ropeMat, pieceLayer: pieceLayer);
    }

    private static void SpawnCraneBeam(Transform parent, string name, Vector3 a, Vector3 b, float thicknessScale, int pieceLayer)
    {
        Vector3 delta = b - a;
        float length = delta.magnitude;
        if (length < 0.05f) return;

        Quaternion rot = Quaternion.FromToRotation(Vector3.up, delta / length);
        Vector3 mid = (a + b) * 0.5f;

        GameObject? beam = SpawnVisualClone("wood_pole_log", parent, mid, rot, Vector3.one, pieceLayer)
            ?? SpawnVisualClone("wood_pole2", parent, mid, rot, Vector3.one, pieceLayer);
        if (beam != null)
        {
            beam.name = name;
            // Measure all 8 corners of every child mesh's bounds in beam-local space (Valheim log meshes are often axis-rotated).
            float minY = float.PositiveInfinity;
            float maxY = float.NegativeInfinity;
            MeshFilter[] filters = beam.GetComponentsInChildren<MeshFilter>(includeInactive: true);
            for (int i = 0; i < filters.Length; i++)
            {
                Mesh? mesh = filters[i].sharedMesh;
                if (mesh == null) continue;
                Bounds mb = mesh.bounds;
                Vector3 mn = mb.min;
                Vector3 mx = mb.max;
                for (int cx = 0; cx < 2; cx++)
                    for (int cy = 0; cy < 2; cy++)
                        for (int cz = 0; cz < 2; cz++)
                        {
                            Vector3 corner = new(cx == 0 ? mn.x : mx.x, cy == 0 ? mn.y : mx.y, cz == 0 ? mn.z : mx.z);
                            Vector3 local = beam.transform.InverseTransformPoint(filters[i].transform.TransformPoint(corner));
                            if (local.y < minY) minY = local.y;
                            if (local.y > maxY) maxY = local.y;
                        }
            }
            float rawHeight = (!float.IsPositiveInfinity(minY) && maxY > minY + 0.05f) ? (maxY - minY) : 2f;
            float rawCenterY = (!float.IsPositiveInfinity(minY) && maxY > minY + 0.05f) ? (minY + maxY) * 0.5f : 0f;
            float yScale = Mathf.Clamp(length / rawHeight, 0.12f, 2.2f);
            beam.transform.localScale = new Vector3(thicknessScale, yScale, thicknessScale);
            // Offset along the beam axis so mesh center lands exactly on midpoint (a + b) / 2.
            beam.transform.localPosition = mid - rot * new Vector3(0f, rawCenterY * yScale, 0f);
            return;
        }

        GameObject fallback = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        fallback.name = name;
        fallback.transform.SetParent(parent, false);
        fallback.transform.localPosition = mid;
        fallback.transform.localRotation = rot;
        fallback.transform.localScale = new Vector3(thicknessScale * 0.25f, length * 0.5f, thicknessScale * 0.25f);
        SetLayerRecursive(fallback, pieceLayer);
    }

    /// <summary>
    /// Builds a lightweight 6-sided 3D catenary cylinder mesh with proper cylindrical normals, tangents, UVs, and shadow
    /// casting/receiving so Valheim's lit Longship <c>cart_rope</c> material matches the posts' sunlight &amp; shadows.
    /// </summary>
    private static void AddCatenaryRopeMesh(
        Transform parent,
        string name,
        Vector3 a,
        Vector3 b,
        float sag,
        float radius,
        int lengthSegments,
        Material? ropeMat,
        int pieceLayer)
    {
        int segs = Math.Max(1, lengthSegments);
        const int sides = 6;
        int ringVerts = sides + 1; // +1 duplicate seam vertex for crisp UV wrap around the cylinder
        int vertCount = (segs + 1) * ringVerts;
        var verts = new Vector3[vertCount];
        var norms = new Vector3[vertCount];
        var uvs = new Vector2[vertCount];
        var tris = new int[segs * sides * 6];

        var centers = new Vector3[segs + 1];
        float totalLen = 0f;
        var cumLen = new float[segs + 1];
        for (int s = 0; s <= segs; s++)
        {
            float t = (float)s / segs;
            Vector3 pt = Vector3.Lerp(a, b, t);
            if (sag > 0.001f) pt.y -= 4f * t * (1f - t) * sag;
            centers[s] = pt;
            if (s > 0) totalLen += Vector3.Distance(centers[s - 1], pt);
            cumLen[s] = totalLen;
        }
        if (totalLen < 0.02f) return;

        // Build a smooth parallel-transport frame along the catenary so the rope never pinches or twists.
        Vector3 prevDir = (centers[1] - centers[0]).normalized;
        Vector3 refUp = Mathf.Abs(Vector3.Dot(prevDir, Vector3.up)) > 0.92f ? Vector3.forward : Vector3.up;
        Vector3 frameX = Vector3.Cross(refUp, prevDir).normalized;
        Vector3 frameY = Vector3.Cross(prevDir, frameX).normalized;

        for (int s = 0; s <= segs; s++)
        {
            Vector3 dir = s == 0
                ? (centers[1] - centers[0]).normalized
                : (s == segs ? (centers[segs] - centers[segs - 1]).normalized : (centers[s + 1] - centers[s - 1]).normalized);
            if (s > 0)
            {
                Quaternion align = Quaternion.FromToRotation(prevDir, dir);
                frameX = (align * frameX).normalized;
                frameY = Vector3.Cross(dir, frameX).normalized;
                prevDir = dir;
            }

            float alongCoord = cumLen[s] * s_ropeTilePerMeter;
            int rowBase = s * ringVerts;
            for (int k = 0; k <= sides; k++)
            {
                float frac = (float)k / sides;
                float ang = frac * Mathf.PI * 2f;
                Vector3 radial = frameX * Mathf.Cos(ang) + frameY * Mathf.Sin(ang);
                verts[rowBase + k] = centers[s] + radial * radius;
                norms[rowBase + k] = radial;
                // Ping-pong across the sampled cross-section strip [s_ropeCrossMin, s_ropeCrossMax] so there is zero UV seam around the tube.
                float crossFrac = frac <= 0.5f ? (frac * 2f) : ((1f - frac) * 2f);
                float crossCoord = Mathf.Lerp(s_ropeCrossMin, s_ropeCrossMax, crossFrac);
                uvs[rowBase + k] = s_ropeUvAlongU
                    ? new Vector2(alongCoord, crossCoord)
                    : new Vector2(crossCoord, alongCoord);
            }
        }

        int ti = 0;
        for (int s = 0; s < segs; s++)
        {
            int r0 = s * ringVerts;
            int r1 = (s + 1) * ringVerts;
            for (int k = 0; k < sides; k++)
            {
                int i00 = r0 + k;
                int i01 = r0 + k + 1;
                int i10 = r1 + k;
                int i11 = r1 + k + 1;
                tris[ti++] = i00;
                tris[ti++] = i10;
                tris[ti++] = i11;
                tris[ti++] = i00;
                tris[ti++] = i11;
                tris[ti++] = i01;
            }
        }

        var mesh = new Mesh { name = $"{name}_Mesh" };
        mesh.vertices = verts;
        mesh.normals = norms;
        mesh.uv = uvs;
        mesh.triangles = tris;
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();

        var ropeObj = new GameObject(name);
        ropeObj.transform.SetParent(parent, false);
        ropeObj.layer = pieceLayer;
        var mf = ropeObj.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        var mr = ropeObj.AddComponent<MeshRenderer>();
        if (ropeMat != null) mr.sharedMaterial = ropeMat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        mr.receiveShadows = true;
    }

    private static void AlignTopToLocalY(GameObject obj, float targetTopLocalY)
    {
        float maxLocalY = float.NegativeInfinity;
        MeshFilter[] filters = obj.GetComponentsInChildren<MeshFilter>(includeInactive: false);
        for (int i = 0; i < filters.Length; i++)
        {
            Mesh? mesh = filters[i].sharedMesh;
            if (mesh == null) continue;
            Bounds b = mesh.bounds;
            Vector3 topWorld = filters[i].transform.TransformPoint(new Vector3(b.center.x, b.max.y, b.center.z));
            float topInParent = obj.transform.parent != null
                ? obj.transform.parent.InverseTransformPoint(topWorld).y
                : topWorld.y;
            if (topInParent > maxLocalY) maxLocalY = topInParent;
        }
        if (!float.IsNegativeInfinity(maxLocalY))
        {
            Vector3 lp = obj.transform.localPosition;
            lp.y += targetTopLocalY - maxLocalY;
            obj.transform.localPosition = lp;
        }
    }

    private void ApplyDynamicContainerSize(PlayerRoadYardPlan plan)
    {
        if (_container == null) return;
        int w = Math.Max(4, plan.ContainerWidth);
        int h = Math.Max(1, plan.ContainerHeight);
        if (_appliedContainerW == w && _appliedContainerH == h) return;

        _appliedContainerW = w;
        _appliedContainerH = h;
        _container.m_width = w;
        _container.m_height = h;

        Inventory? inv = _container.GetInventory();
        if (inv != null)
        {
            s_invWidthField?.SetValue(inv, w);
            s_invHeightField?.SetValue(inv, h);
            inv.SetHeight(h);
        }
    }

    private void SetFallbackBeaconVisible(bool visible)
    {
        Transform? post = transform.Find("YardFallbackPost");
        if (post != null && post.gameObject.activeSelf != visible) post.gameObject.SetActive(visible);
        Transform? beacon = transform.Find("YardFallbackBeacon");
        if (beacon != null && beacon.gameObject.activeSelf != visible) beacon.gameObject.SetActive(visible);
    }

    private static float ComputeOverallFillFraction(Dictionary<string, int> required, Dictionary<string, int> deposited)
    {
        long totalReq = 0L;
        long totalDep = 0L;
        foreach (var kv in required)
        {
            if (kv.Value <= 0) continue;
            totalReq += kv.Value;
            if (deposited.TryGetValue(kv.Key, out int have) && have > 0)
                totalDep += Math.Min(have, kv.Value);
        }
        return totalReq <= 0L ? 0f : Mathf.Clamp01((float)totalDep / totalReq);
    }

    /// <summary>
    /// Spawns a parked visual-only clone of Valheim's vanilla <c>Cart</c> centered in the yard facing the +Z entrance,
    /// with its built-in cargo crates toggled by <paramref name="fillFraction"/> and all physics/pulling stripped
    /// while keeping colliders on the <c>piece</c> layer so pressing <c>[E]</c> on the Cart opens the yard chest.
    /// </summary>
    private static GameObject? SpawnParkedCart(Transform parent, float fillFraction, int pieceLayer)
    {
        if (ZNetScene.instance == null) return null;
        GameObject? src = ZNetScene.instance.GetPrefab("Cart");
        if (src == null) return null;

        GameObject? clone = null;
        ZNetView.m_forceDisableInit = true;
        try
        {
            clone = UnityEngine.Object.Instantiate(src, parent, worldPositionStays: false);
        }
        finally
        {
            ZNetView.m_forceDisableInit = false;
        }
        if (clone == null) return null;

        clone.name = "Yard_Cart";
        clone.transform.localPosition = new Vector3(0f, 0f, -0.15f);
        // Face slightly angled toward the +Z walk-in entrance with a subtle parked tilt.
        clone.transform.localRotation = Quaternion.Euler(4f, 12f, 0f);
        clone.transform.localScale = Vector3.one;

        // Toggle Valheim's built-in cart cargo crates to fill up progressively inside the wagon bed as materials arrive.
        if (clone.TryGetComponent(out Vagon vagon))
        {
            if (vagon.m_loadVis != null && vagon.m_loadVis.Count > 0)
            {
                int visCount = vagon.m_loadVis.Count;
                int showCount = fillFraction <= 0.001f
                    ? 0
                    : Math.Max(1, Math.Min(visCount, Mathf.CeilToInt(fillFraction * visCount)));
                for (int i = 0; i < visCount; i++)
                {
                    Vagon.LoadData ld = vagon.m_loadVis[i];
                    if (ld?.m_gameobject != null)
                        ld.m_gameobject.SetActive(i < showCount);
                }
            }
            if (vagon.m_deepSnowWalkObj != null)
                vagon.m_deepSnowWalkObj.SetActive(false);
        }

        StripGameplayComponents(clone);
        RemoveAll<LineRenderer>(clone);
        SetLayerRecursive(clone, pieceLayer);
        AlignBottomToGround(clone, groundLocalY: 0.02f);
        return clone;
    }

    private static void AlignBottomToGround(GameObject obj, float groundLocalY)
    {
        float minLocalY = float.PositiveInfinity;
        MeshFilter[] filters = obj.GetComponentsInChildren<MeshFilter>(includeInactive: false);
        for (int i = 0; i < filters.Length; i++)
        {
            Mesh? mesh = filters[i].sharedMesh;
            if (mesh == null) continue;
            Bounds b = mesh.bounds;
            Vector3 botWorld = filters[i].transform.TransformPoint(new Vector3(b.center.x, b.min.y, b.center.z));
            float botInParent = obj.transform.parent != null
                ? obj.transform.parent.InverseTransformPoint(botWorld).y
                : botWorld.y;
            if (botInParent < minLocalY) minLocalY = botInParent;
        }
        if (!float.IsPositiveInfinity(minLocalY))
        {
            Vector3 lp = obj.transform.localPosition;
            lp.y += groundLocalY - minLocalY;
            obj.transform.localPosition = lp;
        }
    }

    private static void AlignPostTopToHeight(GameObject postObj, float groundLocalY, float targetTopAboveGround)
    {
        float maxLocalY = float.NegativeInfinity;
        MeshFilter[] filters = postObj.GetComponentsInChildren<MeshFilter>(includeInactive: true);
        for (int i = 0; i < filters.Length; i++)
        {
            Mesh? mesh = filters[i].sharedMesh;
            if (mesh == null) continue;
            Bounds b = mesh.bounds;
            // Transform top center of child mesh into postObj's parent space to measure exact top height.
            Vector3 topWorld = filters[i].transform.TransformPoint(new Vector3(b.center.x, b.max.y, b.center.z));
            float topInParent = postObj.transform.parent != null
                ? postObj.transform.parent.InverseTransformPoint(topWorld).y
                : topWorld.y;
            if (topInParent > maxLocalY) maxLocalY = topInParent;
        }
        if (!float.IsNegativeInfinity(maxLocalY))
        {
            float desiredTop = groundLocalY + targetTopAboveGround;
            Vector3 lp = postObj.transform.localPosition;
            lp.y += desiredTop - maxLocalY;
            postObj.transform.localPosition = lp;
        }
    }

    private static float SampleYardGroundY(float wx, float wz, float fallbackY)
    {
        float y = WorldGenerator.instance != null
            ? RoadNetworkGenerator.GroundBeforeRoads(wx, wz, WorldGenerator.instance)
            : fallbackY;
        if (RoadSpatialGrid.TryGetRoadHeightWithin(new Vector2(wx, wz), RoadConstants.RoadWidth, out float rh))
            y = Mathf.Max(y, rh);
        return y;
    }

    private static GameObject? SpawnVisualClone(
        string prefabName,
        Transform parent,
        Vector3 localPos,
        Quaternion localRot,
        Vector3 localScale,
        int pieceLayer)
    {
        if (ZNetScene.instance == null) return null;
        GameObject? src = ZNetScene.instance.GetPrefab(prefabName);
        if (src == null) return null;

        GameObject? clone = null;
        ZNetView.m_forceDisableInit = true;
        try
        {
            clone = UnityEngine.Object.Instantiate(src, parent, worldPositionStays: false);
        }
        finally
        {
            ZNetView.m_forceDisableInit = false;
        }
        if (clone == null) return null;

        clone.name = $"Yard_{prefabName}";
        clone.transform.localPosition = localPos;
        clone.transform.localRotation = localRot;
        clone.transform.localScale = localScale;

        StripGameplayComponents(clone);
        SetLayerRecursive(clone, pieceLayer);
        return clone;
    }

    private static void StripGameplayComponents(GameObject root)
    {
        // Strip network/gameplay components while keeping MeshRenderers and Colliders so players can hover/interact with any child piece.
        RemoveAll<ZSyncTransform>(root);
        RemoveAll<ZSyncAnimation>(root);
        RemoveAll<Vagon>(root);
        RemoveAll<Chair>(root);
        RemoveAll<Floating>(root);
        RemoveAll<ImpactEffect>(root);
        RemoveAll<ZSFX>(root);
        RemoveAll<WearNTear>(root);
        RemoveAll<Destructible>(root);
        RemoveAll<DropOnDestroyed>(root);
        RemoveAll<MineRock5>(root);
        RemoveAll<MineRock>(root);
        RemoveAll<Container>(root);
        RemoveAll<Sign>(root);
        RemoveAll<HoverText>(root);
        RemoveAll<ItemDrop>(root);
        RemoveAll<EffectArea>(root);
        RemoveAll<StaticPhysics>(root);
        RemoveAll<Piece>(root);
        RemoveAll<ZNetView>(root);
        RemoveAll<ParticleSystem>(root);
        // Destroy Joints before Rigidbodies so Unity releases physics cleanly without warnings.
        foreach (Joint j in root.GetComponentsInChildren<Joint>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(j);
        foreach (Rigidbody rb in root.GetComponentsInChildren<Rigidbody>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(rb);
    }

    private static void RemoveAll<T>(GameObject root) where T : Component
    {
        T[] found = root.GetComponentsInChildren<T>(includeInactive: true);
        for (int i = 0; i < found.Length; i++)
            UnityEngine.Object.DestroyImmediate(found[i]);
    }

    private static void SetLayerRecursive(GameObject root, int layer)
    {
        root.layer = layer;
        Transform t = root.transform;
        for (int i = 0; i < t.childCount; i++)
            SetLayerRecursive(t.GetChild(i).gameObject, layer);
    }

    private static Material? GetOrCreateRopeMaterial()
    {
        if (s_ropeMaterial != null) return s_ropeMaterial;
        Material? shipRope = TryCloneLongshipRopeMaterial();
        if (shipRope != null)
        {
            s_ropeMaterial = shipRope;
            return s_ropeMaterial;
        }
        Shader? shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
        if (shader == null) return null;
        s_ropeTexture ??= CreateBraidedRopeTexture();
        s_ropeMaterial = new Material(shader)
        {
            color = Color.white,
            mainTexture = s_ropeTexture,
        };
        return s_ropeMaterial;
    }

    /// <summary>
    /// Clones Valheim's real Longship (<c>VikingShip</c>, fallback <c>Karve</c>/<c>Raft</c>) rope material/texture
    /// so fence ropes and crane rigging match the vanilla boat ropes natively.
    /// </summary>
    private static Material? TryCloneLongshipRopeMaterial()
    {
        if (ZNetScene.instance == null) return null;
        string[] ships = { "VikingShip", "Karve", "Raft" };
        for (int s = 0; s < ships.Length; s++)
        {
            GameObject? ship = ZNetScene.instance.GetPrefab(ships[s]);
            if (ship == null) continue;
            Renderer[] renderers = ship.GetComponentsInChildren<Renderer>(includeInactive: true);
            Material? foundMat = null;
            Renderer? foundRend = null;
            string foundObj = string.Empty;
            for (int r = 0; r < renderers.Length && foundMat == null; r++)
            {
                Renderer rend = renderers[r];
                if (rend == null) continue;
                Material[] mats = rend.sharedMaterials;
                if (mats == null) continue;
                bool objLooksLikeRope = rend.gameObject.name.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0
                    || rend.gameObject.name.IndexOf("rig", StringComparison.OrdinalIgnoreCase) >= 0;
                for (int m = 0; m < mats.Length; m++)
                {
                    Material? mat = mats[m];
                    if (mat == null) continue;
                    string mName = mat.name ?? string.Empty;
                    string tName = mat.mainTexture != null ? (mat.mainTexture.name ?? string.Empty) : string.Empty;
                    bool isRope = objLooksLikeRope
                        || mName.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0
                        || tName.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isRope && mat.mainTexture != null)
                    {
                        foundMat = mat;
                        foundRend = rend;
                        foundObj = $"{ships[s]}/{rend.gameObject.name} mat={mName} tex={tName}";
                        break;
                    }
                }
            }
            if (foundMat != null)
            {
                if (foundRend != null) InspectShipRopeUvLayout(foundRend.gameObject);
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
                    $"[ConstructionYard] Using vanilla longship rope material: {foundObj} (alongU={s_ropeUvAlongU}, cross=[{s_ropeCrossMin:F3}..{s_ropeCrossMax:F3}], tile={s_ropeTilePerMeter:F2}/m)");
                // Build a clean lit/textured clone using the exact vanilla rope texture & normal map.
                Shader? shader = Shader.Find("Custom/Piece") ?? foundMat.shader ?? Shader.Find("Standard");
                var clone = new Material(foundMat);
                if (shader != null && clone.shader != shader && clone.shader.name.IndexOf("Ship", StringComparison.OrdinalIgnoreCase) >= 0)
                    clone.shader = shader;
                clone.mainTextureScale = new Vector2(1.0f, 1.0f);
                return clone;
            }
        }
        return null;
    }

    /// <summary>
    /// Inspects the vanilla Longship rope mesh's actual UV orientation and cross-section band on <c>rope_d</c>
    /// so our catenary rope tubes tile along the exact same UV axis &amp; strip as the boat's own ropes (no atlas banding).
    /// </summary>
    private static void InspectShipRopeUvLayout(GameObject ropeObj)
    {
        // Valheim's boat rigging (VikingShip/left_bottom mat=cart_rope tex=rope_d) is rendered on a LineRenderer,
        // where rope length ALWAYS runs along U (horizontal) and rope thickness across V (vertical).
        // Defaulting to alongU=true prevents marching across rope_d's dark top/bottom edges (zebra banding).
        s_ropeUvAlongU = true;
        s_ropeCrossMin = 0.08f;
        s_ropeCrossMax = 0.92f;
        s_ropeTilePerMeter = 1.15f;

        if (ropeObj.TryGetComponent(out LineRenderer lr))
        {
            s_ropeUvAlongU = true;
            s_ropeCrossMin = 0.08f;
            s_ropeCrossMax = 0.92f;
            s_ropeTilePerMeter = lr.textureScale.x > 0.05f ? Mathf.Clamp(lr.textureScale.x, 0.35f, 4.0f) : 1.15f;
            return;
        }

        MeshFilter? mf = ropeObj.GetComponent<MeshFilter>();
        Mesh? mesh = mf != null ? mf.sharedMesh : null;
        if (mesh == null) return;
        Vector2[] uvs = mesh.uv;
        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;
        if (uvs == null || verts == null || uvs.Length == 0 || uvs.Length != verts.Length) return;

        float minU = float.PositiveInfinity, maxU = float.NegativeInfinity;
        float minV = float.PositiveInfinity, maxV = float.NegativeInfinity;
        for (int i = 0; i < uvs.Length; i++)
        {
            if (uvs[i].x < minU) minU = uvs[i].x;
            if (uvs[i].x > maxU) maxU = uvs[i].x;
            if (uvs[i].y < minV) minV = uvs[i].y;
            if (uvs[i].y > maxV) maxV = uvs[i].y;
        }

        // Compare UV delta along longer 3D triangle edges to detect whether rope length runs along U or V.
        double sumLenDu = 0.0, sumLenDv = 0.0, sumDist = 0.0;
        if (tris != null && tris.Length >= 3)
        {
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                AccumEdge(a, b);
                AccumEdge(b, c);
                AccumEdge(c, a);
            }
        }

        void AccumEdge(int i0, int i1)
        {
            if ((uint)i0 >= (uint)verts.Length || (uint)i1 >= (uint)verts.Length) return;
            float dist = Vector3.Distance(verts[i0], verts[i1]);
            if (dist < 0.08f) return;
            sumLenDu += Math.Abs(uvs[i1].x - uvs[i0].x);
            sumLenDv += Math.Abs(uvs[i1].y - uvs[i0].y);
            sumDist += dist;
        }

        float spanU = maxU - minU;
        float spanV = maxV - minV;
        bool alongU = (sumLenDu + sumLenDv) > 0.01 ? (sumLenDu > sumLenDv) : (spanU > spanV);
        s_ropeUvAlongU = alongU;

        float crossLo = alongU ? minV : minU;
        float crossHi = alongU ? maxV : maxU;
        float crossSpan = crossHi - crossLo;
        if (crossSpan > 0.005f && crossSpan < 0.98f)
        {
            // Stay safely inside the ship rope's UV strip (inset slightly by 5% to avoid bleeding into adjacent atlas strips).
            float inset = crossSpan * 0.05f;
            s_ropeCrossMin = crossLo + inset;
            s_ropeCrossMax = crossHi - inset;
        }
        if (sumDist > 0.2)
        {
            double alongSum = alongU ? sumLenDu : sumLenDv;
            float rate = (float)(alongSum / sumDist);
            if (rate > 0.1f && rate < 12f)
                s_ropeTilePerMeter = Mathf.Clamp(rate, 0.35f, 4.5f);
        }
    }

    /// <summary>Generates a seamless 64×16 diagonal-twist braided hemp rope texture in memory (zero external asset files).</summary>
    private static Texture2D CreateBraidedRopeTexture()
    {
        const int w = 64;
        const int h = 16;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false)
        {
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
        };
        var pixels = new Color[w * h];
        Color darkGroove = new(0.30f, 0.22f, 0.13f, 1f);
        Color midHemp = new(0.58f, 0.46f, 0.29f, 1f);
        Color lightStrand = new(0.76f, 0.64f, 0.43f, 1f);

        for (int y = 0; y < h; y++)
        {
            float v = (y + 0.5f) / h;
            // Subtle cylindrical shading across the rope's thickness (brighter center, darker edges).
            float cyl = 0.65f + 0.35f * Mathf.Sin(v * Mathf.PI);
            for (int x = 0; x < w; x++)
            {
                float u = (float)x / w;
                // 3-strand diagonal twist repeating seamlessly along u.
                float phase = (u * 4f + v * 1.25f) * Mathf.PI * 2f;
                float strand = 0.5f + 0.5f * Mathf.Sin(phase);
                // Fine fiber ripple along each strand.
                float fiber = 0.5f + 0.5f * Mathf.Sin((u * 24f - v * 6f) * Mathf.PI * 2f);
                Color baseCol = strand < 0.30f
                    ? Color.Lerp(darkGroove, midHemp, strand / 0.30f)
                    : Color.Lerp(midHemp, lightStrand, (strand - 0.30f) / 0.70f);
                float shade = cyl * (0.90f + 0.10f * fiber);
                pixels[y * w + x] = new Color(baseCol.r * shade, baseCol.g * shade, baseCol.b * shade, 1f);
            }
        }
        tex.SetPixels(pixels);
        tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
        return tex;
    }

    internal static void ClearPreviewCache()
    {
        s_cachedRouteDots.Clear();
        s_cachedRouteMarks?.Clear();
    }

    /// <summary>
    /// Returns both the planned route dots and the player's placed surveyor stakes for the nearest active (unsettled)
    /// Construction Yard, so stakes stay standing along the route until the road is built or the yard is cancelled.
    /// </summary>
    internal static void GetNearestPreviewData(
        Player player,
        float maxRadius,
        out IReadOnlyList<YardPreviewDot>? dots,
        out IReadOnlyList<Vector2>? stakes)
    {
        dots = null;
        stakes = null;
        if (s_activeYards.Count == 0) return;

        GameObject? hovered = player.GetHoverObject();
        if (hovered != null)
        {
            PlayerRoadConstructionYardComponent? hoveredYard = hovered.GetComponentInParent<PlayerRoadConstructionYardComponent>();
            if (hoveredYard != null && hoveredYard.isActiveAndEnabled)
            {
                if (hoveredYard.TryGetOrBuildPreviewData(out dots, out stakes))
                    return;
            }
        }

        Vector3 playerPos = player.transform.position;
        float bestSq = maxRadius * maxRadius;
        PlayerRoadConstructionYardComponent? nearest = null;
        for (int i = s_activeYards.Count - 1; i >= 0; i--)
        {
            PlayerRoadConstructionYardComponent yard = s_activeYards[i];
            if (yard == null)
            {
                s_activeYards.RemoveAt(i);
                continue;
            }
            if (!yard.isActiveAndEnabled || yard._nview == null || !yard._nview.IsValid()) continue;
            ZDO zdo = yard._nview.GetZDO();
            if (zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false)) continue;
            float dSq = (yard.transform.position - playerPos).sqrMagnitude;
            if (dSq <= bestSq)
            {
                bestSq = dSq;
                nearest = yard;
            }
        }
        if (nearest != null)
            nearest.TryGetOrBuildPreviewData(out dots, out stakes);
    }

    private bool TryGetOrBuildPreviewData(out IReadOnlyList<YardPreviewDot>? dots, out IReadOnlyList<Vector2>? stakes)
    {
        dots = null;
        stakes = null;
        if (_nview == null || !_nview.IsValid()) return false;
        ZDO zdo = _nview.GetZDO();
        if (zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false)) return false;

        ZDOID uid = zdo.m_uid;
        if (uid.IsNone()) return false;
        s_cachedRouteMarks ??= new Dictionary<ZDOID, List<Vector2>>();
        if (s_cachedRouteDots.TryGetValue(uid, out List<YardPreviewDot>? cachedDots)
            && s_cachedRouteMarks.TryGetValue(uid, out List<Vector2>? cachedMarks))
        {
            dots = cachedDots;
            stakes = cachedMarks;
            return cachedDots.Count > 0;
        }

        byte[]? reqBytes = zdo.GetByteArray(PlayerRoadConstructionYard.ReqBytesHash, null);
        if (reqBytes == null || reqBytes.Length == 0) return false;

        WorldGenerator? world = WorldGenerator.instance;
        if (world == null) return false;

        try
        {
            PlayerRoadCommitRequest req = PlayerRoadCommitRequest.Deserialize(reqBytes, string.Empty, 0L);
            if (req.CoarsePath == null || req.CoarsePath.Count < 2) return false;

            var builtDots = new List<YardPreviewDot>();
            float spacing = PlayerRoadClientPlanner.PreviewDotSpacing;
            float hover = PlayerRoadClientPlanner.PreviewDotHoverHeight;

            void AddSample(Vector2 pt)
            {
                bool onLand = RoadWater.OnLand(world, pt);
                float y = onLand
                    ? RoadNetworkGenerator.GroundBeforeRoads(pt.x, pt.y, world)
                    : RoadWater.AtLeastDryFloor(RoadNetworkGenerator.GroundBeforeRoads(pt.x, pt.y, world));
                if (RoadSpatialGrid.TryGetRoadHeightWithin(pt, PlayerRoadPolicy.AnchorSnapRadius, out float rh))
                    y = Mathf.Max(y, rh);
                builtDots.Add(new YardPreviewDot(new Vector3(pt.x, y + hover, pt.y), !onLand));
            }

            AddSample(req.CoarsePath[0]);
            float carry = 0f;
            for (int i = 1; i < req.CoarsePath.Count; i++)
            {
                Vector2 a = req.CoarsePath[i - 1];
                Vector2 b = req.CoarsePath[i];
                float seg = Vector2.Distance(a, b);
                if (seg < 0.05f) continue;
                float dist = spacing - carry;
                while (dist <= seg)
                {
                    AddSample(Vector2.Lerp(a, b, dist / seg));
                    dist += spacing;
                }
                carry = seg - (dist - spacing);
            }
            AddSample(req.CoarsePath[req.CoarsePath.Count - 1]);

            var builtMarks = req.GuideMarks != null ? new List<Vector2>(req.GuideMarks) : new List<Vector2>();
            _cachedZdoId = uid;
            s_cachedRouteDots[uid] = builtDots;
            s_cachedRouteMarks[uid] = builtMarks;
            dots = builtDots;
            stakes = builtMarks;
            return builtDots.Count > 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"[PlayerRoadConstructionYard] Could not decode yard route preview: {ex.Message}");
            return false;
        }
    }

    public string GetHoverName() => "Construction Yard";
    public float GetHoverOffset() => 0.4f;

    public string GetHoverText()
    {
        if (IsLocalVerifying)
        {
            string verifyingText = s_verifyingLengthMeters > 0.5f
                ? string.Format(CultureInfo.InvariantCulture, "Construction Yard ({0:F0} m)\n<color=#FFDD66>Measuring the ground...</color>", s_verifyingLengthMeters)
                : "Construction Yard\n<color=#FFDD66>Measuring the ground...</color>";
            return verifyingText;
        }
        if (_nview == null || !_nview.IsValid()) return "Construction Yard";
        ZDO zdo = _nview.GetZDO();
        float len = zdo.GetFloat(PlayerRoadConstructionYard.LengthHash, 0f);
        if (zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false))
            return string.Format(CultureInfo.InvariantCulture, "Construction Yard ({0:F0} m)\nLaying the road...", len);

        Dictionary<string, int> required = PlayerRoadConstructionYard.DecodeDict(zdo.GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty));
        Dictionary<string, int> deposited = _container != null && _container.GetInventory() != null
            ? ReadContainerCounts(required)
            : PlayerRoadConstructionYard.DecodeDict(zdo.GetString(PlayerRoadConstructionYard.DepositedHash, string.Empty));

        bool funded = required.Count > 0 && PlayerRoadYardLedger.IsFullyFunded(required, deposited);
        var sb = new StringBuilder();
        sb.Append(string.Format(CultureInfo.InvariantCulture, "Construction Yard ({0:F0} m){1}\n",
            len, funded ? " <color=#66FF88>— Ready to Build!</color>" : string.Empty));
        foreach (var kv in required)
        {
            int have = deposited.TryGetValue(kv.Key, out int d) ? d : 0;
            sb.Append(string.Format(CultureInfo.InvariantCulture, "{0}: {1}/{2}  ", PlayerRoadCost.DisplayNameFor(kv.Key), have, kv.Value));
        }
        if (TryGetExpiryRemainingSeconds(out long expSec) && expSec >= 0L)
        {
            sb.Append(string.Format(CultureInfo.InvariantCulture, "\n<color=#CCCCCC>Expires in {0}</color>",
                PlayerRoadConstructionYard.FormatExpiryRemaining(expSec)));
        }
        sb.Append("\n[<color=yellow><b>$KEY_Use</b></color>] Open Construction Yard\n[<color=yellow><b>Shift+$KEY_Use</b></color>] Take Down and Stack Materials");
        string text = sb.ToString();
        return Localization.instance != null ? Localization.instance.Localize(text) : text;
    }

    public bool Interact(Humanoid user, bool hold, bool alt)
    {
        if (hold) return false;
        if (IsLocalVerifying)
        {
            if (user is Player verifyingPlayer)
                verifyingPlayer.Message(MessageHud.MessageType.Center, "Still measuring the ground...");
            return true;
        }
        if (_nview == null || !_nview.IsValid()) return false;
        if (user is not Player player) return false;

        ZDO zdo = _nview.GetZDO();
        if (zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false))
        {
            player.Message(MessageHud.MessageType.Center, "The road is already being laid...");
            return true;
        }

        if (alt)
        {
            if (RoadLifecycleManager.HoldsTheNetwork)
                PlayerRoadSync.HandleYardCancelOnServer(zdo, player.GetPlayerID(), isAdmin: true, msg => player.Message(MessageHud.MessageType.Center, msg));
            else
                PlayerRoadSync.SendYardCancel(zdo.m_uid);
            return true;
        }

        if (_container != null)
            return _container.Interact(user, hold: false, alt: false);

        return false;
    }

    public bool UseItem(Humanoid user, ItemDrop.ItemData item) => false;
}

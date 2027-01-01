using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>One material pile slot inside a player road construction yard.</summary>
public readonly struct SupplyPileSlot
{
    public readonly string MaterialPrefab;
    public readonly string VisualPrefab;
    public readonly Vector2 LocalOffset;
    public readonly float YawDegrees;
    public readonly int SlotCapacity;
    public readonly int DepositedInSlot;
    public readonly float FillFraction;
    public readonly float Scale;

    public bool IsVisible => DepositedInSlot > 0;

    public SupplyPileSlot(
        string materialPrefab,
        string visualPrefab,
        Vector2 localOffset,
        float yawDegrees,
        int slotCapacity,
        int depositedInSlot)
    {
        MaterialPrefab = materialPrefab;
        VisualPrefab = visualPrefab;
        LocalOffset = localOffset;
        YawDegrees = yawDegrees;
        SlotCapacity = Math.Max(1, slotCapacity);
        DepositedInSlot = Math.Max(0, Math.Min(depositedInSlot, SlotCapacity));
        FillFraction = DepositedInSlot <= 0 ? 0f : Mathf.Clamp01((float)DepositedInSlot / SlotCapacity);
        Scale = DepositedInSlot <= 0 ? 0f : (0.42f + 0.58f * FillFraction);
    }
}

/// <summary>Deterministic crane, supply-box, and material-pile layout for a slim player road site at the last survey stake.</summary>
public sealed class RoadSuppliesPlan
{
    public float Diameter { get; init; }
    public float Radius => Diameter * 0.5f;
    public int UnitsPerPile { get; init; }
    public Vector2 CartLocalOffset { get; init; }
    public float CartLocalYaw { get; init; }
    public IReadOnlyList<SupplyPileSlot> PileSlots { get; init; } = Array.Empty<SupplyPileSlot>();

    /// <summary>Number of pile slots that currently have deposited materials and are visible.</summary>
    public int VisiblePileCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < PileSlots.Count; i++)
                if (PileSlots[i].IsVisible) count++;
            return count;
        }
    }
}

/// <summary>
/// Pure deterministic layout owner for the slim last-stake Road Site (crane at the last stake + parked cart on the flatter side +
/// vanilla material piles that grow beside it once materials arrive; no perimeter fence or ropes).
/// Maps road materials to vanilla Valheim pile prefabs (<c>stone_pile</c>, <c>wood_stack</c>,
/// <c>blackmarble_pile</c>, etc.) requiring zero custom 3D assets.
/// The one owner of slim road site cart placement and pile layout (docs/OWNERS.md).
/// </summary>
public static class RoadSuppliesLayout
{
    /// <summary>Base material units per vanilla pile (matches Valheim's 50-item stack prefabs).</summary>
    public const int BaseUnitsPerPile = 50;

    /// <summary>Hard cap on visual piles at one site so large projects scale pile capacity instead of sprawling across terrain.</summary>
    public const int MaxVisualPiles = 8;

    /// <summary>Compact visual footprint diameter (metres) for 1–3 pile slots beside the cart.</summary>
    public const float SmallDiameter = 5.8f;

    /// <summary>Medium visual footprint diameter (metres) for 4–6 pile slots beside the cart.</summary>
    public const float MediumDiameter = 7.2f;

    /// <summary>Maximum visual footprint diameter (metres) for 7–8 pile slots beside the cart.</summary>
    public const float LargeDiameter = 8.6f;

    /// <summary>Default local offset of the supply boxes beside the last-stake crane when no terrain probe is supplied.</summary>
    public static readonly Vector2 DefaultCartLocalOffset = new(1.90f, 0f);

    /// <summary>Default local yaw (degrees) of the supply boxes alongside the road direction.</summary>
    public const float DefaultCartLocalYaw = 12f;

    private static readonly int[] NiceCapacitySteps = { 50, 100, 150, 200, 250, 300, 400, 500, 750, 1000, 1500, 2000 };

    /// <summary>
    /// Chooses the flattest dry spot for the parked cart around the last survey stake (<paramref name="stakePos"/>,
    /// oriented along <paramref name="roadYawDeg"/>), strongly preferring the flatter side perpendicular to the road.
    /// Returns the chosen <paramref name="cartLocalOffset"/> and <paramref name="cartLocalYaw"/> in the site's local XZ frame
    /// (where <c>(0, 0)</c> is the crane mast at the last stake and <c>+Z</c> points along <paramref name="roadYawDeg"/>).
    /// </summary>
    public static void ChooseCartPlacement(
        Vector2 stakePos,
        float roadYawDeg,
        Func<float, float, float>? ground,
        out Vector2 cartLocalOffset,
        out float cartLocalYaw)
    {
        if (ground == null)
        {
            cartLocalOffset = DefaultCartLocalOffset;
            cartLocalYaw = DefaultCartLocalYaw;
            return;
        }

        float yawRad = roadYawDeg * Mathf.Deg2Rad;
        float sinY = Mathf.Sin(yawRad);
        float cosY = Mathf.Cos(yawRad);
        Vector2 ToWorld(Vector2 local) => new(
            stakePos.x + local.x * cosY + local.y * sinY,
            stakePos.y - local.x * sinY + local.y * cosY);

        float stakeH = ground(stakePos.x, stakePos.y);
        // Probe left/right perpendicular sides first, then front/back diagonals, then slightly further ring.
        (float angleDeg, float dist, float bias)[] probes =
        {
            ( 90f, 1.90f, 0.00f),
            (-90f, 1.90f, 0.00f),
            ( 65f, 2.05f, 0.03f),
            (-65f, 2.05f, 0.03f),
            (115f, 2.05f, 0.03f),
            (-115f, 2.05f, 0.03f),
            ( 90f, 2.55f, 0.08f),
            (-90f, 2.55f, 0.08f),
            ( 40f, 2.25f, 0.12f),
            (-40f, 2.25f, 0.12f),
            (140f, 2.25f, 0.12f),
            (-140f, 2.25f, 0.12f),
            (  0f, 2.35f, 0.18f),
            (180f, 2.35f, 0.18f),
        };

        float bestScore = float.PositiveInfinity;
        Vector2 bestLocal = DefaultCartLocalOffset;
        float bestYaw = DefaultCartLocalYaw;
        const float probeR = 1.05f;
        float dryFloor = RoadWater.ShallowLine;

        for (int i = 0; i < probes.Length; i++)
        {
            float a = probes[i].angleDeg * Mathf.Deg2Rad;
            Vector2 local = new(Mathf.Sin(a) * probes[i].dist, Mathf.Cos(a) * probes[i].dist);
            Vector2 w = ToWorld(local);
            float hc = ground(w.x, w.y);
            float h1 = ground(w.x + probeR, w.y);
            float h2 = ground(w.x - probeR, w.y);
            float h3 = ground(w.x, w.y + probeR);
            float h4 = ground(w.x, w.y - probeR);
            float minH = Mathf.Min(hc, Mathf.Min(Mathf.Min(h1, h2), Mathf.Min(h3, h4)));
            bool wet = hc < dryFloor || minH < RoadWater.Surface;

            float maxDiff = Mathf.Max(
                Mathf.Max(Mathf.Abs(h1 - hc), Mathf.Abs(h2 - hc)),
                Mathf.Max(Mathf.Abs(h3 - hc), Mathf.Abs(h4 - hc)));
            float crossDiff = Mathf.Max(Mathf.Abs(h1 - h2), Mathf.Abs(h3 - h4)) * 0.5f;
            float slope = Mathf.Max(maxDiff, crossDiff) / probeR;
            float stepFromStake = Mathf.Abs(hc - stakeH);
            float score = slope * 2.2f + stepFromStake * 0.45f + probes[i].bias + (wet ? 100f : 0f);
            if (score < bestScore)
            {
                bestScore = score;
                bestLocal = local;
                // Angle the cart cleanly tangent to the crane so shafts never point into the crane mast.
                bestYaw = probes[i].angleDeg >= 0f ? (probes[i].angleDeg - 90f + 12f) : (probes[i].angleDeg + 90f - 12f);
            }
        }

        cartLocalOffset = bestLocal;
        cartLocalYaw = bestYaw;
    }

    /// <summary>Single material metadata row: item prefab name, vanilla pile prefab, default stack size, and canonical display/layout order.</summary>
    internal readonly record struct MaterialInfo(string PrefabName, string PilePrefab, int DefaultStackSize, int SortOrder);

    /// <summary>Single unified material table shared by cost sorting, supply-box sizing, pile spawning, and own-build warning exclusions.</summary>
    internal static readonly MaterialInfo[] Materials =
    {
        new("Stone",         "stone_pile",           50,  0),
        new("Wood",          "wood_stack",           50,  1),
        new("RoundLog",      "wood_core_stack",      50,  2),
        new("FineWood",      "wood_fine_stack",      50,  3),
        new("BlackMarble",   "blackmarble_pile",     50,  4),
        new("Grausten",      "grausten_pile",        50,  5),
        new("Iron",          "bar_iron_stack",       30,  6),
        new("Copper",        "bar_copper_stack",     30,  7),
        new("Tin",           "bar_tin_stack",        30,  8),
        new("Bronze",        "bar_bronze_stack",     30,  9),
        new("Silver",        "bar_silver_stack",     30, 10),
        new("BlackMetal",    "bar_blackmetal_stack", 30, 11),
        new("Coal",          "coal_pile",            50, 12),
        new("YggdrasilWood", "wood_yggdrasil_stack", 50, 13),
        new("Ashwood",       "blackwood_stack",      50, 14),
        new("Coins",         "treasure_stack",      999, 15),
    };

    private static readonly Dictionary<string, MaterialInfo> s_materialByName = BuildMaterialLookup();

    private static Dictionary<string, MaterialInfo> BuildMaterialLookup()
    {
        var map = new Dictionary<string, MaterialInfo>(Materials.Length, StringComparer.Ordinal);
        for (int i = 0; i < Materials.Length; i++)
            map[Materials[i].PrefabName] = Materials[i];
        return map;
    }

    /// <summary>Fallback visual prefab when a material has no dedicated vanilla pile prefab.</summary>
    internal const string FallbackPilePrefab = "piece_chest_wood";

    /// <summary>Maps a material prefab name to its vanilla Valheim visual pile/supply prefab.</summary>
    public static string PilePrefabForMaterial(string? materialPrefab) =>
        materialPrefab != null && s_materialByName.TryGetValue(materialPrefab, out MaterialInfo info)
            ? info.PilePrefab
            : FallbackPilePrefab;

    /// <summary>Vanilla Valheim max stack size per material prefab (used to size the yard container grid cleanly).</summary>
    public static int MaxStackSizeFor(string? materialPrefab) =>
        materialPrefab != null && s_materialByName.TryGetValue(materialPrefab, out MaterialInfo info)
            ? info.DefaultStackSize
            : 50;

    /// <summary>Canonical display and layout sort rank for <paramref name="prefab"/> from <see cref="Materials"/>.</summary>
    internal static int MaterialOrder(string? prefab) =>
        prefab != null && s_materialByName.TryGetValue(prefab, out MaterialInfo info)
            ? info.SortOrder
            : 100;

    /// <summary>Stable prefab hashes for all vanilla material piles in <see cref="Materials"/>.</summary>
    internal static IEnumerable<int> AllPilePrefabHashes()
    {
        for (int i = 0; i < Materials.Length; i++)
            yield return Materials[i].PilePrefab.GetStableHashCode();
    }

    /// <summary>The columns of a yard's chest: the game's widest, which its window is made for.</summary>
    public const int ChestColumns = 8;

    /// <summary>The most rows a chest can have: the game saves an item's row in one byte, and drops what does not fit where it lands on loading.</summary>
    public const int MostChestRows = 256;
    internal const string TooMuchForAYard = "This road needs more materials than Road Supplies can hold. Build it in shorter pieces.";

    /// <summary>The rows a yard's chest needs: a slot for each stack of the materials and two to spare for stacks not full, however many that is
    /// (the window scrolls).</summary>
    public static int ChestRows(IReadOnlyDictionary<string, int>? required, Func<string, int>? stackSizeOf = null)
    {
        int slots = 2;
        if (required != null)
            foreach (var kv in required)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value <= 0) continue;
                int stack = Math.Max(1, (stackSizeOf ?? MaxStackSizeFor)(kv.Key));
                slots += (kv.Value + stack - 1) / stack;
            }
        return (slots + ChestColumns - 1) / ChestColumns;
    }

    /// <summary>Computes the slim last-stake site layout (no perimeter posts or ropes): material pile slots arranged beside the parked cart.</summary>
    public static RoadSuppliesPlan Compute(
        IReadOnlyDictionary<string, int>? required,
        IReadOnlyDictionary<string, int>? deposited) =>
        Compute(required, deposited, DefaultCartLocalOffset, DefaultCartLocalYaw);

    /// <summary>Computes the slim last-stake site layout for a specific <paramref name="cartLocalOffset"/> and <paramref name="cartLocalYaw"/>.</summary>
    public static RoadSuppliesPlan Compute(
        IReadOnlyDictionary<string, int>? required,
        IReadOnlyDictionary<string, int>? deposited,
        Vector2 cartLocalOffset,
        float cartLocalYaw)
    {
        var ordered = new List<KeyValuePair<string, int>>();
        if (required != null)
        {
            foreach (var kv in required)
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value > 0)
                    ordered.Add(kv);
            ordered.Sort((a, b) =>
            {
                int cmp = MaterialOrder(a.Key).CompareTo(MaterialOrder(b.Key));
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Key, b.Key);
            });
        }

        int unitsPerPile = ChooseUnitsPerPile(ordered);
        var rawSlots = new List<(string material, int capacity, int deposited)>();

        for (int i = 0; i < ordered.Count; i++)
        {
            string mat = ordered[i].Key;
            int reqCount = ordered[i].Value;
            int depTotal = deposited != null && deposited.TryGetValue(mat, out int d) ? Math.Max(0, Math.Min(d, reqCount)) : 0;
            int slotCount = Math.Max(1, (reqCount + unitsPerPile - 1) / unitsPerPile);

            int remReq = reqCount;
            int remDep = depTotal;
            for (int s = 0; s < slotCount; s++)
            {
                int cap = Math.Min(unitsPerPile, remReq);
                int depInSlot = Math.Min(cap, remDep);
                rawSlots.Add((mat, cap, depInSlot));
                remReq -= cap;
                remDep -= depInSlot;
            }
        }

        // Guard extreme mod configs with > MaxVisualPiles distinct materials by keeping the top MaxVisualPiles slots.
        if (rawSlots.Count > MaxVisualPiles)
            rawSlots.RemoveRange(MaxVisualPiles, rawSlots.Count - MaxVisualPiles);

        int totalSlots = rawSlots.Count;
        float diameter = totalSlots <= 3 ? SmallDiameter : totalSlots <= 6 ? MediumDiameter : LargeDiameter;

        Vector2[] slotPositions = PlaceSlimPileSlots(totalSlots, cartLocalOffset);
        var slots = new SupplyPileSlot[totalSlots];
        for (int i = 0; i < totalSlots; i++)
        {
            var entry = rawSlots[i];
            Vector2 off = slotPositions[i];
            float baseYaw = Mathf.Atan2(off.x - cartLocalOffset.x, off.y - cartLocalOffset.y) * Mathf.Rad2Deg;
            float jitter = ((i * 53 + entry.material.Length * 19) % 37) - 18f;
            slots[i] = new SupplyPileSlot(
                entry.material,
                PilePrefabForMaterial(entry.material),
                off,
                baseYaw + jitter,
                entry.capacity,
                entry.deposited);
        }

        return new RoadSuppliesPlan
        {
            Diameter = diameter,
            UnitsPerPile = unitsPerPile,
            CartLocalOffset = cartLocalOffset,
            CartLocalYaw = cartLocalYaw,
            PileSlots = slots,
        };
    }

    /// <summary>
    /// Computes restrained, strictly non-overlapping staging accents (barrels and wooden crates — never chests)
    /// that fill in subtly beside the parked Cart and crane as <paramref name="overallFill"/> rises.
    /// Material piles always take priority; any candidate that would clip the crane at <c>(0, 0)</c>, the parked Cart,
    /// a material pile, or another prop is skipped.
    /// </summary>
    public static List<(string[] PrefabCandidates, Vector2 LocalOffset, float YawDegrees, float Scale)> ComputeStagingProps(
        RoadSuppliesPlan plan,
        float overallFill)
    {
        var result = new List<(string[], Vector2, float, float)>(3);
        if (plan == null || overallFill < 0.30f) return result;

        int maxProps = plan.Diameter <= SmallDiameter + 0.05f ? 2 : (plan.PileSlots.Count >= 6 ? 2 : 3);
        int desired = overallFill >= 0.90f ? 3 : (overallFill >= 0.65f ? 2 : 1);
        int targetCount = Math.Min(maxProps, desired);
        if (targetCount <= 0) return result;

        string[] barrels = { "barrell", "piece_chest_barrel" };
        string[] crates = { "CargoCrate", "dvergrprops_crate" };

        Vector2 cart = plan.CartLocalOffset;
        Vector2 outward = cart.sqrMagnitude > 0.01f ? cart.normalized : new Vector2(1f, 0f);
        Vector2 side = new(-outward.y, outward.x);

        var candidates = new List<(string[] prefabs, Vector2 pos, float yaw, float scale)>(12)
        {
            (barrels, cart - side * 1.55f + outward * 0.45f, -18f, 0.90f),
            (crates,  cart + side * 1.55f + outward * 0.45f,  24f, 0.84f),
            (barrels, outward * 0.95f + side * 1.25f,         14f, 0.88f),
            (crates,  outward * 0.95f - side * 1.25f,        -22f, 0.82f),
            (barrels, cart + outward * 1.75f + side * 0.95f,  35f, 0.88f),
            (crates,  cart + outward * 1.75f - side * 0.95f, -31f, 0.82f),
        };

        for (int i = 0; i < candidates.Count && result.Count < targetCount; i++)
        {
            Vector2 p = candidates[i].pos;
            if (!IsClearStagingSpot(p, plan, result))
                continue;
            result.Add((candidates[i].prefabs, p, candidates[i].yaw, candidates[i].scale));
        }
        return result;
    }

    /// <summary>
    /// Returns <paramref name="preferred"/> when it is at least <paramref name="minAvoidDist"/> metres away from
    /// <paramref name="avoidLocal"/> (e.g. where a player is standing while loading supplies), or otherwise picks the
    /// nearest clear alternative around <paramref name="cartLocalOffset"/> that stays clear of the crane at <c>(0, 0)</c>,
    /// the supply boxes, <paramref name="occupied"/> slots, and <paramref name="avoidLocal"/>.
    /// </summary>
    internal static Vector2 FindClearOffset(
        Vector2 preferred,
        Vector2 cartLocalOffset,
        Vector2? avoidLocal,
        IReadOnlyList<Vector2> occupied,
        float minAvoidDist = 1.85f)
    {
        if (avoidLocal is not Vector2 avoid) return preferred;
        if (Vector2.Distance(preferred, avoid) >= minAvoidDist) return preferred;

        float bestScore = float.PositiveInfinity;
        Vector2 best = preferred;
        float[] radii = { 2.05f, 2.55f, 3.05f };
        for (int rIdx = 0; rIdx < radii.Length; rIdx++)
        {
            float r = radii[rIdx];
            for (int step = 0; step < 16; step++)
            {
                float a = step * (Mathf.PI * 2f / 16f);
                Vector2 cand = cartLocalOffset + new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
                if (cand.magnitude < 1.20f) continue;
                if (Vector2.Distance(cand, cartLocalOffset) < 1.50f) continue;
                if (Vector2.Distance(cand, avoid) < minAvoidDist) continue;
                bool clips = false;
                for (int i = 0; i < occupied.Count; i++)
                {
                    if (Vector2.Distance(cand, occupied[i]) < 1.05f) { clips = true; break; }
                }
                if (clips) continue;
                float score = Vector2.Distance(cand, preferred) + rIdx * 0.45f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = cand;
                }
            }
        }
        return best;
    }

    private static bool IsClearStagingSpot(
        Vector2 pos,
        RoadSuppliesPlan plan,
        List<(string[] PrefabCandidates, Vector2 LocalOffset, float YawDegrees, float Scale)> accepted)
    {
        // 1. Keep clear of the crane mast at (0, 0).
        if (pos.magnitude < 1.15f) return false;

        // 2. Keep clear of the parked Cart body & shafts.
        if (Vector2.Distance(pos, plan.CartLocalOffset) < 1.55f) return false;

        // 3. Material piles always take priority — never clip any pile slot.
        for (int i = 0; i < plan.PileSlots.Count; i++)
            if (Vector2.Distance(pos, plan.PileSlots[i].LocalOffset) < 1.15f)
                return false;

        // 4. Never clip another staging barrel/crate.
        for (int i = 0; i < accepted.Count; i++)
            if (Vector2.Distance(pos, accepted[i].LocalOffset) < 0.95f)
                return false;

        return true;
    }

    /// <summary>
    /// Returns the world-space yaw (degrees) that aims the yard's <c>+Z</c> opening and parked Cart directly toward
    /// the nearest point on <paramref name="route"/> (0° when the route is missing or coincides with <paramref name="yardPos"/>).
    /// </summary>
    public static float ComputeYawTowardRoad(Vector2 yardPos, IReadOnlyList<Vector2>? route)
    {
        if (route == null || route.Count == 0) return 0f;
        Vector2 bestPt = route[0];
        float bestSq = (bestPt - yardPos).sqrMagnitude;
        for (int i = 1; i < route.Count; i++)
        {
            Vector2 nearest = Geometry2D.NearestOnSegment(yardPos, route[i - 1], route[i]);
            float dSq = (nearest - yardPos).sqrMagnitude;
            if (dSq < bestSq)
            {
                bestSq = dSq;
                bestPt = nearest;
            }
        }
        Vector2 dir = bestPt - yardPos;
        if (dir.sqrMagnitude < 0.0004f) return 0f;
        return Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
    }

    private static int ChooseUnitsPerPile(List<KeyValuePair<string, int>> ordered)
    {
        if (ordered.Count == 0) return BaseUnitsPerPile;
        int CountSlots(int cap)
        {
            int total = 0;
            for (int i = 0; i < ordered.Count; i++)
                total += Math.Max(1, (ordered[i].Value + cap - 1) / cap);
            return total;
        }

        for (int i = 0; i < NiceCapacitySteps.Length; i++)
            if (CountSlots(NiceCapacitySteps[i]) <= MaxVisualPiles)
                return NiceCapacitySteps[i];

        int maxReq = 0;
        long sumReq = 0;
        for (int i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Value > maxReq) maxReq = ordered[i].Value;
            sumReq += ordered[i].Value;
        }
        int step = Math.Max(2000, (int)((sumReq + MaxVisualPiles - 1) / MaxVisualPiles));
        // Round up to nearest 500 for clean scaling.
        step = ((step + 499) / 500) * 500;
        while (CountSlots(step) > MaxVisualPiles && step < maxReq)
            step += 500;
        return step;
    }

    private static Vector2[] PlaceSlimPileSlots(int count, Vector2 cartLocalOffset)
    {
        var result = new Vector2[count];
        if (count == 0) return result;

        // Arrange material piles in a compact arc on the far/flatter side around the parked cart,
        // staying clear of both the crane mast at (0, 0) and the cart body/shafts.
        Vector2 outward = cartLocalOffset.sqrMagnitude > 0.01f ? cartLocalOffset.normalized : new Vector2(1f, 0f);
        float baseAngle = Mathf.Atan2(outward.y, outward.x);
        float halfArc = count <= 3 ? 1.05f : 1.50f;
        float rInner = 2.05f;
        float rOuter = 2.85f;
        for (int i = 0; i < count; i++)
        {
            float t = count == 1 ? 0.5f : (float)i / (count - 1);
            float a = baseAngle - halfArc + t * (2f * halfArc);
            float r = (count > 5 && (i % 2 == 1)) ? rOuter : rInner;
            result[i] = cartLocalOffset + new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
        }
        return result;
    }
}

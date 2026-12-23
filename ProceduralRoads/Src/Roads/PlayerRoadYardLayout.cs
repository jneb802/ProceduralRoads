using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>One material pile slot inside a player road construction yard.</summary>
public readonly struct YardPileSlot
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

    public YardPileSlot(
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

/// <summary>Deterministic perimeter, cart, and material-pile layout for a player road construction yard.</summary>
public sealed class PlayerRoadYardPlan
{
    public float Diameter { get; init; }
    public float Radius => Diameter * 0.5f;
    public int PostCount { get; init; }
    public int UnitsPerPile { get; init; }
    public int ContainerWidth { get; init; }
    public int ContainerHeight { get; init; }
    public int ContainerSlots => ContainerWidth * ContainerHeight;
    public IReadOnlyList<Vector2> PostOffsets { get; init; } = Array.Empty<Vector2>();
    public IReadOnlyList<YardPileSlot> PileSlots { get; init; } = Array.Empty<YardPileSlot>();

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
/// Pure deterministic layout owner for the roped-off Road Construction Yard: scales diameter compactly
/// (<see cref="SmallDiameter"/> to <see cref="LargeDiameter"/>) and scales per-pile capacity above
/// <see cref="BaseUnitsPerPile"/> so total visual piles never exceed <see cref="MaxVisualPiles"/>.
/// Maps road materials to vanilla Valheim pile prefabs (<c>stone_pile</c>, <c>wood_stack</c>,
/// <c>blackmarble_pile</c>, etc.) requiring zero custom 3D assets.
/// The one owner of construction yard sizing and pile layout (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadYardLayout
{
    /// <summary>Base material units per vanilla pile (matches Valheim's 50-item stack prefabs).</summary>
    public const int BaseUnitsPerPile = 50;

    /// <summary>Hard cap on visual piles inside one yard so large projects scale pile capacity instead of sprawling across terrain.</summary>
    public const int MaxVisualPiles = 8;

    /// <summary>Compact yard diameter (metres) for 1–3 pile slots around the parked cart.</summary>
    public const float SmallDiameter = 5.8f;

    /// <summary>Medium yard diameter (metres) for 4–6 pile slots around the parked cart.</summary>
    public const float MediumDiameter = 7.2f;

    /// <summary>Maximum yard diameter (metres) for 7–8 pile slots around the parked cart.</summary>
    public const float LargeDiameter = 8.6f;

    private static readonly int[] NiceCapacitySteps = { 50, 100, 150, 200, 250, 300, 400, 500, 750, 1000, 1500, 2000 };

    /// <summary>Maps a material prefab name to its vanilla Valheim visual pile/supply prefab.</summary>
    public static string PilePrefabForMaterial(string? materialPrefab) => materialPrefab switch
    {
        "Stone" => "stone_pile",
        "Wood" => "wood_stack",
        "BlackMarble" => "blackmarble_pile",
        "RoundLog" => "wood_core_stack",
        "FineWood" => "wood_fine_stack",
        "Iron" => "iron_pile",
        "Copper" => "copper_pile",
        "Tin" => "tin_pile",
        "Bronze" => "bronze_pile",
        "Silver" => "silver_pile",
        "BlackMetal" => "blackmetal_pile",
        "Coal" => "coal_pile",
        "Grausten" => "grausten_pile",
        "Coins" => "treasure_stack",
        _ => "piece_chest_wood",
    };

    /// <summary>Vanilla Valheim max stack size per material prefab (used to size the yard container grid cleanly).</summary>
    public static int MaxStackSizeFor(string? materialPrefab) => materialPrefab switch
    {
        "Stone" => 50,
        "Wood" => 50,
        "BlackMarble" => 50,
        "RoundLog" => 50,
        "FineWood" => 50,
        "Iron" => 30,
        "Bronze" => 30,
        "Tin" => 30,
        "Copper" => 30,
        "Coins" => 999,
        _ => 50,
    };

    /// <summary>
    /// Computes the Valheim <c>Container</c> grid dimensions (<c>Width × Height</c>) needed to comfortably hold
    /// all required road materials plus 2 spare slots for partial stacks, scaling from <c>4×1</c> up to <c>8×6</c>.
    /// </summary>
    public static (int Width, int Height) ComputeContainerDimensions(IReadOnlyDictionary<string, int>? required)
    {
        int stacks = 0;
        if (required != null)
        {
            foreach (var kv in required)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value <= 0) continue;
                int stackSize = Math.Max(1, MaxStackSizeFor(kv.Key));
                stacks += (kv.Value + stackSize - 1) / stackSize;
            }
        }

        int slotsNeeded = Math.Max(4, stacks + 2);
        if (slotsNeeded <= 4) return (4, 1);
        if (slotsNeeded <= 8) return (4, 2);
        if (slotsNeeded <= 12) return (6, 2);
        if (slotsNeeded <= 16) return (8, 2);
        int rows = Math.Min(6, Math.Max(3, (slotsNeeded + 7) / 8));
        return (8, rows);
    }

    /// <summary>Computes the compact roped-yard diameter, perimeter post ring, filled material pile slots, and chest dimensions.</summary>
    public static PlayerRoadYardPlan Compute(
        IReadOnlyDictionary<string, int>? required,
        IReadOnlyDictionary<string, int>? deposited)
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
        float diameter;
        int postCount;
        if (totalSlots <= 3)
        {
            diameter = SmallDiameter;
            postCount = 6;
        }
        else if (totalSlots <= 6)
        {
            diameter = MediumDiameter;
            postCount = 8;
        }
        else
        {
            diameter = LargeDiameter;
            postCount = 10;
        }

        float radius = diameter * 0.5f;
        var postOffsets = new Vector2[postCount];
        // Frame a ~2.2 m walk-in entrance opening on +Z (between post 0 and post postCount-1) facing the parked cart.
        float entranceHalfAngle = Mathf.Clamp(1.10f / radius, 0.24f, 0.44f);
        float arcSpan = (Mathf.PI * 2f) - 2f * entranceHalfAngle;
        for (int i = 0; i < postCount; i++)
        {
            float t = postCount > 1 ? (float)i / (postCount - 1) : 0f;
            float angle = (Mathf.PI * 0.5f) + entranceHalfAngle + t * arcSpan;
            postOffsets[i] = new Vector2(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius);
        }

        Vector2[] slotPositions = PlacePileSlots(totalSlots, radius);
        var slots = new YardPileSlot[totalSlots];
        for (int i = 0; i < totalSlots; i++)
        {
            var entry = rawSlots[i];
            Vector2 off = slotPositions[i];
            float baseYaw = Mathf.Atan2(off.x, off.y) * Mathf.Rad2Deg;
            float jitter = ((i * 53 + entry.material.Length * 19) % 37) - 18f;
            slots[i] = new YardPileSlot(
                entry.material,
                PilePrefabForMaterial(entry.material),
                off,
                baseYaw + jitter,
                entry.capacity,
                entry.deposited);
        }

        (int containerWidth, int containerHeight) = ComputeContainerDimensions(required);

        return new PlayerRoadYardPlan
        {
            Diameter = diameter,
            PostCount = postCount,
            UnitsPerPile = unitsPerPile,
            ContainerWidth = containerWidth,
            ContainerHeight = containerHeight,
            PostOffsets = postOffsets,
            PileSlots = slots,
        };
    }

    /// <summary>
    /// Computes restrained, strictly non-overlapping staging accents (barrels and wooden crates — never chests)
    /// that fill in subtly around the parked Cart and material piles as <paramref name="overallFill"/> rises.
    /// Material piles always take priority; any candidate that would clip the Cart (including shafts/wheels),
    /// a material pile, a perimeter post/crane/rope, or another prop is skipped.
    /// </summary>
    public static List<(string[] PrefabCandidates, Vector2 LocalOffset, float YawDegrees, float Scale)> ComputeStagingProps(
        PlayerRoadYardPlan plan,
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

        var candidates = new List<(string[] prefabs, Vector2 pos, float yaw, float scale)>(16);
        // First try front-flank spots beside the Cart (great on compact 1-3 pile yards).
        candidates.Add((barrels, new Vector2(-1.62f,  0.88f), -18f, 0.92f));
        candidates.Add((crates,  new Vector2( 1.62f,  0.84f),  24f, 0.86f));
        candidates.Add((barrels, new Vector2(-1.68f, -0.15f),  14f, 0.90f));
        candidates.Add((crates,  new Vector2( 1.68f, -0.20f), -22f, 0.84f));

        // Then probe the open angular midpoints around the yard ring (ideal on Medium/Large yards with 4-8 piles).
        float ringR = Mathf.Clamp(plan.Radius - 1.05f, 1.72f, plan.Radius - 0.86f);
        float[] probeAnglesDeg = { 154f, 26f, 212f, 328f, 180f, 0f, 240f, 300f, 270f };
        for (int i = 0; i < probeAnglesDeg.Length; i++)
        {
            float rad = probeAnglesDeg[i] * Mathf.Deg2Rad;
            Vector2 pos = new(Mathf.Cos(rad) * ringR, Mathf.Sin(rad) * ringR);
            string[] prefabs = (i % 2 == 0) ? barrels : crates;
            float yaw = (probeAnglesDeg[i] * 1.37f) % 360f;
            candidates.Add((prefabs, pos, yaw, (i % 2 == 0) ? 0.90f : 0.84f));
        }

        for (int i = 0; i < candidates.Count && result.Count < targetCount; i++)
        {
            Vector2 p = candidates[i].pos;
            if (!IsClearStagingSpot(p, plan, result))
                continue;
            result.Add((candidates[i].prefabs, p, candidates[i].yaw, candidates[i].scale));
        }
        return result;
    }

    private static bool IsClearStagingSpot(
        Vector2 pos,
        PlayerRoadYardPlan plan,
        List<(string[] PrefabCandidates, Vector2 LocalOffset, float YawDegrees, float Scale)> accepted)
    {
        // 1. Stay strictly inside the perimeter rope with comfortable margin.
        if (pos.magnitude > plan.Radius - 0.78f) return false;

        // 2. Keep the entire parked Cart (body, wheels at ±0.95 m, and +Z shafts) & entrance corridor clear.
        if (Mathf.Abs(pos.x) < 1.28f && pos.y > -1.55f && pos.y < 2.05f) return false;

        // 3. Material piles always take priority — never clip any pile slot (0.55 m pile + 0.35 m barrel + 0.25 m air).
        for (int i = 0; i < plan.PileSlots.Count; i++)
            if (Vector2.Distance(pos, plan.PileSlots[i].LocalOffset) < 1.15f)
                return false;

        // 4. Keep clear of every perimeter post & crane mast.
        for (int i = 0; i < plan.PostOffsets.Count; i++)
            if (Vector2.Distance(pos, plan.PostOffsets[i]) < 0.72f)
                return false;

        // 5. Never clip another staging barrel/crate.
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
            Vector2 a = route[i - 1];
            Vector2 b = route[i];
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            float t = lenSq < 0.0001f ? 0f : Mathf.Clamp01(Vector2.Dot(yardPos - a, ab) / lenSq);
            Vector2 nearest = a + ab * t;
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

    /// <summary>Formats a remaining Construction Yard lifetime (seconds) into compact player-facing text.</summary>
    public static string FormatExpiryRemaining(long remainingSeconds)
    {
        if (remainingSeconds <= 0L) return "expiring";
        if (remainingSeconds < 60L) return "<1m";
        long totalMinutes = remainingSeconds / 60L;
        long hours = totalMinutes / 60L;
        long minutes = totalMinutes % 60L;
        if (hours >= 24L)
        {
            long days = hours / 24L;
            long remHours = hours % 24L;
            return remHours > 0L
                ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}d {1}h", days, remHours)
                : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}d", days);
        }
        if (hours > 0L)
            return minutes > 0L
                ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}h {1}m", hours, minutes)
                : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}h", hours);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}m", minutes);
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

    private static Vector2[] PlacePileSlots(int count, float yardRadius)
    {
        var result = new Vector2[count];
        if (count == 0) return result;

        // Keep center (r < 1.65 m) and the +Z entrance corridor completely clear for the parked Cart.
        float r = count <= 3
            ? Mathf.Min(1.90f, yardRadius - 0.95f)
            : count <= 6
                ? Mathf.Min(2.45f, yardRadius - 1.05f)
                : Mathf.Min(3.05f, yardRadius - 1.15f);
        float entranceClear = count <= 3 ? 0.72f : 0.62f;
        float startAngle = Mathf.PI * 0.5f + entranceClear;
        float span = (Mathf.PI * 2f) - 2f * entranceClear;
        for (int i = 0; i < count; i++)
        {
            float t = count == 1 ? 0.5f : (float)i / (count - 1);
            float a = startAngle + t * span;
            result[i] = new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
        }
        return result;
    }

    private static int MaterialOrder(string prefab) => prefab switch
    {
        "Stone" => 0,
        "Wood" => 1,
        "BlackMarble" => 2,
        "Iron" => 3,
        "RoundLog" => 4,
        "FineWood" => 5,
        "Coins" => 6,
        _ => 10,
    };
}

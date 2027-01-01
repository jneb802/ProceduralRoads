using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Category of a clutter rule group (used for spacing, controls and reporting).</summary>
public enum ClutterCategory
{
    Marker = 0,
    Light = 1,
    Sign = 2,
    Arch = 3,
    Scene = 4,
    Ruin = 5,
}

/// <summary>Roadside anchor slot types a clutter rule may occupy.</summary>
public enum ClutterSlotType
{
    Roadside = 0,
    Intersection = 1,
    Approach = 2,
    OverRoadArch = 3,
    BridgeEntry = 4,
    BridgeJob = 5,
    RestLanding = 6,
    BiomeBorder = 7,
}

/// <summary>How a clutter group sits relative to the road.</summary>
public enum ClutterSideRule
{
    Either = 0,
    UphillOnly = 1,
    DownhillOnly = 2,
    PairedBothSides = 3,
    SpanRoad = 4,
}

/// <summary>Role of an individual piece inside a clutter group.</summary>
public enum ClutterPieceRole
{
    Prop = 0,
    SignArm = 1,
    OverheadSpan = 2,
}

/// <summary>Placement conflict resolution priority (higher wins before hash tie-break).</summary>
public enum ClutterPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Critical = 3,
}

/// <summary>How piece vertical Y offsets are grounded relative to terrain.</summary>
public enum ClutterAnchorYMode
{
    /// <summary>Each non-overhead piece samples finished ground at its own XZ position (ideal for fences, curbs, walls).</summary>
    Terrain = 0,
    /// <summary>All pieces share one anchor ground Y so multi-piece stacked assemblies never vertically shear on slopes.</summary>
    GroupAnchor = 1,
}

/// <summary>Selection and budget tier separating rhythmic cadence props from rare storytelling set-pieces.</summary>
public enum ClutterRarity
{
    /// <summary>Rhythmic corridor props (lamps, mileposts, curbs, fences) governed by the standard open-road budget.</summary>
    Cadence = 0,
    /// <summary>Rare one-off storytelling vignettes (shrines, shelters, arches, bivouacs) evaluated with their own budget and high spacing.</summary>
    Rare = 1,
}

/// <summary>One piece inside a <see cref="ClutterRuleSpec"/> (offsets in metres, angles in degrees).</summary>
public sealed class ClutterPieceSpec
{
    public string Id { get; init; } = "";
    public string Prefab { get; init; } = "";
    public ClutterPieceRole Role { get; init; } = ClutterPieceRole.Prop;
    public float Along { get; init; }
    public float Across { get; init; }
    public float Y { get; init; }
    public float Yaw { get; init; }
    public float Pitch { get; init; }
    public float Roll { get; init; }
    /// <summary>Inclusion probability in (0, 1]. 1.0 means mandatory; &lt; 1.0 means optional.</summary>
    public float OptionalChance { get; init; } = 1f;
    /// <summary>Optional explicit footprint radius in metres (0 = derive from prefab bounds).</summary>
    public float Radius { get; init; }
    /// <summary>When true on a <see cref="ClutterPieceRole.SignArm"/> piece, also emits a 180-degree back-face sign.</summary>
    public bool DoubleSided { get; init; }
    /// <summary>When &gt; 0 on a <see cref="ClutterPieceRole.SignArm"/> piece, cantilevers the sign plank outward along its departing branch direction by this many metres (fingerpost style).</summary>
    public float CantileverMeters { get; init; }
    /// <summary>Optional per-piece override of <see cref="ClutterPlacementSpec.AnchorYMode"/>.</summary>
    public ClutterAnchorYMode? AnchorYMode { get; init; }
    /// <summary>When <see cref="ClutterPlacementSpec.FollowRoadCurve"/> is enabled, optional shared along-road station (metres) used to sample the road curve for stacked sub-pieces so they move rigidly with their parent pillar while each pillar tracks the curve.</summary>
    public float? CurveAlong { get; init; }

    public bool IsMandatory => OptionalChance >= 1f;
}

/// <summary>Minimum spacing distances in metres.</summary>
public sealed class ClutterSpacingSpec
{
    public static readonly ClutterSpacingSpec Default = new();
    public float Same { get; init; } = 22f;
    public float Category { get; init; } = 18f;
    public float Any { get; init; } = 10f;
}

/// <summary>Anchor setback, side rule, slope limits and overhead clearance.</summary>
public sealed class ClutterPlacementSpec
{
    public static readonly ClutterPlacementSpec Default = new();
    public ClutterSideRule Side { get; init; } = ClutterSideRule.Either;
    /// <summary>Metres outside the road edge (local half-width + travel margin).</summary>
    public float EdgeOffset { get; init; } = 1.25f;
    public float MaxGrade { get; init; } = 0.15f;
    public float MaxCrossSlope { get; init; } = 0.18f;
    public float MaxGroundStep { get; init; } = 0.50f;
    /// <summary>Required vertical clearance above the highest corridor point for <see cref="ClutterSideRule.SpanRoad"/> arches (metres).</summary>
    public float MinClearHeadroom { get; init; } = 0f;
    /// <summary>Minimum clear shoulder width outside the travel corridor (metres).</summary>
    public float MinShoulderWidth { get; init; } = 1.0f;
    /// <summary>Whether pieces sample ground independently (<see cref="ClutterAnchorYMode.Terrain"/>) or share one anchor Y (<see cref="ClutterAnchorYMode.GroupAnchor"/>).</summary>
    public ClutterAnchorYMode AnchorYMode { get; init; } = ClutterAnchorYMode.Terrain;
    /// <summary>Rigid group-wide lean angle in degrees around the base anchor pivot (clamped to [-20, 20]).</summary>
    public float GroupTiltDegrees { get; init; }
    /// <summary>When true, linear roadside rules sample the actual road polyline at each piece's along-road offset so boulders, fences, walls, and colonnades hug road curves.</summary>
    public bool FollowRoadCurve { get; init; }
    /// <summary>Optional radius (metres) of a soft cleared-dirt paint patch applied under camps, gardens, shelters, and rest tables to clear tall grass/ferns (0 = leave natural ground untouched).</summary>
    public float DirtPatchRadius { get; init; }
}

/// <summary>Deterministic weathering, tilt jitter, initial light fuel and vine chance.</summary>
public sealed class ClutterRuinProfile
{
    public static readonly ClutterRuinProfile Default = new();
    public float MinHealth { get; init; } = 0.45f;
    public float MaxHealth { get; init; } = 0.80f;
    public float TiltJitterDegrees { get; init; } = 5f;
    public float MissingPieceChance { get; init; } = 0f;
    public float LitChance { get; init; } = 0.35f;
    public float VineChance { get; init; } = 0.25f;
}

/// <summary>Declarative specification of one roadside clutter rule.</summary>
public sealed class ClutterRuleSpec
{
    public string Id { get; init; } = "";
    public string PackGuid { get; init; } = "";
    public ClutterCategory Category { get; init; } = ClutterCategory.Marker;
    public IReadOnlyList<ClutterSlotType> Slots { get; init; } = Array.Empty<ClutterSlotType>();
    public IReadOnlyList<ClutterPieceSpec> Pieces { get; init; } = Array.Empty<ClutterPieceSpec>();
    /// <summary>Allowed biomes bitmask; <see cref="Heightmap.Biome.None"/> allows any server-permitted biome.</summary>
    public Heightmap.Biome Biomes { get; init; } = Heightmap.Biome.None;
    public ClutterSpacingSpec Spacing { get; init; } = ClutterSpacingSpec.Default;
    public ClutterPlacementSpec Placement { get; init; } = ClutterPlacementSpec.Default;
    public ClutterRuinProfile RuinProfile { get; init; } = ClutterRuinProfile.Default;
    public ClutterPriority Priority { get; init; } = ClutterPriority.Normal;
    public float Weight { get; init; } = 1f;
    /// <summary>Cadence repeat vs. rare one-off set-piece budget tier.</summary>
    public ClutterRarity Rarity { get; init; } = ClutterRarity.Cadence;
    /// <summary>Optional world-wide instance cap for rare set-pieces (0 = unlimited). The one part of the plan that depends on the
    /// order zones are explored in: it counts the groups the world holds when a zone is planned, so the zones planned first take
    /// them (RoadClutterPlanner.PlanZone).</summary>
    public int MaxPerWorld { get; init; }

    public string FullId => $"{PackGuid}:{Id}";

    public bool SupportsSlot(ClutterSlotType slot)
    {
        for (int i = 0; i < Slots.Count; i++)
            if (Slots[i] == slot) return true;
        return false;
    }
}

/// <summary>Immutable built-in vanilla clutter rule set.</summary>
public sealed class ClutterPackSpec
{
    public string PackGuid { get; init; } = "";
    public IReadOnlyList<ClutterRuleSpec> Rules { get; init; } = Array.Empty<ClutterRuleSpec>();
}

/// <summary>One resolved piece ready to persist and spawn inside a <see cref="ClutterGroupPlan"/>.</summary>
public sealed class ClutterPiecePlan
{
    public string PieceKey { get; }
    public string PieceId { get; }
    public string Prefab { get; }
    public ClutterPieceRole Role { get; }
    public Vector3 Position { get; }
    public float YawDegrees { get; }
    public float PitchDegrees { get; }
    public float RollDegrees { get; }
    public float HealthFraction { get; }
    public float InitialFuel { get; }
    public string SignText { get; }
    public float Radius { get; }
    /// <summary>Whether this piece samples terrain independently (<see cref="ClutterAnchorYMode.Terrain"/>) rather than sharing the group anchor Y.</summary>
    public bool TerrainSeated { get; }

    public ClutterPiecePlan(
        string pieceKey,
        string pieceId,
        string prefab,
        ClutterPieceRole role,
        Vector3 position,
        float yawDegrees,
        float pitchDegrees,
        float rollDegrees,
        float healthFraction,
        float initialFuel,
        string signText,
        float radius,
        bool terrainSeated = false)
    {
        PieceKey = pieceKey ?? "";
        PieceId = pieceId ?? "";
        Prefab = prefab ?? "";
        Role = role;
        Position = position;
        YawDegrees = yawDegrees;
        PitchDegrees = pitchDegrees;
        RollDegrees = rollDegrees;
        HealthFraction = healthFraction;
        InitialFuel = initialFuel;
        SignText = signText ?? "";
        Radius = radius;
        TerrainSeated = terrainSeated;
    }
}

/// <summary>One resolved clutter group assigned to a single owning zone.</summary>
public sealed class ClutterGroupPlan
{
    public string GroupId { get; }
    public string PackGuid { get; }
    public string RuleId { get; }
    public ClutterCategory Category { get; }
    public ClutterSlotType SlotType { get; }
    public ClutterPriority Priority { get; }
    public ulong SlotHash { get; }
    public Vector2s OwnerZone { get; }
    public Vector3 Anchor { get; }
    public float FootprintRadius { get; }
    public float SameSpacing { get; }
    public float CategorySpacing { get; }
    public float AnySpacing { get; }
    public string BridgeJobId { get; }
    public IReadOnlyList<ClutterPiecePlan> Pieces { get; }
    public ClutterRarity Rarity { get; }
    public int MaxPerWorld { get; }
    public bool Completed { get; set; }
    public bool Retired { get; set; }

    public Vector2 Anchor2D => new(Anchor.x, Anchor.z);

    public ClutterGroupPlan(
        string groupId,
        string packGuid,
        string ruleId,
        ClutterCategory category,
        ClutterSlotType slotType,
        ClutterPriority priority,
        ulong slotHash,
        Vector2s ownerZone,
        Vector3 anchor,
        float footprintRadius,
        float sameSpacing,
        float categorySpacing,
        float anySpacing,
        string bridgeJobId,
        IReadOnlyList<ClutterPiecePlan> pieces,
        bool completed = false,
        bool retired = false,
        ClutterRarity rarity = ClutterRarity.Cadence,
        int maxPerWorld = 0)
    {
        GroupId = groupId ?? "";
        PackGuid = packGuid ?? "";
        RuleId = ruleId ?? "";
        Category = category;
        SlotType = slotType;
        Priority = priority;
        SlotHash = slotHash;
        OwnerZone = ownerZone;
        Anchor = anchor;
        FootprintRadius = footprintRadius;
        SameSpacing = sameSpacing;
        CategorySpacing = categorySpacing;
        AnySpacing = anySpacing;
        BridgeJobId = bridgeJobId ?? "";
        Pieces = pieces ?? Array.Empty<ClutterPiecePlan>();
        Rarity = rarity;
        MaxPerWorld = maxPerWorld;
        Completed = completed;
        Retired = retired;
    }
}

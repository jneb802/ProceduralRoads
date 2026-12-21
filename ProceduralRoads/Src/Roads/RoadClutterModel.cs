using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Category of a clutter rule group (used for spacing, controls and reporting; plan §2, §7).</summary>
public enum ClutterCategory
{
    Marker = 0,
    Light = 1,
    Sign = 2,
    Arch = 3,
    Scene = 4,
    Ruin = 5,
}

/// <summary>Roadside anchor slot types a clutter rule may occupy (plan §2, §7).</summary>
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

/// <summary>How a clutter group sits relative to the road (plan §2, §7).</summary>
public enum ClutterSideRule
{
    Either = 0,
    UphillOnly = 1,
    DownhillOnly = 2,
    PairedBothSides = 3,
    SpanRoad = 4,
}

/// <summary>Role of an individual piece inside a clutter group (plan §7).</summary>
public enum ClutterPieceRole
{
    Prop = 0,
    SignArm = 1,
    OverheadSpan = 2,
}

/// <summary>Placement conflict resolution priority (higher wins before hash tie-break; plan §2).</summary>
public enum ClutterPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Critical = 3,
}

/// <summary>One piece inside a <see cref="ClutterRuleSpec"/> (offsets in metres, angles in degrees; plan §2, §7).</summary>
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

    public bool IsMandatory => OptionalChance >= 1f;
}

/// <summary>Minimum spacing distances in metres (plan §2).</summary>
public sealed class ClutterSpacingSpec
{
    public static readonly ClutterSpacingSpec Default = new();
    public float Same { get; init; } = 22f;
    public float Category { get; init; } = 18f;
    public float Any { get; init; } = 10f;
}

/// <summary>Anchor setback, side rule, slope limits and overhead clearance (plan §2, §3, §4).</summary>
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
}

/// <summary>Deterministic weathering, tilt jitter, initial light fuel and vine chance (plan §2, §4.2).</summary>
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

/// <summary>Optional destination/group affinity weighting with along-road falloff (plan §2).</summary>
public sealed class ClutterAffinitySpec
{
    public IReadOnlyList<string> LocationNames { get; init; } = Array.Empty<string>();
    public string LocationGroup { get; init; } = "";
    public bool RequiredOnly { get; init; }
    public float Radius { get; init; } = 120f;
    public float NearWeight { get; init; } = 4f;
    public float FarWeight { get; init; } = 0.2f;
}

/// <summary>Declarative specification of one roadside clutter rule (plan §2, §7).</summary>
public sealed class ClutterRuleSpec
{
    public string Id { get; init; } = "";
    public string PackGuid { get; init; } = "";
    public ClutterCategory Category { get; init; } = ClutterCategory.Marker;
    public IReadOnlyList<ClutterSlotType> Slots { get; init; } = Array.Empty<ClutterSlotType>();
    public IReadOnlyList<ClutterPieceSpec> Pieces { get; init; } = Array.Empty<ClutterPieceSpec>();
    /// <summary>Allowed biomes bitmask; <see cref="Heightmap.Biome.None"/> allows any server-permitted biome.</summary>
    public Heightmap.Biome Biomes { get; init; } = Heightmap.Biome.None;
    /// <summary>Hard target filter (e.g. "Port", "Required", or a location name/group). Empty means no hard target required.</summary>
    public string RequiresTarget { get; init; } = "";
    public ClutterAffinitySpec? Affinity { get; init; }
    public ClutterSpacingSpec Spacing { get; init; } = ClutterSpacingSpec.Default;
    public ClutterPlacementSpec Placement { get; init; } = ClutterPlacementSpec.Default;
    public ClutterRuinProfile RuinProfile { get; init; } = ClutterRuinProfile.Default;
    public ClutterPriority Priority { get; init; } = ClutterPriority.Normal;
    public float Weight { get; init; } = 1f;

    public string FullId => $"{PackGuid}:{Id}";

    public bool SupportsSlot(ClutterSlotType slot)
    {
        for (int i = 0; i < Slots.Count; i++)
            if (Slots[i] == slot) return true;
        return false;
    }
}

/// <summary>Immutable validated clutter content pack (plan §2, §7).</summary>
public sealed class ClutterPackSpec
{
    public int SchemaVersion { get; init; } = 1;
    public string Kind { get; init; } = "RoadClutter";
    public string ProviderGuid { get; init; } = "";
    public string PackGuid { get; init; } = "";
    public string Source { get; init; } = "";
    public IReadOnlyList<ClutterRuleSpec> Rules { get; init; } = Array.Empty<ClutterRuleSpec>();
}

/// <summary>Validation and prefab-resolution summary for one pack (<see cref="RoadClutterApi.TryGetPackStatus"/>).</summary>
public sealed class ClutterPackStatus
{
    public string PackGuid { get; }
    public int ActiveRules { get; }
    public int SkippedRules { get; }
    public string Reason { get; }

    public ClutterPackStatus(string packGuid, int activeRules, int skippedRules, string reason)
    {
        PackGuid = packGuid;
        ActiveRules = activeRules;
        SkippedRules = skippedRules;
        Reason = reason ?? "";
    }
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
        float radius)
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
    }
}

/// <summary>One resolved clutter group assigned to a single owning zone (plan §1, §5).</summary>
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
        bool retired = false)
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
        Completed = completed;
        Retired = retired;
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The one owner of RoadClutter's audited inert vanilla prefab allowlist/blocklist, built-in vanilla scenery rules,
/// and per-world prefab resolution (docs/OWNERS.md).
/// </summary>
public static class RoadClutterCatalog
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    /// <summary>Stable PackGuid of the opt-in built-in vanilla scenery pack.</summary>
    public const string BuiltInPackGuid = "warpalicious.ProceduralRoads.vanilla";

    /// <summary>A vine as its owner hangs one (<see cref="Vines.Hang"/>): the packs' vine pieces take its prefab and its
    /// hanging roll, and the planner hangs each at its own place through the owner.</summary>
    private static readonly StructurePiece HungVine = Vines.Hang(Vector3.zero, 0f, 0f, Vines.Hanging);

    /// <summary>
    /// Audited allowlist of persistent, inert vanilla prefabs with known bounds and safe drops.
    /// Excludes functional containers, loot chests, mobile vehicles (Cart), workstations, spawners, portals, mist-clearers, and progression items.
    /// Value is the default horizontal clearance radius (metres) when <see cref="BuriedPieces.BoundsOf"/> does not measure the prefab.
    /// </summary>
    private static readonly Dictionary<string, (float radius, bool isLight)> s_vanillaAllowlist = new(StringComparer.Ordinal)
    {
        // Wood, core-wood & timber structure props (inert)
        ["wood_pole"] = (0.35f, false),
        ["wood_pole2"] = (0.35f, false),
        ["wood_beam"] = (1.05f, false),
        ["wood_beam_1"] = (0.55f, false),
        ["wood_beam_26"] = (1.15f, false),
        ["wood_beam_45"] = (1.15f, false),
        ["wood_wall_roof_top"] = (1.30f, false),
        ["wood_wall_roof_top_45"] = (1.20f, false),
        ["wood_wall_half"] = (1.05f, false),
        ["woodwall"] = (1.05f, false),
        ["wood_floor"] = (1.45f, false),
        ["wood_fence"] = (1.00f, false),
        ["stake_wall"] = (0.90f, false),
        ["piece_sharpstakes"] = (0.80f, false),
        ["woodiron_pole"] = (0.35f, false),
        ["woodiron_beam"] = (1.05f, false),
        ["wood_pole_log"] = (0.40f, false),
        ["wood_pole_log_4"] = (0.40f, false),
        ["wood_wall_log"] = (1.10f, false),
        ["wood_wall_log_4x0.5"] = (1.90f, false),
        ["wood_log_26"] = (1.15f, false),
        ["wood_log_45"] = (1.15f, false),
        ["wood_roof"] = (1.25f, false),
        ["wood_roof_top"] = (1.25f, false),
        ["wood_roof_45"] = (1.25f, false),
        ["wood_roof_top_45"] = (1.25f, false),
        ["iron_wall_1x1"] = (0.60f, false),
        ["iron_floor_2x2"] = (1.45f, false),
        ["sign"] = (0.55f, false),
        // Darkwood trim & arches (inert)
        ["darkwood_pole"] = (0.35f, false),
        ["darkwood_pole4"] = (0.35f, false),
        ["darkwood_beam"] = (1.05f, false),
        ["darkwood_beam4x4"] = (1.60f, false),
        ["darkwood_beam_26"] = (1.15f, false),
        ["darkwood_beam_45"] = (1.15f, false),
        ["darkwood_arch"] = (1.10f, false),
        ["darkwood_roof"] = (1.25f, false),
        ["darkwood_roof_45"] = (1.25f, false),
        ["darkwood_roof_top_45"] = (1.25f, false),
        // Seating & rest furniture (inert)
        ["piece_bench01"] = (0.90f, false),
        ["piece_logbench01"] = (1.00f, false),
        ["piece_blackmarble_bench"] = (0.95f, false),
        ["piece_blackwood_bench01"] = (1.10f, false),
        ["piece_table"] = (1.10f, false),
        ["piece_chair02"] = (0.55f, false),
        // Stone, black marble, grausten, flametal & deep north architecture (inert)
        ["stone_pillar"] = (0.60f, false),
        ["stone_wall_1x1"] = (0.60f, false),
        ["stone_wall_2x1"] = (1.10f, false),
        ["stone_wall_4x2"] = (2.00f, false),
        ["stone_wall_1x1_ruin"] = (0.60f, false),
        ["stone_wall_2x1_ruin"] = (1.10f, false),
        ["stone_wall_ruin"] = (2.00f, false),
        ["stone_wall_ruin_2"] = (2.05f, false),
        ["stone_arch"] = (1.10f, false),
        ["stone_floor"] = (0.75f, false),
        ["stone_floor_2x2"] = (1.25f, false),
        ["iron_wall_1x1_rusty"] = (0.60f, false),
        ["blackmarble_column_1"] = (0.60f, false),
        ["blackmarble_column_2"] = (1.10f, false),
        ["blackmarble_column_3"] = (0.65f, false),
        ["blackmarble_1x1"] = (0.60f, false),
        ["blackmarble_2x1x1"] = (1.10f, false),
        ["blackmarble_2x2x2"] = (1.35f, false),
        ["blackmarble_arch"] = (1.10f, false),
        ["blackmarble_base_1"] = (1.10f, false),
        ["blackmarble_out_1"] = (1.10f, false),
        ["blackmarble_floor"] = (1.45f, false),
        ["blackmarble_floor_large"] = (1.40f, false),
        ["blackmarble_slope_1x2"] = (0.75f, false),
        ["blackmarble_head01"] = (0.55f, false),
        ["blackmarble_head02"] = (0.75f, false),
        ["blackmarble_head_big01"] = (0.86f, false),
        ["blackmarble_head_big02"] = (0.86f, false),
        ["blackmarble_tip"] = (0.75f, false),
        ["blackmarble_post01"] = (0.65f, false),
        ["dverger_demister_broken"] = (0.55f, false),
        ["dvergrtown_arch"] = (1.40f, false),
        ["dvergrtown_wood_stake"] = (0.45f, false),
        ["Piece_grausten_pillarbase_medium"] = (0.86f, false),
        ["Piece_grausten_pillarbase_small"] = (0.60f, false),
        ["Piece_grausten_pillarbeam_small"] = (0.60f, false),
        ["Piece_grausten_floor_2x2"] = (1.45f, false),
        ["Piece_grausten_wall_1x2"] = (0.80f, false),
        ["Piece_grausten_wall_2x2"] = (1.10f, false),
        ["Piece_grausten_wall_4x2"] = (2.00f, false),
        ["piece_grausten_roof_45"] = (1.50f, false),
        ["Piece_flametal_pillar"] = (0.45f, false),
        ["Piece_flametal_beam"] = (1.15f, false),
        ["stave_pole_4m"] = (0.45f, false),
        ["stave_deco_wall_2x2"] = (1.05f, false),
        ["stave_beam_2m"] = (1.05f, false),
        ["piece_icecube"] = (0.65f, false),
        ["Ice_ship_2"] = (1.85f, false),
        // Dvergr architectural & inert supply props
        ["dvergrprops_wood_pole"] = (0.50f, false),
        ["dvergrprops_wood_beam"] = (1.50f, false),
        ["dvergrprops_crate"] = (0.65f, false),
        ["dvergrprops_barrel"] = (0.55f, false),
        ["dvergrprops_banner"] = (1.05f, false),
        ["dvergrprops_hooknchain"] = (0.45f, false),
        ["wood_stack"] = (0.95f, false),
        ["wood_core_stack"] = (1.15f, false),
        ["stone_pile"] = (0.90f, false),
        ["bone_stack"] = (0.65f, false),
        ["skull_pile"] = (0.80f, false),
        ["shipwreck_karve_dragonhead"] = (0.85f, false),
        ["shipwreck_karve_sternpost"] = (1.05f, false),
        // Banners, statues, finials & dark-biome markers (inert)
        ["piece_banner01"] = (0.55f, false),
        ["piece_banner02"] = (0.55f, false),
        ["piece_banner03"] = (0.55f, false),
        ["piece_banner04"] = (0.55f, false),
        ["piece_banner05"] = (0.55f, false),
        ["piece_banner06"] = (0.55f, false),
        ["piece_banner07"] = (0.55f, false),
        ["piece_banner08"] = (0.55f, false),
        ["piece_banner09"] = (0.55f, false),
        ["piece_banner10"] = (0.55f, false),
        ["piece_banner11"] = (0.55f, false),
        ["StatueDeer"] = (0.95f, false),
        ["StatueEvil"] = (0.95f, false),
        ["StatueFreya"] = (1.10f, false),
        ["StatueThor"] = (1.10f, false),
        ["StatueSeed"] = (0.95f, false),
        ["StatueHare"] = (0.85f, false),
        ["marker01"] = (0.85f, false),
        ["marker02"] = (0.85f, false),
        ["MemorialStone_Medium"] = (0.95f, false),
        ["MemorialStone_Small"] = (0.75f, false),
        ["Skull1"] = (0.40f, false),
        ["Skull2"] = (0.40f, false),
        ["MountainGraveStone01"] = (0.86f, false),
        ["caverock_ice_stalagmite"] = (0.80f, false),
        ["highstone"] = (1.15f, false),
        ["goblin_banner"] = (1.05f, false),
        ["goblin_strawpile"] = (0.90f, false),
        ["goblin_woodwall_2m_ribs"] = (1.05f, false),
        ["wood_dragon1"] = (0.60f, false),
        ["darkwood_raven"] = (0.55f, false),
        ["ashland_pot1_red"] = (0.40f, false),
        ["ashland_pot2_green"] = (0.40f, false),
        ["ashland_pot3_red"] = (0.45f, false),
        ["asksvin_carrion2"] = (1.45f, false),
        ["goblin_pole"] = (0.40f, false),
        ["goblin_pole_small"] = (0.35f, false),
        ["goblin_fence"] = (1.10f, false),
        ["lox_ribs"] = (1.20f, false),
        ["Ashlands_Pillar4"] = (0.75f, false),
        ["Ashlands_Pillar4_tip"] = (1.20f, false),
        ["Ashlands_Ruins_Wall_Broken3_4x6"] = (1.50f, false),
        ["Ashlands_Ruins_Wall_Broken4_4x6"] = (2.00f, false),
        ["GraveStone_CharredFaderLocation"] = (0.86f, false),
        ["CharredBanner1"] = (1.85f, false),
        ["CharredBanner3"] = (0.90f, false),
        ["Morkhalla_StatuePieceSword"] = (1.20f, false),
        ["Morkhalla_Banner1"] = (1.25f, false),
        ["FrozenSkeleton_Pose1"] = (0.65f, false),
        ["FrozenGD"] = (0.75f, false),
        // Decorative overgrowth & inert non-pickable flora/rocks
        [HungVine.Prefab] = (0.30f, false),
        ["shrub_2"] = (0.65f, false),
        ["shrub_2_heath"] = (0.65f, false),
        ["Bush01"] = (0.75f, false),
        ["Rock_3"] = (0.90f, false),
        ["Rock_4"] = (0.86f, false),
        ["placeable_bigrock_01"] = (0.75f, false),
        ["placeable_bigrock_02"] = (0.80f, false),
        ["FirTree_small"] = (0.80f, false),
        ["FirTree_oldLog"] = (1.20f, false),
        ["FernAshlands"] = (0.65f, false),
        ["FireFlies"] = (0.40f, false),
        // Light prefabs (additionally gated by RoadClutterConfig.AllowLights)
        ["piece_groundtorch_wood"] = (0.45f, true),
        ["piece_groundtorch"] = (0.45f, true),
        ["piece_groundtorch_mist"] = (0.45f, true),
        ["piece_groundtorch_blue"] = (0.45f, true),
        ["piece_groundtorch_green"] = (0.45f, true),
        ["CastleKit_groundtorch"] = (0.40f, true),
        ["CastleKit_groundtorch_green"] = (0.40f, true),
        ["CastleKit_groundtorch_blue"] = (0.40f, true),
        ["piece_walltorch"] = (0.35f, true),
        ["piece_hoodedlantern"] = (0.40f, true),
        ["piece_brazierfloor01"] = (0.65f, true),
        ["piece_brazierfloor02"] = (0.65f, true),
        ["piece_brazierceiling01"] = (0.55f, true),
        ["piece_dvergr_lantern_pole"] = (0.40f, true),
        ["piece_dvergr_lantern"] = (0.35f, true),
        ["dvergrprops_lantern"] = (0.65f, true),
        ["dvergrprops_lantern_standing"] = (0.40f, true),
        [ColdCampfirePrefab] = (0.86f, true),
        ["fire_pit_iron"] = (0.86f, true),
        ["bonfire"] = (2.30f, true),
        ["piece_FairylightGarland"] = (0.60f, true),
        ["Candle_resin_bogwitch"] = (0.35f, true),
        ["piece_snowlantern"] = (0.40f, true),
        ["piece_Lavalantern"] = (0.40f, true),
        ["deepnorth_lantern_standing"] = (0.40f, true),
        ["Morkhalla_giant_railing_torch"] = (0.60f, true),
        ["Morkhalla_coal_pile_memorial"] = (1.20f, true),
    };

    /// <summary>Prefabs explicitly forbidden in clutter packs (containers, mobile vehicles, workstations, wards, beds, pickables, item stands, portals, mist-clearers, spawners).</summary>
    private static readonly string[] s_blockedPrefixes =
    {
        "piece_chest",
        "piece_pot",
        "TreasureChest",
        "Cart",
        "piece_workbench",
        "forge",
        "blackforge",
        "piece_artisanstation",
        "piece_stonecutter",
        "piece_galdrtable",
        "portal",
        "guard_stone",
        "bed",
        "piece_bed",
        "Pickable_",
        "itemstand",
        "dverger_demister",
        "dvergrprops_crate_long",
        "Spawner_",
        "BonePileSpawner",
        "GreydwarfNest",
        "DraugrPile",
    };

    /// <summary>
    /// Exact verified prefabs whose names start with a blocked prefix: the broken demister (no Demister, no drops), while
    /// <c>dverger_demister</c>, <c>dverger_demister_large</c> and <c>dverger_demister_ruins</c> stay blocked.
    /// </summary>
    private static readonly string[] s_blockedPrefixExemptions =
    {
        "dverger_demister_broken",
    };

    /// <summary>Read-only view of every prefab name in the audited inert vanilla allowlist.</summary>
    internal static IReadOnlyCollection<string> VanillaAllowlistPrefabs => s_vanillaAllowlist.Keys;

    private static readonly object s_gate = new();
    private static readonly Dictionary<string, byte> s_warnedMissingPrefabs = new(StringComparer.Ordinal);
    private static Dictionary<string, ClutterRuleSpec>? s_builtInById;
    private static List<ClutterRuleSpec> s_frozenActiveRules = new();
    private static bool s_worldResolved;
    private static int s_registryRevision;

#if ROADS_TESTS
    /// <summary>Test hook overriding live <see cref="ZNetScene"/> prefab availability checks.</summary>
    internal static Func<string, bool>? PrefabExistsOverride { get; set; }
#endif

    /// <summary>Increments whenever active clutter rules are resolved for a world.</summary>
    public static int RegistryRevision { get { lock (s_gate) return s_registryRevision; } }

    /// <summary>Whether <see cref="ResolveForWorld"/> has frozen the active rule set for the current world.</summary>
    public static bool IsWorldResolved { get { lock (s_gate) return s_worldResolved; } }

    /// <summary>Whether <paramref name="prefabName"/> is on the audited vanilla allowlist (docs/OWNERS.md).</summary>
    public static bool IsVanillaAllowedPrefab(string? prefabName) =>
        !string.IsNullOrWhiteSpace(prefabName) && s_vanillaAllowlist.ContainsKey(prefabName!.Trim());

    /// <summary>Whether <paramref name="prefabName"/> is explicitly blocked as a functional/gameplay object.</summary>
    public static bool IsBlockedPrefab(string? prefabName)
    {
        if (string.IsNullOrWhiteSpace(prefabName)) return true;
        string name = prefabName!.Trim();
        for (int i = 0; i < s_blockedPrefixExemptions.Length; i++)
            if (string.Equals(name, s_blockedPrefixExemptions[i], StringComparison.Ordinal))
                return false;
        for (int i = 0; i < s_blockedPrefixes.Length; i++)
            if (name.StartsWith(s_blockedPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Whether <paramref name="prefabName"/> is a light/fuel prefab subject to <see cref="RoadClutterConfig.AllowLights"/>.</summary>
    public static bool IsLightPrefab(string? prefabName) =>
        !string.IsNullOrWhiteSpace(prefabName) && s_vanillaAllowlist.TryGetValue(prefabName!.Trim(), out var entry) && entry.isLight;

    /// <summary>
    /// Whether <paramref name="prefabName"/> is allowed to spawn under the audited inert vanilla prefab allowlist
    /// (docs/OWNERS.md).
    /// </summary>
    public static bool IsAllowedPrefab(string? prefabName, out string reason)
    {
        if (string.IsNullOrWhiteSpace(prefabName))
        {
            reason = "empty prefab name";
            return false;
        }
        string trimmed = prefabName!.Trim();
        if (IsBlockedPrefab(trimmed))
        {
            reason = $"prefab '{trimmed}' is excluded (functional container, vehicle, workstation, portal, mist-clearer, or spawner)";
            return false;
        }
        if (IsVanillaAllowedPrefab(trimmed))
        {
            reason = "";
            return true;
        }
        reason = $"prefab '{trimmed}' is not on the audited inert vanilla prefab allowlist";
        return false;
    }

    /// <summary>The least clearance radius a measured piece is given (<see cref="PieceFootprintRadius"/>), metres.</summary>
    public const float MinFootprintRadius = 0.35f;
    /// <summary>The clearance radius of a piece neither measured nor on the allowlist (<see cref="PieceFootprintRadius"/>), metres.</summary>
    public const float UnknownFootprintRadius = 0.80f;
    /// <summary>How far under its origin an unmeasured piece is taken to reach (<see cref="PieceMinLocalY"/>), metres.</summary>
    public const float UnknownMinLocalY = -0.5f;
    /// <summary>The fire ring a non-Light scene keeps, cold, with lights off (<see cref="ResolveForWorld"/>).</summary>
    public const string ColdCampfirePrefab = "fire_pit";

    /// <summary>Horizontal clearance radius in metres for a piece (explicit override, measured bounds, or audited default).</summary>
    public static float PieceFootprintRadius(ClutterPieceSpec piece)
    {
        if (piece.Radius > 0f) return piece.Radius;
        if (BuriedPieces.BoundsOf(piece.Prefab, out Vector3 min, out Vector3 max))
        {
            float hx = Mathf.Max(Mathf.Abs(min.x), Mathf.Abs(max.x));
            float hz = Mathf.Max(Mathf.Abs(min.z), Mathf.Abs(max.z));
            return Mathf.Max(MinFootprintRadius, Mathf.Sqrt(hx * hx + hz * hz));
        }
        if (s_vanillaAllowlist.TryGetValue(piece.Prefab, out var fallback))
            return fallback.radius;
        return UnknownFootprintRadius;
    }

    /// <summary>How far under its origin a prefab reaches (its measured bounds' bottom), for headroom calculations.</summary>
    public static float PieceMinLocalY(string prefab)
    {
        if (BuriedPieces.BoundsOf(prefab, out Vector3 min, out _))
            return min.y;
        return UnknownMinLocalY;
    }

#if ROADS_TESTS
    /// <summary>Clears cached resolution state and test overrides.</summary>
    public static void ResetAllForTests()
    {
        lock (s_gate)
        {
            s_warnedMissingPrefabs.Clear();
            s_frozenActiveRules.Clear();
            s_worldResolved = false;
            s_registryRevision++;
        }
        PrefabExistsOverride = null;
    }
#endif

    /// <summary>Unfreezes world prefab resolution on world unload.</summary>
    public static void ResetWorldResolution()
    {
        lock (s_gate)
        {
            s_frozenActiveRules.Clear();
            s_worldResolved = false;
            s_warnedMissingPrefabs.Clear();
        }
    }

    /// <summary>Returns the frozen active rule list resolved for the current world.</summary>
    public static IReadOnlyList<ClutterRuleSpec> ActiveRules
    {
        get { lock (s_gate) return s_frozenActiveRules; }
    }

    /// <summary>
    /// Resolves the built-in vanilla scenery pack against <see cref="ZNetScene"/>, server controls
    /// (<see cref="RoadClutterConfig"/>), and the audited inert vanilla prefab allowlist, then freezes the active
    /// rule set for the current world (docs/OWNERS.md).
    /// </summary>
    public static IReadOnlyList<ClutterRuleSpec> ResolveForWorld(RoadClutterConfig config)
    {
        var active = new List<ClutterRuleSpec>();
        HashSet<string> disabled = config.ParseDisabledIds();
        ClutterPackSpec pack = BuildBuiltInVanillaPack();

        if (!disabled.Contains(pack.PackGuid))
        {
            foreach (ClutterRuleSpec rule in pack.Rules)
            {
                if (disabled.Contains(rule.Id) || disabled.Contains(rule.FullId))
                    continue;
                if (rule.Category == ClutterCategory.Arch && !config.AllowArches)
                    continue;
                if (rule.Category == ClutterCategory.Light && !config.AllowLights)
                    continue;
                if (rule.Category == ClutterCategory.Sign && !config.AllowSigns)
                    continue;

                // Resolve pieces: missing/disallowed mandatory prefab skips the rule; unavailable optional piece is omitted.
                var resolvedPieces = new List<ClutterPieceSpec>(rule.Pieces.Count);
                bool ruleValid = true;
                bool hasMandatoryRemaining = false;

                foreach (ClutterPieceSpec piece in rule.Pieces)
                {
                    // Cold burnt-out fire_pit rings in non-Light Scene camps remain active even when AllowLights = false.
                    bool isColdCampfire = rule.Category != ClutterCategory.Light
                        && string.Equals(piece.Prefab, ColdCampfirePrefab, StringComparison.Ordinal);
                    if (IsLightPrefab(piece.Prefab) && !config.AllowLights && !isColdCampfire)
                    {
                        if (piece.IsMandatory)
                        {
                            ruleValid = false;
                            break;
                        }
                        continue;
                    }
                    if (!IsAllowedPrefab(piece.Prefab, out _))
                    {
                        if (piece.IsMandatory)
                        {
                            ruleValid = false;
                            break;
                        }
                        continue;
                    }
                    if (!PrefabExistsInScene(piece.Prefab))
                    {
                        bool shouldWarn;
                        lock (s_gate)
                        {
                            shouldWarn = !s_warnedMissingPrefabs.ContainsKey(piece.Prefab);
                            if (shouldWarn) s_warnedMissingPrefabs[piece.Prefab] = 1;
                        }
                        if (shouldWarn)
                            Log.LogWarning($"[CLUTTER] Prefab '{piece.Prefab}' (rule '{rule.FullId}') not found in ZNetScene");
                        if (piece.IsMandatory)
                        {
                            ruleValid = false;
                            break;
                        }
                        continue;
                    }
                    if (piece.IsMandatory) hasMandatoryRemaining = true;
                    resolvedPieces.Add(piece);
                }

                if (!ruleValid || !hasMandatoryRemaining || resolvedPieces.Count == 0)
                    continue;

                // Keep resolved copy (possibly with unavailable optional pieces omitted).
                ClutterRuleSpec resolvedRule = resolvedPieces.Count == rule.Pieces.Count
                    ? rule
                    : new ClutterRuleSpec
                    {
                        Id = rule.Id,
                        PackGuid = rule.PackGuid,
                        Category = rule.Category,
                        Slots = rule.Slots,
                        Pieces = resolvedPieces,
                        Biomes = rule.Biomes,
                        Spacing = rule.Spacing,
                        Placement = rule.Placement,
                        RuinProfile = rule.RuinProfile,
                        Priority = rule.Priority,
                        Weight = rule.Weight,
                        Rarity = rule.Rarity,
                        MaxPerWorld = rule.MaxPerWorld,
                    };
                active.Add(resolvedRule);
            }
        }

        // Sort rules deterministically by PackGuid then RuleId.
        active.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.PackGuid, b.PackGuid);
            return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
        });

        lock (s_gate)
        {
            s_frozenActiveRules = active;
            s_worldResolved = true;
            s_registryRevision++;
        }

        return active;
    }

    /// <summary>Looks up a rule by ID (checking active resolved rules first, then built-in catalog fallback) without changing persisted group binary records.</summary>
    public static bool TryGetRule(string ruleId, out ClutterRuleSpec? rule)
    {
        rule = null;
        if (string.IsNullOrEmpty(ruleId)) return false;
        IReadOnlyList<ClutterRuleSpec> active = ActiveRules;
        for (int i = 0; i < active.Count; i++)
        {
            if (string.Equals(active[i].Id, ruleId, StringComparison.Ordinal))
            {
                rule = active[i];
                return true;
            }
        }
        Dictionary<string, ClutterRuleSpec> builtIn;
        lock (s_gate)
        {
            if (s_builtInById == null)
            {
                var map = new Dictionary<string, ClutterRuleSpec>(StringComparer.Ordinal);
                IReadOnlyList<ClutterRuleSpec> all = BuildBuiltInVanillaPack().Rules;
                for (int i = 0; i < all.Count; i++)
                    map[all[i].Id] = all[i];
                s_builtInById = map;
            }
            builtIn = s_builtInById;
        }
        return builtIn.TryGetValue(ruleId, out rule);
    }

    internal static bool PrefabExistsInScene(string prefabName)
    {
#if ROADS_TESTS
        if (PrefabExistsOverride != null) return PrefabExistsOverride(prefabName);
#endif
        if (ZNetScene.instance == null) return IsVanillaAllowedPrefab(prefabName);
        return ZNetScene.instance.GetPrefab(prefabName) != null;
    }

    /// <summary>The steepest road grade most built-in rules stand beside.</summary>
    private const float VanillaMaxGrade = 0.26f;
    /// <summary>The steepest cross slope an over-road arch stands on.</summary>
    private const float ArchMaxCrossSlope = 0.16f;
    /// <summary>The steepest cross slope a bridge-job rule stands on.</summary>
    private const float BridgeJobMaxCrossSlope = 0.28f;

    /// <summary>
    /// The built-in pack, of audited, persistent, inert vanilla prefabs only. Lights and arches are rules gated by
    /// <see cref="RoadClutterConfig.AllowLights"/> and <see cref="RoadClutterConfig.AllowArches"/>.
    /// </summary>
    public static ClutterPackSpec BuildBuiltInVanillaPack()
    {
        // Each rule's biomes, from the biome overrides (RoadRules.ClutterSets): a biome's own set, and the eras it shares.
        Heightmap.Biome meadowsMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.Meadows);
        Heightmap.Biome blackForestMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.BlackForest);
        Heightmap.Biome swampMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.Swamp);
        Heightmap.Biome mountainMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.Mountain);
        Heightmap.Biome plainsMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.Plains);
        Heightmap.Biome mistlandsMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.Mistlands);
        Heightmap.Biome ashlandsMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.AshLands);
        Heightmap.Biome deepNorthMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.DeepNorth);
        Heightmap.Biome temperateMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.Temperate);
        Heightmap.Biome stoneEraMask = RoadRules.ClutterBiomes(RoadRules.ClutterSet.StoneEra);

        var rules = new List<ClutterRuleSpec>
        {
            // ======================== MEADOWS-ERA & MULTI-BIOME WOODEN RULES ========================

            // 1. Weathered wooden milepost along open roads (Meadows | BF | Plains)
            new()
            {
                Id = "vanilla.milepost_wood",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Biomes = temperateMask,
                Priority = ClutterPriority.Low,
                Weight = 1.2f,
                Spacing = new ClutterSpacingSpec { Same = 90f, Category = 45f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.85f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.40f, MaxHealth = 0.80f, TiltJitterDegrees = 6f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "post", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.80f },
                    new ClutterPieceSpec { Id = "cross", Prefab = "wood_beam_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.55f, OptionalChance = 0.45f },
                },
            },

            // 2. Scenic roadside rest bench (Meadows | BF | Plains)
            new()
            {
                Id = "vanilla.rest_bench",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = temperateMask,
                Priority = ClutterPriority.Normal,
                Weight = 0.9f,
                Spacing = new ClutterSpacingSpec { Same = 180f, Category = 90f, Any = 32f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.35f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.40f, MinShoulderWidth = 2.0f, DirtPatchRadius = 2.0f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.80f, TiltJitterDegrees = 3f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "bench", Prefab = "piece_bench01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.0f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "table", Prefab = "piece_table", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.25f, Y = 0.0f, Yaw = -90f, OptionalChance = 0.45f },
                    new ClutterPieceSpec { Id = "hitch_post", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = 1.80f, Across = 0.20f, Y = 0.40f, OptionalChance = 0.55f },
                },
            },

            // 3. Vanilla WoodFarm1 cantilevered fingerpost signpost at meaningful forks (Meadows | BF | Plains - 2-4 blank editable arms pointing down every departing branch)
            new()
            {
                Id = "vanilla.fork_signpost",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Sign,
                Slots = new[] { ClutterSlotType.Intersection },
                Biomes = temperateMask,
                Priority = ClutterPriority.High,
                Weight = 2.2f,
                Spacing = new ClutterSpacingSpec { Same = 160f, Category = 140f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.15f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.22f, MaxGroundStep = 0.60f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.90f, TiltJitterDegrees = 2f, LitChance = 0.85f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "base_post", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.50f },
                    new ClutterPieceSpec { Id = "upper_post", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 2.50f },
                    new ClutterPieceSpec { Id = "arm_primary", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = 0f, Across = 0f, Y = 3.00f, CantileverMeters = 0.50f },
                    new ClutterPieceSpec { Id = "arm_secondary", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = 0f, Across = 0f, Y = 2.60f, OptionalChance = 0.99f, CantileverMeters = 0.50f },
                    new ClutterPieceSpec { Id = "arm_tertiary", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = 0f, Across = 0f, Y = 2.20f, OptionalChance = 0.99f, CantileverMeters = 0.50f },
                    new ClutterPieceSpec { Id = "arm_quaternary", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = 0f, Across = 0f, Y = 1.80f, OptionalChance = 0.99f, CantileverMeters = 0.50f },
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.55f, Y = 0.60f, OptionalChance = 0.65f },
                },
            },

            // 4. Bridge-head & biome-border double-sided wooden waymarker signpost (Meadows | BF | Plains | Mountain - fork_signpost owns intersections)
            new()
            {
                Id = "vanilla.bridge_waymarker_sign",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Sign,
                Slots = new[] { ClutterSlotType.BridgeEntry, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach },
                Biomes = temperateMask | mountainMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 120f, Category = 90f, Any = 16f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.85f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.22f, MaxGroundStep = 0.60f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.90f, TiltJitterDegrees = 3f, LitChance = 0.80f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "post", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.85f },
                    new ClutterPieceSpec { Id = "waymarker", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = 0f, Across = 0f, Y = 1.65f, Yaw = 0f, DoubleSided = true },
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.45f, Y = 0.60f, OptionalChance = 0.65f },
                },
            },

            // 5. Meadows wooden threshold & roadside bollards (Meadows ONLY)
            new()
            {
                Id = "vanilla.bridge_entry_wood_bollards",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.BridgeEntry, ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = meadowsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 130f, Category = 64f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.PairedBothSides, EdgeOffset = 0.85f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.85f, TiltJitterDegrees = 4f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "bollard", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.80f },
                    new ClutterPieceSpec { Id = "cap", Prefab = "wood_beam_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.60f, Yaw = 90f, OptionalChance = 0.50f },
                },
            },

            // 6. Clustered approach/roadside wood torch run (3-5 torches spaced 8 m apart hugging the road curve - gated by AllowLights)
            new()
            {
                Id = "vanilla.approach_torch",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Approach, ClutterSlotType.Roadside },
                Biomes = temperateMask,
                Priority = ClutterPriority.Normal,
                Weight = 0.95f,
                Spacing = new ClutterSpacingSpec { Same = 72f, Category = 36f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.75f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.90f, TiltJitterDegrees = 4f, LitChance = 0.85f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "torch_l2", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = -16f, Across = 0f, Y = 0.60f, OptionalChance = 0.70f },
                    new ClutterPieceSpec { Id = "torch_l1", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = -8f, Across = 0f, Y = 0.60f },
                    new ClutterPieceSpec { Id = "torch_c", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.60f },
                    new ClutterPieceSpec { Id = "torch_r1", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = 8f, Across = 0f, Y = 0.60f },
                    new ClutterPieceSpec { Id = "torch_r2", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = 16f, Across = 0f, Y = 0.60f, OptionalChance = 0.80f },
                },
            },

            // 8. Meadows/Plains Split-Rail Fence + Inert Shrub Border (3-5 curved panels along road)
            new()
            {
                Id = "vanilla.meadows_split_rail_fence",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Ruin,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach },
                Biomes = meadowsMask | plainsMask,
                Priority = ClutterPriority.Low,
                Weight = 1.1f,
                Spacing = new ClutterSpacingSpec { Same = 75f, Category = 40f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.40f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.2f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.88f, TiltJitterDegrees = 3f, MissingPieceChance = 0.10f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "fence_far_l", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = -4.50f, Across = 0.05f, Y = 0.05f, Yaw = 92f, OptionalChance = 0.58f },
                    new ClutterPieceSpec { Id = "fence_l", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = -2.25f, Across = 0.05f, Y = 0.05f, Yaw = 89f },
                    new ClutterPieceSpec { Id = "fence_c", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.05f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "fence_r", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = 2.25f, Across = 0.05f, Y = 0.05f, Yaw = 91f },
                    new ClutterPieceSpec { Id = "fence_far_r", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = 4.50f, Across = 0.05f, Y = 0.05f, Yaw = 88f, OptionalChance = 0.78f },
                    new ClutterPieceSpec { Id = "verge_shrub", Prefab = "shrub_2", Role = ClutterPieceRole.Prop, Along = 0.90f, Across = 0.80f, Y = 0.0f, OptionalChance = 0.65f },
                    new ClutterPieceSpec { Id = "verge_bush", Prefab = "Bush01", Role = ClutterPieceRole.Prop, Along = -1.20f, Across = 0.86f, Y = 0.0f, OptionalChance = 0.45f },
                },
            },

            // 9. UphillOnly Wayside Timber Lean-To Bivouac (Meadows | BF - 100% Meadows wood, exercises UphillOnly)
            // Stacked back posts (2.45 m) carry header_l/r at Y = 2.40 m; wood_roof at Yaw = +90 deg seats its low back edge
            // directly onto header_l/r (2.33 m back eave) and opens tall toward the road (3.21 m front opening);
            // fire_pit sits cleanly outside the roof overhang and firmly grounded at Y = -0.05.
            new()
            {
                Id = "vanilla.uphill_wayside_bivouac",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = meadowsMask | blackForestMask,
                Priority = ClutterPriority.Normal,
                Weight = 0.8f,
                Spacing = new ClutterSpacingSpec { Same = 260f, Category = 120f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.UphillOnly, EdgeOffset = 0.86f, MaxGrade = 0.16f, MaxCrossSlope = 0.20f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor, DirtPatchRadius = 2.6f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.50f, MaxHealth = 0.88f, TiltJitterDegrees = 2f, LitChance = 0.65f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "post_l", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = -1.75f, Across = 1.55f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "post_c", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.55f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "post_r", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 1.75f, Across = 1.55f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "post_l_top", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = -1.75f, Across = 1.55f, Y = 1.95f },
                    new ClutterPieceSpec { Id = "post_c_top", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.55f, Y = 1.95f },
                    new ClutterPieceSpec { Id = "post_r_top", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = 1.75f, Across = 1.55f, Y = 1.95f },
                    new ClutterPieceSpec { Id = "header_l", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = -0.90f, Across = 1.55f, Y = 2.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "header_r", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = 0.90f, Across = 1.55f, Y = 2.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "roof_l", Prefab = "wood_roof", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.90f, Y = 2.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "roof_r", Prefab = "wood_roof", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 0.90f, Y = 2.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "bench", Prefab = "piece_bench01", Role = ClutterPieceRole.Prop, Along = -0.15f, Across = 0.70f, Y = -0.05f, Yaw = -90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "campfire", Prefab = "fire_pit", Role = ClutterPieceRole.Prop, Along = 2.45f, Across = 0.45f, Y = -0.05f, OptionalChance = 0.75f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "firewood", Prefab = "wood_stack", Role = ClutterPieceRole.Prop, Along = -3.35f, Across = 1.15f, Y = 0.0f, Yaw = 0f, OptionalChance = 0.70f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 10. Vanillaheim Survival: Road Crew Stockpile (Meadows | BF | Plains)
            new()
            {
                Id = "vanilla.road_crew_stockpile",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding, ClutterSlotType.Approach },
                Biomes = temperateMask,
                Priority = ClutterPriority.Low,
                Weight = 0.9f,
                Spacing = new ClutterSpacingSpec { Same = 160f, Category = 85f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.20f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.2f, AnchorYMode = ClutterAnchorYMode.Terrain, DirtPatchRadius = 2.2f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.92f, TiltJitterDegrees = 3f, LitChance = 0.55f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "wood", Prefab = "wood_stack", Role = ClutterPieceRole.Prop, Along = -1.95f, Across = 1.05f, Y = 0.0f, Yaw = 12f },
                    new ClutterPieceSpec { Id = "stone", Prefab = "stone_pile", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 1.05f, Y = 0.0f, Yaw = -20f },
                    new ClutterPieceSpec { Id = "bench", Prefab = "piece_bench01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.25f, Y = -0.05f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "fire", Prefab = "fire_pit", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.95f, Y = 0.0f, OptionalChance = 0.70f },
                },
            },

            // 11. Vanillaheim Survival (Rare): Open-Sided Wayside Timber & Thatch Shelter (Meadows | BF)
            // Stacked 2.45 m posts lift the wood_roof_top gables to Y = 2.40 m (2.31 m clear eave height) for full standing headroom;
            // bench and fire_pit sit firmly grounded (Y = -0.05) with fire_pit cleanly outside the roof overhang.
            new()
            {
                Id = "vanilla.rare_wayside_timber_shelter",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = meadowsMask | blackForestMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 900f, Category = 280f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.25f, MaxGrade = 0.16f, MaxCrossSlope = 0.20f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor, DirtPatchRadius = 2.8f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 0.95f, TiltJitterDegrees = 1.0f, LitChance = 0.75f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "post_fl", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 0.25f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "post_fr", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 0.25f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "post_bl", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 2.05f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "post_bc", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 2.05f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "post_br", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 2.05f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "post_fl_top", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 0.25f, Y = 1.95f },
                    new ClutterPieceSpec { Id = "post_fr_top", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 0.25f, Y = 1.95f },
                    new ClutterPieceSpec { Id = "post_bl_top", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 2.05f, Y = 1.95f },
                    new ClutterPieceSpec { Id = "post_bc_top", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 2.05f, Y = 1.95f },
                    new ClutterPieceSpec { Id = "post_br_top", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 2.05f, Y = 1.95f },
                    new ClutterPieceSpec { Id = "wall_bl", Prefab = "wood_wall_half", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 2.05f, Y = 0.20f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "wall_br", Prefab = "wood_wall_half", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 2.05f, Y = 0.20f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam_fl", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.25f, Y = 2.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam_fr", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 0.25f, Y = 2.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam_bl", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 2.05f, Y = 2.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam_br", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 2.05f, Y = 2.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "tie_l", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 1.15f, Y = 2.40f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "tie_r", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 1.15f, Y = 2.40f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "roof_l", Prefab = "wood_roof_top", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 1.15f, Y = 2.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "roof_r", Prefab = "wood_roof_top", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 1.15f, Y = 2.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "bench", Prefab = "piece_bench01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.40f, Y = -0.05f, Yaw = -90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "campfire", Prefab = "fire_pit", Role = ClutterPieceRole.Prop, Along = -2.65f, Across = 0.35f, Y = -0.05f, OptionalChance = 0.85f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "firewood", Prefab = "wood_stack", Role = ClutterPieceRole.Prop, Along = 3.15f, Across = 1.25f, Y = 0.0f, Yaw = 0f, OptionalChance = 0.80f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = 2.25f, Across = 0.15f, Y = 0.55f, OptionalChance = 0.80f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 12. Vanillaheim Survival (Rare): Bonfire Rest Camp (Swamp | Mountain | Plains - gated by AllowLights)
            new()
            {
                Id = "vanilla.rare_bonfire_rest_camp",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = swampMask | mountainMask | plainsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1000f, Category = 280f, Any = 28f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.95f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.45f, MinShoulderWidth = 3.8f, AnchorYMode = ClutterAnchorYMode.Terrain, DirtPatchRadius = 3.0f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 0.95f, TiltJitterDegrees = 2f, LitChance = 0.85f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "bonfire", Prefab = "bonfire", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.45f, Y = 0.0f },
                    new ClutterPieceSpec { Id = "bench_l", Prefab = "piece_logbench01", Role = ClutterPieceRole.Prop, Along = -2.35f, Across = 0.85f, Y = -0.05f, Yaw = -50f },
                    new ClutterPieceSpec { Id = "bench_r", Prefab = "piece_logbench01", Role = ClutterPieceRole.Prop, Along = 2.35f, Across = 0.85f, Y = -0.05f, Yaw = -130f },
                    new ClutterPieceSpec { Id = "firewood", Prefab = "wood_stack", Role = ClutterPieceRole.Prop, Along = 3.05f, Across = 2.55f, Y = 0.0f, Yaw = 10f, OptionalChance = 0.85f },
                    new ClutterPieceSpec { Id = "fence_l", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = -1.35f, Across = 3.25f, Y = -0.05f, Yaw = 90f, OptionalChance = 0.80f },
                    new ClutterPieceSpec { Id = "fence_r", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = 1.35f, Across = 3.25f, Y = -0.05f, Yaw = 90f, OptionalChance = 0.80f },
                },
            },

            // ======================== BLACK FOREST+ ANCIENT STONE & CORE-WOOD RULES ========================

            // 13. Ancient stone cairn / mile marker (BF | Swamp | Mountain | Plains)
            new()
            {
                Id = "vanilla.stone_cairn",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding, ClutterSlotType.BiomeBorder },
                Biomes = stoneEraMask,
                Priority = ClutterPriority.Low,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 110f, Category = 50f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.90f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.35f, MaxHealth = 0.78f, TiltJitterDegrees = 4f, VineChance = 0.35f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "base", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.25f },
                    new ClutterPieceSpec { Id = "cap", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.55f, OptionalChance = 0.50f },
                },
            },

            // 14. Ruined low stone wall stub hugging a shoulder (BF | Swamp | Mountain | Plains - zero-drop ruin walls!)
            new()
            {
                Id = "vanilla.ruined_wall_stub",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Ruin,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach },
                Biomes = stoneEraMask,
                Priority = ClutterPriority.Low,
                Weight = 0.8f,
                Spacing = new ClutterSpacingSpec { Same = 140f, Category = 60f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.40f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.6f, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.25f, MaxHealth = 0.65f, TiltJitterDegrees = 5f, VineChance = 0.45f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "wall_main", Prefab = "stone_wall_2x1_ruin", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.35f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "wall_lead", Prefab = "stone_wall_2x1_ruin", Role = ClutterPieceRole.Prop, Along = -1.95f, Across = 0.08f, Y = 0.35f, Yaw = 95f, OptionalChance = 0.70f },
                    new ClutterPieceSpec { Id = "wall_stub", Prefab = "stone_wall_1x1_ruin", Role = ClutterPieceRole.Prop, Along = 1.65f, Across = 0.16f, Y = 0.35f, Yaw = 78f, OptionalChance = 0.65f },
                },
            },

            // 15. Stone bridge / roadside threshold bollards (BF | Swamp | Mountain | Plains)
            new()
            {
                Id = "vanilla.bridge_entry_bollards",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.BridgeEntry, ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = stoneEraMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 140f, Category = 68f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.PairedBothSides, EdgeOffset = 0.90f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.80f, TiltJitterDegrees = 4f, VineChance = 0.25f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "bollard", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.85f },
                },
            },

            // 16. DownhillOnly Embankment Stone Retaining Curb (BF | Swamp | Mountain | Plains - exercises DownhillOnly)
            new()
            {
                Id = "vanilla.embankment_retaining_curb",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Ruin,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.BridgeEntry },
                Biomes = stoneEraMask,
                Priority = ClutterPriority.Low,
                Weight = 1.1f,
                Spacing = new ClutterSpacingSpec { Same = 72f, Category = 36f, Any = 16f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.DownhillOnly, EdgeOffset = 1.35f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.60f, MinShoulderWidth = 1.2f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.50f, MaxHealth = 0.90f, TiltJitterDegrees = 2.5f, MissingPieceChance = 0.12f, VineChance = 0.25f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "curb_c", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "curb_l", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = -1.95f, Across = 0.04f, Y = 0.40f, Yaw = 94f, OptionalChance = 0.84f },
                    new ClutterPieceSpec { Id = "curb_r", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = 1.95f, Across = 0.04f, Y = 0.40f, Yaw = 86f, OptionalChance = 0.80f },
                    new ClutterPieceSpec { Id = "end_post", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 3.35f, Across = 0.05f, Y = 0.85f, OptionalChance = 0.65f },
                },
            },

            // 17. Over-road stone gateway arch (BF | Swamp | Mountain | Plains - gated by AllowArches)
            // Twin grounded piers (Across = +/-3.50 m, sunk -0.50 m so grounded on 12% cross-slope) carry outward-facing
            // stone_arch haunches (Yaw 180 left / Yaw 0 right) topped by a continuous 6 m stone lintel & locked keystone.
            new()
            {
                Id = "vanilla.stone_gateway_arch",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Arch,
                Slots = new[] { ClutterSlotType.OverRoadArch, ClutterSlotType.BiomeBorder },
                Biomes = stoneEraMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 800f, Category = 800f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.SpanRoad, EdgeOffset = 1.0f, MaxGrade = 0.12f, MaxCrossSlope = ArchMaxCrossSlope, MaxGroundStep = 0.55f, MinClearHeadroom = 4.2f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.80f, TiltJitterDegrees = 1.5f, VineChance = 0.35f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "left_base", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.50f, Y = 0.50f },
                    new ClutterPieceSpec { Id = "left_mid", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.50f, Y = 2.50f },
                    new ClutterPieceSpec { Id = "left_cap", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.50f, Y = 4.00f },
                    new ClutterPieceSpec { Id = "right_base", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.50f, Y = 0.50f },
                    new ClutterPieceSpec { Id = "right_mid", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.50f, Y = 2.50f },
                    new ClutterPieceSpec { Id = "right_cap", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.50f, Y = 4.00f },
                    new ClutterPieceSpec { Id = "arch_left", Prefab = "stone_arch", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -2.50f, Y = 5.00f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "arch_right", Prefab = "stone_arch", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 2.50f, Y = 5.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "lintel_left", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -2.00f, Y = 6.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "lintel_right", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 2.00f, Y = 6.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "keystone", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 0f, Y = 6.00f, Yaw = 0f },
                },
            },

            // 18. Overgrown Deer Stone-Circle Shrine (Black Forest ONLY - 18 pieces)
            new()
            {
                Id = "vanilla.rare_deer_stone_shrine",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = blackForestMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1200f, Category = 320f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.90f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.50f, MaxHealth = 0.88f, TiltJitterDegrees = 2.5f, LitChance = 0.65f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "statue", Prefab = "StatueDeer", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.35f, Y = 0.55f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "dais_l", Prefab = "stone_floor_2x2", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 1.35f, Y = 0.10f },
                    new ClutterPieceSpec { Id = "dais_r", Prefab = "stone_floor_2x2", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 1.35f, Y = 0.10f },
                    new ClutterPieceSpec { Id = "pillar_1", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = -1.95f, Across = 0.55f, Y = 0.65f },
                    new ClutterPieceSpec { Id = "pillar_2", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = -1.55f, Across = 2.45f, Y = 0.65f },
                    new ClutterPieceSpec { Id = "pillar_3", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 2.85f, Y = 0.70f },
                    new ClutterPieceSpec { Id = "pillar_4", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 1.55f, Across = 2.45f, Y = 0.65f },
                    new ClutterPieceSpec { Id = "pillar_5", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 1.95f, Across = 0.55f, Y = 0.65f },
                    new ClutterPieceSpec { Id = "curb_l", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = -1.15f, Across = 0.15f, Y = 0.25f, Yaw = 12f },
                    new ClutterPieceSpec { Id = "curb_r", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = 1.15f, Across = 0.15f, Y = 0.25f, Yaw = -12f },
                    new ClutterPieceSpec { Id = "back_wall", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 2.55f, Y = 0.20f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "vine_1", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = -1.55f, Across = 1.95f, Y = 1.00f, Yaw = 90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "vine_2", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 1.55f, Across = 1.95f, Y = 1.00f, Yaw = 90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "vine_3", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0f, Across = 2.35f, Y = 1.10f, Yaw = 90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "vine_4", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = -1.95f, Across = 0.05f, Y = 0.90f, Yaw = 90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "boulder", Prefab = "Rock_3", Role = ClutterPieceRole.Prop, Along = 2.35f, Across = 1.75f, Y = 0.0f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "shrub", Prefab = "shrub_2", Role = ClutterPieceRole.Prop, Along = -2.35f, Across = 1.65f, Y = 0.0f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.25f, Y = 0.60f, OptionalChance = 0.80f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 19. Nordic Core-Wood Over-Road Log Arch (Black Forest | Mountain - gated by AllowArches)
            // All cross-lintels and braces use Yaw 0/180 so local X spans ACROSS the road from pillar to pillar.
            new()
            {
                Id = "vanilla.rare_nordic_log_arch",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Arch,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.OverRoadArch, ClutterSlotType.BiomeBorder },
                Biomes = blackForestMask | mountainMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1100f, Category = 800f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.SpanRoad, EdgeOffset = 1.0f, MaxGrade = 0.12f, MaxCrossSlope = ArchMaxCrossSlope, MaxGroundStep = 0.55f, MinClearHeadroom = 4.3f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.90f, TiltJitterDegrees = 1.0f, VineChance = 0.30f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "post_l_low", Prefab = "wood_pole_log_4", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.40f, Y = 1.50f },
                    new ClutterPieceSpec { Id = "post_l_high", Prefab = "wood_pole_log", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.40f, Y = 4.50f },
                    new ClutterPieceSpec { Id = "post_r_low", Prefab = "wood_pole_log_4", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.40f, Y = 1.50f },
                    new ClutterPieceSpec { Id = "post_r_high", Prefab = "wood_pole_log", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.40f, Y = 4.50f },
                    new ClutterPieceSpec { Id = "brace_l", Prefab = "wood_log_26", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -2.40f, Y = 4.65f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "brace_r", Prefab = "wood_log_26", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 2.40f, Y = 4.65f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "lintel_l", Prefab = "wood_wall_log_4x0.5", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -1.70f, Y = 5.45f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "lintel_r", Prefab = "wood_wall_log_4x0.5", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 1.70f, Y = 5.45f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "crown", Prefab = "wood_dragon1", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -1.15f, Y = 5.75f, Yaw = 270f },
                    new ClutterPieceSpec { Id = "crown_back", Prefab = "wood_dragon1", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 1.15f, Y = 5.75f, Yaw = 90f },
                },
            },

            // ======================== SWAMP IRON-ERA RULES ========================

            // 20. Swamp Iron & Green-Flame Streetlamp (Swamp ONLY - gated by AllowLights)
            new()
            {
                Id = "vanilla.swamp_iron_streetlamp",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder, ClutterSlotType.Intersection },
                Biomes = swampMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.5f,
                Spacing = new ClutterSpacingSpec { Same = 38f, Category = 26f, Any = 14f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.65f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.0f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.95f, TiltJitterDegrees = 1.5f, LitChance = 0.85f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "plinth", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.70f },
                    new ClutterPieceSpec { Id = "shaft", Prefab = "woodiron_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 2.65f },
                    new ClutterPieceSpec { Id = "cross_arm", Prefab = "woodiron_beam", Role = ClutterPieceRole.Prop, Along = 0f, Across = -0.45f, Y = 3.65f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch_green", Role = ClutterPieceRole.Prop, Along = 0f, Across = -1.10f, Y = 4.25f },
                },
            },

            // 21. Swamp Paired Iron Green-Flame Lanterns (Swamp ONLY - gated by AllowLights)
            new()
            {
                Id = "vanilla.bridge_head_swamp_lanterns",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.BridgeEntry, ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = swampMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.4f,
                Spacing = new ClutterSpacingSpec { Same = 130f, Category = 64f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.PairedBothSides, EdgeOffset = 1.15f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.95f, TiltJitterDegrees = 1.5f, LitChance = 0.85f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pedestal", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.70f },
                    new ClutterPieceSpec { Id = "shaft", Prefab = "woodiron_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 2.65f },
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch_green", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 4.25f },
                    new ClutterPieceSpec { Id = "wing_wall", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = -1.65f, Across = 0.25f, Y = 0.35f, Yaw = 90f, OptionalChance = 0.70f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // ======================== MOUNTAIN IRON & WARMING FIRE RULES ========================

            // 22. Mountain Paired Iron Torches (Mountain ONLY - gated by AllowLights)
            new()
            {
                Id = "vanilla.bridge_head_mountain_lanterns",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.BridgeEntry, ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = mountainMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.4f,
                Spacing = new ClutterSpacingSpec { Same = 130f, Category = 64f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.PairedBothSides, EdgeOffset = 1.15f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.95f, TiltJitterDegrees = 1.5f, LitChance = 0.85f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pedestal", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.70f },
                    new ClutterPieceSpec { Id = "shaft", Prefab = "woodiron_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 2.65f },
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 4.25f },
                    new ClutterPieceSpec { Id = "wing_wall", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = -1.65f, Across = 0.25f, Y = 0.35f, Yaw = 90f, OptionalChance = 0.70f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 23. Brazier Wayside Shrine (Mountain | Plains - gated by AllowLights)
            new()
            {
                Id = "vanilla.rare_brazier_shrine",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Biomes = mountainMask | plainsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 950f, Category = 280f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.85f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.90f, TiltJitterDegrees = 1.5f, LitChance = 0.86f, VineChance = 0.15f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "brazier", Prefab = "piece_brazierfloor01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.65f, Y = 1.20f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "back_pillar", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.55f, Y = 0.65f },
                    new ClutterPieceSpec { Id = "wall_back", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.55f, Y = 0.20f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "wall_l", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = -1.25f, Across = 0.95f, Y = 0.20f, Yaw = 35f },
                    new ClutterPieceSpec { Id = "wall_r", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = 1.25f, Across = 0.95f, Y = 0.20f, Yaw = -35f },
                    new ClutterPieceSpec { Id = "corner_l", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = -1.35f, Across = 0.05f, Y = 0.25f },
                    new ClutterPieceSpec { Id = "corner_r", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = 1.35f, Across = 0.05f, Y = 0.25f },
                },
            },

            // 24. Stone-Ringed Iron Fire-Beacon (Mountain | Swamp - gated by AllowLights)
            new()
            {
                Id = "vanilla.rare_iron_fire_beacon",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Biomes = mountainMask | swampMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1000f, Category = 280f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.90f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.2f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.95f, TiltJitterDegrees = 1.5f, LitChance = 0.86f, VineChance = 0.10f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "center_pedestal", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.95f, Y = 0.65f },
                    new ClutterPieceSpec { Id = "beacon_fire", Prefab = "fire_pit_iron", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.95f, Y = 1.65f },
                    new ClutterPieceSpec { Id = "ring_0", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 0.95f, Y = 0.65f },
                    new ClutterPieceSpec { Id = "ring_1", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0.67f, Across = 1.62f, Y = 0.65f, Yaw = 45f },
                    new ClutterPieceSpec { Id = "ring_2", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.90f, Y = 0.65f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "ring_3", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = -0.67f, Across = 1.62f, Y = 0.65f, Yaw = 135f },
                    new ClutterPieceSpec { Id = "ring_4", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.95f, Y = 0.65f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "ring_5", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = -0.67f, Across = 0.28f, Y = 0.65f, Yaw = 225f },
                    new ClutterPieceSpec { Id = "ring_6", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.65f, Yaw = 270f },
                    new ClutterPieceSpec { Id = "ring_7", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0.67f, Across = 0.28f, Y = 0.65f, Yaw = 315f },
                },
            },

            // 25. Windswept Mountain Signpost (Mountain ONLY - GroupTiltDegrees = 14 deg, Iron-era sconce instead of Mistlands lantern)
            new()
            {
                Id = "vanilla.rare_windswept_mountain_signpost",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Sign,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.Intersection, ClutterSlotType.BiomeBorder },
                Biomes = mountainMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 900f, Category = 240f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.90f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.60f, AnchorYMode = ClutterAnchorYMode.GroupAnchor, GroupTiltDegrees = 14f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.50f, MaxHealth = 0.86f, TiltJitterDegrees = 0f, LitChance = 0.85f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "base", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.70f },
                    new ClutterPieceSpec { Id = "mast_low", Prefab = "woodiron_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 2.25f },
                    new ClutterPieceSpec { Id = "mast_top", Prefab = "woodiron_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 3.75f },
                    new ClutterPieceSpec { Id = "sconce", Prefab = "piece_walltorch", Role = ClutterPieceRole.Prop, Along = 0f, Across = -0.22f, Y = 3.30f, Yaw = 180f, OptionalChance = 0.90f },
                    new ClutterPieceSpec { Id = "arm_beam_1", Prefab = "wood_beam_1", Role = ClutterPieceRole.Prop, Along = 0.45f, Across = 0f, Y = 4.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "arm_beam_2", Prefab = "wood_beam_1", Role = ClutterPieceRole.Prop, Along = -0.45f, Across = 0f, Y = 4.70f, Yaw = 90f, OptionalChance = 0.86f },
                    new ClutterPieceSpec { Id = "sign_1", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = 0.55f, Across = 0f, Y = 3.85f, Yaw = 90f, DoubleSided = true },
                    new ClutterPieceSpec { Id = "sign_2", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = -0.55f, Across = 0f, Y = 4.30f, Yaw = 90f, OptionalChance = 0.86f, DoubleSided = true },
                },
            },

            // ======================== PLAINS DARKWOOD & FULING-ERA RULES ========================

            // 26. Plains Cantilevered Hanging-Brazier Lamp (Plains ONLY - gated by AllowLights)
            // Beam, counter-beam, and pitched knee brace use Yaw 0/180 so local X cantilevers ACROSS toward the road.
            new()
            {
                Id = "vanilla.plains_hanging_brazier_lamp",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BridgeEntry },
                Biomes = plainsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.3f,
                Spacing = new ClutterSpacingSpec { Same = 38f, Category = 26f, Any = 14f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.90f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.2f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.95f, TiltJitterDegrees = 1.5f, LitChance = 0.80f, VineChance = 0.10f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "base", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.40f, Y = 0.70f },
                    new ClutterPieceSpec { Id = "mast_low", Prefab = "darkwood_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.40f, Y = 2.65f },
                    new ClutterPieceSpec { Id = "mast_top", Prefab = "darkwood_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.40f, Y = 4.55f },
                    new ClutterPieceSpec { Id = "brace", Prefab = "darkwood_beam_26", Role = ClutterPieceRole.Prop, Along = 0f, Across = -0.35f, Y = 4.50f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "arm", Prefab = "darkwood_beam", Role = ClutterPieceRole.Prop, Along = 0f, Across = -0.35f, Y = 4.95f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "counter", Prefab = "wood_beam_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.85f, Y = 5.15f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "brazier", Prefab = "piece_brazierceiling01", Role = ClutterPieceRole.Prop, Along = 0f, Across = -1.05f, Y = 3.20f },
                },
            },

            // 27. Plains Fuling/Lox Trail Marker (Plains ONLY - every piece seated deeply below Y = 0 so none float on slopes!)
            new()
            {
                Id = "vanilla.dark_biome_trail_marker",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Biomes = plainsMask,
                Priority = ClutterPriority.Low,
                Weight = 1.2f,
                Spacing = new ClutterSpacingSpec { Same = 80f, Category = 42f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.40f, MaxGrade = 0.24f, MaxCrossSlope = BridgeJobMaxCrossSlope, MaxGroundStep = 0.55f, MinShoulderWidth = 1.2f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.40f, MaxHealth = 0.80f, TiltJitterDegrees = 5f, VineChance = 0.15f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "fence", Prefab = "goblin_fence", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = -0.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "stake", Prefab = "goblin_pole_small", Role = ClutterPieceRole.Prop, Along = 1.25f, Across = 0.15f, Y = -0.25f },
                    new ClutterPieceSpec { Id = "ribs", Prefab = "lox_ribs", Role = ClutterPieceRole.Prop, Along = -1.25f, Across = 0.35f, Y = -0.15f, Pitch = -10f, OptionalChance = 0.60f },
                    new ClutterPieceSpec { Id = "spikes", Prefab = "piece_sharpstakes", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.80f, Y = -0.18f, Yaw = 90f, OptionalChance = 0.50f },
                },
            },

            // 28. Darkwood & Raven Banner Welcome Arch (Plains ONLY - gated by AllowArches)
            // Stone plinths ground 4 m darkwood poles; darkwood_arch piers sit at +/-3.45 m with arms reaching inward (Yaw 0 left / 180 right);
            // darkwood_beam4x4 lintels and darkwood_beam_45 gable trusses span ACROSS the road (Yaw 0/180).
            new()
            {
                Id = "vanilla.rare_darkwood_banner_arch",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Arch,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.OverRoadArch, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = plainsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1400f, Category = 800f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.SpanRoad, EdgeOffset = 1.0f, MaxGrade = 0.12f, MaxCrossSlope = ArchMaxCrossSlope, MaxGroundStep = 0.55f, MinClearHeadroom = 4.5f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.95f, TiltJitterDegrees = 1.0f, VineChance = 0.10f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "plinth_l", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.45f, Y = 0.50f },
                    new ClutterPieceSpec { Id = "plinth_r", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.45f, Y = 0.50f },
                    new ClutterPieceSpec { Id = "post_l", Prefab = "darkwood_pole4", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.45f, Y = 3.45f },
                    new ClutterPieceSpec { Id = "post_r", Prefab = "darkwood_pole4", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.45f, Y = 3.45f },
                    new ClutterPieceSpec { Id = "banner_l", Prefab = "piece_banner04", Role = ClutterPieceRole.Prop, Along = -0.15f, Across = -3.45f, Y = 3.40f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "banner_r", Prefab = "piece_banner04", Role = ClutterPieceRole.Prop, Along = -0.15f, Across = 3.45f, Y = 3.40f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "arch_l", Prefab = "darkwood_arch", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -3.45f, Y = 4.55f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "arch_r", Prefab = "darkwood_arch", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 3.45f, Y = 4.55f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "beam_l", Prefab = "darkwood_beam4x4", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -1.70f, Y = 6.35f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "beam_r", Prefab = "darkwood_beam4x4", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 1.70f, Y = 6.35f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "truss_l", Prefab = "darkwood_beam_45", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -1.00f, Y = 7.45f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "truss_r", Prefab = "darkwood_beam_45", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 1.00f, Y = 7.45f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "raven_l", Prefab = "darkwood_raven", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -1.65f, Y = 6.75f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "raven_r", Prefab = "darkwood_raven", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 1.65f, Y = 6.75f, Yaw = 90f },
                },
            },

            // ======================== MISTLANDS BLACK MARBLE, DVERGR & WISP RULES ========================

            // 29. Mistlands zero-fuel Dvergr approach lamp (Mistlands ONLY - gated by AllowLights)
            new()
            {
                Id = "vanilla.dvergr_approach_lamp",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Approach, ClutterSlotType.BridgeEntry },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.High,
                Weight = 3.0f,
                Spacing = new ClutterSpacingSpec { Same = 22f, Category = 18f, Any = 10f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.60f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.70f, MaxHealth = 1.0f, TiltJitterDegrees = 2f, LitChance = 1.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pole", Prefab = "dvergrprops_wood_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.65f },
                    new ClutterPieceSpec { Id = "lamp", Prefab = "piece_dvergr_lantern", Role = ClutterPieceRole.Prop, Along = 0f, Across = -0.35f, Y = 3.10f, Yaw = 0f },
                },
            },

            // 30. Mistlands Black Marble & Dvergr Streetlamp (Mistlands ONLY - fuel-free permanent light, gated by AllowLights)
            new()
            {
                Id = "vanilla.dvergr_streetlamp",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BridgeEntry, ClutterSlotType.BiomeBorder },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.8f,
                Spacing = new ClutterSpacingSpec { Same = 36f, Category = 26f, Any = 14f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.65f, MaxGrade = 0.18f, MaxCrossSlope = BridgeJobMaxCrossSlope, MaxGroundStep = 0.55f, MinShoulderWidth = 1.0f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.70f, MaxHealth = 1.0f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.15f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "plinth", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.35f },
                    new ClutterPieceSpec { Id = "shaft", Prefab = "dvergrprops_wood_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 2.75f },
                    new ClutterPieceSpec { Id = "cross_arm", Prefab = "woodiron_beam", Role = ClutterPieceRole.Prop, Along = 0f, Across = -0.45f, Y = 4.45f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "lantern", Prefab = "piece_dvergr_lantern_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = -0.25f, Y = 3.85f, Yaw = 0f },
                },
            },

            // 31. Mistlands Paired Marble Lantern Pillars (Mistlands ONLY - gated by AllowLights)
            new()
            {
                Id = "vanilla.bridge_head_lanterns",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.BridgeEntry, ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.4f,
                Spacing = new ClutterSpacingSpec { Same = 130f, Category = 64f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.PairedBothSides, EdgeOffset = 1.15f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.98f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.15f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pedestal", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.35f },
                    new ClutterPieceSpec { Id = "shaft", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.35f },
                    new ClutterPieceSpec { Id = "cap", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 2.35f },
                    new ClutterPieceSpec { Id = "lantern", Prefab = "dvergrprops_lantern_standing", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 2.85f },
                    new ClutterPieceSpec { Id = "wing_wall", Prefab = "blackmarble_2x1x1", Role = ClutterPieceRole.Prop, Along = -1.65f, Across = 0.25f, Y = 0.35f, Yaw = 90f, OptionalChance = 0.70f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 32. Mistlands Wisp-Torch Curved Waymarker Run (3-4 blue mist-torches spaced 8 m apart hugging road curves - gated by AllowLights)
            new()
            {
                Id = "vanilla.mist_wisp_waymarker",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.RestLanding },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.4f,
                Spacing = new ClutterSpacingSpec { Same = 72f, Category = 36f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.90f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.70f, MaxHealth = 1.0f, TiltJitterDegrees = 2f, LitChance = 1.0f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "column_l", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = -8f, Across = 0f, Y = 0.35f, CurveAlong = -8f },
                    new ClutterPieceSpec { Id = "wisp_l", Prefab = "piece_groundtorch_mist", Role = ClutterPieceRole.Prop, Along = -8f, Across = 0f, Y = 1.50f, CurveAlong = -8f },
                    new ClutterPieceSpec { Id = "column", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.35f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "wisp_torch", Prefab = "piece_groundtorch_mist", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.50f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "column_r", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = 8f, Across = 0f, Y = 0.35f, OptionalChance = 0.80f, CurveAlong = 8f },
                    new ClutterPieceSpec { Id = "wisp_r", Prefab = "piece_groundtorch_mist", Role = ClutterPieceRole.Prop, Along = 8f, Across = 0f, Y = 1.50f, OptionalChance = 0.80f, CurveAlong = 8f },
                    new ClutterPieceSpec { Id = "column_far", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = 16f, Across = 0f, Y = 0.35f, OptionalChance = 0.65f, CurveAlong = 16f },
                    new ClutterPieceSpec { Id = "wisp_far", Prefab = "piece_groundtorch_mist", Role = ClutterPieceRole.Prop, Along = 16f, Across = 0f, Y = 1.50f, OptionalChance = 0.65f, CurveAlong = 16f },
                },
            },

            // 33. Mistlands Overgrown Black-Marble Vine Arch (Mistlands ONLY - gated by AllowArches)
            // Stacked 2x2x2 + 2x1x1 blackmarble masonry piers at +/-4.15 m carry outward-facing blackmarble_arch
            // haunches (Yaw 180 left / Yaw 0 right) topped by a continuous blackmarble_2x1x1 lintel & locked keystone.
            new()
            {
                Id = "vanilla.rare_mistlands_vine_arch",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Arch,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.OverRoadArch, ClutterSlotType.BiomeBorder },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1400f, Category = 800f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.SpanRoad, EdgeOffset = 1.0f, MaxGrade = 0.12f, MaxCrossSlope = ArchMaxCrossSlope, MaxGroundStep = 0.55f, MinClearHeadroom = 4.4f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.90f, TiltJitterDegrees = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "base_l", Prefab = "blackmarble_2x2x2", Role = ClutterPieceRole.Prop, Along = 0f, Across = -4.15f, Y = 0.50f },
                    new ClutterPieceSpec { Id = "base_r", Prefab = "blackmarble_2x2x2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 4.15f, Y = 0.50f },
                    new ClutterPieceSpec { Id = "mid_l", Prefab = "blackmarble_2x2x2", Role = ClutterPieceRole.Prop, Along = 0f, Across = -4.15f, Y = 2.50f },
                    new ClutterPieceSpec { Id = "mid_r", Prefab = "blackmarble_2x2x2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 4.15f, Y = 2.50f },
                    new ClutterPieceSpec { Id = "cap_l", Prefab = "blackmarble_2x1x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = -4.15f, Y = 4.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "cap_r", Prefab = "blackmarble_2x1x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 4.15f, Y = 4.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "arch_l", Prefab = "blackmarble_arch", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -3.15f, Y = 5.50f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "arch_r", Prefab = "blackmarble_arch", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 3.15f, Y = 5.50f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "lintel_l", Prefab = "blackmarble_2x1x1", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -2.00f, Y = 7.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "lintel_r", Prefab = "blackmarble_2x1x1", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 2.00f, Y = 7.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "keystone", Prefab = "blackmarble_2x1x1", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 0f, Y = 7.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "head_l", Prefab = "blackmarble_head_big01", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -4.15f, Y = 5.50f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "head_r", Prefab = "blackmarble_head_big01", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 4.15f, Y = 5.50f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "vine_l1", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.15f, Y = 2.25f, Yaw = -90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "vine_l2", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.15f, Y = 3.65f, Yaw = -90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "vine_r1", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.15f, Y = 2.25f, Yaw = 90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "vine_r2", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.15f, Y = 3.65f, Yaw = 90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "vine_top_l", Prefab = HungVine.Prefab, Role = ClutterPieceRole.OverheadSpan, Along = -0.48f, Across = -1.15f, Y = 6.90f, Yaw = 0f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "vine_top_r", Prefab = HungVine.Prefab, Role = ClutterPieceRole.OverheadSpan, Along = 0.48f, Across = 1.15f, Y = 6.90f, Yaw = 180f, Roll = HungVine.RollDegrees },
                },
            },

            // ======================== ASHLANDS GRAUSTEN & FLAMETAL RULES ========================

            // 34. Ashlands Covered Wayside Rest Shelter (Ashlands ONLY - 4 grounded Flametal/Grausten pillars supporting full canopy)
            new()
            {
                Id = "vanilla.rare_covered_rest_shelter",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = ashlandsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1000f, Category = 300f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.05f, MaxGrade = 0.16f, MaxCrossSlope = 0.20f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.8f, AnchorYMode = ClutterAnchorYMode.GroupAnchor, DirtPatchRadius = 2.8f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.98f, TiltJitterDegrees = 1.0f, LitChance = 0.90f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pad_fl", Prefab = "Piece_grausten_floor_2x2", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.95f, Y = 0.0f },
                    new ClutterPieceSpec { Id = "pad_fr", Prefab = "Piece_grausten_floor_2x2", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 0.95f, Y = 0.0f },
                    new ClutterPieceSpec { Id = "pad_bl", Prefab = "Piece_grausten_floor_2x2", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 2.15f, Y = 0.0f },
                    new ClutterPieceSpec { Id = "pad_br", Prefab = "Piece_grausten_floor_2x2", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 2.15f, Y = 0.0f },
                    new ClutterPieceSpec { Id = "plinth_fl", Prefab = "Piece_grausten_pillarbase_small", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 0.55f, Y = -0.35f },
                    new ClutterPieceSpec { Id = "plinth_fr", Prefab = "Piece_grausten_pillarbase_small", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 0.55f, Y = -0.35f },
                    new ClutterPieceSpec { Id = "plinth_bl", Prefab = "Piece_grausten_pillarbase_small", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 2.55f, Y = -0.35f },
                    new ClutterPieceSpec { Id = "plinth_br", Prefab = "Piece_grausten_pillarbase_small", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 2.55f, Y = -0.35f },
                    new ClutterPieceSpec { Id = "pillar_fl", Prefab = "Piece_flametal_pillar", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 0.55f, Y = 0.60f },
                    new ClutterPieceSpec { Id = "pillar_fr", Prefab = "Piece_flametal_pillar", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 0.55f, Y = 0.60f },
                    new ClutterPieceSpec { Id = "pillar_bl", Prefab = "Piece_flametal_pillar", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 2.55f, Y = 0.60f },
                    new ClutterPieceSpec { Id = "pillar_br", Prefab = "Piece_flametal_pillar", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 2.55f, Y = 0.60f },
                    new ClutterPieceSpec { Id = "wall_bl", Prefab = "Piece_grausten_wall_2x2", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 2.55f, Y = -0.35f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "wall_br", Prefab = "Piece_grausten_wall_2x2", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 2.55f, Y = -0.35f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam_fl", Prefab = "Piece_flametal_beam", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.55f, Y = 2.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam_fr", Prefab = "Piece_flametal_beam", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 0.55f, Y = 2.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam_bl", Prefab = "Piece_flametal_beam", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 2.55f, Y = 2.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam_br", Prefab = "Piece_flametal_beam", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 2.55f, Y = 2.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "tie_l", Prefab = "Piece_flametal_beam", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 1.55f, Y = 2.75f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "tie_r", Prefab = "Piece_flametal_beam", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 1.55f, Y = 2.75f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "roof_l", Prefab = "Piece_grausten_floor_2x2", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 1.55f, Y = 3.10f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "roof_r", Prefab = "Piece_grausten_floor_2x2", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 1.55f, Y = 3.10f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "bench", Prefab = "piece_blackwood_bench01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.65f, Y = 0.25f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "pot_l", Prefab = "ashland_pot3_red", Role = ClutterPieceRole.Prop, Along = -1.45f, Across = 1.05f, Y = 0.25f },
                    new ClutterPieceSpec { Id = "pot_r", Prefab = "ashland_pot3_red", Role = ClutterPieceRole.Prop, Along = 1.45f, Across = 1.05f, Y = 0.25f },
                    new ClutterPieceSpec { Id = "banner", Prefab = "piece_banner02", Role = ClutterPieceRole.Prop, Along = 0f, Across = 2.40f, Y = 2.65f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "brazier_l", Prefab = "piece_brazierfloor02", Role = ClutterPieceRole.Prop, Along = -2.35f, Across = 0.55f, Y = 1.20f, OptionalChance = 0.90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "brazier_r", Prefab = "piece_brazierfloor02", Role = ClutterPieceRole.Prop, Along = 2.35f, Across = 0.55f, Y = 1.20f, OptionalChance = 0.90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // ======================== VALHEIM 1.0.32 SAFE-INERT BIOME ATMOSPHERE VIGNETTES ========================

            // 35. Curved Stone Pillar Colonnade (3-5 weathered stone pillars at staggered heights/rotations hugging road curves)
            new()
            {
                Id = "vanilla.stone_pillar_colonnade",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Biomes = stoneEraMask,
                Priority = ClutterPriority.Low,
                Weight = 1.05f,
                Spacing = new ClutterSpacingSpec { Same = 140f, Category = 65f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.70f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.4f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.88f, TiltJitterDegrees = 4.5f, VineChance = 0.35f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pillar_l2", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = -8.0f, Across = 0.25f, Y = 0.25f, Yaw = 18f, OptionalChance = 0.62f },
                    new ClutterPieceSpec { Id = "pillar_l1", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = -4.0f, Across = 0.20f, Y = 0.70f, Yaw = -22f },
                    new ClutterPieceSpec { Id = "pillar_c", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0.0f, Across = 0.25f, Y = 0.90f, Yaw = 6f },
                    new ClutterPieceSpec { Id = "pillar_r1", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 4.0f, Across = 0.20f, Y = 0.45f, Yaw = 34f },
                    new ClutterPieceSpec { Id = "pillar_r2", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 8.0f, Across = 0.30f, Y = 0.65f, Yaw = -16f, OptionalChance = 0.78f },
                },
            },

            // 36. Ancient Freya & Thor Statue Shrine (Black Forest ONLY - SAFE-INERT zero-drop statues + ruin stones + vines)
            new()
            {
                Id = "vanilla.rare_ancient_statue_shrine",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = blackForestMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1200f, Category = 320f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.85f, TiltJitterDegrees = 2.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "freya", Prefab = "StatueFreya", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 1.25f, Y = 0.0f, Yaw = -75f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "thor", Prefab = "StatueThor", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 1.25f, Y = 0.0f, Yaw = -105f, OptionalChance = 0.85f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "back_wall", Prefab = "stone_wall_2x1_ruin", Role = ClutterPieceRole.Prop, Along = 0f, Across = 2.25f, Y = 0.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "plinth_l", Prefab = "stone_wall_1x1_ruin", Role = ClutterPieceRole.Prop, Along = -1.65f, Across = 1.75f, Y = 0.25f },
                    new ClutterPieceSpec { Id = "plinth_r", Prefab = "stone_wall_1x1_ruin", Role = ClutterPieceRole.Prop, Along = 1.65f, Across = 1.75f, Y = 0.25f },
                    new ClutterPieceSpec { Id = "vine_c", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.75f, Y = 0.70f, Yaw = 90f, Roll = HungVine.RollDegrees },
                    new ClutterPieceSpec { Id = "boulder", Prefab = "Rock_3", Role = ClutterPieceRole.Prop, Along = 2.15f, Across = 0.90f, Y = 0.0f, OptionalChance = 0.75f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 37. Swamp Skull & Bog-Candle Shrine (Swamp ONLY - sunken ruin stone, rusty crypt grate, StatueEvil, Skull1, bogwitch candle, green torch, vines)
            new()
            {
                Id = "vanilla.swamp_skull_shrine",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.RestLanding },
                Biomes = swampMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 95f, Category = 48f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.80f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.35f, MaxHealth = 0.75f, TiltJitterDegrees = 3.0f, LitChance = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "plinth", Prefab = "stone_wall_2x1_ruin", Role = ClutterPieceRole.Prop, Along = -0.10f, Across = 0.75f, Y = 0.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "grate", Prefab = "iron_wall_1x1_rusty", Role = ClutterPieceRole.Prop, Along = -0.10f, Across = 1.25f, Y = 0.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "evil_statue", Prefab = "StatueEvil", Role = ClutterPieceRole.Prop, Along = 1.20f, Across = 1.45f, Y = -0.35f, Yaw = 75f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "skull_altar", Prefab = "Skull1", Role = ClutterPieceRole.Prop, Along = -0.45f, Across = 0.75f, Y = 0.72f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "ruin_side", Prefab = "stone_wall_1x1_ruin", Role = ClutterPieceRole.Prop, Along = -1.45f, Across = 0.75f, Y = 0.25f },
                    new ClutterPieceSpec { Id = "green_torch", Prefab = "piece_groundtorch_green", Role = ClutterPieceRole.Prop, Along = -1.45f, Across = 0.75f, Y = 1.15f, OptionalChance = 0.85f },
                    new ClutterPieceSpec { Id = "vine_plinth", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = -0.10f, Across = 0.25f, Y = 0.55f, Yaw = 90f, Roll = HungVine.RollDegrees, OptionalChance = 0.85f },
                    new ClutterPieceSpec { Id = "candle", Prefab = "Candle_resin_bogwitch", Role = ClutterPieceRole.Prop, Along = 0.35f, Across = 0.72f, Y = 0.72f, OptionalChance = 0.85f },
                },
            },

            // 38. Mountain Cairn & Snow Lantern (Mountain ONLY - alpine gravestone, ruin stone plinth, snow lantern, ice stalagmite)
            new()
            {
                Id = "vanilla.deepnorth_cairn_lantern",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.RestLanding },
                Biomes = deepNorthMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.25f,
                Spacing = new ClutterSpacingSpec { Same = 85f, Category = 44f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.51f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.4f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.88f, TiltJitterDegrees = 2.5f, LitChance = 0.90f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "gravestone", Prefab = "MountainGraveStone01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.65f, Y = -0.05f, Yaw = -90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "cairn", Prefab = "stone_wall_1x1_ruin", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.55f, Y = 0.25f },
                    new ClutterPieceSpec { Id = "snow_lantern", Prefab = "piece_snowlantern", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.55f, Y = 0.74f, OptionalChance = 0.90f },
                    new ClutterPieceSpec { Id = "ice_spire", Prefab = "caverock_ice_stalagmite", Role = ClutterPieceRole.Prop, Along = 1.15f, Across = 0.95f, Y = -0.10f, OptionalChance = 0.80f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 39. Plains Standing Monolith & War Banner (Plains ONLY - highstone menhir, Fuling banner pole clear of stone, ruin stone, strawpile)
            new()
            {
                Id = "vanilla.plains_standing_monolith",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.RestLanding },
                Biomes = plainsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 105f, Category = 52f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.20f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.8f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.50f, MaxHealth = 0.90f, TiltJitterDegrees = 3.0f, VineChance = 0.10f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "monolith", Prefab = "highstone", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.30f, Y = -0.10f, Yaw = -90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "pole", Prefab = "goblin_pole", Role = ClutterPieceRole.Prop, Along = -2.35f, Across = 0.35f, Y = -0.25f },
                    new ClutterPieceSpec { Id = "banner", Prefab = "goblin_banner", Role = ClutterPieceRole.Prop, Along = -2.35f, Across = 0.15f, Y = 1.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "stone", Prefab = "stone_wall_1x1_ruin", Role = ClutterPieceRole.Prop, Along = 2.15f, Across = 0.45f, Y = 0.25f, OptionalChance = 0.80f },
                    new ClutterPieceSpec { Id = "straw", Prefab = "goblin_strawpile", Role = ClutterPieceRole.Prop, Along = 2.25f, Across = 1.35f, Y = 0.0f, OptionalChance = 0.75f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 40. Mistlands Black Marble Roadpost & Broken Mistlight (Mistlands ONLY - Iron Gate Mistlands_RoadPost1 recipe with broken lantern at exact +3.50 m delta)
            new()
            {
                Id = "vanilla.mistlands_roadpost",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach, ClutterSlotType.Intersection },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.4f,
                Spacing = new ClutterSpacingSpec { Same = 64f, Category = 34f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.55f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.4f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.92f, TiltJitterDegrees = 2.0f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "roadpost", Prefab = "blackmarble_post01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.40f, Y = -0.10f, Yaw = -90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "broken_mistlight", Prefab = "dverger_demister_broken", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.40f, Y = 3.40f, Yaw = -90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "stake", Prefab = "dvergrtown_wood_stake", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.65f, Y = -0.10f, OptionalChance = 0.75f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },


            // 42. Ashlands Charred Ruin Waymarker (AshLands ONLY - broken Grausten spire/wall, charred gravestone, banner, pot & lava lantern)
            new()
            {
                Id = "vanilla.ashlands_charred_waymarker",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach, ClutterSlotType.Intersection },
                Biomes = ashlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.3f,
                Spacing = new ClutterSpacingSpec { Same = 78f, Category = 42f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.80f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.2f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.92f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "spire", Prefab = "Ashlands_Pillar4_tip", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.25f, Y = -0.35f },
                    new ClutterPieceSpec { Id = "ruin_wall", Prefab = "Ashlands_Ruins_Wall_Broken3_4x6", Role = ClutterPieceRole.Prop, Along = -0.55f, Across = 1.45f, Y = -0.35f, Yaw = -90f, OptionalChance = 0.75f },
                    new ClutterPieceSpec { Id = "gravestone", Prefab = "GraveStone_CharredFaderLocation", Role = ClutterPieceRole.Prop, Along = -1.45f, Across = 0.55f, Y = -0.10f, Yaw = -90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "banner", Prefab = "CharredBanner1", Role = ClutterPieceRole.Prop, Along = 1.75f, Across = 0.65f, Y = -0.25f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "pot", Prefab = "ashland_pot3_red", Role = ClutterPieceRole.Prop, Along = -0.85f, Across = 0.35f, Y = -0.05f, OptionalChance = 0.85f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "lavalantern", Prefab = "piece_Lavalantern", Role = ClutterPieceRole.Prop, Along = 0.90f, Across = 0.35f, Y = -0.05f, OptionalChance = 0.90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // ======================== DEEP NORTH TIMBERWOOD, ICE & JOTUN RULES ========================

            // 43. Deep North Stave Lantern & Banner Waypost (DeepNorth ONLY - fuel-free 3.2 m standing lantern, separated Timberwood pole & Morkhalla banner)
            new()
            {
                Id = "vanilla.deepnorth_stave_lantern",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach, ClutterSlotType.BridgeEntry, ClutterSlotType.Intersection },
                Biomes = deepNorthMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.4f,
                Spacing = new ClutterSpacingSpec { Same = 54f, Category = 32f, Any = 16f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.85f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.4f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 0.98f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "stave_pole", Prefab = "stave_pole_4m", Role = ClutterPieceRole.Prop, Along = -1.25f, Across = 0.55f, Y = 0.45f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "lantern", Prefab = "deepnorth_lantern_standing", Role = ClutterPieceRole.Prop, Along = -0.60f, Across = 0.15f, Y = -0.05f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "banner", Prefab = "Morkhalla_Banner1", Role = ClutterPieceRole.Prop, Along = 0.20f, Across = 0.70f, Y = 1.60f, Yaw = 90f, OptionalChance = 0.85f },
                    new ClutterPieceSpec { Id = "ice_block", Prefab = "piece_icecube", Role = ClutterPieceRole.Prop, Along = 1.40f, Across = 0.55f, Y = -0.20f, OptionalChance = 0.75f },
                },
            },

            // 44. Deep North Fallen Jotun Relic (DeepNorth ONLY - SAFE-INERT grounded colossal Jotun sword framed by Morkhalla banner, glacial ice & lantern)
            new()
            {
                Id = "vanilla.rare_fallen_jotun_relic",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = deepNorthMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1200f, Category = 320f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 0.95f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "jotun_sword", Prefab = "Morkhalla_StatuePieceSword", Role = ClutterPieceRole.Prop, Along = 0.65f, Across = 1.05f, Y = -0.10f, Yaw = -105f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "stave_marker", Prefab = "stave_pole_4m", Role = ClutterPieceRole.Prop, Along = -1.65f, Across = 1.65f, Y = 0.45f },
                    new ClutterPieceSpec { Id = "banner", Prefab = "Morkhalla_Banner1", Role = ClutterPieceRole.Prop, Along = -0.45f, Across = 1.65f, Y = 1.60f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "ice_spire", Prefab = "caverock_ice_stalagmite", Role = ClutterPieceRole.Prop, Along = 1.65f, Across = 1.45f, Y = -0.10f, OptionalChance = 0.85f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "ice_front", Prefab = "piece_icecube", Role = ClutterPieceRole.Prop, Along = -1.35f, Across = 0.70f, Y = -0.20f },
                    new ClutterPieceSpec { Id = "ice_base", Prefab = "piece_icecube", Role = ClutterPieceRole.Prop, Along = -1.35f, Across = 1.65f, Y = -0.20f },
                    new ClutterPieceSpec { Id = "ice_top", Prefab = "piece_icecube", Role = ClutterPieceRole.Prop, Along = -1.35f, Across = 1.65f, Y = 0.75f },
                    new ClutterPieceSpec { Id = "lantern", Prefab = "deepnorth_lantern_standing", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 0.35f, Y = -0.05f, OptionalChance = 0.85f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // ======================== VALHEIM 1.0.32 HIDDEN-GEM & COMMUNITY-WORLD VIGNETTES (45..62) ========================

            // 46. Meadows Seed Shrine (Cadence/Low, Meadows | BF - ancient seed idol framed by mossy boulders & fireflies)
            new()
            {
                Id = "vanilla.meadows_seed_shrine",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Biomes = meadowsMask | blackForestMask,
                Priority = ClutterPriority.Low,
                Weight = 0.9f,
                Spacing = new ClutterSpacingSpec { Same = 150f, Category = 75f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.8f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.85f, TiltJitterDegrees = 2.5f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "statue", Prefab = "StatueSeed", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.90f, Y = 0.0f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "rock_l", Prefab = "placeable_bigrock_01", Role = ClutterPieceRole.Prop, Along = -1.05f, Across = 0.55f, Y = -0.05f, Yaw = 25f },
                    new ClutterPieceSpec { Id = "rock_r", Prefab = "placeable_bigrock_02", Role = ClutterPieceRole.Prop, Along = 1.05f, Across = 0.65f, Y = -0.05f, Yaw = -35f },
                    new ClutterPieceSpec { Id = "fireflies", Prefab = "FireFlies", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.65f, Y = 0.40f },
                },
            },

            // 47. Coastal Karve Wreck (Rare, MaxPerWorld=2, BF | Plains - half-buried karve prow & sternpost)
            // Karve shipwreck parts share the vessel center origin (~6.5 m from their colliders), so Along offsets center the meshes cleanly.
            new()
            {
                Id = "vanilla.coastal_karve_wreck",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding },
                Biomes = blackForestMask | plainsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1200f, Category = 320f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.95f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.60f, MinShoulderWidth = 2.4f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.40f, MaxHealth = 0.80f, TiltJitterDegrees = 2.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "dragonhead", Prefab = "shipwreck_karve_dragonhead", Role = ClutterPieceRole.Prop, Along = 7.30f, Across = 0.90f, Y = -1.80f, Yaw = 0f, Radius = 0.85f },
                    new ClutterPieceSpec { Id = "sternpost", Prefab = "shipwreck_karve_sternpost", Role = ClutterPieceRole.Prop, Along = -7.50f, Across = 1.50f, Y = -0.80f, Yaw = 0f, Radius = 1.05f },
                    new ClutterPieceSpec { Id = "timber", Prefab = "wood_stack", Role = ClutterPieceRole.Prop, Along = -2.25f, Across = 0.85f, Y = 0.0f, Yaw = 20f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "boulder", Prefab = "Rock_3", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 1.15f, Y = 0.0f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 49. Ancient Dolmen Marker (Cadence, BF | Meadows | Plains - standing dolmen waymarker stones & fallen old timber)
            new()
            {
                Id = "vanilla.ancient_dolmen_marker",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Biomes = temperateMask,
                Priority = ClutterPriority.Low,
                Weight = 1.05f,
                Spacing = new ClutterSpacingSpec { Same = 115f, Category = 52f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.50f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.8f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.88f, TiltJitterDegrees = 3.0f, VineChance = 0.25f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "menhir", Prefab = "marker01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.85f, Y = -0.10f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "rock_l", Prefab = "placeable_bigrock_01", Role = ClutterPieceRole.Prop, Along = -1.15f, Across = 0.55f, Y = -0.05f, Yaw = 15f },
                    new ClutterPieceSpec { Id = "rock_r", Prefab = "placeable_bigrock_02", Role = ClutterPieceRole.Prop, Along = 1.15f, Across = 0.65f, Y = -0.05f, Yaw = -25f },
                    new ClutterPieceSpec { Id = "old_log", Prefab = "FirTree_oldLog", Role = ClutterPieceRole.Prop, Along = -2.10f, Across = 1.35f, Y = 0.0f, Yaw = 30f, OptionalChance = 0.70f },
                    new ClutterPieceSpec { Id = "stone_2", Prefab = "marker02", Role = ClutterPieceRole.Prop, Along = 1.95f, Across = 1.10f, Y = -0.10f, Yaw = -60f, OptionalChance = 0.65f },
                },
            },

            // 51. Swamp Bog Candle Cairn (Cadence, Swamp - skull pile, bone stack, bogwitch candle & fireflies)
            new()
            {
                Id = "vanilla.swamp_bog_candle_cairn",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding, ClutterSlotType.BiomeBorder },
                Biomes = swampMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 90f, Category = 46f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.6f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.40f, MaxHealth = 0.80f, TiltJitterDegrees = 3.0f, LitChance = 1.0f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "skulls", Prefab = "skull_pile", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.75f, Y = -0.05f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "bones", Prefab = "bone_stack", Role = ClutterPieceRole.Prop, Along = -1.05f, Across = 0.60f, Y = -0.10f, Yaw = 20f },
                    new ClutterPieceSpec { Id = "candle", Prefab = "Candle_resin_bogwitch", Role = ClutterPieceRole.Prop, Along = 0.75f, Across = 0.45f, Y = 0.0f, OptionalChance = 0.90f },
                    new ClutterPieceSpec { Id = "fireflies", Prefab = "FireFlies", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.75f, Y = 0.35f },
                    new ClutterPieceSpec { Id = "skull_2", Prefab = "Skull2", Role = ClutterPieceRole.Prop, Along = 0.95f, Across = 0.95f, Y = 0.0f, Yaw = -60f },
                },
            },

            // 52. Swamp Stakes Barricade (Cadence, Swamp ONLY - triple sharp-stakes chevaux-de-frise, core-wood post, skull & green torch)
            new()
            {
                Id = "vanilla.swamp_stakes_barricade",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Ruin,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = swampMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.05f,
                Spacing = new ClutterSpacingSpec { Same = 110f, Category = 52f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.05f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.40f, MaxHealth = 0.80f, TiltJitterDegrees = 3.0f, LitChance = 0.85f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "stakes_c", Prefab = "piece_sharpstakes", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.35f, Y = -0.18f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "stakes_l", Prefab = "piece_sharpstakes", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 0.45f, Y = -0.18f, Yaw = 96f },
                    new ClutterPieceSpec { Id = "stakes_r", Prefab = "piece_sharpstakes", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 0.45f, Y = -0.18f, Yaw = 84f },
                    new ClutterPieceSpec { Id = "post", Prefab = "wood_pole_log", Role = ClutterPieceRole.Prop, Along = -1.05f, Across = 1.10f, Y = 0.70f },
                    new ClutterPieceSpec { Id = "skull", Prefab = "Skull1", Role = ClutterPieceRole.Prop, Along = -1.05f, Across = 1.10f, Y = 1.65f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch_green", Role = ClutterPieceRole.Prop, Along = 1.05f, Across = 1.05f, Y = 0.55f, OptionalChance = 0.85f },
                },
            },

            // 54. Mountain Grave Cairn (Cadence, Mountain ONLY - alpine headstone, glacial stalagmite, boulder & blue castle torch)
            new()
            {
                Id = "vanilla.mountain_grave_cairn",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.RestLanding },
                Biomes = mountainMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 95f, Category = 46f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.5f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.88f, TiltJitterDegrees = 2.5f, LitChance = 0.90f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "gravestone", Prefab = "MountainGraveStone01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.65f, Y = -0.05f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "ice_spire", Prefab = "caverock_ice_stalagmite", Role = ClutterPieceRole.Prop, Along = 1.15f, Across = 0.90f, Y = -0.10f },
                    new ClutterPieceSpec { Id = "rock", Prefab = "placeable_bigrock_01", Role = ClutterPieceRole.Prop, Along = -0.95f, Across = 0.55f, Y = -0.05f, Yaw = 30f },
                    new ClutterPieceSpec { Id = "torch", Prefab = "CastleKit_groundtorch_blue", Role = ClutterPieceRole.Prop, Along = -1.05f, Across = 0.05f, Y = -0.05f, OptionalChance = 0.85f },
                },
            },

            // 55. Plains Fuling War Banner (Cadence, Plains ONLY - bone-ribbed palisade, Fuling war banner, strawpile & lox ribs)
            new()
            {
                Id = "vanilla.plains_fuling_war_banner",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach },
                Biomes = plainsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 95f, Category = 48f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.60f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.8f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.88f, TiltJitterDegrees = 3.0f, VineChance = 0.10f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "rib_wall", Prefab = "goblin_woodwall_2m_ribs", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.85f, Y = -0.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "banner", Prefab = "goblin_banner", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.75f, Y = 1.10f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "straw", Prefab = "goblin_strawpile", Role = ClutterPieceRole.Prop, Along = 1.45f, Across = 0.75f, Y = 0.0f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "ribs", Prefab = "lox_ribs", Role = ClutterPieceRole.Prop, Along = -1.55f, Across = 0.95f, Y = -0.15f, Pitch = -8f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 57. Mistlands Dvergr Checkpoint (Rare, MaxPerWorld=3, Mistlands ONLY - Dvergr arch, stakes, banner/lantern pole & inert supply barrel)
            new()
            {
                Id = "vanilla.mistlands_dvergr_checkpoint",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside, ClutterSlotType.Approach },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1000f, Category = 280f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 0.95f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.15f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "arch", Prefab = "dvergrtown_arch", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.75f, Y = -0.10f, Yaw = 90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "stake_l", Prefab = "dvergrtown_wood_stake", Role = ClutterPieceRole.Prop, Along = -1.95f, Across = 0.65f, Y = -0.10f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "stake_r", Prefab = "dvergrtown_wood_stake", Role = ClutterPieceRole.Prop, Along = 1.95f, Across = 0.65f, Y = -0.10f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "pole", Prefab = "dvergrprops_wood_pole", Role = ClutterPieceRole.Prop, Along = -1.45f, Across = 1.25f, Y = 1.65f },
                    new ClutterPieceSpec { Id = "banner", Prefab = "dvergrprops_banner", Role = ClutterPieceRole.Prop, Along = -1.45f, Across = 1.25f, Y = 0.85f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "barrel", Prefab = "dvergrprops_barrel", Role = ClutterPieceRole.Prop, Along = 1.25f, Across = 1.05f, Y = 0.0f, Yaw = 15f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "lantern", Prefab = "dvergrprops_lantern", Role = ClutterPieceRole.Prop, Along = -1.45f, Across = 0.90f, Y = 3.15f, Yaw = 0f, OptionalChance = 0.90f },
                },
            },

            // 58. Mistlands Hare Shrine (Rare, MaxPerWorld=2, Mistlands ONLY - compact road-facing StatueHare framed by carved black marble)
            new()
            {
                Id = "vanilla.mistlands_hare_shrine",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1200f, Category = 320f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.92f, TiltJitterDegrees = 2.0f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "hare", Prefab = "StatueHare", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.90f, Y = 0.0f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "tip", Prefab = "blackmarble_tip", Role = ClutterPieceRole.Prop, Along = 1.25f, Across = 1.15f, Y = 0.85f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "head", Prefab = "blackmarble_head02", Role = ClutterPieceRole.Prop, Along = -1.25f, Across = 1.15f, Y = 0.35f, Yaw = -90f },
                },
            },

            // 59. Ashlands Lava Ruin Wall (Cadence, AshLands ONLY - fractured Grausten wall, spire tip, charred banner & lava lantern)
            new()
            {
                Id = "vanilla.ashlands_lava_ruin_wall",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Ruin,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = ashlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.2f,
                Spacing = new ClutterSpacingSpec { Same = 90f, Category = 46f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 2.00f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.2f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.92f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "wall", Prefab = "Ashlands_Ruins_Wall_Broken4_4x6", Role = ClutterPieceRole.Prop, Along = 1.75f, Across = 1.25f, Y = -0.35f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "spire", Prefab = "Ashlands_Pillar4_tip", Role = ClutterPieceRole.Prop, Along = -1.75f, Across = 1.35f, Y = -0.35f },
                    new ClutterPieceSpec { Id = "banner", Prefab = "CharredBanner3", Role = ClutterPieceRole.Prop, Along = 1.65f, Across = 0.65f, Y = -0.45f, Yaw = -90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                    new ClutterPieceSpec { Id = "lantern", Prefab = "piece_Lavalantern", Role = ClutterPieceRole.Prop, Along = -0.65f, Across = 0.25f, Y = -0.05f, OptionalChance = 0.90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 60. Ashlands Charred Ossuary (Cadence, AshLands ONLY - charred headstone, clay amphorae, asksvin carrion & ash fern)
            new()
            {
                Id = "vanilla.ashlands_charred_ossuary",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding, ClutterSlotType.BiomeBorder },
                Biomes = ashlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 95f, Category = 48f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.50f, MaxHealth = 0.90f, TiltJitterDegrees = 2.5f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "gravestone", Prefab = "GraveStone_CharredFaderLocation", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.95f, Y = -0.10f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "pot_red", Prefab = "ashland_pot1_red", Role = ClutterPieceRole.Prop, Along = -1.05f, Across = 0.45f, Y = -0.05f },
                    new ClutterPieceSpec { Id = "pot_green", Prefab = "ashland_pot2_green", Role = ClutterPieceRole.Prop, Along = 1.05f, Across = 0.55f, Y = -0.05f },
                    new ClutterPieceSpec { Id = "carrion", Prefab = "asksvin_carrion2", Role = ClutterPieceRole.Prop, Along = 0.25f, Across = 1.55f, Y = -0.05f, Yaw = 25f },
                    new ClutterPieceSpec { Id = "fern", Prefab = "FernAshlands", Role = ClutterPieceRole.Prop, Along = -1.45f, Across = 1.15f, Y = 0.0f },
                },
            },

            // 61. Deep North Stave Waystation (Cadence, DeepNorth ONLY - twin Timberwood stave poles, carved wall, crossbeam, banner & giant railing torch)
            new()
            {
                Id = "vanilla.deepnorth_stave_waystation",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach, ClutterSlotType.Intersection },
                Biomes = deepNorthMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.25f,
                Spacing = new ClutterSpacingSpec { Same = 85f, Category = 44f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 0.96f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pole_l", Prefab = "stave_pole_4m", Role = ClutterPieceRole.Prop, Along = -1.05f, Across = 1.15f, Y = 0.55f },
                    new ClutterPieceSpec { Id = "pole_r", Prefab = "stave_pole_4m", Role = ClutterPieceRole.Prop, Along = 1.05f, Across = 1.15f, Y = 0.55f },
                    new ClutterPieceSpec { Id = "wall", Prefab = "stave_deco_wall_2x2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.15f, Y = 0.70f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "beam", Prefab = "stave_beam_2m", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.15f, Y = 3.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "banner", Prefab = "Morkhalla_Banner1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.15f, Y = 1.55f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "torch", Prefab = "Morkhalla_giant_railing_torch", Role = ClutterPieceRole.Prop, Along = 1.75f, Across = 0.55f, Y = 0.0f, OptionalChance = 0.85f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 62. Deep North Frozen Expedition (Rare, MaxPerWorld=2, DeepNorth ONLY - ice-locked ship hull, frozen explorers, memorial coals & glacial ice)
            new()
            {
                Id = "vanilla.deepnorth_frozen_expedition",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 2,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = deepNorthMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1200f, Category = 320f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.05f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.92f, TiltJitterDegrees = 1.5f, LitChance = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "ice_ship", Prefab = "Ice_ship_2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.25f, Y = 0.35f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "skeleton", Prefab = "FrozenSkeleton_Pose1", Role = ClutterPieceRole.Prop, Along = -2.25f, Across = 0.85f, Y = 0.0f, Yaw = -75f },
                    new ClutterPieceSpec { Id = "frozen_gd", Prefab = "FrozenGD", Role = ClutterPieceRole.Prop, Along = 2.25f, Across = 0.95f, Y = 0.0f, Yaw = -105f },
                    new ClutterPieceSpec { Id = "coal_memorial", Prefab = "Morkhalla_coal_pile_memorial", Role = ClutterPieceRole.Prop, Along = -1.65f, Across = 1.85f, Y = 0.0f, OptionalChance = 0.85f },
                    new ClutterPieceSpec { Id = "ice_cube", Prefab = "piece_icecube", Role = ClutterPieceRole.Prop, Along = 1.55f, Across = 1.85f, Y = -0.20f },
                },
            },

            // ======================== CURATED VANILLA MONOLITHS, RUINS & MISTLANDS STATUE LOCATIONS (63..70) ========================

            // 63. Small Standing Memorial Stone (Cadence, Meadows | BF | Mountain | Plains - clean Viking menhir waystone facing road)
            new()
            {
                Id = "vanilla.memorial_stone_small",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach },
                Biomes = temperateMask | mountainMask,
                Priority = ClutterPriority.Low,
                Weight = 1.05f,
                Spacing = new ClutterSpacingSpec { Same = 110f, Category = 50f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.50f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.4f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 1.0f, TiltJitterDegrees = 3.0f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "stone", Prefab = "MemorialStone_Small", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.55f, Y = -0.15f, Yaw = 90f, Radius = 0.75f },
                    new ClutterPieceSpec { Id = "boulder", Prefab = "placeable_bigrock_01", Role = ClutterPieceRole.Prop, Along = -1.05f, Across = 0.75f, Y = -0.05f, Yaw = 20f, OptionalChance = 0.60f },
                },
            },

            // 64. Ancestral Memorial Stone Pair (Cadence/Low, Meadows | BF | Mountain | Plains - localized Ancestral Memorial medium & small stones facing road)
            new()
            {
                Id = "vanilla.memorial_stone_pair",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.RestLanding },
                Biomes = temperateMask | mountainMask,
                Priority = ClutterPriority.Normal,
                Weight = 0.85f,
                Spacing = new ClutterSpacingSpec { Same = 175f, Category = 75f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.50f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.8f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 1.0f, TiltJitterDegrees = 2.5f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "monolith", Prefab = "MemorialStone_Medium", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.75f, Y = -0.15f, Yaw = 90f, Radius = 0.95f },
                    new ClutterPieceSpec { Id = "companion", Prefab = "MemorialStone_Small", Role = ClutterPieceRole.Prop, Along = 1.75f, Across = 1.00f, Y = -0.15f, Yaw = 105f, Radius = 0.75f, OptionalChance = 0.65f },
                    new ClutterPieceSpec { Id = "boulder", Prefab = "placeable_bigrock_02", Role = ClutterPieceRole.Prop, Along = -1.35f, Across = 0.75f, Y = -0.05f, Yaw = -30f, OptionalChance = 0.65f },
                },
            },

            // 65. Weathered Stepped Stone Ruin Wall (Cadence, BF | Swamp | Mountain | Plains - zero-drop stone_wall_ruin_2 hugging roadside)
            new()
            {
                Id = "vanilla.weathered_ruin_wall",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Ruin,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach, ClutterSlotType.BiomeBorder },
                Biomes = stoneEraMask,
                Priority = ClutterPriority.Low,
                Weight = 0.95f,
                Spacing = new ClutterSpacingSpec { Same = 145f, Category = 65f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.00f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.35f, MaxHealth = 0.80f, TiltJitterDegrees = 2.5f, VineChance = 0.45f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "wall", Prefab = "stone_wall_ruin_2", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 0.45f, Y = 0.15f, Yaw = 90f, Radius = 1.15f },
                    new ClutterPieceSpec { Id = "stub", Prefab = "stone_wall_1x1_ruin", Role = ClutterPieceRole.Prop, Along = 2.55f, Across = 0.45f, Y = 0.25f, OptionalChance = 0.70f },
                    new ClutterPieceSpec { Id = "boulder", Prefab = "Rock_3", Role = ClutterPieceRole.Prop, Along = -2.45f, Across = 0.95f, Y = 0.0f, OptionalChance = 0.65f },
                },
            },

            // 66. Stacked Stone Waymarker Cairn (Cadence, Meadows through Plains - Iron Gate Waymarker02 / marker02 + optional marker01, also at forks)
            new()
            {
                Id = "vanilla.waymarker_cairn",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach, ClutterSlotType.Intersection },
                Biomes = meadowsMask | stoneEraMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 90f, Category = 46f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.50f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.4f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 1.0f, TiltJitterDegrees = 3.0f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "waymarker", Prefab = "marker02", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.65f, Y = -0.10f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "companion", Prefab = "marker01", Role = ClutterPieceRole.Prop, Along = 1.95f, Across = 0.95f, Y = -0.10f, Yaw = -60f, OptionalChance = 0.45f },
                },
            },

            // 66b. Mixed Trail Cairn & Stone Pile (Cadence, Meadows through Plains - marker01 paired with stone_pile / marker02 mix-and-match at roads & junctions)
            new()
            {
                Id = "vanilla.waymarker_cairn_pile",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach, ClutterSlotType.Intersection },
                Biomes = meadowsMask | stoneEraMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.05f,
                Spacing = new ClutterSpacingSpec { Same = 95f, Category = 46f, Any = 20f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.50f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.55f, MinShoulderWidth = 1.4f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 1.0f, TiltJitterDegrees = 3.5f, VineChance = 0.15f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "cairn_main", Prefab = "marker01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.65f, Y = -0.10f, Yaw = 25f },
                    new ClutterPieceSpec { Id = "stones", Prefab = "stone_pile", Role = ClutterPieceRole.Prop, Along = -1.65f, Across = 0.85f, Y = 0.0f, Yaw = -40f, OptionalChance = 0.70f },
                    new ClutterPieceSpec { Id = "cairn_tall", Prefab = "marker02", Role = ClutterPieceRole.Prop, Along = 1.80f, Across = 1.15f, Y = -0.10f, Yaw = 110f, OptionalChance = 0.40f },
                },
            },

            // 67. Swamp Sunken Crypt Statue (Cadence, Swamp ONLY - standalone SAFE-INERT StatueEvil sentinel, also at forks)
            new()
            {
                Id = "vanilla.swamp_evil_statue",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.Approach, ClutterSlotType.Intersection },
                Biomes = swampMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.1f,
                Spacing = new ClutterSpacingSpec { Same = 115f, Category = 54f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.40f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.8f, AnchorYMode = ClutterAnchorYMode.Terrain },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.85f, TiltJitterDegrees = 3.0f, VineChance = 0.35f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "statue", Prefab = "StatueEvil", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.05f, Y = -0.35f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "ruin_stone", Prefab = "stone_wall_1x1_ruin", Role = ClutterPieceRole.Prop, Along = -1.35f, Across = 0.85f, Y = 0.25f, OptionalChance = 0.70f },
                },
            },

            // 68. Mistlands Carved Head Statue I (Cadence, Mistlands ONLY - exact Iron Gate Mistlands_Statue1 recipe facing road)
            new()
            {
                Id = "vanilla.mistlands_statue_1",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.RestLanding },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 110f, Category = 52f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.75f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 1.0f, TiltJitterDegrees = 1.5f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pedestal", Prefab = "blackmarble_2x2x2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.00f, Y = 0.50f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "head", Prefab = "blackmarble_head_big01", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.75f, Y = 2.50f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "vine_front", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.05f, Y = 1.00f, Yaw = 90f, Roll = HungVine.RollDegrees },
                },
            },

            // 69. Mistlands Carved Head Statue II (Cadence, Mistlands ONLY - exact Iron Gate Mistlands_Statue2 recipe facing road)
            new()
            {
                Id = "vanilla.mistlands_statue_2",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder, ClutterSlotType.RestLanding },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.Normal,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 110f, Category = 52f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.75f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, MinShoulderWidth = 2.0f, AnchorYMode = ClutterAnchorYMode.GroupAnchor },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 1.0f, TiltJitterDegrees = 1.5f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pedestal", Prefab = "blackmarble_2x2x2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 1.00f, Y = 0.50f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "head", Prefab = "blackmarble_head_big02", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.75f, Y = 2.50f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "vine_front", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0f, Across = 0.05f, Y = 1.00f, Yaw = 90f, Roll = HungVine.RollDegrees },
                },
            },

            // 70. Mistlands 5-Pillar Statue Colonnade (Rare, MaxPerWorld=3, Mistlands ONLY - exact 31-piece Iron Gate Mistlands_StatueGroup1 recipe with weathered optional caps)
            new()
            {
                Id = "vanilla.rare_mistlands_statue_group",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1100f, Category = 300f, Any = 28f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.18f, MaxCrossSlope = 0.22f, MaxGroundStep = 0.55f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.65f, MaxHealth = 1.0f, TiltJitterDegrees = 0.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    // 5 deep-grounded 8 m Black Marble columns spaced 4.5 m along the roadside at Iron Gate's staggered heights
                    new ClutterPieceSpec { Id = "col_l2", Prefab = "blackmarble_column_3", Role = ClutterPieceRole.Prop, Along = -9.0f, Across = 1.50f, Y = -2.5f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "col_l1", Prefab = "blackmarble_column_3", Role = ClutterPieceRole.Prop, Along = -4.5f, Across = 1.50f, Y = -2.0f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "col_c", Prefab = "blackmarble_column_3", Role = ClutterPieceRole.Prop, Along = 0.0f, Across = 1.50f, Y = -0.5f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "col_r1", Prefab = "blackmarble_column_3", Role = ClutterPieceRole.Prop, Along = 4.5f, Across = 1.50f, Y = -3.0f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "col_r2", Prefab = "blackmarble_column_3", Role = ClutterPieceRole.Prop, Along = 9.0f, Across = 1.50f, Y = -2.5f, Yaw = -90f },
                    // Center pillar head, 4-tip pyramid crown, shoulder blocks & vines (CurveAlong = 0f keeps center sub-assembly rigid)
                    new ClutterPieceSpec { Id = "head_c", Prefab = "blackmarble_head_big01", Role = ClutterPieceRole.Prop, Along = 0.0f, Across = 1.25f, Y = 4.5f, Yaw = -90f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "tip_0", Prefab = "blackmarble_tip", Role = ClutterPieceRole.Prop, Along = 0.5f, Across = 1.75f, Y = 6.5f, Yaw = 270f, OptionalChance = 0.75f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "tip_1", Prefab = "blackmarble_tip", Role = ClutterPieceRole.Prop, Along = 0.5f, Across = 0.75f, Y = 6.5f, Yaw = 180f, OptionalChance = 0.75f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "tip_2", Prefab = "blackmarble_tip", Role = ClutterPieceRole.Prop, Along = -0.5f, Across = 1.75f, Y = 6.5f, Yaw = 0f, OptionalChance = 0.75f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "tip_3", Prefab = "blackmarble_tip", Role = ClutterPieceRole.Prop, Along = -0.5f, Across = 0.75f, Y = 6.5f, Yaw = 90f, OptionalChance = 0.75f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "arm_l_low", Prefab = "blackmarble_1x1", Role = ClutterPieceRole.Prop, Along = -1.5f, Across = 1.50f, Y = 0.0f, Yaw = -90f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "arm_l_mid", Prefab = "blackmarble_1x1", Role = ClutterPieceRole.Prop, Along = -1.5f, Across = 1.50f, Y = 1.0f, Yaw = -90f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "arm_l_top", Prefab = "blackmarble_slope_1x2", Role = ClutterPieceRole.Prop, Along = -1.5f, Across = 1.50f, Y = 2.5f, Yaw = 0f, OptionalChance = 0.75f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "arm_r_low", Prefab = "blackmarble_1x1", Role = ClutterPieceRole.Prop, Along = 1.5f, Across = 1.50f, Y = 0.0f, Yaw = -90f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "arm_r_mid", Prefab = "blackmarble_1x1", Role = ClutterPieceRole.Prop, Along = 1.5f, Across = 1.50f, Y = 1.0f, Yaw = -90f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "arm_r_top", Prefab = "blackmarble_slope_1x2", Role = ClutterPieceRole.Prop, Along = 1.5f, Across = 1.50f, Y = 2.5f, Yaw = 180f, OptionalChance = 0.75f, CurveAlong = 0f },
                    new ClutterPieceSpec { Id = "vine_c", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 0.0f, Across = 0.55f, Y = 2.5f, Yaw = 90f, Roll = HungVine.RollDegrees, OptionalChance = 0.85f, CurveAlong = 0f },
                    // Inner-left pillar (-4.5 m)
                    new ClutterPieceSpec { Id = "head_l1", Prefab = "blackmarble_head_big02", Role = ClutterPieceRole.Prop, Along = -4.5f, Across = 1.25f, Y = 3.0f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "floor_l1", Prefab = "blackmarble_floor", Role = ClutterPieceRole.Prop, Along = -4.5f, Across = 1.50f, Y = 4.5f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "cap_l1", Prefab = "blackmarble_column_1", Role = ClutterPieceRole.Prop, Along = -4.5f, Across = 1.50f, Y = 5.5f, Yaw = -90f, OptionalChance = 0.65f },
                    new ClutterPieceSpec { Id = "vine_l1", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = -4.5f, Across = 0.55f, Y = 1.0f, Yaw = 90f, Roll = HungVine.RollDegrees, OptionalChance = 0.80f },
                    // Outer-left pillar (-9.0 m)
                    new ClutterPieceSpec { Id = "head_l2", Prefab = "blackmarble_head_big01", Role = ClutterPieceRole.Prop, Along = -9.0f, Across = 1.25f, Y = 2.5f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "crest_l2", Prefab = "blackmarble_slope_1x2", Role = ClutterPieceRole.Prop, Along = -9.0f, Across = 1.25f, Y = 4.5f, Yaw = 90f, OptionalChance = 0.65f },
                    new ClutterPieceSpec { Id = "vine_l2", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = -9.0f, Across = 0.55f, Y = 0.5f, Yaw = 90f, Roll = HungVine.RollDegrees, OptionalChance = 0.80f },
                    // Inner-right pillar (+4.5 m)
                    new ClutterPieceSpec { Id = "head_r1", Prefab = "blackmarble_head_big02", Role = ClutterPieceRole.Prop, Along = 4.5f, Across = 1.25f, Y = 2.0f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "cap_r1", Prefab = "blackmarble_column_2", Role = ClutterPieceRole.Prop, Along = 4.5f, Across = 1.50f, Y = 3.5f, Yaw = -90f, OptionalChance = 0.65f },
                    new ClutterPieceSpec { Id = "vine_r1", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 4.5f, Across = 0.55f, Y = 0.0f, Yaw = 90f, Roll = HungVine.RollDegrees, OptionalChance = 0.80f },
                    // Outer-right pillar (+9.0 m)
                    new ClutterPieceSpec { Id = "head_r2", Prefab = "blackmarble_head_big01", Role = ClutterPieceRole.Prop, Along = 9.0f, Across = 1.25f, Y = 2.5f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "floor_r2", Prefab = "blackmarble_floor", Role = ClutterPieceRole.Prop, Along = 9.0f, Across = 1.50f, Y = 4.0f, Yaw = -90f },
                    new ClutterPieceSpec { Id = "crest_r2", Prefab = "blackmarble_slope_1x2", Role = ClutterPieceRole.Prop, Along = 9.0f, Across = 1.50f, Y = 5.5f, Yaw = -90f, OptionalChance = 0.65f },
                    new ClutterPieceSpec { Id = "vine_r2", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 9.0f, Across = 0.55f, Y = 0.5f, Yaw = 90f, Roll = HungVine.RollDegrees, OptionalChance = 0.80f },
                },
            },

            // ======================== VANILLA MEADOWS & PLAINS WORLD-INSPIRED CLUTTER (71..76) ========================

            // 71. Meadows Flat-Ground Lean-To Camp (Cadence/Low, Meadows ONLY - exact Iron Gate WoodHouse3 low log lean-to + cold campfire + cleared dirt)
            new()
            {
                Id = "vanilla.meadows_lean_to_camp",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = meadowsMask,
                Priority = ClutterPriority.Normal,
                Weight = 0.85f,
                Spacing = new ClutterSpacingSpec { Same = 240f, Category = 110f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.66f, MaxGrade = 0.16f, MaxCrossSlope = 0.20f, MaxGroundStep = 0.35f, MinShoulderWidth = 3.6f, AnchorYMode = ClutterAnchorYMode.GroupAnchor, DirtPatchRadius = 2.5f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.82f, TiltJitterDegrees = 1.5f, LitChance = 0.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "post_l", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = -2.00f, Across = 1.20f, Y = 0.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "post_r", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 2.00f, Across = 1.20f, Y = 0.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "header_l", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 1.20f, Y = 1.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "header_r", Prefab = "wood_beam", Role = ClutterPieceRole.Prop, Along = 1.00f, Across = 1.20f, Y = 1.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "rafter_ul", Prefab = "wood_beam_26", Role = ClutterPieceRole.Prop, Along = -2.00f, Across = 2.20f, Y = 0.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "rafter_ur", Prefab = "wood_beam_26", Role = ClutterPieceRole.Prop, Along = 2.00f, Across = 2.20f, Y = 0.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "rafter_ll", Prefab = "wood_beam_26", Role = ClutterPieceRole.Prop, Along = -2.00f, Across = 4.20f, Y = -0.25f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "rafter_lr", Prefab = "wood_beam_26", Role = ClutterPieceRole.Prop, Along = 2.00f, Across = 4.20f, Y = -0.25f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "roof_ul", Prefab = "wood_roof", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 2.20f, Y = 0.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "roof_ur", Prefab = "wood_roof", Role = ClutterPieceRole.Prop, Along = 1.00f, Across = 2.20f, Y = 0.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "roof_ll", Prefab = "wood_roof", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 4.20f, Y = -0.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "roof_lr", Prefab = "wood_roof", Role = ClutterPieceRole.Prop, Along = 1.00f, Across = 4.20f, Y = -0.25f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "vine_1", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = -2.00f, Across = 1.05f, Y = 0.85f, Yaw = 90f, Roll = HungVine.RollDegrees, OptionalChance = 0.80f },
                    new ClutterPieceSpec { Id = "vine_2", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 2.00f, Across = 1.05f, Y = 0.85f, Yaw = 90f, Roll = HungVine.RollDegrees, OptionalChance = 0.75f },
                    new ClutterPieceSpec { Id = "campfire", Prefab = "fire_pit", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = -0.35f, Y = -0.05f, OptionalChance = 0.90f, AnchorYMode = ClutterAnchorYMode.Terrain },
                },
            },

            // 72. Meadows Fenced Garden (Cadence/Low, Meadows ONLY: a WoodFarm1 loose gapped dirt garden bed gone to bush)
            new()
            {
                Id = "vanilla.meadows_fenced_garden",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding },
                Biomes = meadowsMask,
                Priority = ClutterPriority.Low,
                Weight = 0.95f,
                Spacing = new ClutterSpacingSpec { Same = 190f, Category = 90f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.90f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.40f, MinShoulderWidth = 3.8f, AnchorYMode = ClutterAnchorYMode.Terrain, DirtPatchRadius = 2.8f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.40f, MaxHealth = 0.82f, TiltJitterDegrees = 3.0f, MissingPieceChance = 0.10f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "fence_bl", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = -1.60f, Across = 4.30f, Y = -0.05f, Yaw = 86f },
                    new ClutterPieceSpec { Id = "fence_br", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = 1.55f, Across = 4.25f, Y = -0.05f, Yaw = 96f, OptionalChance = 0.85f },
                    new ClutterPieceSpec { Id = "fence_l", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = -2.85f, Across = 2.35f, Y = -0.05f, Yaw = 6f },
                    new ClutterPieceSpec { Id = "fence_r", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = 2.85f, Across = 2.45f, Y = -0.05f, Yaw = -8f },
                    new ClutterPieceSpec { Id = "fence_fl", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 0.55f, Y = -0.05f, Yaw = 82f, OptionalChance = 0.80f },
                    new ClutterPieceSpec { Id = "fence_fr", Prefab = "wood_fence", Role = ClutterPieceRole.Prop, Along = 1.95f, Across = 0.60f, Y = -0.05f, Yaw = 98f, OptionalChance = 0.72f },
                    new ClutterPieceSpec { Id = "bush_1", Prefab = "Bush01", Role = ClutterPieceRole.Prop, Along = -1.10f, Across = 2.80f, Y = 0.0f },
                    new ClutterPieceSpec { Id = "bush_2", Prefab = "Bush01", Role = ClutterPieceRole.Prop, Along = 1.15f, Across = 2.35f, Y = 0.0f, OptionalChance = 0.85f },
                },
            },

            // 73. Meadows Tiny Wayside Shack (Rare, MaxPerWorld=3, Meadows ONLY - exact Iron Gate WoodHouse12 2x2 timber shack, empty/no chest)
            new()
            {
                Id = "vanilla.meadows_wayside_shack",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Rarity = ClutterRarity.Rare,
                MaxPerWorld = 3,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding },
                Biomes = meadowsMask,
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 1000f, Category = 280f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.25f, MaxGrade = 0.16f, MaxCrossSlope = 0.20f, MaxGroundStep = 0.35f, MinShoulderWidth = 2.8f, AnchorYMode = ClutterAnchorYMode.GroupAnchor, DirtPatchRadius = 2.0f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.82f, TiltJitterDegrees = 1.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "post_fl_lo", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 0.50f, Y = 0.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "post_fl_hi", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 0.50f, Y = 2.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "post_fr_lo", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 1.00f, Across = 0.50f, Y = 0.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "post_fr_hi", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 1.00f, Across = 0.50f, Y = 2.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "post_bl_lo", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 2.50f, Y = 0.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "post_bl_hi", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 2.50f, Y = 2.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "post_br_lo", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 1.00f, Across = 2.50f, Y = 0.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "post_br_hi", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 1.00f, Across = 2.50f, Y = 2.75f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "wall_l", Prefab = "woodwall", Role = ClutterPieceRole.Prop, Along = -1.00f, Across = 1.50f, Y = 1.00f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "wall_r", Prefab = "woodwall", Role = ClutterPieceRole.Prop, Along = 1.00f, Across = 1.50f, Y = 1.00f, Yaw = 0f },
                    new ClutterPieceSpec { Id = "wall_b", Prefab = "woodwall", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = 2.50f, Y = 1.00f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "loft", Prefab = "wood_floor", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = 1.50f, Y = 3.25f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "roof", Prefab = "wood_roof_top", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = 1.50f, Y = 3.71f, Yaw = 180f },
                    new ClutterPieceSpec { Id = "gable_f", Prefab = "wood_wall_roof_top", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = 0.50f, Y = 3.75f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "gable_b", Prefab = "wood_wall_roof_top", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = 2.50f, Y = 3.75f, Yaw = 270f },
                    new ClutterPieceSpec { Id = "vine_1", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = 1.10f, Across = 1.85f, Y = 1.75f, Yaw = 180f, Roll = HungVine.RollDegrees, OptionalChance = 0.85f },
                    new ClutterPieceSpec { Id = "vine_2", Prefab = HungVine.Prefab, Role = ClutterPieceRole.Prop, Along = -1.10f, Across = 2.05f, Y = 1.75f, Yaw = 0f, Roll = HungVine.RollDegrees, OptionalChance = 0.85f },
                },
            },

            // 74. Plains Fuling Fence Stretch (Cadence, Plains ONLY - 3-5 weathered goblin_fence panels hugging curved roads)
            new()
            {
                Id = "vanilla.plains_fuling_fence",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Ruin,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach },
                Biomes = plainsMask,
                Priority = ClutterPriority.Low,
                Weight = 1.15f,
                Spacing = new ClutterSpacingSpec { Same = 75f, Category = 40f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.15f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.4f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.88f, TiltJitterDegrees = 3.0f, MissingPieceChance = 0.10f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "fence_far_l", Prefab = "goblin_fence", Role = ClutterPieceRole.Prop, Along = -3.70f, Across = 0.30f, Y = -0.20f, Yaw = 93f, OptionalChance = 0.58f },
                    new ClutterPieceSpec { Id = "fence_l", Prefab = "goblin_fence", Role = ClutterPieceRole.Prop, Along = -1.85f, Across = 0.28f, Y = -0.20f, Yaw = 92f },
                    new ClutterPieceSpec { Id = "fence_c", Prefab = "goblin_fence", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = 0.25f, Y = -0.20f, Yaw = 90f },
                    new ClutterPieceSpec { Id = "fence_r", Prefab = "goblin_fence", Role = ClutterPieceRole.Prop, Along = 1.85f, Across = 0.28f, Y = -0.20f, Yaw = 88f },
                    new ClutterPieceSpec { Id = "fence_far_r", Prefab = "goblin_fence", Role = ClutterPieceRole.Prop, Along = 3.70f, Across = 0.32f, Y = -0.20f, Yaw = 87f, OptionalChance = 0.78f },
                    new ClutterPieceSpec { Id = "heath_bush", Prefab = "shrub_2_heath", Role = ClutterPieceRole.Prop, Along = -0.80f, Across = 0.95f, Y = 0.0f, OptionalChance = 0.70f },
                },
            },

            // 75. Plains Standing Boulder Row (Cadence, Plains ONLY - row of weathered Rock_3 boulders & heath shrubs hugging curved roads)
            new()
            {
                Id = "vanilla.plains_standing_boulders",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Biomes = plainsMask,
                Priority = ClutterPriority.Low,
                Weight = 1.1f,
                Spacing = new ClutterSpacingSpec { Same = 95f, Category = 48f, Any = 22f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.40f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.8f, AnchorYMode = ClutterAnchorYMode.Terrain, FollowRoadCurve = true },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.60f, MaxHealth = 1.0f, TiltJitterDegrees = 4.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "rock_c", Prefab = "Rock_3", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = 0.85f, Y = -0.35f, Yaw = 15f },
                    new ClutterPieceSpec { Id = "rock_l", Prefab = "Rock_3", Role = ClutterPieceRole.Prop, Along = -2.65f, Across = 0.95f, Y = -0.35f, Yaw = 110f },
                    new ClutterPieceSpec { Id = "rock_r", Prefab = "Rock_3", Role = ClutterPieceRole.Prop, Along = 2.65f, Across = 0.90f, Y = -0.35f, Yaw = 235f },
                    new ClutterPieceSpec { Id = "rock_far", Prefab = "Rock_3", Role = ClutterPieceRole.Prop, Along = 5.20f, Across = 1.15f, Y = -0.35f, Yaw = 310f, OptionalChance = 0.65f },
                    new ClutterPieceSpec { Id = "shrub_l", Prefab = "shrub_2_heath", Role = ClutterPieceRole.Prop, Along = -1.30f, Across = 0.65f, Y = 0.0f, OptionalChance = 0.75f },
                    new ClutterPieceSpec { Id = "shrub_r", Prefab = "shrub_2_heath", Role = ClutterPieceRole.Prop, Along = 1.35f, Across = 1.25f, Y = 0.0f, OptionalChance = 0.75f },
                },
            },

            // 76. Abandoned Wayside Campfire (Cadence, Meadows | BF | Plains - cleared dirt circle, cold unlit fire_pit & 2 well-spaced sitting logs)
            new()
            {
                Id = "vanilla.wayside_campfire",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Biomes = temperateMask,
                Priority = ClutterPriority.Low,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 150f, Category = 75f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 0.65f, MaxGrade = 0.24f, MaxCrossSlope = 0.26f, MaxGroundStep = 0.45f, MinShoulderWidth = 2.6f, AnchorYMode = ClutterAnchorYMode.Terrain, DirtPatchRadius = 2.6f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.50f, MaxHealth = 0.90f, TiltJitterDegrees = 2.5f, LitChance = 0.0f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "campfire", Prefab = "fire_pit", Role = ClutterPieceRole.Prop, Along = 0.00f, Across = 1.25f, Y = -0.05f },
                    new ClutterPieceSpec { Id = "log_1", Prefab = "piece_bench01", Role = ClutterPieceRole.Prop, Along = -1.65f, Across = 2.55f, Y = -0.05f, Yaw = -50f },
                    new ClutterPieceSpec { Id = "log_2", Prefab = "piece_bench01", Role = ClutterPieceRole.Prop, Along = 1.65f, Across = 2.45f, Y = -0.05f, Yaw = -130f },
                    new ClutterPieceSpec { Id = "firewood", Prefab = "wood_stack", Role = ClutterPieceRole.Prop, Along = -3.20f, Across = 1.15f, Y = 0.0f, Yaw = 15f, OptionalChance = 0.65f },
                },
            },
        };

        return new ClutterPackSpec
        {
            PackGuid = BuiltInPackGuid,
            Rules = rules,
        };
    }
}

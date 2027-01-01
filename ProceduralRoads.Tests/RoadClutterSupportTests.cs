using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Full physics (<see cref="SupportGraph"/> + <see cref="BuriedPieces"/>), world-space orientation,
/// arch continuity, non-floating prop, exact prefab casing, and strict biome-era progression verification
/// across every rule in <see cref="RoadClutterCatalog.BuildBuiltInVanillaPack"/>.
/// </summary>
public sealed class RoadClutterSupportTests
{
    /// <summary>
    /// Live Valheim 1.0.32 non-WearNTear world/statue/flora prefabs verified in ZNetScene (not in BuriedPieces.Vanilla.cs
    /// because they have no WearNTear component), and the vine (Vines.Prefab), which BuriedPieces leaves unmeasured: the
    /// structures that hang it read it by its origin. Every other prefab MUST exist verbatim in BuriedPieces!
    /// </summary>
    private static readonly HashSet<string> VerifiedNonWearNTearProps = new(StringComparer.Ordinal)
    {
        "StatueDeer", "StatueEvil", "StatueFreya", "StatueThor", "StatueSeed", "StatueHare",
        "trader_wagon_destructable", "marker01", "marker02", "MemorialStone_Medium", "MemorialStone_Small", "FirTree_oldLog", "FireFlies",
        "Skull1", "Skull2", "Candle_resin_bogwitch",
        "MountainGraveStone01", "caverock_ice_stalagmite",
        "highstone", "goblin_strawpile",
        "blackmarble_post01", "blackmarble_altar_crystal", "dvergrtown_arch", "dvergrtown_wood_stake", "dvergrprops_barrel",
        "GraveStone_CharredFaderLocation", "FernAshlands",
        "Morkhalla_StatuePieceSword", "Morkhalla_giant_railing_torch", "FrozenSkeleton_Pose1", "FrozenGD",
        "shrub_2", "shrub_2_heath", "Bush01", "Rock_3", "Rock_4", "FirTree_small",
        Vines.Prefab,
    };

    private enum BiomeTier
    {
        Meadows = 0,
        BlackForest = 1,
        Swamp = 2,
        Mountain = 3,
        Plains = 4,
        Mistlands = 5,
        AshLands = 6,
        DeepNorth = 7,
    }

    private static readonly Dictionary<string, BiomeTier> PrefabMinBiomeTier = new(StringComparer.Ordinal)
    {
        // Tier 0: Meadows (regular wood, campfire, simple flora/rocks, basic furniture, stone)
        ["wood_pole"] = BiomeTier.Meadows,
        ["wood_pole2"] = BiomeTier.Meadows,
        ["wood_beam"] = BiomeTier.Meadows,
        ["wood_beam_1"] = BiomeTier.Meadows,
        ["wood_beam_26"] = BiomeTier.Meadows,
        ["wood_beam_45"] = BiomeTier.Meadows,
        ["wood_wall_roof_top"] = BiomeTier.Meadows,
        ["wood_wall_roof_top_45"] = BiomeTier.Meadows,
        ["wood_wall_half"] = BiomeTier.Meadows,
        ["woodwall"] = BiomeTier.Meadows,
        ["wood_floor"] = BiomeTier.Meadows,
        ["wood_fence"] = BiomeTier.Meadows,
        ["stake_wall"] = BiomeTier.Meadows,
        ["wood_roof"] = BiomeTier.Meadows,
        ["wood_roof_top"] = BiomeTier.Meadows,
        ["wood_roof_45"] = BiomeTier.Meadows,
        ["wood_roof_top_45"] = BiomeTier.Meadows,
        ["sign"] = BiomeTier.Meadows,
        ["piece_bench01"] = BiomeTier.Meadows,
        ["piece_table"] = BiomeTier.Meadows,
        ["wood_stack"] = BiomeTier.Meadows,
        ["stone_pile"] = BiomeTier.Meadows,
        ["vines"] = BiomeTier.Meadows,
        ["shrub_2"] = BiomeTier.Meadows,
        ["Bush01"] = BiomeTier.Meadows,
        ["Rock_3"] = BiomeTier.Meadows,
        ["Rock_4"] = BiomeTier.Meadows,
        ["FirTree_small"] = BiomeTier.Meadows,
        ["fire_pit"] = BiomeTier.Meadows,
        ["piece_groundtorch_wood"] = BiomeTier.Meadows,
        ["trader_wagon_destructable"] = BiomeTier.Meadows,
        ["StatueSeed"] = BiomeTier.Meadows,
        ["placeable_bigrock_01"] = BiomeTier.Meadows,
        ["placeable_bigrock_02"] = BiomeTier.Meadows,
        ["marker01"] = BiomeTier.Meadows,
        ["marker02"] = BiomeTier.Meadows,
        ["MemorialStone_Medium"] = BiomeTier.Meadows,
        ["MemorialStone_Small"] = BiomeTier.Meadows,
        ["FirTree_oldLog"] = BiomeTier.Meadows,
        ["FireFlies"] = BiomeTier.Meadows,

        // Tier 1: Black Forest (core wood, fine wood, copper/bronze, carved ancient stone ruins, statues, BF banners)
        ["wood_pole_log"] = BiomeTier.BlackForest,
        ["wood_pole_log_4"] = BiomeTier.BlackForest,
        ["wood_wall_log"] = BiomeTier.BlackForest,
        ["wood_wall_log_4x0.5"] = BiomeTier.BlackForest,
        ["wood_log_26"] = BiomeTier.BlackForest,
        ["wood_log_45"] = BiomeTier.BlackForest,
        ["wood_core_stack"] = BiomeTier.BlackForest,
        ["wood_dragon1"] = BiomeTier.BlackForest,
        ["piece_logbench01"] = BiomeTier.BlackForest,
        ["piece_chair02"] = BiomeTier.BlackForest,
        ["shipwreck_karve_dragonhead"] = BiomeTier.BlackForest,
        ["shipwreck_karve_sternpost"] = BiomeTier.BlackForest,
        ["piece_sharpstakes"] = BiomeTier.BlackForest,
        ["piece_walltorch"] = BiomeTier.BlackForest,
        ["piece_brazierfloor01"] = BiomeTier.BlackForest,
        ["stone_pillar"] = BiomeTier.BlackForest,
        ["stone_wall_1x1"] = BiomeTier.BlackForest,
        ["stone_wall_2x1"] = BiomeTier.BlackForest,
        ["stone_wall_4x2"] = BiomeTier.BlackForest,
        ["stone_wall_1x1_ruin"] = BiomeTier.BlackForest,
        ["stone_wall_2x1_ruin"] = BiomeTier.BlackForest,
        ["stone_wall_ruin"] = BiomeTier.BlackForest,
        ["stone_wall_ruin_2"] = BiomeTier.BlackForest,
        ["stone_arch"] = BiomeTier.BlackForest,
        ["stone_floor"] = BiomeTier.BlackForest,
        ["stone_floor_2x2"] = BiomeTier.BlackForest,
        ["StatueDeer"] = BiomeTier.BlackForest,
        ["StatueFreya"] = BiomeTier.BlackForest,
        ["StatueThor"] = BiomeTier.BlackForest,
        ["piece_banner01"] = BiomeTier.BlackForest,
        ["piece_banner02"] = BiomeTier.BlackForest,
        ["piece_banner03"] = BiomeTier.BlackForest,
        ["piece_banner07"] = BiomeTier.BlackForest,
        ["piece_banner08"] = BiomeTier.BlackForest,
        ["piece_banner09"] = BiomeTier.BlackForest,
        ["piece_banner10"] = BiomeTier.BlackForest,
        ["piece_banner11"] = BiomeTier.BlackForest,

        // Tier 2: Swamp (iron-reinforced wood/grates, iron torches, chain brazier, bonfire [Ancient Bark], swamp shrine props)
        ["woodiron_pole"] = BiomeTier.Swamp,
        ["woodiron_beam"] = BiomeTier.Swamp,
        ["iron_wall_1x1"] = BiomeTier.Swamp,
        ["iron_wall_1x1_rusty"] = BiomeTier.Swamp,
        ["iron_floor_2x2"] = BiomeTier.Swamp,
        ["piece_groundtorch"] = BiomeTier.Swamp,
        ["piece_groundtorch_blue"] = BiomeTier.Swamp,
        ["piece_groundtorch_green"] = BiomeTier.Swamp,
        ["CastleKit_groundtorch"] = BiomeTier.Swamp,
        ["CastleKit_groundtorch_green"] = BiomeTier.Swamp,
        ["CastleKit_groundtorch_blue"] = BiomeTier.Swamp,
        ["piece_brazierceiling01"] = BiomeTier.Swamp,
        ["bonfire"] = BiomeTier.Swamp,
        ["piece_banner04"] = BiomeTier.Swamp,
        ["piece_banner05"] = BiomeTier.Swamp,
        ["StatueEvil"] = BiomeTier.Swamp,
        ["fire_pit_iron"] = BiomeTier.Swamp,
        ["Skull1"] = BiomeTier.Swamp,
        ["Skull2"] = BiomeTier.Swamp,
        ["skull_pile"] = BiomeTier.Swamp,
        ["bone_stack"] = BiomeTier.Swamp,
        ["Candle_resin_bogwitch"] = BiomeTier.Swamp,

        // Tier 3: Mountain (alpine gravestone, glacial stalagmite)
        ["MountainGraveStone01"] = BiomeTier.Mountain,
        ["caverock_ice_stalagmite"] = BiomeTier.Mountain,

        // Tier 4: Plains (darkwood/tar, cloudberry banner, Fuling/Lox props, standing monoliths)
        ["piece_banner06"] = BiomeTier.Plains,
        ["darkwood_pole"] = BiomeTier.Plains,
        ["darkwood_pole4"] = BiomeTier.Plains,
        ["darkwood_beam"] = BiomeTier.Plains,
        ["darkwood_beam4x4"] = BiomeTier.Plains,
        ["darkwood_beam_26"] = BiomeTier.Plains,
        ["darkwood_beam_45"] = BiomeTier.Plains,
        ["darkwood_arch"] = BiomeTier.Plains,
        ["darkwood_roof"] = BiomeTier.Plains,
        ["darkwood_roof_45"] = BiomeTier.Plains,
        ["darkwood_roof_top_45"] = BiomeTier.Plains,
        ["darkwood_raven"] = BiomeTier.Plains,
        ["piece_hoodedlantern"] = BiomeTier.Plains,
        ["goblin_pole"] = BiomeTier.Plains,
        ["goblin_pole_small"] = BiomeTier.Plains,
        ["goblin_fence"] = BiomeTier.Plains,
        ["goblin_banner"] = BiomeTier.Plains,
        ["goblin_strawpile"] = BiomeTier.Plains,
        ["goblin_woodwall_2m_ribs"] = BiomeTier.Plains,
        ["highstone"] = BiomeTier.Plains,
        ["lox_ribs"] = BiomeTier.Plains,
        ["shrub_2_heath"] = BiomeTier.Plains,
        ["piece_FairylightGarland"] = BiomeTier.Plains,

        // Tier 5: Mistlands (black marble, Dvergr architecture & lanterns, broken mistlight, crystal altar, wisp torches)
        ["blackmarble_column_1"] = BiomeTier.Mistlands,
        ["blackmarble_column_2"] = BiomeTier.Mistlands,
        ["blackmarble_column_3"] = BiomeTier.Mistlands,
        ["blackmarble_1x1"] = BiomeTier.Mistlands,
        ["blackmarble_2x1x1"] = BiomeTier.Mistlands,
        ["blackmarble_2x2x2"] = BiomeTier.Mistlands,
        ["blackmarble_arch"] = BiomeTier.Mistlands,
        ["blackmarble_base_1"] = BiomeTier.Mistlands,
        ["blackmarble_out_1"] = BiomeTier.Mistlands,
        ["blackmarble_floor"] = BiomeTier.Mistlands,
        ["blackmarble_floor_large"] = BiomeTier.Mistlands,
        ["blackmarble_slope_1x2"] = BiomeTier.Mistlands,
        ["blackmarble_head01"] = BiomeTier.Mistlands,
        ["blackmarble_head02"] = BiomeTier.Mistlands,
        ["blackmarble_head_big01"] = BiomeTier.Mistlands,
        ["blackmarble_head_big02"] = BiomeTier.Mistlands,
        ["blackmarble_tip"] = BiomeTier.Mistlands,
        ["blackmarble_post01"] = BiomeTier.Mistlands,
        ["blackmarble_altar_crystal"] = BiomeTier.Mistlands,
        ["dverger_demister_broken"] = BiomeTier.Mistlands,
        ["dvergrtown_arch"] = BiomeTier.Mistlands,
        ["dvergrtown_wood_stake"] = BiomeTier.Mistlands,
        ["piece_blackmarble_bench"] = BiomeTier.Mistlands,
        ["dvergrprops_wood_pole"] = BiomeTier.Mistlands,
        ["dvergrprops_wood_beam"] = BiomeTier.Mistlands,
        ["dvergrprops_crate"] = BiomeTier.Mistlands,
        ["dvergrprops_barrel"] = BiomeTier.Mistlands,
        ["dvergrprops_banner"] = BiomeTier.Mistlands,
        ["dvergrprops_hooknchain"] = BiomeTier.Mistlands,
        ["piece_dvergr_lantern"] = BiomeTier.Mistlands,
        ["piece_dvergr_lantern_pole"] = BiomeTier.Mistlands,
        ["dvergrprops_lantern"] = BiomeTier.Mistlands,
        ["dvergrprops_lantern_standing"] = BiomeTier.Mistlands,
        ["piece_groundtorch_mist"] = BiomeTier.Mistlands,
        ["StatueHare"] = BiomeTier.Mistlands,

        // Tier 6: Ashlands (grausten, flametal, ashwood furniture, Ashlands pots, lava lantern, charred ruins)
        ["Piece_grausten_pillarbase_medium"] = BiomeTier.AshLands,
        ["Piece_grausten_pillarbase_small"] = BiomeTier.AshLands,
        ["Piece_grausten_pillarbeam_small"] = BiomeTier.AshLands,
        ["Piece_grausten_floor_2x2"] = BiomeTier.AshLands,
        ["Piece_grausten_wall_1x2"] = BiomeTier.AshLands,
        ["Piece_grausten_wall_2x2"] = BiomeTier.AshLands,
        ["Piece_grausten_wall_4x2"] = BiomeTier.AshLands,
        ["piece_grausten_roof_45"] = BiomeTier.AshLands,
        ["Piece_flametal_pillar"] = BiomeTier.AshLands,
        ["Piece_flametal_beam"] = BiomeTier.AshLands,
        ["piece_blackwood_bench01"] = BiomeTier.AshLands,
        ["ashland_pot1_red"] = BiomeTier.AshLands,
        ["ashland_pot2_green"] = BiomeTier.AshLands,
        ["ashland_pot3_red"] = BiomeTier.AshLands,
        ["asksvin_carrion2"] = BiomeTier.AshLands,
        ["FernAshlands"] = BiomeTier.AshLands,
        ["piece_Lavalantern"] = BiomeTier.AshLands,
        ["piece_brazierfloor02"] = BiomeTier.AshLands,
        ["Ashlands_Pillar4"] = BiomeTier.AshLands,
        ["Ashlands_Pillar4_tip"] = BiomeTier.AshLands,
        ["Ashlands_Ruins_Wall_Broken3_4x6"] = BiomeTier.AshLands,
        ["Ashlands_Ruins_Wall_Broken4_4x6"] = BiomeTier.AshLands,
        ["GraveStone_CharredFaderLocation"] = BiomeTier.AshLands,
        ["CharredBanner1"] = BiomeTier.AshLands,
        ["CharredBanner3"] = BiomeTier.AshLands,

        // Tier 7: Deep North (Timberwood stave poles, glacial ice blocks, snow/standing lanterns, Morkhalla banners & fallen Jotun relics)
        ["Morkhalla_StatuePieceSword"] = BiomeTier.DeepNorth,
        ["deepnorth_lantern_standing"] = BiomeTier.DeepNorth,
        ["piece_snowlantern"] = BiomeTier.DeepNorth,
        ["Morkhalla_Banner1"] = BiomeTier.DeepNorth,
        ["Morkhalla_giant_railing_torch"] = BiomeTier.DeepNorth,
        ["Morkhalla_coal_pile_memorial"] = BiomeTier.DeepNorth,
        ["stave_pole_4m"] = BiomeTier.DeepNorth,
        ["stave_deco_wall_2x2"] = BiomeTier.DeepNorth,
        ["stave_beam_2m"] = BiomeTier.DeepNorth,
        ["piece_icecube"] = BiomeTier.DeepNorth,
        ["Ice_ship_2"] = BiomeTier.DeepNorth,
        ["FrozenSkeleton_Pose1"] = BiomeTier.DeepNorth,
        ["FrozenGD"] = BiomeTier.DeepNorth,
    };

    private static readonly (Heightmap.Biome Biome, BiomeTier Tier)[] AllPlayableBiomes =
    {
        (Heightmap.Biome.Meadows, BiomeTier.Meadows),
        (Heightmap.Biome.BlackForest, BiomeTier.BlackForest),
        (Heightmap.Biome.Swamp, BiomeTier.Swamp),
        (Heightmap.Biome.Mountain, BiomeTier.Mountain),
        (Heightmap.Biome.Plains, BiomeTier.Plains),
        (Heightmap.Biome.Mistlands, BiomeTier.Mistlands),
        (Heightmap.Biome.AshLands, BiomeTier.AshLands),
        (Heightmap.Biome.DeepNorth, BiomeTier.DeepNorth),
    };

    // --------------------------------------------------------- 1. Exact Prefab Verification

    [Fact]
    public void EveryAllowlistAndBuiltInRulePrefabExistsVerbatimInMeasuredCatalogOrVerifiedProps()
    {
        foreach (string prefab in RoadClutterCatalog.VanillaAllowlistPrefabs)
        {
            Assert.True(BuriedPieces.Known(prefab) || VerifiedNonWearNTearProps.Contains(prefab),
                $"Allowlist prefab '{prefab}' does not exist in live-measured BuriedPieces.Vanilla.cs or VerifiedNonWearNTearProps!");
            Assert.True(PrefabMinBiomeTier.ContainsKey(prefab),
                $"Allowlist prefab '{prefab}' is missing a BiomeTier classification in PrefabMinBiomeTier!");
        }

        ClutterPackSpec pack = RoadClutterCatalog.BuildBuiltInVanillaPack();
        foreach (ClutterRuleSpec rule in pack.Rules)
        {
            foreach (ClutterPieceSpec p in rule.Pieces)
            {
                Assert.True(BuriedPieces.Known(p.Prefab) || VerifiedNonWearNTearProps.Contains(p.Prefab),
                    $"Rule '{rule.Id}' piece '{p.Id}' references unknown/misspelled prefab '{p.Prefab}'!");
            }
        }
    }

    // --------------------------------------------------------- 2. Strict Biome-Era Progression

    [Fact]
    public void EveryBuiltInRuleRespectsStrictBiomeEraProgression()
    {
        ClutterPackSpec pack = RoadClutterCatalog.BuildBuiltInVanillaPack();
        var violations = new List<string>();

        foreach (ClutterRuleSpec rule in pack.Rules)
        {
            var allowedBiomes = AllPlayableBiomes
                .Where(b => rule.Biomes == Heightmap.Biome.None || (rule.Biomes & b.Biome) != 0)
                .ToList();
            Assert.NotEmpty(allowedBiomes);

            foreach (ClutterPieceSpec piece in rule.Pieces)
            {
                Assert.True(PrefabMinBiomeTier.TryGetValue(piece.Prefab, out BiomeTier minTier),
                    $"Prefab '{piece.Prefab}' in rule '{rule.Id}' has no BiomeTier mapping.");

                foreach (var (biome, biomeTier) in allowedBiomes)
                {
                    if (biomeTier < minTier)
                    {
                        violations.Add(
                            $"Rule '{rule.Id}' allows biome {biome} (tier {(int)biomeTier}) but uses '{piece.Prefab}' (min tier {minTier} = {(int)minTier})");
                    }
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Out-of-era biome leaks detected:\n" + string.Join("\n", violations));

        // Explicitly confirm Meadows has a rich set of Meadows-only/wood rules and zero stone/iron/marble/darkwood/grausten leaks.
        var meadowsRules = pack.Rules
            .Where(r => r.Biomes == Heightmap.Biome.None || (r.Biomes & Heightmap.Biome.Meadows) != 0)
            .ToList();
        Assert.True(meadowsRules.Count >= 10, $"Expected >= 10 Meadows-authentic rules, got {meadowsRules.Count}");
        Assert.Contains(meadowsRules, r => r.Id == "vanilla.road_crew_stockpile");
        Assert.Contains(meadowsRules, r => r.Id == "vanilla.rare_wayside_timber_shelter");
        Assert.DoesNotContain(meadowsRules, r => r.Id == "vanilla.rare_bonfire_rest_camp");
        Assert.DoesNotContain(meadowsRules, r => r.Id == "vanilla.coastal_karve_wreck");
        Assert.Contains(meadowsRules, r => r.Id == "vanilla.bridge_entry_wood_bollards");
        Assert.DoesNotContain(meadowsRules, r => r.Id == "vanilla.rare_covered_rest_shelter");
        Assert.DoesNotContain(meadowsRules, r => r.Id == "vanilla.stone_gateway_arch");
        Assert.DoesNotContain(meadowsRules, r => r.Id == "vanilla.dvergr_streetlamp");

        // Every one of the 8 playable biomes has rich vignette coverage (>= 4 rules each).
        foreach (var (biome, _) in AllPlayableBiomes)
        {
            int count = pack.Rules.Count(r => r.Biomes == Heightmap.Biome.None || (r.Biomes & biome) != 0);
            Assert.True(count >= 4, $"Expected >= 4 rules covering {biome}, got {count}");
        }
    }

    // --------------------------------------------------------- 3. SupportGraph Structural Stability Across Slopes & Sides

    private readonly struct PlacedPiece
    {
        public readonly ClutterPieceSpec Spec;
        public readonly string Id;
        public readonly Vector3 RawPos;
        public readonly Vector3 FinalPos;
        public readonly float RawYaw;
        public readonly float FinalYaw;
        public readonly float FinalPitch;
        public readonly float FinalRoll;
        public readonly int SideSign;
        public readonly Vector2 SideAnchor;

        public PlacedPiece(ClutterPieceSpec spec, string id, Vector3 rawPos, Vector3 finalPos,
            float rawYaw, float finalYaw, float finalPitch, float finalRoll, int sideSign, Vector2 sideAnchor)
        {
            Spec = spec; Id = id; RawPos = rawPos; FinalPos = finalPos;
            RawYaw = rawYaw; FinalYaw = finalYaw; FinalPitch = finalPitch; FinalRoll = finalRoll;
            SideSign = sideSign; SideAnchor = sideAnchor;
        }
    }

    /// <summary>
    /// Places a rule using the exact same coordinate and rotation math as <see cref="RoadClutterPlanner"/>
    /// on a straight North-running road (<c>tangent = (0, 1)</c>, <c>right = (1, 0)</c>, <c>baseYaw = 0</c>).
    /// </summary>
    private static List<PlacedPiece> PlaceRuleExactly(
        ClutterRuleSpec rule,
        int sideSign,
        Func<float, float, float> groundAt,
        bool includeOptional)
    {
        var placed = new List<PlacedPiece>();
        Vector2 tangent = new(0f, 1f);
        Vector2 right = new(1f, 0f);
        const float baseYaw = 0f;
        float corridorHalf = RoadConstants.RoadWidth * 0.5f + RoadClutterPlanner.CorridorSafetyMarginMeters;
        float edgeDist = corridorHalf + rule.Placement.EdgeOffset;

        int[] sides = rule.Placement.Side == ClutterSideRule.PairedBothSides
            ? new[] { 1, -1 }
            : new[] { rule.Placement.Side == ClutterSideRule.SpanRoad ? 0 : sideSign };

        float clampedGroupTilt = Mathf.Clamp(rule.Placement.GroupTiltDegrees, -RoadClutterPlanner.MaxGroupTiltDegrees, RoadClutterPlanner.MaxGroupTiltDegrees);
        bool hasGroupTilt = Mathf.Abs(clampedGroupTilt) > 0.01f && rule.Placement.Side != ClutterSideRule.SpanRoad;

        foreach (int curSide in sides)
        {
            string suffix = rule.Placement.Side == ClutterSideRule.PairedBothSides ? (curSide > 0 ? "_r" : "_l") : "";
            Vector2 sideAnchor = rule.Placement.Side == ClutterSideRule.SpanRoad
                ? new Vector2(0f, 0f)
                : right * (curSide * edgeDist);
            float sideAnchorY = groundAt(sideAnchor.x, sideAnchor.y);

            Vector3 tiltPivot = new(sideAnchor.x, sideAnchorY, sideAnchor.y);
            float halfTiltRad = clampedGroupTilt * 0.5f * Mathf.Deg2Rad;
            Quaternion groupTiltRot = hasGroupTilt
                ? new Quaternion(right.x * Mathf.Sin(halfTiltRad), 0f, right.y * Mathf.Sin(halfTiltRad), Mathf.Cos(halfTiltRad))
                : Quaternion.identity;

            foreach (ClutterPieceSpec p in rule.Pieces)
            {
                if (!includeOptional && !p.IsMandatory) continue;

                bool rigidFlip = curSide < 0
                    && rule.Placement.Side != ClutterSideRule.SpanRoad
                    && rule.Placement.Side != ClutterSideRule.PairedBothSides;
                float alongOffset = rigidFlip ? -p.Along : p.Along;
                float acrossOffset = rule.Placement.Side == ClutterSideRule.SpanRoad ? p.Across : p.Across * curSide;
                Vector2 world2D = sideAnchor + tangent * alongOffset + right * acrossOffset;

                ClutterAnchorYMode effectiveYMode = p.AnchorYMode ?? rule.Placement.AnchorYMode;
                float pieceGroundY = (p.Role == ClutterPieceRole.OverheadSpan || effectiveYMode == ClutterAnchorYMode.GroupAnchor)
                    ? sideAnchorY
                    : groundAt(world2D.x, world2D.y);

                float worldY = pieceGroundY + p.Y;
                float rawYaw = rigidFlip
                    ? baseYaw + p.Yaw + 180f
                    : baseYaw + (curSide < 0 && rule.Placement.Side == ClutterSideRule.PairedBothSides ? -p.Yaw : p.Yaw);
                rawYaw = ((rawYaw % 360f) + 360f) % 360f;
                if (p.Role == ClutterPieceRole.SignArm && p.CantileverMeters > 0f)
                {
                    float dirDeg = 45f;
                    float dirRad = dirDeg * Mathf.Deg2Rad;
                    world2D += new Vector2(Mathf.Sin(dirRad), Mathf.Cos(dirRad)) * p.CantileverMeters;
                    rawYaw = ((dirDeg - 90f) % 360f + 360f) % 360f;
                }

                Vector3 rawPos = new(world2D.x, worldY, world2D.y);
                Vector3 frontRawPos = rawPos;
                Vector3 frontNormal = Vector3.zero;
                if (p.Role == ClutterPieceRole.SignArm && p.DoubleSided)
                {
                    float yawRad = rawYaw * Mathf.Deg2Rad;
                    frontNormal = new Vector3(Mathf.Sin(yawRad), 0f, Mathf.Cos(yawRad));
                    frontRawPos = rawPos + frontNormal * RoadClutterPlanner.DoubleSidedSignHalfOffset;
                }

                Vector3 finalPos = hasGroupTilt ? tiltPivot + groupTiltRot * (frontRawPos - tiltPivot) : frontRawPos;
                float finalYaw = rawYaw, finalPitch = p.Pitch, finalRoll = p.Roll;
                if (hasGroupTilt)
                {
                    Quaternion combined = groupTiltRot * Quaternion.Euler(p.Pitch, rawYaw, p.Roll);
                    Vector3 e = combined.eulerAngles;
                    finalPitch = NormalizeSigned(e.x);
                    finalYaw = ((e.y % 360f) + 360f) % 360f;
                    finalRoll = NormalizeSigned(e.z);
                }

                placed.Add(new PlacedPiece(p, p.Id + suffix, frontRawPos, finalPos, rawYaw, finalYaw, finalPitch, finalRoll, curSide, sideAnchor));

                if (p.Role == ClutterPieceRole.SignArm && p.DoubleSided)
                {
                    float backYawRaw = ((rawYaw + 180f) % 360f + 360f) % 360f;
                    Vector3 backRawPos = rawPos - frontNormal * RoadClutterPlanner.DoubleSidedSignHalfOffset;
                    Vector3 backFinalPos = hasGroupTilt ? tiltPivot + groupTiltRot * (backRawPos - tiltPivot) : backRawPos;
                    float bYaw = backYawRaw, bPitch = p.Pitch, bRoll = p.Roll;
                    if (hasGroupTilt)
                    {
                        Quaternion combined = groupTiltRot * Quaternion.Euler(p.Pitch, backYawRaw, p.Roll);
                        Vector3 e = combined.eulerAngles;
                        bPitch = NormalizeSigned(e.x);
                        bYaw = ((e.y % 360f) + 360f) % 360f;
                        bRoll = NormalizeSigned(e.z);
                    }
                    placed.Add(new PlacedPiece(p, p.Id + suffix + "_back", backRawPos, backFinalPos, backYawRaw, bYaw, bPitch, bRoll, curSide, sideAnchor));
                }
            }
        }

        return placed;
    }

    private static float NormalizeSigned(float deg)
    {
        float a = ((deg % 360f) + 360f) % 360f;
        return a > 180f ? a - 360f : a;
    }

    private static SupportGraph.Piece BuildGraphPiece(string prefab, Vector3 pos, float yaw, BuriedPieces.Measured data, Func<int, int, float> vertex)
    {
        SupportGraph.Material mat = data.Material!.Value;
        if (data.Pitched != null)
        {
            var probe = new SupportGraph.Piece(pos, data.ComOffset, yaw, data.Pitched, mat, false);
            bool grounded = SupportGraph.OnTerrain(probe, vertex) == SupportGraph.Terrain.Meets;
            return new SupportGraph.Piece(pos, data.ComOffset, yaw, data.Pitched, mat, grounded);
        }
        var box = new SupportGraph.Piece(pos, data.ComOffset, yaw, data.Min, data.Max, mat, false, data.MeshCollider);
        bool isGrounded = SupportGraph.OnTerrain(box, vertex) == SupportGraph.Terrain.Meets;
        return new SupportGraph.Piece(pos, data.ComOffset, yaw, data.Min, data.Max, mat, isGrounded, data.MeshCollider);
    }

    private static (Vector3 min, Vector3 max) WorldAabbOf(string prefab, Vector3 pos, float pitch, float yaw, float roll)
    {
        Vector3 lMin, lMax;
        if (!BuriedPieces.BoundsOf(prefab, out lMin, out lMax))
        {
            lMin = new Vector3(-0.35f, 0f, -0.35f);
            lMax = new Vector3(0.35f, 0.8f, 0.35f);
        }
        Quaternion q = Quaternion.Euler(pitch, yaw, roll);
        Vector3 wMin = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        Vector3 wMax = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        for (int c = 0; c < 8; c++)
        {
            Vector3 corner = new(
                (c & 1) == 0 ? lMin.x : lMax.x,
                (c & 2) == 0 ? lMin.y : lMax.y,
                (c & 4) == 0 ? lMin.z : lMax.z);
            Vector3 wp = pos + q * corner;
            wMin = new Vector3(Mathf.Min(wMin.x, wp.x), Mathf.Min(wMin.y, wp.y), Mathf.Min(wMin.z, wp.z));
            wMax = new Vector3(Mathf.Max(wMax.x, wp.x), Mathf.Max(wMax.y, wp.y), Mathf.Max(wMax.z, wp.z));
        }
        return (wMin, wMax);
    }

    [Fact]
    public void EveryBuiltInRuleHoldsUnderSupportGraphOnFlatAndWorstCaseSlopedTerrain()
    {
        ClutterPackSpec pack = RoadClutterCatalog.BuildBuiltInVanillaPack();
        var failures = new List<string>();
        const float minSupportMargin = 1.15f;

        foreach (ClutterRuleSpec rule in pack.Rules)
        {
            int[] testSides = rule.Placement.Side == ClutterSideRule.SpanRoad || rule.Placement.Side == ClutterSideRule.PairedBothSides
                ? new[] { 1 }
                : new[] { 1, -1 };

            foreach (int sideSign in testSides)
            {
                // Cross-slope scenarios matching this rule's Side constraint and MaxCrossSlope.
                float maxSlope = rule.Placement.MaxCrossSlope;
                var slopeScenarios = new List<(string Label, float SlopeX)> { ("flat", 0f) };
                if (rule.Placement.Side == ClutterSideRule.UphillOnly)
                    slopeScenarios.Add(($"uphill_{maxSlope:F2}", sideSign * maxSlope));
                else if (rule.Placement.Side == ClutterSideRule.DownhillOnly)
                    slopeScenarios.Add(($"downhill_{maxSlope:F2}", -sideSign * maxSlope));
                else
                {
                    slopeScenarios.Add(($"slope+_{maxSlope:F2}", maxSlope));
                    slopeScenarios.Add(($"slope-_{maxSlope:F2}", -maxSlope));
                }

                foreach (var (slopeLabel, slopeX) in slopeScenarios)
                {
                    Func<float, float, float> groundAt = (x, _) => 35f + slopeX * x;
                    Func<int, int, float> vertex = (x, _) => 35f + slopeX * x;

                    foreach (bool includeOptional in new[] { true, false })
                    {
                        string optLabel = includeOptional ? "all" : "mandatory";
                        List<PlacedPiece> placed = PlaceRuleExactly(rule, sideSign, groundAt, includeOptional);
                        Assert.NotEmpty(placed);

                        // Build SupportGraph pieces for every structural WearNTear piece.
                        // For rigid GroupTiltDegrees clusters (e.g., windswept signpost tilted 14 deg), evaluate
                        // internal connectivity in the group's un-tilted frame while checking grounding AFTER tilt.
                        bool hasGroupTilt = Mathf.Abs(rule.Placement.GroupTiltDegrees) > 0.01f;
                        var graphPieces = new List<SupportGraph.Piece>();
                        var graphPlaced = new List<PlacedPiece>();

                        foreach (PlacedPiece pp in placed)
                        {
                            if (!BuriedPieces.DataOf(pp.Spec.Prefab, out BuriedPieces.Measured data) || !data.Material.HasValue)
                                continue;

                            if (!hasGroupTilt)
                            {
                                if (Mathf.Abs(pp.FinalPitch) > 0.01f || Mathf.Abs(pp.FinalRoll) > 0.01f)
                                {
                                    failures.Add($"{rule.Id} [{sideSign}/{slopeLabel}/{optLabel}] structural piece '{pp.Id}' ({pp.Spec.Prefab}) has non-zero Pitch/Roll ({pp.FinalPitch},{pp.FinalRoll}) outside GroupTiltDegrees");
                                    continue;
                                }
                                graphPieces.Add(BuildGraphPiece(pp.Spec.Prefab, pp.FinalPos, pp.FinalYaw, data, vertex));
                                graphPlaced.Add(pp);
                            }
                            else
                            {
                                // Check grounding using the tilted world AABB against the terrain mesh!
                                var (wMin, wMax) = WorldAabbOf(pp.Spec.Prefab, pp.FinalPos, pp.FinalPitch, pp.FinalYaw, pp.FinalRoll);
                                var (lowG, highG) = BuriedPieces.RangeOver(new[]
                                {
                                    new Vector2(wMin.x - SupportGraph.Reach, wMin.z - SupportGraph.Reach),
                                    new Vector2(wMax.x + SupportGraph.Reach, wMin.z - SupportGraph.Reach),
                                    new Vector2(wMax.x + SupportGraph.Reach, wMax.z + SupportGraph.Reach),
                                    new Vector2(wMin.x - SupportGraph.Reach, wMax.z + SupportGraph.Reach),
                                }, vertex);
                                bool tiltedGrounded = SupportGraph.Against(lowG, highG, wMin.y, wMax.y) == SupportGraph.Terrain.Meets;
                                SupportGraph.Material mat = data.Material.Value;
                                SupportGraph.Piece gp = data.Pitched != null
                                    ? new SupportGraph.Piece(pp.RawPos, data.ComOffset, pp.RawYaw, data.Pitched, mat, tiltedGrounded)
                                    : new SupportGraph.Piece(pp.RawPos, data.ComOffset, pp.RawYaw, data.Min, data.Max, mat, tiltedGrounded, data.MeshCollider);
                                graphPieces.Add(gp);
                                graphPlaced.Add(pp);
                            }
                        }

                        if (graphPieces.Count > 0)
                        {
                            float[] settled = SupportGraph.Settle(graphPieces);
                            for (int i = 0; i < graphPieces.Count; i++)
                            {
                                float s = settled[i];
                                float minReq = graphPieces[i].Material.Min * minSupportMargin;
                                float share = s / graphPieces[i].Material.Min;
                                if (s < minReq)
                                {
                                    PlacedPiece pp = graphPlaced[i];
                                    failures.Add(
                                        $"{rule.Id} [{sideSign}/{slopeLabel}/{optLabel}] piece '{pp.Id}' ({pp.Spec.Prefab}) FAILS SupportGraph: support={s:F1} < {minSupportMargin:F2}x Min ({minReq:F1}, share={share:F2}, grounded={graphPieces[i].Grounded})");
                                }
                            }
                        }

                        // Non-structural props (torches, lanterns, braziers, benches, banners, stakes, rocks, flora, vines, statues)
                        // must never float in mid-air:
                        // - Measured WearNTear non-structural pieces (which STILL take m_noSupportWear in Valheim!) must either
                        //   meet ground strictly within WearNTear.Reach (<= 0.05 m margin on flat, <= 0.14 m on slopes) OR touch
                        //   a structural piece within SupportGraph.Reach (0.15 m)!
                        // - Unmeasured non-WearNTear world props (statues, rocks, flora) must sit cleanly on/near ground or a structural plinth.
                        {
                            var structuralAabbs = new List<(Vector3 min, Vector3 max)>();
                            foreach (PlacedPiece sp in graphPlaced)
                                structuralAabbs.Add(WorldAabbOf(sp.Spec.Prefab, sp.FinalPos, sp.FinalPitch, sp.FinalYaw, sp.FinalRoll));
                            // Static non-WearNTear solid supports (e.g., blackmarble_post01 carries a lantern inside its top chamber
                            // and grounds WearNTear pieces in Valheim via its static solid collider).
                            foreach (PlacedPiece pp in placed)
                            {
                                if (pp.Spec.Prefab == "blackmarble_post01")
                                    structuralAabbs.Add((pp.FinalPos + new Vector3(-0.65f, 0f, -0.65f), pp.FinalPos + new Vector3(0.65f, 4.2f, 0.65f)));
                            }

                            // Real sloped-plane support verification for wood_roof (26 deg tilted BoxCollider in Valheim,
                            // whose collider rises along local -Z rather than filling its flat AABB).
                            foreach (PlacedPiece rp in placed)
                            {
                                if (rp.Spec.Prefab != "wood_roof") continue;
                                // Real Valheim wood_roof collider: center=(0, 0.517, 0.003), half=(1.0, 0.070, 1.147), slope dz=-0.4384 in Y
                                Quaternion rq = Quaternion.Euler(rp.FinalPitch, rp.FinalYaw, rp.FinalRoll);
                                bool roofTouchesSupport = false;
                                foreach (PlacedPiece sp in graphPlaced)
                                {
                                    if (sp.Id == rp.Id || sp.Spec.Prefab == "wood_roof") continue;
                                    var (sMin, sMax) = WorldAabbOf(sp.Spec.Prefab, sp.FinalPos, sp.FinalPitch, sp.FinalYaw, sp.FinalRoll);
                                    // Sample 9x9 grid across the sloped roof plane and check overlap with grown support AABB (Reach = 0.15 m).
                                    for (int ix = -4; ix <= 4 && !roofTouchesSupport; ix++)
                                        for (int iz = -4; iz <= 4 && !roofTouchesSupport; iz++)
                                        {
                                            float lx = ix * 0.25f;
                                            float lz = iz * 0.25f;
                                            float ly = 0.517f + lz * (-0.4384f);
                                            Vector3 wp = rp.FinalPos + rq * new Vector3(lx, ly, lz);
                                            float vPad = 0.078f + SupportGraph.Reach;
                                            if (wp.x + SupportGraph.Reach >= sMin.x && wp.x - SupportGraph.Reach <= sMax.x
                                                && wp.z + SupportGraph.Reach >= sMin.z && wp.z - SupportGraph.Reach <= sMax.z
                                                && wp.y + vPad >= sMin.y && wp.y - vPad <= sMax.y)
                                            {
                                                roofTouchesSupport = true;
                                            }
                                        }
                                }
                                if (!roofTouchesSupport)
                                {
                                    failures.Add(
                                        $"{rule.Id} [{sideSign}/{slopeLabel}/{optLabel}] sloped roof '{rp.Id}' (wood_roof) misses all supporting beams/posts under its true 26-deg plane!");
                                }
                            }

                            foreach (PlacedPiece pp in placed)
                            {
                                bool isMeasured = BuriedPieces.DataOf(pp.Spec.Prefab, out BuriedPieces.Measured dm);
                                if (isMeasured && dm.Material.HasValue)
                                    continue;
                                var (pMin, pMax) = WorldAabbOf(pp.Spec.Prefab, pp.FinalPos, pp.FinalPitch, pp.FinalYaw, pp.FinalRoll);
                                float g = groundAt(pp.FinalPos.x, pp.FinalPos.z);
                                float heightAboveGround = pMin.y - g;
                                float groundTol = isMeasured ? (slopeLabel == "flat" ? 0.05f : 0.14f) : 0.45f;
                                bool onGround = heightAboveGround <= groundTol && pMax.y >= g - 0.05f;

                                bool nearStructural = false;
                                float attachTol = isMeasured ? SupportGraph.Reach : 0.40f;
                                foreach (var (sMin, sMax) in structuralAabbs)
                                {
                                    if (pMin.x - attachTol <= sMax.x && sMin.x <= pMax.x + attachTol
                                        && pMin.y - attachTol <= sMax.y && sMin.y <= pMax.y + attachTol
                                        && pMin.z - attachTol <= sMax.z && sMin.z <= pMax.z + attachTol)
                                    {
                                        nearStructural = true;
                                        break;
                                    }
                                }

                                if (!onGround && !nearStructural)
                                {
                                    failures.Add(
                                        $"{rule.Id} [{sideSign}/{slopeLabel}/{optLabel}] prop '{pp.Id}' ({pp.Spec.Prefab}) FLOATS in mid-air: worldY=[{pMin.y:F2}..{pMax.y:F2}], ground={g:F2} (tol={groundTol:F2})");
                                }
                            }
                        }
                    }
                }
            }
        }

        Assert.True(failures.Count == 0,
            $"SupportGraph / floating-prop failures ({failures.Count}):\n" + string.Join("\n", failures));
    }

    // --------------------------------------------------------- 4. World-Space Orientation, Extent & Arch Continuity

    [Fact]
    public void EveryBuiltInRuleHasVerifiedWorldSpaceOrientationAndArchChains()
    {
        ClutterPackSpec pack = RoadClutterCatalog.BuildBuiltInVanillaPack();
        Func<float, float, float> flatGround = (_, _) => 35f;
        Func<int, int, float> flatVertex = (_, _) => 35f;
        var failures = new List<string>();
        float corridorHalf = RoadConstants.RoadWidth * 0.5f + RoadClutterPlanner.CorridorSafetyMarginMeters;

        // A. Over-road Arch rules: pillar clearance, headroom, span-across orientation, outward arch facing, continuous chain!
        var archRules = pack.Rules.Where(r => r.Category == ClutterCategory.Arch).ToList();
        Assert.Equal(4, archRules.Count);
        var finialPrefabs = new HashSet<string>(StringComparer.Ordinal)
        {
            "wood_dragon1", "darkwood_raven", "blackmarble_head_big01", "blackmarble_head_big02", "vines",
        };

        foreach (ClutterRuleSpec rule in archRules)
        {
            List<PlacedPiece> placed = PlaceRuleExactly(rule, sideSign: 1, flatGround, includeOptional: true);
            var structPieces = new List<(PlacedPiece pp, SupportGraph.Piece gp)>();

            foreach (PlacedPiece pp in placed)
            {
                var (wMin, wMax) = WorldAabbOf(pp.Spec.Prefab, pp.FinalPos, pp.FinalPitch, pp.FinalYaw, pp.FinalRoll);
                float spanAcross = wMax.x - wMin.x;
                float spanAlong = wMax.z - wMin.z;

                if (pp.Spec.Role == ClutterPieceRole.Prop)
                {
                    float radius = RoadClutterCatalog.PieceFootprintRadius(pp.Spec);
                    if (Mathf.Abs(pp.FinalPos.x) < corridorHalf + radius - 0.01f)
                        failures.Add($"{rule.Id}: pillar/prop '{pp.Id}' at Across={pp.FinalPos.x:F2} encroaches corridor ({corridorHalf + radius:F2})");
                }
                else if (pp.Spec.Role == ClutterPieceRole.OverheadSpan)
                {
                    float reqHeadroom = Mathf.Max(RoadClutterPlanner.MinArchHeadroomMeters, rule.Placement.MinClearHeadroom);
                    if (wMin.y < 35f + reqHeadroom - 0.01f)
                        failures.Add($"{rule.Id}: overhead '{pp.Id}' ({pp.Spec.Prefab}) bottom={wMin.y:F2} < headroom {35f + reqHeadroom:F2}");

                    if (!finialPrefabs.Contains(pp.Spec.Prefab) && spanAcross <= spanAlong)
                        failures.Add($"{rule.Id}: overhead '{pp.Id}' ({pp.Spec.Prefab}) is rotated 90 deg wrong! spanAcross={spanAcross:F2} <= spanAlong={spanAlong:F2}");

                    // Verify asymmetric arch tall/pier end faces OUTWARD toward its supporting pillar!
                    if (pp.Spec.Prefab == "stone_arch" || pp.Spec.Prefab == "blackmarble_arch")
                    {
                        // Local +X is the tall pier end; its world X component MUST share sign with pp.FinalPos.x (outward).
                        Vector2 localX = StairLayout.Right(pp.FinalYaw);
                        float expectedOutwardSign = pp.FinalPos.x >= 0f ? 1f : -1f;
                        if (localX.x * expectedOutwardSign < 0.9f)
                            failures.Add($"{rule.Id}: '{pp.Id}' ({pp.Spec.Prefab}) tall pier end faces INWARD (localX.x={localX.x:F2}, Across={pp.FinalPos.x:F2})!");
                    }
                    else if (pp.Spec.Prefab == "darkwood_arch")
                    {
                        // darkwood_arch has its vertical leg at local x=0 and top arm extending along local +X toward road center!
                        Vector2 localX = StairLayout.Right(pp.FinalYaw);
                        float expectedInwardSign = pp.FinalPos.x >= 0f ? -1f : 1f;
                        if (localX.x * expectedInwardSign < 0.9f)
                            failures.Add($"{rule.Id}: '{pp.Id}' (darkwood_arch) top arm faces OUTWARD instead of spanning inward (localX.x={localX.x:F2}, Across={pp.FinalPos.x:F2})!");
                    }
                }

                if (BuriedPieces.DataOf(pp.Spec.Prefab, out BuriedPieces.Measured m) && m.Material.HasValue)
                    structPieces.Add((pp, BuildGraphPiece(pp.Spec.Prefab, pp.FinalPos, pp.FinalYaw, m, flatVertex)));
            }

            // BFS connectivity over SupportGraph.Touches: left grounded pillar MUST connect through overhead span to right grounded pillar!
            int leftGroundIdx = structPieces.FindIndex(x => x.gp.Grounded && x.pp.FinalPos.x < -2.5f);
            int rightGroundIdx = structPieces.FindIndex(x => x.gp.Grounded && x.pp.FinalPos.x > 2.5f);
            if (leftGroundIdx < 0 || rightGroundIdx < 0)
            {
                failures.Add($"{rule.Id}: missing grounded left ({leftGroundIdx}) or right ({rightGroundIdx}) pillar!");
            }
            else
            {
                var visited = new HashSet<int> { leftGroundIdx };
                var q = new Queue<int>();
                q.Enqueue(leftGroundIdx);
                while (q.Count > 0)
                {
                    int cur = q.Dequeue();
                    for (int next = 0; next < structPieces.Count; next++)
                    {
                        if (visited.Contains(next)) continue;
                        if (SupportGraph.Touches(structPieces[cur].gp, structPieces[next].gp)
                            || SupportGraph.Touches(structPieces[next].gp, structPieces[cur].gp))
                        {
                            visited.Add(next);
                            q.Enqueue(next);
                        }
                    }
                }
                if (!visited.Contains(rightGroundIdx))
                    failures.Add($"{rule.Id}: arch does NOT form a continuous touching structural chain from left pillar to right pillar!");
                if (visited.Count != structPieces.Count)
                    failures.Add($"{rule.Id}: {structPieces.Count - visited.Count} structural piece(s) disconnected from main arch chain!");
            }
        }

        // B. Roadside fences/curbs/walls meant to run ALONG the road (spanAlong > spanAcross)
        var alongRules = new[] { "vanilla.meadows_split_rail_fence", "vanilla.ruined_wall_stub", "vanilla.embankment_retaining_curb" };
        foreach (string ruleId in alongRules)
        {
            ClutterRuleSpec rule = Assert.Single(pack.Rules, r => r.Id == ruleId);
            foreach (int sideSign in new[] { 1, -1 })
            {
                foreach (PlacedPiece pp in PlaceRuleExactly(rule, sideSign, flatGround, includeOptional: true))
                {
                    if (pp.Spec.Prefab != "wood_fence" && pp.Spec.Prefab != "stone_wall_2x1" && pp.Spec.Prefab != "stone_wall_2x1_ruin") continue;
                    var (wMin, wMax) = WorldAabbOf(pp.Spec.Prefab, pp.FinalPos, pp.FinalPitch, pp.FinalYaw, pp.FinalRoll);
                    if ((wMax.z - wMin.z) <= (wMax.x - wMin.x))
                        failures.Add($"{ruleId} [side={sideSign}] '{pp.Id}' ({pp.Spec.Prefab}) does not run ALONG road: spanAlong={wMax.z - wMin.z:F2}, spanAcross={wMax.x - wMin.x:F2}");
                }
            }
        }

        // C. Streetlamps & cantilevered lamps: cross-arm spans ACROSS and lantern/brazier hangs TOWARD road on BOTH sides!
        var cantileverLampIds = new[]
        {
            "vanilla.dvergr_approach_lamp",
            "vanilla.dvergr_streetlamp",
            "vanilla.swamp_iron_streetlamp",
            "vanilla.plains_hanging_brazier_lamp",
        };
        foreach (string ruleId in cantileverLampIds)
        {
            ClutterRuleSpec rule = Assert.Single(pack.Rules, r => r.Id == ruleId);
            foreach (int sideSign in new[] { 1, -1 })
            {
                List<PlacedPiece> placed = PlaceRuleExactly(rule, sideSign, flatGround, includeOptional: true);
                PlacedPiece pole = placed.First(p => p.Spec.Prefab.Contains("pole") || p.Spec.Prefab.Contains("pillar") || p.Spec.Prefab.Contains("column"));
                float poleOutward = (pole.FinalPos.x - pole.SideAnchor.x) * sideSign;

                foreach (PlacedPiece pp in placed)
                {
                    var (wMin, wMax) = WorldAabbOf(pp.Spec.Prefab, pp.FinalPos, pp.FinalPitch, pp.FinalYaw, pp.FinalRoll);
                    Vector3 center = (wMin + wMax) * 0.5f;
                    float centerOutward = (center.x - pp.SideAnchor.x) * sideSign;

                    if (pp.Spec.Prefab is "woodiron_beam" or "darkwood_beam" or "darkwood_beam_26")
                    {
                        float spanAcross = wMax.x - wMin.x;
                        float spanAlong = wMax.z - wMin.z;
                        if (spanAcross <= spanAlong)
                            failures.Add($"{ruleId} [side={sideSign}] cantilever '{pp.Id}' ({pp.Spec.Prefab}) is sideways! spanAcross={spanAcross:F2} <= spanAlong={spanAlong:F2}");
                    }

                    if (RoadClutterCatalog.IsLightPrefab(pp.Spec.Prefab))
                    {
                        if (centerOutward >= poleOutward - 0.10f)
                            failures.Add($"{ruleId} [side={sideSign}] light '{pp.Id}' ({pp.Spec.Prefab}) faces AWAY from road! lightOutward={centerOutward:F2} >= poleOutward={poleOutward:F2}");
                    }
                }
            }
        }

        // D. Benches & shelters: seat runs ALONG the road, and back walls stand BEHIND the bench on BOTH sides!
        var benchShelterIds = new[]
        {
            "vanilla.rest_bench",
            "vanilla.uphill_wayside_bivouac",
            "vanilla.rare_wayside_timber_shelter",
            "vanilla.rare_covered_rest_shelter",
        };
        foreach (string ruleId in benchShelterIds)
        {
            ClutterRuleSpec rule = Assert.Single(pack.Rules, r => r.Id == ruleId);
            foreach (int sideSign in new[] { 1, -1 })
            {
                List<PlacedPiece> placed = PlaceRuleExactly(rule, sideSign, flatGround, includeOptional: true);
                PlacedPiece bench = placed.First(p => p.Spec.Prefab.Contains("bench"));
                var (bMin, bMax) = WorldAabbOf(bench.Spec.Prefab, bench.FinalPos, bench.FinalPitch, bench.FinalYaw, bench.FinalRoll);
                if ((bMax.z - bMin.z) <= (bMax.x - bMin.x))
                    failures.Add($"{ruleId} [side={sideSign}] bench '{bench.Id}' does not align along road: spanAlong={bMax.z - bMin.z:F2} <= spanAcross={bMax.x - bMin.x:F2}");

                float benchOutward = (((bMin.x + bMax.x) * 0.5f) - bench.SideAnchor.x) * sideSign;
                foreach (PlacedPiece wall in placed.Where(p => p.Id.StartsWith("wall_", StringComparison.Ordinal) || p.Id.StartsWith("post_b", StringComparison.Ordinal)))
                {
                    float wallOutward = (wall.FinalPos.x - wall.SideAnchor.x) * sideSign;
                    if (wallOutward <= benchOutward)
                        failures.Add($"{ruleId} [side={sideSign}] back piece '{wall.Id}' is in FRONT of bench! wallOutward={wallOutward:F2} <= benchOutward={benchOutward:F2}");
                }

                // Timber shelters & lean-to bivouac must provide >= 2.2 m clear walk-under headroom for a 1.85 m Viking!
                if (ruleId is "vanilla.uphill_wayside_bivouac" or "vanilla.rare_wayside_timber_shelter")
                {
                    foreach (PlacedPiece roof in placed.Where(p => p.Spec.Prefab is "wood_roof" or "wood_roof_top"))
                    {
                        var (rMin, _) = WorldAabbOf(roof.Spec.Prefab, roof.FinalPos, roof.FinalPitch, roof.FinalYaw, roof.FinalRoll);
                        if (rMin.y < 35f + 2.20f)
                            failures.Add($"{ruleId} [side={sideSign}] roof '{roof.Id}' ({roof.Spec.Prefab}) eave bottom={rMin.y - 35f:F2} m < 2.20 m clear headroom!");
                    }
                }
            }
        }

        // E. Every non-SpanRoad built-in rule clears the travel corridor on a flat straight road (EdgeOffset + Across >= Radius)!
        foreach (ClutterRuleSpec rule in pack.Rules)
        {
            if (rule.Placement.Side == ClutterSideRule.SpanRoad) continue;
            foreach (ClutterPieceSpec p in rule.Pieces)
            {
                if (p.Role == ClutterPieceRole.OverheadSpan) continue;
                float radius = RoadClutterCatalog.PieceFootprintRadius(p);
                float distFromCorridorEdge = rule.Placement.EdgeOffset + p.Across;
                if (distFromCorridorEdge < radius - 0.001f)
                    failures.Add($"{rule.Id}: piece '{p.Id}' ({p.Prefab}) encroaches corridor on flat road! EdgeOffset({rule.Placement.EdgeOffset:F2})+Across({p.Across:F2})={distFromCorridorEdge:F2} < Radius({radius:F2})");
            }
        }

        Assert.True(failures.Count == 0,
            $"Orientation / arch continuity failures ({failures.Count}):\n" + string.Join("\n", failures));
    }

    // --------------------------------------------------------- 5. Sign Non-Clipping Verification

    [Fact]
    public void EverySignInBuiltInRulesAndGalleryClearsHostPostFaceWithoutClipping()
    {
        ClutterPackSpec pack = RoadClutterCatalog.BuildBuiltInVanillaPack();
        Assert.True(BuriedPieces.BoundsOf("sign", out Vector3 sMin, out Vector3 sMax));
        float signHalfThick = (sMax.z - sMin.z) * 0.5f; // ~0.0445 m
        const float postHalfWidth = 0.20f;              // wood_pole / wood_pole2 / wood_beam_1 collider & visual half-width (-0.20..+0.20 m)
        const float minInnerFace = 0.17f;               // inner face at 0.1755 m: solid WearNTear contact with 0.20 m post, outer text face at 0.2645 m proud of post

        Func<float, float, float> flatGround = (_, _) => 35f;
        var signRules = pack.Rules.Where(r => r.Pieces.Any(p => p.Prefab == "sign")).ToList();
        Assert.True(signRules.Count >= 3);

        foreach (ClutterRuleSpec rule in signRules)
        {
            foreach (int sideSign in new[] { 1, -1 })
            {
                List<PlacedPiece> placed = PlaceRuleExactly(rule, sideSign, flatGround, includeOptional: true);
                var posts = placed.Where(p => p.Spec.Prefab is "wood_pole" or "wood_pole2" or "woodiron_pole" or "wood_beam_1").ToList();
                var signs = placed.Where(p => p.Spec.Prefab == "sign").ToList();
                Assert.NotEmpty(posts);
                Assert.NotEmpty(signs);

                foreach (PlacedPiece sp in signs)
                {
                    if (sp.Spec.CantileverMeters > 0f)
                    {
                        // Fingerpost arms cantilever cleanly outward from the host post (matching vanilla WoodFarm1).
                        Assert.True(sp.Spec.CantileverMeters >= 0.45f,
                            $"Rule '{rule.Id}' cantilevered sign '{sp.Id}' CantileverMeters={sp.Spec.CantileverMeters:F2} < 0.45 m");
                        continue;
                    }
                    // Every sign plank's outer text face must clear the 0.20 m host post half-width while its inner face keeps solid WearNTear contact!
                    float yawRad = sp.RawYaw * Mathf.Deg2Rad;
                    Vector2 signNormal = new(Mathf.Sin(yawRad), Mathf.Cos(yawRad));
                    foreach (PlacedPiece post in posts)
                    {
                        var (pMin, pMax) = WorldAabbOf(post.Spec.Prefab, post.RawPos, 0f, post.RawYaw, 0f);
                        bool overlapsVertically = sp.RawPos.y + sMax.y > pMin.y + 0.05f && sp.RawPos.y + sMin.y < pMax.y - 0.05f;
                        if (!overlapsVertically) continue;

                        Vector2 delta = new(sp.RawPos.x - post.RawPos.x, sp.RawPos.z - post.RawPos.z);
                        float signedNormal = Vector2.Dot(delta, signNormal);
                        float alongNormal = Mathf.Abs(signedNormal);
                        float alongPlank = Mathf.Abs(delta.x * (-signNormal.y) + delta.y * signNormal.x);
                        if (alongPlank < 0.55f)
                        {
                            Assert.True(signedNormal > 0f,
                                $"Rule '{rule.Id}' [side={sideSign}] sign '{sp.Id}' text normal faces INWARD into host '{post.Id}' (dot={signedNormal:F3})");
                            Assert.True(alongNormal + signHalfThick > postHalfWidth,
                                $"Rule '{rule.Id}' [side={sideSign}] sign '{sp.Id}' outer text face buried in host '{post.Id}' ({post.Spec.Prefab}): outerFace={alongNormal + signHalfThick:F3} <= {postHalfWidth:F2}");
                            Assert.True(alongNormal - signHalfThick >= minInnerFace,
                                $"Rule '{rule.Id}' [side={sideSign}] sign '{sp.Id}' clips host '{post.Id}' ({post.Spec.Prefab}): normalOffset={alongNormal:F3}, innerFace={alongNormal - signHalfThick:F3} < {minInnerFace:F2}");
                        }
                    }

                    // Double-sided front/back pairs must separate cleanly outside the 0.20 m half-width post (>= 0.42 m center-to-center).
                    if (!sp.Id.EndsWith("_back", StringComparison.Ordinal) && sp.Spec.DoubleSided)
                    {
                        PlacedPiece back = Assert.Single(signs, x => x.Id == sp.Id + "_back");
                        float sep = Vector3.Distance(sp.FinalPos, back.FinalPos);
                        Assert.True(sep >= 0.42f,
                            $"Rule '{rule.Id}' [side={sideSign}] double-sided sign '{sp.Id}' front/back separation {sep:F3} m < 0.42 m!");
                    }
                }
            }
        }

        // Gallery header & exhibit label signs also clear their host wood_pole/wood_pole2 faces cleanly!
        List<RoadClutterGallery.LaneLayout> lanes = RoadClutterGallery.BuildLayout(pack.Rules, new Vector3(100f, 35f, 200f));
        foreach (RoadClutterGallery.LaneLayout lane in lanes)
        {
            var hPost = Assert.Single(lane.HeaderPieces, p => p.PieceId == "header_post");
            var hSign = Assert.Single(lane.HeaderPieces, p => p.PieceId == "header_sign");
            float hDz = Mathf.Abs(hSign.Position.z - hPost.Position.z);
            Assert.True(hDz + signHalfThick > postHalfWidth && hDz - signHalfThick >= minInnerFace,
                $"Gallery header_sign clips header_post (dz={hDz:F3})");
            Assert.Equal(180f, hSign.YawDegrees);
            Assert.Equal(lane.DisplayName, hSign.SignText);

            foreach (RoadClutterGallery.ExhibitLayout ex in lane.Exhibits)
            {
                var lPost = Assert.Single(ex.LabelPieces, p => p.PieceId == "label_post");
                var lSign = Assert.Single(ex.LabelPieces, p => p.PieceId == "label_sign");
                float lDz = Mathf.Abs(lSign.Position.z - lPost.Position.z);
                Assert.True(lDz + signHalfThick > postHalfWidth && lDz - signHalfThick >= minInnerFace,
                    $"Gallery label_sign for '{ex.Rule.Id}' clips label_post (dz={lDz:F3})");
                Assert.Equal(180f, lSign.YawDegrees);
                Assert.Equal(ex.ShortLabel, lSign.SignText);

                // Exhibit SignArm pieces spawn blank by default while gallery labels stay readable.
                foreach (var ep in ex.ExhibitPieces.Where(p => p.Prefab == "sign"))
                    Assert.Equal("", ep.SignText);
            }
        }
    }

    // --------------------------------------------------------- 6. Dev-Only Clutter Gallery Layout Math

    [Fact]
    public void ClutterGalleryGroupsEveryBuiltInRuleByPrimaryBiomeWithNonOverlappingStations()
    {
        ClutterPackSpec pack = RoadClutterCatalog.BuildBuiltInVanillaPack();
        Vector3 origin = new(100f, 35f, 200f);

        List<RoadClutterGallery.LaneLayout> lanes = RoadClutterGallery.BuildLayout(pack.Rules, origin);
        Assert.True(lanes.Count >= 8, $"Expected >= 8 lanes across 8 biomes with wrapping, got {lanes.Count}");
        Assert.Equal(8, lanes.Select(l => l.Biome).Distinct().Count());
        Assert.Contains(lanes, l => l.Biome == Heightmap.Biome.DeepNorth && l.DisplayName == "DEEP NORTH");
        Assert.Contains(lanes, l => l.Biome == Heightmap.Biome.Meadows && l.DisplayName == "MEADOWS 1");
        Assert.Contains(lanes, l => l.Biome == Heightmap.Biome.Meadows && l.DisplayName == "MEADOWS 2");
        Assert.All(lanes, l => Assert.InRange(l.Exhibits.Count, 1, RoadClutterGallery.MaxExhibitsPerLane));

        // Every built-in rule appears exactly once across all lanes, in its primary biome lane.
        var allExhibits = lanes.SelectMany(l => l.Exhibits).ToList();
        Assert.Equal(pack.Rules.Count, allExhibits.Count);
        Assert.Equal(pack.Rules.Count, allExhibits.Select(e => e.Rule.Id).Distinct(StringComparer.Ordinal).Count());

        // Layout is centered on origin and fits cleanly inside ±2 loaded Valheim zones (±160 m)!
        float expectedStartX = origin.x - (lanes.Count - 1) * RoadClutterGallery.LaneSpacingMeters * 0.5f;
        int maxLaneExhibits = lanes.Max(l => l.Exhibits.Count);
        float expectedStartZ = origin.z - (maxLaneExhibits * RoadClutterGallery.ExhibitSpacingMeters + RoadClutterGallery.FirstExhibitOffsetZ) * 0.5f;

        for (int l = 0; l < lanes.Count; l++)
        {
            RoadClutterGallery.LaneLayout lane = lanes[l];
            Assert.Equal(expectedStartX + l * RoadClutterGallery.LaneSpacingMeters, lane.CenterX, 3);
            Assert.Equal(expectedStartZ + RoadClutterGallery.HeaderOffsetZ - 4f, lane.StartZ, 3);
            Assert.True(Mathf.Abs(lane.CenterX - origin.x) + RoadClutterGallery.LaneStripHalfWidthMeters < 150f,
                $"Lane '{lane.DisplayName}' X={lane.CenterX} runs past ±2 loaded zones from origin.x={origin.x}");
            Assert.True(Mathf.Abs(lane.StartZ - origin.z) < 150f && Mathf.Abs(lane.EndZ - origin.z) < 150f,
                $"Lane '{lane.DisplayName}' Z=[{lane.StartZ}..{lane.EndZ}] runs past ±2 loaded zones from origin.z={origin.z}");
            Assert.Equal(2, lane.HeaderPieces.Count);
            Assert.All(lane.Exhibits, ex =>
            {
                Assert.Equal(lane.Biome, RoadClutterGallery.PrimaryBiomeOf(ex.Rule));
                Assert.True(ex.ExhibitPieces.Count >= ex.Rule.Pieces.Count,
                    $"Exhibit '{ex.Rule.Id}' should emit all mandatory + optional pieces");
                Assert.Equal(2, ex.LabelPieces.Count);
                Assert.DoesNotContain("vanilla.", ex.ShortLabel);
            });
        }

        // Verify zero horizontal AABB overlap between any two exhibits (both along-lane and across-lane!).
        for (int i = 0; i < allExhibits.Count; i++)
        {
            for (int j = i + 1; j < allExhibits.Count; j++)
            {
                var a = allExhibits[i];
                var b = allExhibits[j];
                bool overlapX = a.MinXZ.x < b.MaxXZ.x && b.MinXZ.x < a.MaxXZ.x;
                bool overlapZ = a.MinXZ.y < b.MaxXZ.y && b.MinXZ.y < a.MaxXZ.y;
                Assert.False(overlapX && overlapZ,
                    $"Gallery exhibits '{a.Rule.Id}' ([{a.MinXZ.x:F1}..{a.MaxXZ.x:F1}], [{a.MinXZ.y:F1}..{a.MaxXZ.y:F1}]) " +
                    $"and '{b.Rule.Id}' ([{b.MinXZ.x:F1}..{b.MaxXZ.x:F1}], [{b.MinXZ.y:F1}..{b.MaxXZ.y:F1}]) overlap!");
            }
        }

        // Biome filter returns only that biome's wrapped sub-lanes; pack filter returns only that pack's rules.
        List<RoadClutterGallery.LaneLayout> meadowsOnly = RoadClutterGallery.BuildLayout(pack.Rules, origin, biomeFilter: "meadows");
        Assert.True(meadowsOnly.Count >= 2);
        Assert.All(meadowsOnly, l =>
        {
            Assert.Equal(Heightmap.Biome.Meadows, l.Biome);
            Assert.InRange(l.Exhibits.Count, 1, RoadClutterGallery.MaxExhibitsPerLane);
        });
        Assert.True(meadowsOnly.Sum(l => l.Exhibits.Count) >= 10);

        List<RoadClutterGallery.LaneLayout> packOnly = RoadClutterGallery.BuildLayout(pack.Rules, origin, packFilter: RoadClutterCatalog.BuiltInPackGuid);
        Assert.Equal(pack.Rules.Count, packOnly.SelectMany(l => l.Exhibits).Count());
        Assert.Empty(RoadClutterGallery.BuildLayout(pack.Rules, origin, packFilter: "no.such.pack"));
    }
}

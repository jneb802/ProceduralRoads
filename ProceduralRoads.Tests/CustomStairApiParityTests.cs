using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using ProceduralRoads;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Parity and contract tests for <see cref="StairKitApi"/> v1 and <see cref="StairKitValidator"/>:
/// proves that all 3 built-in staircase kits (Wood, Stone, Black Marble) can be expressed cleanly
/// through the zero-dependency reflection API with full steps, cheek railings / stepped parapets,
/// mid &amp; top landings, piers / walls / cornices, and weathering while passing <see cref="BuriedPieces.Omit"/>
/// and <see cref="StairSupport.Holding(IReadOnlyList{StructurePiece}, Func{int, int, float})"/> (<see cref="SupportGraph"/>).
/// </summary>
public sealed class CustomStairApiParityTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithZdos().WithZoneSystem();

    public CustomStairApiParityTests(ITestOutputHelper output)
    {
        _output = output;
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        StairKitApi.ResetForTests();
        RoadRules.AmbientForTests = RoadRules.Plain;
    }

    public void Dispose()
    {
        StairKitApi.ResetForTests();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    // =========================================================================
    // Inline Parity Solvers Mirroring Built-In Wood, Stone & Black Marble Kits
    // =========================================================================

    private static float WeatherRoll(int seed, float u, float v, float y, uint role)
    {
        unchecked
        {
            uint h = (uint)seed ^ 0x5EEDu;
            h = Mix(h, (uint)Mathf.RoundToInt(u * 100f));
            h = Mix(h, (uint)Mathf.RoundToInt(v * 100f));
            h = Mix(h, (uint)Mathf.RoundToInt(y * 100f));
            h = Mix(h, role);
            return (h >> 8) / 16777216f;
        }
    }

    private static uint Mix(uint h, uint v)
    {
        unchecked
        {
            h ^= v + 0x9E3779B9u + (h << 6) + (h >> 2);
            h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
            return h;
        }
    }

    private static float PieceHealth(bool weathered, int seed, float u, float v, float y)
    {
        if (!weathered) return 1f;
        float roll = WeatherRoll(seed, u, v, y, 1u);
        return BridgeLayout.LocationHealth(roll);
    }

    private static float[] LaneOffsets(float deckWidth)
    {
        int lanes = Mathf.Max(1, Mathf.RoundToInt(deckWidth / StairLayout.PieceRun));
        var arr = new float[lanes];
        for (int k = 0; k < lanes; k++)
            arr[k] = (k + 0.5f - lanes * 0.5f) * StairLayout.PieceRun;
        return arr;
    }

    private static void EmitWoodCheekRailing(
        List<object> list,
        float u0,
        float u1,
        float yLow,
        bool isStair,
        float halfDeck,
        bool weathered,
        int ruinSeed,
        float stepRise)
    {
        float uMid = (u0 + u1) * 0.5f;
        foreach (int side in new[] { -1, 1 })
        {
            float vEdge = side * halfDeck;
            // Posts at each joint (never dropped by weathering so rails always stay supported).
            float postLowH = PieceHealth(weathered, ruinSeed, u0, vEdge, yLow + 0.5f);
            list.Add(new object[] { "wood_pole", u0, vEdge, yLow + 0.5f, 0f, 0f, 0f, StairKitApi.RoleRailingPost, postLowH });
            float yTop = isStair ? yLow + stepRise : yLow;
            float postHighH = PieceHealth(weathered, ruinSeed, u1, vEdge, yTop + 0.5f);
            list.Add(new object[] { "wood_pole", u1, vEdge, yTop + 0.5f, 0f, 0f, 0f, StairKitApi.RoleRailingPost, postHighH });

            for (int tier = 0; tier < 2; tier++)
            {
                float railY = yLow + tier * BridgeLayout.RailHeight;
                if (weathered && WeatherRoll(ruinSeed, uMid, vEdge, railY, 2u) < StairWear.RailLoss)
                    continue;
                float rh = PieceHealth(weathered, ruinSeed, uMid, vEdge, railY);
                if (isStair)
                {
                    // wood_beam_26 rises toward local +X -> localYaw = -90 deg rises toward +u.
                    list.Add(new object[] { "wood_beam_26", uMid, vEdge, railY, -90f, 0f, 0f, StairKitApi.RoleRail, rh });
                }
                else
                {
                    // wood_beam runs along local X -> localYaw = 90 deg runs along +u.
                    list.Add(new object[] { "wood_beam", uMid, vEdge, railY, 90f, 0f, 0f, StairKitApi.RoleRail, rh });
                }
            }
        }
    }

    /// <summary>
    /// Parity solver mirroring <see cref="StairKit.Wood"/>:
    /// <c>wood_stair</c> treads, <c>wood_floor</c> mid &amp; top landings, <c>wood_pole2</c> pier columns,
    /// and <c>wood_pole</c> + <c>wood_beam_26</c>/<c>wood_beam</c> cheek railings with deterministic weathering.
    /// </summary>
    private static object[] SolveParityWoodStair(float[] ctx, Func<float, float, float> groundAtUV)
    {
        int steps = Mathf.Max(1, Mathf.RoundToInt(ctx[StairKitApi.CtxStepCount]));
        float stepRun = ctx[StairKitApi.CtxStepRun];
        float stepRise = ctx[StairKitApi.CtxStepRise];
        float deckWidth = ctx[StairKitApi.CtxDeckWidth];
        float startY = ctx[StairKitApi.CtxStartHeight];
        bool weathered = ctx[StairKitApi.CtxWeathered] > 0.5f;
        int ruinSeed = StairKitApi.UnpackInt32(ctx[StairKitApi.CtxRuinSeedLo], ctx[StairKitApi.CtxRuinSeedHi]);
        bool hasLanding = ctx[StairKitApi.CtxHasLanding] > 0.5f;
        int landingStart = Mathf.RoundToInt(ctx[StairKitApi.CtxLandingStartStep]);
        float landingLen = ctx[StairKitApi.CtxLandingLength];
        bool hasTopLanding = ctx[StairKitApi.CtxHasTopLanding] > 0.5f;
        float topLandingLen = ctx[StairKitApi.CtxTopLandingLength];

        float[] lanes = LaneOffsets(deckWidth);
        float halfDeck = deckWidth * 0.5f;
        var list = new List<object>();

        void EmitWoodColumns(float uCenter, float undersideY)
        {
            foreach (float v in lanes)
            {
                float g = groundAtUV(uCenter, v);
                if (float.IsNaN(g)) g = undersideY - 4f;
                // Sink a column of wood_pole2 (2 m tall, centered origin) from underside down past ground.
                for (float top = undersideY; top > g - 0.5f; top -= 2f)
                {
                    float cy = top - 1f;
                    float h = PieceHealth(weathered, ruinSeed, uCenter, v, cy);
                    list.Add(new object[] { "wood_pole2", uCenter, v, cy, 0f, 0f, 0f, StairKitApi.RoleSupport, h });
                }
            }
        }

        void EmitLandingRows(ref float uCur, float surfaceY, float length)
        {
            int rows = Mathf.Max(1, Mathf.RoundToInt(length / stepRun));
            for (int r = 0; r < rows; r++)
            {
                float u0 = uCur;
                float uMid = u0 + stepRun * 0.5f;
                float u1 = u0 + stepRun;
                foreach (float v in lanes)
                {
                    float h = PieceHealth(weathered, ruinSeed, uMid, v, surfaceY);
                    list.Add(new object[] { "wood_floor", uMid, v, surfaceY, 0f, 0f, 0f, StairKitApi.RoleLanding, h });
                }
                EmitWoodColumns(uMid, surfaceY);
                EmitWoodCheekRailing(list, u0, u1, surfaceY, isStair: false, halfDeck, weathered, ruinSeed, stepRise);
                uCur = u1;
            }
        }

        float u = 0f;
        float curY = startY;
        for (int s = 0; s < steps; s++)
        {
            if (hasLanding && s == landingStart && landingLen > 0.1f)
                EmitLandingRows(ref u, curY, landingLen);

            float u0 = u;
            float uMid = u0 + stepRun * 0.5f;
            float u1 = u0 + stepRun;
            foreach (float v in lanes)
            {
                float h = PieceHealth(weathered, ruinSeed, uMid, v, curY);
                // Valheim stairs climb UP toward local -Z -> localYaw = 180 deg climbs toward +u.
                list.Add(new object[] { "wood_stair", uMid, v, curY, 180f, 0f, 0f, StairKitApi.RoleStep, h });
            }
            EmitWoodColumns(uMid, curY);
            EmitWoodCheekRailing(list, u0, u1, curY, isStair: true, halfDeck, weathered, ruinSeed, stepRise);
            u = u1;
            curY += stepRise;
        }

        if (hasTopLanding && topLandingLen > 0.1f)
            EmitLandingRows(ref u, curY, topLandingLen);

        return list.ToArray();
    }

    /// <summary>
    /// Parity solver mirroring <see cref="StairKit.Stone"/>:
    /// <c>stone_stair</c> treads, <c>stone_floor_2x2</c> landings (placed at <c>y = surface - 0.5f</c>),
    /// running-bond <c>stone_wall_2x1</c> masonry support walls down to ground (plus <c>stone_wall_1x1</c> headers),
    /// and wooden cheek railings (<c>wood_pole</c> + <c>wood_beam_26</c>/<c>wood_beam</c>) with deterministic weathering.
    /// </summary>
    private static object[] SolveParityStoneStair(float[] ctx, Func<float, float, float> groundAtUV)
    {
        int steps = Mathf.Max(1, Mathf.RoundToInt(ctx[StairKitApi.CtxStepCount]));
        float stepRun = ctx[StairKitApi.CtxStepRun];
        float stepRise = ctx[StairKitApi.CtxStepRise];
        float deckWidth = ctx[StairKitApi.CtxDeckWidth];
        float startY = ctx[StairKitApi.CtxStartHeight];
        bool weathered = ctx[StairKitApi.CtxWeathered] > 0.5f;
        int ruinSeed = StairKitApi.UnpackInt32(ctx[StairKitApi.CtxRuinSeedLo], ctx[StairKitApi.CtxRuinSeedHi]);
        bool hasLanding = ctx[StairKitApi.CtxHasLanding] > 0.5f;
        int landingStart = Mathf.RoundToInt(ctx[StairKitApi.CtxLandingStartStep]);
        float landingLen = ctx[StairKitApi.CtxLandingLength];
        bool hasTopLanding = ctx[StairKitApi.CtxHasTopLanding] > 0.5f;
        float topLandingLen = ctx[StairKitApi.CtxTopLandingLength];

        float[] lanes = LaneOffsets(deckWidth);
        float halfDeck = deckWidth * 0.5f;
        var list = new List<object>();

        void EmitStoneUnderSupport(float uCenter, float undersideY)
        {
            // Place transverse stone_wall_2x1 courses under each lane (long axis along v -> localYaw = 0 deg),
            // stacking down in 1 m courses until firmly embedded into terrain so every stone_stair & stone_floor_2x2
            // rests directly on grounded masonry with high SupportGraph margin.
            foreach (float v in lanes)
            {
                float gLow = Mathf.Min(
                    Mathf.Min(groundAtUV(uCenter, v - 0.8f), groundAtUV(uCenter, v + 0.8f)),
                    Mathf.Min(groundAtUV(uCenter - 0.5f, v), groundAtUV(uCenter + 0.5f, v)));
                if (float.IsNaN(gLow)) gLow = undersideY - 3f;
                int maxCourses = 12;
                float top = undersideY;
                for (int c = 0; c < maxCourses && top > gLow - 0.35f; c++)
                {
                    float cy = top - 0.5f;
                    float h = PieceHealth(weathered, ruinSeed, uCenter, v, cy);
                    // Two longitudinal ribs along u (localYaw = 90 deg, 2x1x1) under each lane ensure full 2 m x 2 m contact.
                    list.Add(new object[] { "stone_wall_2x1", uCenter, v - 0.5f, cy, 90f, 0f, 0f, StairKitApi.RoleSupport, h });
                    list.Add(new object[] { "stone_wall_2x1", uCenter, v + 0.5f, cy, 90f, 0f, 0f, StairKitApi.RoleSupport, h });
                    top -= 1f;
                }
            }
        }

        void EmitLandingRows(ref float uCur, float surfaceY, float length)
        {
            int rows = Mathf.Max(1, Mathf.RoundToInt(length / stepRun));
            for (int r = 0; r < rows; r++)
            {
                float u0 = uCur;
                float uMid = u0 + stepRun * 0.5f;
                float u1 = u0 + stepRun;
                float slabY = surfaceY - 0.5f; // stone_floor_2x2 maxY = +0.5 -> origin at surface - 0.5
                foreach (float v in lanes)
                {
                    float h = PieceHealth(weathered, ruinSeed, uMid, v, slabY);
                    list.Add(new object[] { "stone_floor_2x2", uMid, v, slabY, 0f, 0f, 0f, StairKitApi.RoleLanding, h });
                }
                EmitStoneUnderSupport(uMid, surfaceY - 1f);
                EmitWoodCheekRailing(list, u0, u1, surfaceY, isStair: false, halfDeck, weathered, ruinSeed, stepRise);
                uCur = u1;
            }
        }

        float u = 0f;
        float curY = startY;
        for (int s = 0; s < steps; s++)
        {
            if (hasLanding && s == landingStart && landingLen > 0.1f)
                EmitLandingRows(ref u, curY, landingLen);

            float u0 = u;
            float uMid = u0 + stepRun * 0.5f;
            float u1 = u0 + stepRun;
            foreach (float v in lanes)
            {
                float h = PieceHealth(weathered, ruinSeed, uMid, v, curY);
                list.Add(new object[] { "stone_stair", uMid, v, curY, 180f, 0f, 0f, StairKitApi.RoleStep, h });
            }
            EmitStoneUnderSupport(uMid, curY);
            EmitWoodCheekRailing(list, u0, u1, curY, isStair: true, halfDeck, weathered, ruinSeed, stepRise);
            u = u1;
            curY += stepRise;
        }

        if (hasTopLanding && topLandingLen > 0.1f)
            EmitLandingRows(ref u, curY, topLandingLen);

        return list.ToArray();
    }

    /// <summary>
    /// Parity solver mirroring <see cref="StairKit.BlackMarble"/>:
    /// <c>blackmarble_stair</c> treads, <c>blackmarble_floor</c> landings (<c>y = surface - 0.5f</c>),
    /// <c>blackmarble_2x1x1</c> masonry courses &amp; stepped <c>blackmarble_out_1</c> cornices / straight piers,
    /// and stepped <c>blackmarble_base_1</c> + <c>blackmarble_1x1</c> cap + <c>blackmarble_2x1x1</c> cheek parapets
    /// with deterministic weathering.
    /// </summary>
    private static object[] SolveParityBlackMarbleStair(float[] ctx, Func<float, float, float> groundAtUV)
    {
        int steps = Mathf.Max(1, Mathf.RoundToInt(ctx[StairKitApi.CtxStepCount]));
        float stepRun = ctx[StairKitApi.CtxStepRun];
        float stepRise = ctx[StairKitApi.CtxStepRise];
        float deckWidth = ctx[StairKitApi.CtxDeckWidth];
        float startY = ctx[StairKitApi.CtxStartHeight];
        bool weathered = ctx[StairKitApi.CtxWeathered] > 0.5f;
        int ruinSeed = StairKitApi.UnpackInt32(ctx[StairKitApi.CtxRuinSeedLo], ctx[StairKitApi.CtxRuinSeedHi]);
        bool hasLanding = ctx[StairKitApi.CtxHasLanding] > 0.5f;
        int landingStart = Mathf.RoundToInt(ctx[StairKitApi.CtxLandingStartStep]);
        float landingLen = ctx[StairKitApi.CtxLandingLength];
        bool hasTopLanding = ctx[StairKitApi.CtxHasTopLanding] > 0.5f;
        float topLandingLen = ctx[StairKitApi.CtxTopLandingLength];

        float[] lanes = LaneOffsets(deckWidth);
        float halfDeck = deckWidth * 0.5f;
        var list = new List<object>();

        void EmitMarbleUnderSupport(float uCenter, float undersideY)
        {
            foreach (float v in lanes)
            {
                float gLow = Mathf.Min(
                    Mathf.Min(groundAtUV(uCenter, v - 0.8f), groundAtUV(uCenter, v + 0.8f)),
                    Mathf.Min(groundAtUV(uCenter - 0.5f, v), groundAtUV(uCenter + 0.5f, v)));
                if (float.IsNaN(gLow)) gLow = undersideY - 4f;
                float top = undersideY;
                for (int c = 0; c < 18 && top > gLow - 0.35f; c++)
                {
                    float cy = top - 0.5f;
                    float h = PieceHealth(weathered, ruinSeed, uCenter, v, cy);
                    list.Add(new object[] { "blackmarble_2x1x1", uCenter, v - 0.5f, cy, 90f, 0f, 0f, StairKitApi.RoleSupport, h });
                    list.Add(new object[] { "blackmarble_2x1x1", uCenter, v + 0.5f, cy, 90f, 0f, 0f, StairKitApi.RoleSupport, h });
                    top -= 1f;
                }
            }
        }

        void EmitMarbleParapet(float u0, float u1, float yBase, bool isStair, bool emitCap)
        {
            float uMid = (u0 + u1) * 0.5f;
            foreach (int side in new[] { -1, 1 })
            {
                float vStrip = side * (halfDeck + 0.5f);
                // Parapet support courses down to ground so parapet blocks always hold up in SupportGraph.
                float gStrip = groundAtUV(uMid, vStrip);
                if (float.IsNaN(gStrip)) gStrip = yBase - 4f;
                float suppTop = isStair ? yBase : yBase - 1f;
                for (int c = 0; c < 18 && suppTop > gStrip - 0.35f; c++)
                {
                    float cy = suppTop - 0.5f;
                    float sh = PieceHealth(weathered, ruinSeed, uMid, vStrip, cy);
                    list.Add(new object[] { "blackmarble_2x1x1", uMid, vStrip, cy, 90f, 0f, 0f, StairKitApi.RoleParapetSupport, sh });
                    suppTop -= 1f;
                }

                if (isStair)
                {
                    // blackmarble_base_1 slopes down toward local +X -> localYaw = +90 deg slopes down toward -u.
                    float slopeY = yBase + 1f;
                    bool dropSlope = weathered && !emitCap && WeatherRoll(ruinSeed, uMid, vStrip, slopeY, 2u) < StairWear.RailLoss;
                    if (!dropSlope)
                    {
                        float ph = PieceHealth(weathered, ruinSeed, uMid, vStrip, slopeY);
                        list.Add(new object[] { "blackmarble_base_1", uMid, vStrip, slopeY, 90f, 0f, 0f, StairKitApi.RoleParapet, ph });
                    }
                    if (emitCap)
                    {
                        float capU = u1 + 0.5f;
                        float capY = yBase + stepRise + 0.5f;
                        bool dropCap = weathered && WeatherRoll(ruinSeed, capU, vStrip, capY, 2u) < StairWear.RailLoss;
                        if (!dropCap)
                        {
                            float ch = PieceHealth(weathered, ruinSeed, capU, vStrip, capY);
                            list.Add(new object[] { "blackmarble_1x1", capU, vStrip, capY, 90f, 0f, 0f, StairKitApi.RoleParapet, ch });
                        }
                    }
                }
                else
                {
                    // Level parapet beside landing: lower course flush with floor underside + upper parapet course.
                    float lowerY = yBase - 0.5f;
                    float lh = PieceHealth(weathered, ruinSeed, uMid, vStrip, lowerY);
                    list.Add(new object[] { "blackmarble_2x1x1", uMid, vStrip, lowerY, 90f, 0f, 0f, StairKitApi.RoleParapetSupport, lh });

                    float upperY = yBase + 0.5f;
                    if (!weathered || WeatherRoll(ruinSeed, uMid, vStrip, upperY, 2u) >= StairWear.RailLoss)
                    {
                        float uh = PieceHealth(weathered, ruinSeed, uMid, vStrip, upperY);
                        list.Add(new object[] { "blackmarble_2x1x1", uMid, vStrip, upperY, 90f, 0f, 0f, StairKitApi.RoleParapet, uh });
                    }
                }
            }
        }

        void EmitLandingRows(ref float uCur, float surfaceY, float length)
        {
            int rows = Mathf.Max(1, Mathf.RoundToInt(length / stepRun));
            for (int r = 0; r < rows; r++)
            {
                float u0 = uCur;
                float uMid = u0 + stepRun * 0.5f;
                float u1 = u0 + stepRun;
                float slabY = surfaceY - 0.5f;
                foreach (float v in lanes)
                {
                    float h = PieceHealth(weathered, ruinSeed, uMid, v, slabY);
                    list.Add(new object[] { "blackmarble_floor", uMid, v, slabY, 0f, 0f, 0f, StairKitApi.RoleLanding, h });
                }
                EmitMarbleUnderSupport(uMid, surfaceY - 1f);
                EmitMarbleParapet(u0, u1, surfaceY, isStair: false, emitCap: false);
                uCur = u1;
            }
        }

        float u = 0f;
        float curY = startY;
        for (int s = 0; s < steps; s++)
        {
            if (hasLanding && s == landingStart && landingLen > 0.1f)
                EmitLandingRows(ref u, curY, landingLen);

            float u0 = u;
            float uMid = u0 + stepRun * 0.5f;
            float u1 = u0 + stepRun;
            foreach (float v in lanes)
            {
                float h = PieceHealth(weathered, ruinSeed, uMid, v, curY);
                list.Add(new object[] { "blackmarble_stair", uMid, v, curY, 180f, 0f, 0f, StairKitApi.RoleStep, h });
            }
            EmitMarbleUnderSupport(uMid, curY);
            bool nextIsLanding = (hasLanding && s + 1 == landingStart) || (hasTopLanding && s == steps - 1);
            EmitMarbleParapet(u0, u1, curY, isStair: true, emitCap: !nextIsLanding && s == steps - 1);
            u = u1;
            curY += stepRise;
        }

        if (hasTopLanding && topLandingLen > 0.1f)
            EmitLandingRows(ref u, curY, topLandingLen);

        return list.ToArray();
    }

    // =========================================================================
    // 1. Full Suite Validation for All 3 Built-In Parity Kits (Wood, Stone, Black Marble)
    // =========================================================================

    [Theory]
    [InlineData("parity_wood_stair", "Meadows", 16f)]
    [InlineData("parity_stone_stair", "BlackForest,Mountain,Plains", 14f)]
    [InlineData("parity_blackmarble_stair", "Mistlands", 20f)]
    public void BuiltInParityKitPassesFullSixScenarioValidationSuite(string kitId, string biomes, float maxPier)
    {
        Func<float[], Func<float, float, float>, object[]> solver = kitId switch
        {
            "parity_wood_stair" => SolveParityWoodStair,
            "parity_stone_stair" => SolveParityStoneStair,
            _ => SolveParityBlackMarbleStair,
        };

        Assert.True(StairKitApi.RegisterKit(kitId, biomes, 1f, 60f, maxPier, 1f, solver));

        StairKitValidator.SuiteReport suite = StairKitValidator.ValidateSuite(kitId);
        foreach (string line in suite.TableLines)
            _output.WriteLine(line);

        Assert.True(suite.AllPassed, string.Join("\n", suite.TableLines));
        Assert.Equal(6, suite.Scenarios.Count);
        Assert.Equal(0, suite.FailedCount);

        foreach (StairKitValidator.ValidationReport rep in suite.Scenarios)
        {
            Assert.True(rep.Passed, $"{kitId}/{rep.ScenarioName}: {rep.Error}");
            Assert.True(rep.StepPieceCount > 0, $"{kitId}/{rep.ScenarioName}: expected StairStep pieces");
            Assert.True(rep.RailingPieceCount > 0, $"{kitId}/{rep.ScenarioName}: expected cheek railings/parapets");
            Assert.Equal(0, rep.FailingCount);
            Assert.Equal(0, rep.TreadGapCount);
            Assert.Equal(0, rep.OverheadIntrusionCount);
            Assert.Equal(0, rep.CorridorIntrusionCount);
            Assert.Equal(0, rep.SurfaceLipWarningCount);
            Assert.Equal(0, rep.UnmeasuredStructuralCount);
        }

        // Verify mid-landing scenarios actually produced landing pieces.
        StairKitValidator.ValidationReport steep = suite.Scenarios.Single(s => s.ScenarioName == "steep");
        StairKitValidator.ValidationReport tall = suite.Scenarios.Single(s => s.ScenarioName == "tall");
        Assert.True(steep.LandingPieceCount > 0, $"{kitId}/steep should include landing pieces");
        Assert.True(tall.LandingPieceCount > 0, $"{kitId}/tall should include landing pieces");
    }

    // =========================================================================
    // 2. Direct Parity Against Built-In StairKit.Wood / Stone / BlackMarble Dress()
    // =========================================================================

    [Theory]
    [InlineData("wooden", "parity_wood_stair", Heightmap.Biome.Meadows, 4, false, false)]
    [InlineData("stone", "parity_stone_stair", Heightmap.Biome.BlackForest, 10, true, false)]
    [InlineData("stone", "parity_stone_stair", Heightmap.Biome.Mountain, 8, false, true)]
    [InlineData("blackmarble", "parity_blackmarble_stair", Heightmap.Biome.Mistlands, 12, true, false)]
    [InlineData("blackmarble", "parity_blackmarble_stair", Heightmap.Biome.Mistlands, 8, false, true)]
    public void CustomParityKitMatchesBuiltInWalkableStepsLandingsRailingsAndSupport(
        string builtInName, string customId, Heightmap.Biome biome, int steps, bool withMidLanding, bool weathered)
    {
        StairKit builtIn = StairKit.Named(builtInName)!;
        float startY = 40f;
        float runLen = steps * StairLayout.PieceRun + (withMidLanding ? StairLayout.PieceRun : 0f) + StairLayout.PieceRun;
        float rise = steps * StairLayout.PieceRise;

        // Sloped hillside hugging the flight with a cross-grade so supports and burial are exercised.
        float Ground(float x, float z)
        {
            float t = Mathf.Clamp01(z / runLen);
            float baseH = startY + rise * t - 1.2f * Mathf.Sin(t * Mathf.PI);
            float cross = Mathf.Clamp(x * 0.2f, -1.5f, 1.5f);
            return baseH + cross;
        }
        Func<int, int, float> finished = (x, z) => Ground(x, z);

        // Compose a real StairRun via StairLayout.Composed.
        var comp = new StairLayout.Composed(new Vector2(0f, 0f), startY, 0f, StairWidth.TwoStairsMetres);
        if (withMidLanding)
        {
            int firstHalf = steps / 2;
            comp.Stairs(firstHalf).Floors(1).Stairs(steps - firstHalf).Floors(1);
        }
        else
        {
            comp.Stairs(steps).Floors(1);
        }
        StairPlan plan = comp.Lay(builtIn, Ground);
        StairRun run = StairRun.FromPlan(comp.Foot, comp.Edge, StairWidth.TwoStairsMetres, plan, builtIn);

        // Dress with built-in kit first (zero custom kits registered).
        var builtInShortfall = new StairSupport.Shortfall();
        List<StructurePiece> builtInPieces = builtIn.Dress(run, Ground, finished, weathered, builtInShortfall, biomeAt: (_, _) => biome);
        Assert.NotEmpty(builtInPieces);
        Assert.Empty(builtInShortfall.Falling);

        // Register the matching custom parity solver and dress the EXACT same StairRun through StairKit.Dress!
        Func<float[], Func<float, float, float>, object[]> solver = customId switch
        {
            "parity_wood_stair" => SolveParityWoodStair,
            "parity_stone_stair" => SolveParityStoneStair,
            _ => SolveParityBlackMarbleStair,
        };
        Assert.True(StairKitApi.RegisterKit(customId, biome.ToString(), 1f, 60f, 20f, 1f, solver));

        var customShortfall = new StairSupport.Shortfall();
        List<StructurePiece> customPieces = builtIn.Dress(run, Ground, finished, weathered, customShortfall, biomeAt: (_, _) => biome);
        Assert.NotEmpty(customPieces);
        Assert.Empty(customShortfall.Falling);

        // Verify parity: exact same number of walked stair steps, landings, railings present, and 100% SupportGraph PASS!
        int builtInSteps = builtInPieces.Count(p => p.Kind == StructurePieceKind.StairStep);
        int customSteps = customPieces.Count(p => p.Kind == StructurePieceKind.StairStep);
        Assert.Equal(builtInSteps, customSteps);

        int builtInFloors = builtInPieces.Count(p => p.Kind == StructurePieceKind.StairFloor);
        int customFloors = customPieces.Count(p => p.Kind == StructurePieceKind.StairFloor);
        Assert.Equal(builtInFloors, customFloors);

        Assert.True(customPieces.Any(p => p.Railing), $"{customId} should emit cheek railings/parapets");
        Assert.True(customPieces.Any(p => p.Kind == StructurePieceKind.StairSupport), $"{customId} should emit under-stair supports");

        // Verify weathered health clamping vs intact health = 1.0f.
        if (weathered)
            Assert.True(customPieces.Any(p => p.HealthFraction < 0.99f && p.HealthFraction >= 0.05f), "weathered pieces should have worn health");
        else
            Assert.All(customPieces, p => Assert.Equal(1f, p.HealthFraction));

        // Verify SupportGraph passes every single measured piece in customPieces!
        List<ViaductSupport.Held> held = StairSupport.Holding(customPieces, finished);
        var falling = held.Where(h => h.Falls && !h.ThroughUnread).ToList();
        Assert.True(falling.Count == 0,
            $"{customId} has {falling.Count} failing piece(s): " + string.Join(", ", falling.Select(f => $"{f.Piece.Prefab}@{f.Piece.Position}({f.Share:F2})")));
    }

    // =========================================================================
    // 3. Zero-Dependency Reflection API, Pull Discovery & Pricer Contract Tests
    // =========================================================================

    [AttributeUsage(AttributeTargets.Class)]
    private sealed class ProceduralRoadsStairKitAttribute : Attribute { }

    [ProceduralRoadsStairKit]
    private static class DiscoveredAttributeStairKit
    {
        public static bool TryDescribeStairKit(
            out string id, out string biomesCsv, out float minRise, out float maxRise, out float maxPierHeight, out float weight)
        {
            id = "discovered_attr_stair";
            biomesCsv = "Plains,Mountain";
            minRise = 2f;
            maxRise = 40f;
            maxPierHeight = 18f;
            weight = 1.5f;
            return true;
        }

        public static bool TryPriceStairKit(float[] ctx, out float priceMultiplier)
        {
            priceMultiplier = ctx[StairKitApi.CtxTotalRise] >= 6f ? 0.8f : 1.2f;
            return true;
        }

        public static bool TrySolveStairKit(float[] ctx, Func<float, float, float> groundAtUV, out object[] pieces)
        {
            pieces = SolveParityStoneStair(ctx, groundAtUV);
            return pieces.Length > 0;
        }
    }

    private static class DiscoveredDuckTypedStairKit
    {
        public static bool TryDescribeStairKit(
            out string id, out string biomesCsv, out float minRise, out float maxRise, out float maxPierHeight, out float weight)
        {
            id = "discovered_duck_stair";
            biomesCsv = "Swamp";
            minRise = 1f;
            maxRise = 24f;
            maxPierHeight = 16f;
            weight = 1.0f;
            return true;
        }

        public static bool TrySolveStairKit(float[] ctx, Func<float, float, float> groundAtUV, out object[] pieces)
        {
            pieces = SolveParityWoodStair(ctx, groundAtUV);
            return pieces.Length > 0;
        }
    }

    [Fact]
    public void ReflectionPushAndPullDiscoveryAndPricerWorkWithZeroCompileDependency()
    {
        // Resolve StairKitApi purely via reflection (matching external mod pattern).
        Type? api = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("ProceduralRoads.StairKitApi", throwOnError: false))
            .FirstOrDefault(t => t != null);
        Assert.NotNull(api);

        int ver = (int)api!.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static)!.GetRawConstantValue()!;
        Assert.Equal(1, ver);

        // Push registration via reflection (unique method names, no AmbiguousMatchException).
        MethodInfo register = api.GetMethod("RegisterKitWithPricer", BindingFlags.Public | BindingFlags.Static)!;
        MethodInfo listKits = api.GetMethod("ListKits", BindingFlags.Public | BindingFlags.Static)!;
        MethodInfo setPricer = api.GetMethod("SetKitPricer", BindingFlags.Public | BindingFlags.Static)!;
        MethodInfo unregister = api.GetMethod("UnregisterKit", BindingFlags.Public | BindingFlags.Static)!;
        MethodInfo discoverAsm = api.GetMethod("DiscoverFromAssembly", BindingFlags.Public | BindingFlags.Static)!;

        Func<float[], Func<float, float, float>, object[]> solver = SolveParityStoneStair;
        Func<float[], float> pricer = ctx => ctx[StairKitApi.CtxTotalRise] >= 4f ? 0.75f : float.NaN;

        Assert.Equal(true, register.Invoke(null, new object[] { "reflected_stone", "BlackForest", 1f, 30f, 16f, 1.0f, solver, pricer }));
        Assert.Contains("reflected_stone", (string[])listKits.Invoke(null, null)!);

        // Pull discovery from this test assembly finds both [ProceduralRoadsStairKit] and duck-typed kits.
        int discovered = (int)discoverAsm.Invoke(null, new object[] { typeof(CustomStairApiParityTests).Assembly })!;
        Assert.True(discovered >= 2);
        string[] ids = (string[])listKits.Invoke(null, null)!;
        Assert.Contains("discovered_attr_stair", ids);
        Assert.Contains("discovered_duck_stair", ids);

        // Pricing hook modulates price when matched and declines when NaN/<=0.
        float[] ctxTall = StairKitApi.BuildContext(
            16f, 8f, 8, 2f, 1f, 4f, 40f, 48f, Heightmap.Biome.Plains, false, 10, 20, false, false, 18f,
            false, -1, 0f, false, 0f, new Vector2(0f, 0f), 0f, 2f);
        Assert.Equal(0.8f, StairKitApi.RoutingPriceMultiplier(ctxTall, Heightmap.Biome.Plains), 3);

        // Replacing pricer with null restores default 1.0x.
        Assert.Equal(true, setPricer.Invoke(null, new object?[] { "discovered_attr_stair", null }));
        Assert.Equal(1f, StairKitApi.RoutingPriceMultiplier(ctxTall, Heightmap.Biome.Plains), 3);

        Assert.Equal(true, unregister.Invoke(null, new object[] { "reflected_stone" }));
        Assert.DoesNotContain("reflected_stone", (string[])listKits.Invoke(null, null)!);
    }

    // =========================================================================
    // 4. Piece Encodings, EvaluateSupport, Fallbacks, Persistence & 9-Material Check
    // =========================================================================

    [Fact]
    public void AllThreePieceRecordEncodingsAndEvaluateSupportAndBurialWork()
    {
        float[] ctx = StairKitApi.BuildContext(
            4f, 2f, 2, 2f, 1f, 4f, 40f, 42f, Heightmap.Biome.BlackForest, false, 123, 456, false, false, 16f,
            false, -1, 0f, false, 0f, new Vector2(10f, 20f), 90f, 1f);
        Func<float, float, float> ground = (u, _) => 40f + u * 0.5f;

        // Mix all three zero-dependency encodings: object[], ValueTuple, and semicolon string!
        object[] pieces =
        {
            new object[] { "stone_stair", 1f, -1f, 40f, 180f, 0f, 0f, StairKitApi.RoleStep, 1f, 1f },
            ("stone_stair", 1f, 1f, 40f, 180f, 0f, 0f, StairKitApi.RoleStep, 1f),
            "stone_stair;3.0;-1.0;41.0;180;0;0;1;1",
            "stone_stair;3.0;1.0;41.0;180;0;0;1;1",
            // Intentionally deeply buried stone block that BuriedPieces.Omit will prune cleanly:
            new object[] { "stone_wall_2x1", 1f, 0f, 34f, 0f, 0f, 0f, StairKitApi.RoleSupport, 1f },
        };

        float[] scores = StairKitApi.EvaluateSupport(pieces, ctx, ground, out int[] statuses, out string? error, omitBuried: true);
        Assert.Null(error);
        Assert.Equal(pieces.Length, scores.Length);
        Assert.Equal(pieces.Length, statuses.Length);

        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(StairKitApi.SupportStatusHeld, statuses[i]);
            Assert.True(scores[i] >= 1f, $"step[{i}] share={scores[i]}");
        }
        Assert.Equal(StairKitApi.SupportStatusBuriedPruned, statuses[4]);
        Assert.True(StairKitApi.IsPieceBuried("stone_wall_2x1", 1f, 0f, 34f, 0f, ctx, ground));
        Assert.False(StairKitApi.IsPieceBuried("stone_stair", 1f, -1f, 40f, 180f, ctx, ground));

        // Verify 9-material vanilla catalog (Ashlands Ashstone & Deep North Timberwood).
        Assert.True(StairKitApi.IsPrefabMeasured("Piece_grausten_floor_2x2"));
        Assert.True(StairKitApi.IsPrefabMeasured("Ashland_Stair"));
        Assert.True(StairKitApi.IsPrefabMeasured("stave_pole_4m"));
        Assert.True(StairKitApi.IsPrefabMeasured("stave_beam_2m"));
        Assert.Equal(6, StairKitApi.GetPrefabBounds("stone_stair").Length);
    }

    [Fact]
    public void FailingOrThrowingCustomKitFallsThroughToNextValidKitOrBuiltIn()
    {
        var comp = new StairLayout.Composed(new Vector2(0f, 0f), 40f, 0f, StairWidth.TwoStairsMetres);
        comp.Stairs(4).Floors(1);
        Func<float, float, float> ground = (_, z) => 40f + Mathf.Clamp(z, 0f, 8f) * 0.5f;
        StairPlan plan = comp.Lay(StairKit.Stone, ground);
        StairRun run = StairRun.FromPlan(comp.Foot, comp.Edge, StairWidth.TwoStairsMetres, plan, StairKit.Stone);
        Func<int, int, float> finished = (x, z) => ground(x, z);

        // Register a throwing kit (weight 1000) and a floating/collapsing kit (weight 500): must fall back to built-in Stone!
        Assert.True(StairKitApi.RegisterKit("bad_throw", "All", 1f, 40f, 20f, 1000f, (_, _) => throw new InvalidOperationException("boom")));
        Assert.True(StairKitApi.RegisterKit("bad_float", "All", 1f, 40f, 20f, 500f, (_, _) => new object[]
        {
            new object[] { "stone_stair", 1f, 0f, 80f, 180f, 0f, 0f, StairKitApi.RoleStep, 1f },
        }));

        List<StructurePiece> fallback = StairKit.Stone.Dress(run, ground, finished, weathered: false, biomeAt: (_, _) => Heightmap.Biome.BlackForest);
        Assert.NotEmpty(fallback);
        Assert.True(fallback.All(p => p.Position.y < 60f), "should have fallen back cleanly to built-in Stone");

        // Now add a valid custom kit: even with lower weight than bad_throw, fallthrough must select it!
        Assert.True(StairKitApi.RegisterKit("good_custom", "All", 1f, 40f, 20f, 1f, SolveParityBlackMarbleStair));
        List<StructurePiece> chosen = StairKit.Stone.Dress(run, ground, finished, weathered: false, biomeAt: (_, _) => Heightmap.Biome.BlackForest);
        Assert.NotEmpty(chosen);
        Assert.Contains(chosen, p => p.Prefab == "blackmarble_stair");
    }

    [Fact]
    public void CustomStairKitKindAndPersistenceRoundTripPreserveExistingAndReservedIds()
    {
        Assert.Equal(StairKit.Kind.Stone, StairKit.Stone.KitKind);
        Assert.Equal(StairKit.Kind.BlackMarble, StairKit.BlackMarble.KitKind);
        Assert.Equal(StairKit.Kind.DvergrWood, StairKit.DvergrWood.KitKind);
        Assert.Equal(StairKit.Kind.Wood, StairKit.Wood.KitKind);
        Assert.Equal(StairKit.Kind.Custom, StairKit.Custom.KitKind);
        Assert.Equal(7, StairKit.Custom.Number);
        Assert.Same(StairKit.Custom, StairKit.Numbered(7));
        Assert.Same(StairKit.Custom, StairKit.Named("custom"));

        // Reserved record numbers & names must remain unknown (UnreadRecordTests invariant).
        Assert.Null(StairKit.Numbered(3));
        Assert.Null(StairKit.Named("wood"));
        Assert.Null(StairKit.Numbered(6));
        Assert.Null(StairKit.Named("blackmarbleparapet"));

        // Full persistence round-trip for StairRun + BuiltStairs with StairKit.Custom.
        RoadNetworkPersistence.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        BuiltStairs.Reset();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.CommitLevelled(new[] { new Vector2(0, 0), new Vector2(8, 0) }, new[] { 40f, 40f }, 4f);
        RoadSpatialGrid.FinalizeRoadNetwork();

        var run = new StairRun { From = new Vector2(0, 0), To = new Vector2(0, 2), Width = 4f, Kit = StairKit.Custom };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(0, 40, 1), YawDegrees = 180f });
        StairStructures.Add(run);
        Assert.NotNull(BuiltStairs.Keep(run, StairKit.Custom, run.Pieces, world: null, TestRecord.Current));

        byte[] runsBytes = StairStructures.Serialize();
        byte[] builtBytes = BuiltStairs.Serialize();
        StairStructures.Reset();
        BuiltStairs.Reset();

        StairStructures.Load(runsBytes);
        BuiltStairs.Load(builtBytes);
        Assert.Same(StairKit.Custom, Assert.Single(StairStructures.Runs).Kit);
        Assert.Same(StairKit.Custom, Assert.Single(BuiltStairs.Sites).Kit);
    }

    [Fact]
    public void ValidatorCatchesTreadGapOverheadIntrusionAndCollapsingStair()
    {
        // Kit with missing mid-flight tread + overhead beam blocking headroom at y = walk + 1.0 m.
        Assert.True(StairKitApi.RegisterKit("broken_stair", "All", 1f, 40f, 20f, 1f, (ctx, _) =>
        {
            float y0 = ctx[StairKitApi.CtxStartHeight];
            return new object[]
            {
                new object[] { "stone_stair", 1f, -1f, y0, 180f, 0f, 0f, StairKitApi.RoleStep, 1f },
                new object[] { "stone_stair", 1f,  1f, y0, 180f, 0f, 0f, StairKitApi.RoleStep, 1f },
                // Skip step 1 (u = 3) -> tread gap!
                // Place overhead stone beam right at player head height over step 0!
                new object[] { "stone_wall_2x1", 1f, 0f, y0 + 1.5f, 0f, 0f, 0f, StairKitApi.RoleSupport, 1f },
            };
        }));

        StairKitValidator.ValidationReport rep = StairKitValidator.Validate("broken_stair", steps: 4, rise: 4f);
        Assert.False(rep.Passed);
        Assert.True(rep.TreadGapCount > 0, "expected tread gap detection");
        Assert.True(rep.OverheadIntrusionCount > 0, "expected overhead clearance detection");
    }

    [Fact]
    public void ConcurrentWorkerEvaluationIsThreadSafeAndDeterministic()
    {
        Assert.True(StairKitApi.RegisterKit("concurrent_stone", "All", 1f, 40f, 20f, 1f, SolveParityStoneStair));

        StairKitValidator.SuiteReport baseline = StairKitValidator.ValidateSuite("concurrent_stone");
        Assert.True(baseline.AllPassed);

        Parallel.For(0, 16, _ =>
        {
            StairKitValidator.SuiteReport r = StairKitValidator.ValidateSuite("concurrent_stone");
            Assert.True(r.AllPassed);
            Assert.Equal(baseline.Scenarios.Count, r.Scenarios.Count);
            for (int i = 0; i < r.Scenarios.Count; i++)
                Assert.Equal(baseline.Scenarios[i].PieceCount, r.Scenarios[i].PieceCount);
        });
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Dev-only RoadClutter QA Showroom (<c>road_clutter gallery [level] [biome|all|pack &lt;packGuid&gt;] | check | clear</c>).
/// Excluded from Release builds (<c>Src/Debug/**/*.cs</c>). <c>level</c> lays parallel levelled, paved road lanes grouped by
/// primary biome as a manual road (the terrain writer and the road clearing write them); the lay that follows spawns every
/// exhibit by the clutter spawn (<see cref="StructurePlacement.SpawnClutterPiece"/>) with the exact
/// <see cref="RoadClutterPlanner"/> coordinate/rotation math, all optional pieces enabled and lit; <c>check</c> counts what
/// stands for <see cref="WearNTear"/> survival, and <c>clear</c> removes the pieces.
/// </summary>
public static class RoadClutterGallery
{
    /// <summary>Maximum exhibits per parallel lane before wrapping a biome into numbered sub-lanes (keeps total Z span well inside ±2 loaded zones).</summary>
    public const int MaxExhibitsPerLane = 8;

    /// <summary>Centre-to-centre X spacing between parallel biome lanes (metres).</summary>
    public const float LaneSpacingMeters = 20f;

    /// <summary>Centre-to-centre Z spacing between consecutive exhibits along a lane (metres).</summary>
    public const float ExhibitSpacingMeters = 16f;

    /// <summary>Half-width of the flattened road + shoulder strip for each lane (17 m total width, leaving a clean gap between adjacent 20 m lanes).</summary>
    public const float LaneStripHalfWidthMeters = 8.5f;

    /// <summary>Half-width of the paved road ribbon down the centre of each lane.</summary>
    public const float PavedRoadHalfWidthMeters = 2.2f;

    /// <summary>Z offset ahead of the player/origin where the lane header sign stands.</summary>
    public const float HeaderOffsetZ = 6f;

    /// <summary>Z offset ahead of the player/origin where the first exhibit station sits.</summary>
    public const float FirstExhibitOffsetZ = 16f;


    private static readonly (Heightmap.Biome Biome, string Key, string DisplayName)[] BiomeOrder = BuildBiomeOrder();

    /// <summary>The gallery's rows, one per biome in the order a player meets them: each the biome whose own clutter set it is
    /// (<see cref="RoadRules.ClutterBiomes"/>).</summary>
    private static (Heightmap.Biome Biome, string Key, string DisplayName)[] BuildBiomeOrder()
    {
        return new[]
        {
            (RoadRules.ClutterBiomes(RoadRules.ClutterSet.Meadows), "meadows", "MEADOWS"),
            (RoadRules.ClutterBiomes(RoadRules.ClutterSet.BlackForest), "blackforest", "BLACK FOREST"),
            (RoadRules.ClutterBiomes(RoadRules.ClutterSet.Swamp), "swamp", "SWAMP"),
            (RoadRules.ClutterBiomes(RoadRules.ClutterSet.Mountain), "mountain", "MOUNTAIN"),
            (RoadRules.ClutterBiomes(RoadRules.ClutterSet.Plains), "plains", "PLAINS"),
            (RoadRules.ClutterBiomes(RoadRules.ClutterSet.Mistlands), "mistlands", "MISTLANDS"),
            (RoadRules.ClutterBiomes(RoadRules.ClutterSet.AshLands), "ashlands", "ASHLANDS"),
            (RoadRules.ClutterBiomes(RoadRules.ClutterSet.DeepNorth), "deepnorth", "DEEP NORTH"),
        };
    }

    /// <summary>One spawned piece blueprint inside a gallery exhibit or sign.</summary>
    public sealed class PieceBlueprint
    {
        public string PieceId { get; }
        public string Prefab { get; }
        public Vector3 Position { get; }
        public float YawDegrees { get; }
        public float PitchDegrees { get; }
        public float RollDegrees { get; }
        public float InitialFuel { get; }
        public string SignText { get; }
        public bool IsExhibitPiece { get; }

        public PieceBlueprint(string pieceId, string prefab, Vector3 position, float yawDegrees, float pitchDegrees,
            float rollDegrees, float initialFuel, string signText, bool isExhibitPiece)
        {
            PieceId = pieceId;
            Prefab = prefab;
            Position = position;
            YawDegrees = yawDegrees;
            PitchDegrees = pitchDegrees;
            RollDegrees = rollDegrees;
            InitialFuel = initialFuel;
            SignText = signText;
            IsExhibitPiece = isExhibitPiece;
        }
    }

    /// <summary>One exhibit station along a biome lane.</summary>
    public sealed class ExhibitLayout
    {
        public ClutterRuleSpec Rule { get; }
        public string ShortLabel { get; }
        public Vector3 StationCenter { get; }
        public List<PieceBlueprint> LabelPieces { get; }
        public List<PieceBlueprint> ExhibitPieces { get; }
        public Vector2 MinXZ { get; }
        public Vector2 MaxXZ { get; }

        public ExhibitLayout(ClutterRuleSpec rule, string shortLabel, Vector3 stationCenter,
            List<PieceBlueprint> labelPieces, List<PieceBlueprint> exhibitPieces, Vector2 minXZ, Vector2 maxXZ)
        {
            Rule = rule;
            ShortLabel = shortLabel;
            StationCenter = stationCenter;
            LabelPieces = labelPieces;
            ExhibitPieces = exhibitPieces;
            MinXZ = minXZ;
            MaxXZ = maxXZ;
        }
    }

    /// <summary>One parallel road lane grouped by primary biome.</summary>
    public sealed class LaneLayout
    {
        public Heightmap.Biome Biome { get; }
        public string DisplayName { get; }
        public float CenterX { get; }
        public float StartZ { get; }
        public float EndZ { get; }
        public float GroundY { get; }
        public List<PieceBlueprint> HeaderPieces { get; }
        public List<ExhibitLayout> Exhibits { get; }

        public LaneLayout(Heightmap.Biome biome, string displayName, float centerX, float startZ, float endZ,
            float groundY, List<PieceBlueprint> headerPieces, List<ExhibitLayout> exhibits)
        {
            Biome = biome;
            DisplayName = displayName;
            CenterX = centerX;
            StartZ = startZ;
            EndZ = endZ;
            GroundY = groundY;
            HeaderPieces = headerPieces;
            Exhibits = exhibits;
        }
    }

    /// <summary>Returns the earliest/primary progression biome for <paramref name="rule"/>.</summary>
    public static Heightmap.Biome PrimaryBiomeOf(ClutterRuleSpec rule)
    {
        if (rule.Biomes == Heightmap.Biome.None)
            return BiomeOrder[0].Biome;
        for (int i = 0; i < BiomeOrder.Length; i++)
            if ((rule.Biomes & BiomeOrder[i].Biome) != 0)
                return BiomeOrder[i].Biome;
        return BiomeOrder[0].Biome;
    }

    /// <summary>Returns a compact sign-friendly label for <paramref name="ruleId"/>.</summary>
    public static string ShortRuleLabel(string ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId)) return "";
        string s = ruleId.Trim();
        if (s.StartsWith("vanilla.", StringComparison.OrdinalIgnoreCase))
            s = s.Substring("vanilla.".Length);
        return s;
    }

    /// <summary>Tries to parse a biome filter argument (e.g. <c>meadows</c>, <c>blackforest</c>, <c>ashlands</c>).</summary>
    public static bool TryParseBiomeFilter(string? raw, out Heightmap.Biome biome)
    {
        biome = Heightmap.Biome.None;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string key = raw!.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "");
        for (int i = 0; i < BiomeOrder.Length; i++)
        {
            if (BiomeOrder[i].Key == key)
            {
                biome = BiomeOrder[i].Biome;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Computes the pure deterministic gallery layout of parallel biome lanes centered around <paramref name="origin"/>
    /// (road lanes run North along +Z, spaced <see cref="LaneSpacingMeters"/> apart along +X, with biomes exceeding
    /// <see cref="MaxExhibitsPerLane"/> split into numbered sub-lanes so the entire showroom fits inside ±2 loaded zones).
    /// </summary>
    public static List<LaneLayout> BuildLayout(
        IReadOnlyList<ClutterRuleSpec> allRules,
        Vector3 origin,
        string? biomeFilter = null,
        string? packFilter = null)
    {
        Heightmap.Biome? onlyBiome = null;
        if (!string.IsNullOrWhiteSpace(biomeFilter)
            && !string.Equals(biomeFilter!.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseBiomeFilter(biomeFilter, out Heightmap.Biome parsed))
                return new List<LaneLayout>();
            onlyBiome = parsed;
        }

        string? packKey = string.IsNullOrWhiteSpace(packFilter) ? null : packFilter!.Trim();
        var byBiome = new Dictionary<Heightmap.Biome, List<ClutterRuleSpec>>();

        for (int i = 0; i < allRules.Count; i++)
        {
            ClutterRuleSpec rule = allRules[i];
            if (packKey != null && !string.Equals(rule.PackGuid, packKey, StringComparison.OrdinalIgnoreCase))
                continue;
            Heightmap.Biome primary = PrimaryBiomeOf(rule);
            if (onlyBiome.HasValue && primary != onlyBiome.Value)
                continue;
            if (!byBiome.TryGetValue(primary, out List<ClutterRuleSpec>? list))
                byBiome[primary] = list = new List<ClutterRuleSpec>();
            list.Add(rule);
        }

        var chunks = new List<(Heightmap.Biome Biome, string DisplayName, List<ClutterRuleSpec> Rules)>();
        int maxLaneExhibits = 0;
        for (int b = 0; b < BiomeOrder.Length; b++)
        {
            var (biome, _, displayName) = BiomeOrder[b];
            if (!byBiome.TryGetValue(biome, out List<ClutterRuleSpec>? rules) || rules.Count == 0)
                continue;

            rules.Sort((x, y) => string.CompareOrdinal(x.Id, y.Id));
            if (rules.Count <= MaxExhibitsPerLane)
            {
                chunks.Add((biome, displayName, rules));
                if (rules.Count > maxLaneExhibits) maxLaneExhibits = rules.Count;
            }
            else
            {
                int partCount = (rules.Count + MaxExhibitsPerLane - 1) / MaxExhibitsPerLane;
                for (int p = 0; p < partCount; p++)
                {
                    int start = p * MaxExhibitsPerLane;
                    int take = Math.Min(MaxExhibitsPerLane, rules.Count - start);
                    List<ClutterRuleSpec> slice = rules.GetRange(start, take);
                    chunks.Add((biome, $"{displayName} {p + 1}", slice));
                    if (take > maxLaneExhibits) maxLaneExhibits = take;
                }
            }
        }

        var lanes = new List<LaneLayout>(chunks.Count);
        if (chunks.Count == 0)
            return lanes;

        int totalLanes = chunks.Count;
        float startX = origin.x - (totalLanes - 1) * LaneSpacingMeters * 0.5f;
        float startZ = origin.z - (maxLaneExhibits * ExhibitSpacingMeters + FirstExhibitOffsetZ) * 0.5f;
        float groundY = origin.y;

        for (int laneIdx = 0; laneIdx < totalLanes; laneIdx++)
        {
            var (biome, displayName, rules) = chunks[laneIdx];
            float laneX = startX + laneIdx * LaneSpacingMeters;
            float laneStartZ = startZ + HeaderOffsetZ - 4f;
            float headerZ = startZ + HeaderOffsetZ;

            var headerPieces = new List<PieceBlueprint>
            {
                new("header_post", "wood_pole2", new Vector3(laneX - 2.8f, groundY + 0.85f, headerZ), 0f, 0f, 0f, 0f, "", isExhibitPiece: false),
                new("header_sign", "sign", new Vector3(laneX - 2.8f, groundY + 1.65f, headerZ - RoadClutterPlanner.DoubleSidedSignHalfOffset), 180f, 0f, 0f, 0f, displayName, isExhibitPiece: false),
            };

            var exhibits = new List<ExhibitLayout>(rules.Count);
            float lastZ = headerZ + 6f;
            float nextStationZ = startZ + FirstExhibitOffsetZ;
            float prevMaxZ = headerZ + 2f;

            for (int e = 0; e < rules.Count; e++)
            {
                ClutterRuleSpec rule = rules[e];
                // Probe footprint around origin so oversized along-road set-pieces (e.g. 20 m Mistlands colonnade) never overlap neighbors.
                BuildExhibitPieces(rule, Vector3.zero, out Vector2 probeMin, out Vector2 probeMax);
                float backExtent = Mathf.Max(4.5f, -probeMin.y);
                float stationZ = e == 0
                    ? Mathf.Max(nextStationZ, prevMaxZ + backExtent + 3f)
                    : Mathf.Max(nextStationZ, prevMaxZ + backExtent + 4f);
                Vector3 stationCenter = new(laneX, groundY, stationZ);
                string shortLabel = ShortRuleLabel(rule.Id);

                // Place a compact label sign on the left road edge slightly ahead of the station so it never overlaps the exhibit.
                var labelPieces = new List<PieceBlueprint>
                {
                    new("label_post", "wood_pole", new Vector3(laneX - 2.9f, groundY + 0.45f, stationZ - 4.2f), 0f, 0f, 0f, 0f, "", isExhibitPiece: false),
                    new("label_sign", "sign", new Vector3(laneX - 2.9f, groundY + 0.90f, stationZ - 4.2f - RoadClutterPlanner.DoubleSidedSignHalfOffset), 180f, 0f, 0f, 0f, shortLabel, isExhibitPiece: false),
                };

                List<PieceBlueprint> exhibitPieces = BuildExhibitPieces(rule, stationCenter, out Vector2 minXZ, out Vector2 maxXZ);
                exhibits.Add(new ExhibitLayout(rule, shortLabel, stationCenter, labelPieces, exhibitPieces, minXZ, maxXZ));
                prevMaxZ = maxXZ.y;
                nextStationZ = stationZ + ExhibitSpacingMeters;
                lastZ = Mathf.Max(lastZ, Mathf.Max(stationZ + 8f, maxXZ.y + 4f));
            }

            lanes.Add(new LaneLayout(biome, displayName, laneX, laneStartZ, lastZ, groundY, headerPieces, exhibits));
        }

        return lanes;
    }

    /// <summary>
    /// Builds all pieces for one exhibit at <paramref name="stationCenter"/> using the exact <see cref="RoadClutterPlanner"/>
    /// coordinate and rotation transform (road heading North along +Z, right along +X, all optional pieces ON, lights lit).
    /// </summary>
    internal static List<PieceBlueprint> BuildExhibitPieces(
        ClutterRuleSpec rule,
        Vector3 stationCenter,
        out Vector2 minXZ,
        out Vector2 maxXZ)
    {
        var pieces = new List<PieceBlueprint>();
        Vector2 tangent = new(0f, 1f);
        Vector2 right = new(1f, 0f);
        const float baseYaw = 0f;

        float corridorHalf = RoadConstants.RoadWidth * 0.5f + RoadClutterPlanner.CorridorSafetyMarginMeters;
        float edgeDist = corridorHalf + rule.Placement.EdgeOffset;

        int[] sides = rule.Placement.Side == ClutterSideRule.PairedBothSides
            ? new[] { 1, -1 }
            : new[] { rule.Placement.Side == ClutterSideRule.SpanRoad ? 0 : 1 };

        float clampedGroupTilt = Mathf.Clamp(rule.Placement.GroupTiltDegrees, -RoadClutterPlanner.MaxGroupTiltDegrees, RoadClutterPlanner.MaxGroupTiltDegrees);
        bool hasGroupTilt = Mathf.Abs(clampedGroupTilt) > 0.01f && rule.Placement.Side != ClutterSideRule.SpanRoad;

        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
        int signCursor = 0;

        foreach (int curSide in sides)
        {
            string sideSuffix = rule.Placement.Side == ClutterSideRule.PairedBothSides ? (curSide > 0 ? "_r" : "_l") : "";
            Vector2 sideAnchor = rule.Placement.Side == ClutterSideRule.SpanRoad
                ? new Vector2(stationCenter.x, stationCenter.z)
                : new Vector2(stationCenter.x, stationCenter.z) + right * (curSide * edgeDist);
            float sideAnchorY = stationCenter.y;

            Vector3 tiltPivot = new(sideAnchor.x, sideAnchorY, sideAnchor.y);
            float halfTiltRad = clampedGroupTilt * 0.5f * Mathf.Deg2Rad;
            Quaternion groupTiltRot = hasGroupTilt
                ? new Quaternion(right.x * Mathf.Sin(halfTiltRad), 0f, right.y * Mathf.Sin(halfTiltRad), Mathf.Cos(halfTiltRad))
                : Quaternion.identity;

            for (int i = 0; i < rule.Pieces.Count; i++)
            {
                ClutterPieceSpec p = rule.Pieces[i];
                string pieceId = p.Id + sideSuffix;

                bool rigidFlip = curSide < 0
                    && rule.Placement.Side != ClutterSideRule.SpanRoad
                    && rule.Placement.Side != ClutterSideRule.PairedBothSides;
                float alongOffset = rigidFlip ? -p.Along : p.Along;
                float acrossOffset = rule.Placement.Side == ClutterSideRule.SpanRoad ? p.Across : p.Across * curSide;
                Vector2 world2D = sideAnchor + tangent * alongOffset + right * acrossOffset;

                float worldY = sideAnchorY + p.Y;
                float yaw = rigidFlip
                    ? baseYaw + p.Yaw + 180f
                    : baseYaw + (curSide < 0 && rule.Placement.Side == ClutterSideRule.PairedBothSides ? -p.Yaw : p.Yaw);
                float pitch = p.Pitch;
                float roll = p.Roll;
                string signText = "";

                if (p.Role == ClutterPieceRole.SignArm)
                {
                    // Procedural roadside signs spawn blank by default (gallery lane/exhibit labels stay readable).
                    signText = "";
                    if (rule.SupportsSlot(ClutterSlotType.Intersection))
                    {
                        float[] demoDirs = { 45f, 225f, 135f, 315f };
                        float dirDeg = demoDirs[signCursor % demoDirs.Length];
                        if (p.CantileverMeters > 0f)
                        {
                            float dirRad = dirDeg * Mathf.Deg2Rad;
                            world2D += new Vector2(Mathf.Sin(dirRad), Mathf.Cos(dirRad)) * p.CantileverMeters;
                            yaw = dirDeg - 90f;
                        }
                        else
                        {
                            yaw = signCursor == 0 ? 45f : 315f;
                        }
                    }
                    signCursor++;
                }

                // Fueled fireplaces/torches spawn burnt-out (0 fuel) matching live play; eternal lights glow naturally.
                const float initialFuel = 0f;
                Vector3 rawPos = new(world2D.x, worldY, world2D.y);
                Vector3 frontRawPos = rawPos;
                Vector3 frontNormal = Vector3.zero;
                if (p.Role == ClutterPieceRole.SignArm && p.DoubleSided)
                {
                    float yawRad = yaw * Mathf.Deg2Rad;
                    frontNormal = new Vector3(Mathf.Sin(yawRad), 0f, Mathf.Cos(yawRad));
                    frontRawPos = rawPos + frontNormal * RoadClutterPlanner.DoubleSidedSignHalfOffset;
                }

                ApplyTilt(hasGroupTilt, tiltPivot, groupTiltRot, frontRawPos, yaw, pitch, roll,
                    out Vector3 finalPos, out float finalYaw, out float finalPitch, out float finalRoll);

                pieces.Add(new PieceBlueprint(pieceId, p.Prefab, finalPos, finalYaw, finalPitch, finalRoll, initialFuel, signText, isExhibitPiece: true));
                AccumulateBounds(p.Prefab, finalPos, finalPitch, finalYaw, finalRoll, ref minX, ref maxX, ref minZ, ref maxZ);

                if (p.Role == ClutterPieceRole.SignArm && p.DoubleSided)
                {
                    float backYawRaw = NormalizeAngle(yaw + 180f);
                    Vector3 backRawPos = rawPos - frontNormal * RoadClutterPlanner.DoubleSidedSignHalfOffset;
                    ApplyTilt(hasGroupTilt, tiltPivot, groupTiltRot, backRawPos, backYawRaw, pitch, roll,
                        out Vector3 backPos, out float backYaw, out float backPitch, out float backRoll);

                    pieces.Add(new PieceBlueprint(pieceId + "_back", p.Prefab, backPos, backYaw, backPitch, backRoll,
                        initialFuel, "", isExhibitPiece: true));
                    AccumulateBounds(p.Prefab, backPos, backPitch, backYaw, backRoll, ref minX, ref maxX, ref minZ, ref maxZ);
                }
            }
        }

        minXZ = float.IsInfinity(minX) ? new Vector2(stationCenter.x, stationCenter.z) : new Vector2(minX, minZ);
        maxXZ = float.IsInfinity(maxX) ? new Vector2(stationCenter.x, stationCenter.z) : new Vector2(maxX, maxZ);
        return pieces;
    }

    private static void ApplyTilt(
        bool hasGroupTilt,
        Vector3 pivot,
        Quaternion groupTiltRot,
        Vector3 rawPos,
        float rawYaw,
        float rawPitch,
        float rawRoll,
        out Vector3 finalPos,
        out float finalYaw,
        out float finalPitch,
        out float finalRoll)
    {
        if (!hasGroupTilt)
        {
            finalPos = rawPos;
            finalYaw = NormalizeAngle(rawYaw);
            finalPitch = rawPitch;
            finalRoll = rawRoll;
            return;
        }
        finalPos = pivot + groupTiltRot * (rawPos - pivot);
        Quaternion combined = groupTiltRot * Quaternion.Euler(rawPitch, rawYaw, rawRoll);
        Vector3 euler = combined.eulerAngles;
        finalPitch = NormalizeSignedAngle(euler.x);
        finalYaw = NormalizeAngle(euler.y);
        finalRoll = NormalizeSignedAngle(euler.z);
    }

    private static void AccumulateBounds(string prefab, Vector3 pos, float pitch, float yaw, float roll,
        ref float minX, ref float maxX, ref float minZ, ref float maxZ)
    {
        if (!BuriedPieces.BoundsOf(prefab, out Vector3 lMin, out Vector3 lMax))
        {
            lMin = new Vector3(-0.5f, 0f, -0.5f);
            lMax = new Vector3(0.5f, 1f, 0.5f);
        }
        Quaternion q = Quaternion.Euler(pitch, yaw, roll);
        for (int c = 0; c < 8; c++)
        {
            Vector3 corner = new(
                (c & 1) == 0 ? lMin.x : lMax.x,
                (c & 2) == 0 ? lMin.y : lMax.y,
                (c & 4) == 0 ? lMin.z : lMax.z);
            Vector3 wp = pos + q * corner;
            if (wp.x < minX) minX = wp.x;
            if (wp.x > maxX) maxX = wp.x;
            if (wp.z < minZ) minZ = wp.z;
            if (wp.z > maxZ) maxZ = wp.z;
        }
    }

    private static float NormalizeAngle(float deg) => ((deg % 360f) + 360f) % 360f;

    private static float NormalizeSignedAngle(float deg)
    {
        float a = NormalizeAngle(deg);
        return a > 180f ? a - 360f : a;
    }

#if !ROADS_TESTS
    /// <summary>The pack every gallery piece is laid under (<see cref="RoadClutterState.ClutterPackHash"/>): laid by the clutter
    /// spawn (<see cref="StructurePlacement.SpawnClutterPiece"/>) in groups no zone's clutter state holds, so no zone spawn,
    /// save or reconciliation lays them again; <c>clear</c> and <c>check</c> find them by it.</summary>
    private const string GalleryPack = "ProceduralRoads.ClutterGallery";

    private sealed class TrackedExhibit
    {
        public string RuleId = "";
        public string GroupId = "";
        public string BiomeName = "";
        public Vector3 StationCenter;
        public int ExpectedCount;
    }

    private static readonly List<TrackedExhibit> s_trackedExhibits = new();

    /// <summary>The origin the last <c>level</c> laid the showroom's pad at this session: <c>lay</c> builds on it.</summary>
    private static Vector3? s_levelledOrigin;

    /// <summary>Console entry point for <c>road_clutter gallery [level] [all|&lt;biome&gt;|pack &lt;packGuid&gt;] | check | clear</c>.</summary>
    internal static void RunCommand(Terminal.ConsoleEventArgs args)
    {
        if (ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null || ZNetScene.instance == null)
        {
            args.Context.AddString("ERROR: road_clutter gallery requires a hosted world (host/server only).");
            return;
        }

        var words = new List<string>();
        for (int i = 2; i < args.Length; i++) words.Add(args[i].Trim());
        string first = words.Count > 0 ? words[0].ToLowerInvariant() : "all";

        if (first == "clear")
        {
            int removed = ClearGallery();
            Say(args, $"CLUTTER GALLERY cleared {removed} piece(s).");
            return;
        }

        if (first == "check")
        {
            CheckGallery(args);
            return;
        }

        bool level = first == "level";
        if (level) words.RemoveAt(0);
        string mode = words.Count > 0 ? words[0] : "all";
        string modeLower = mode.ToLowerInvariant();

        string? biomeFilter = null;
        string? packFilter = null;
        if (modeLower == "pack")
        {
            if (words.Count < 2 || string.IsNullOrWhiteSpace(words[1]))
            {
                args.Context.AddString("Usage: road_clutter gallery [level] [all|<biome>|pack <packGuid>] | check | clear");
                return;
            }
            packFilter = words[1];
        }
        else if (modeLower != "all")
        {
            if (!TryParseBiomeFilter(mode, out _))
            {
                args.Context.AddString($"Unknown gallery mode/biome '{mode}'. Use: all, meadows, blackforest, swamp, mountain, plains, mistlands, ashlands, deepnorth, pack <packGuid>, level, check, or clear.");
                return;
            }
            biomeFilter = mode;
        }

        if (Player.m_localPlayer == null)
        {
            args.Context.AddString("ERROR: road_clutter gallery requires a local player to anchor the showroom.");
            return;
        }

        // Every built-in vanilla rule, so each rule can be looked at even where lights or arches are off.
        IReadOnlyList<ClutterRuleSpec> allRules = RoadClutterCatalog.BuildBuiltInVanillaPack().Rules;

        Vector3 origin;
        if (level || s_levelledOrigin is not Vector3 levelled)
        {
            if (!level)
            {
                args.Context.AddString("ERROR: level the showroom first (road_clutter gallery level ...), then lay it once its terrain is written.");
                return;
            }
            Vector3 playerPos = Player.m_localPlayer.transform.position;
            float groundY = ZoneSystem.instance != null && NaturalGround.Live(playerPos, out float gh) ? gh : playerPos.y;
            origin = new Vector3(Mathf.Round(playerPos.x), Mathf.Round(groundY * 2f) * 0.5f, Mathf.Round(playerPos.z));
        }
        else origin = levelled;

        List<LaneLayout> lanes = BuildLayout(allRules, origin, biomeFilter, packFilter);
        if (lanes.Count == 0)
        {
            args.Context.AddString("No clutter rules matched the requested gallery filter.");
            return;
        }

        if (level)
        {
            Level(args, lanes, origin);
            return;
        }

        int prevCleared = ClearGallery();
        if (prevCleared > 0)
            Say(args, $"Cleared {prevCleared} previous gallery piece(s).");

        int totalSpawned = 0;
        int totalMissing = 0;
        int totalExhibits = 0;
        foreach (LaneLayout lane in lanes)
        {
            int laneSpawned = Lay(GalleryGroup($"header:{lane.DisplayName}", null, lane.HeaderPieces), lane.HeaderPieces, out _);
            foreach (ExhibitLayout ex in lane.Exhibits)
            {
                totalExhibits++;
                laneSpawned += Lay(GalleryGroup($"label:{ex.Rule.Id}", null, ex.LabelPieces), ex.LabelPieces, out _);
                ClutterGroupPlan group = GalleryGroup(ex.Rule.Id, ex.Rule, ex.ExhibitPieces);
                int laid = Lay(group, ex.ExhibitPieces, out int missing);
                laneSpawned += laid;
                totalMissing += missing;
                s_trackedExhibits.Add(new TrackedExhibit
                {
                    RuleId = ex.Rule.Id,
                    GroupId = group.GroupId,
                    BiomeName = lane.DisplayName,
                    StationCenter = ex.StationCenter,
                    ExpectedCount = ex.ExhibitPieces.Count,
                });
            }

            totalSpawned += laneSpawned;
            Say(args, string.Format(CultureInfo.InvariantCulture,
                "  Lane {0,-13} start=({1:F0}, {2:F0}) y={3:F1}  rules={4,2}  pieces={5}",
                lane.DisplayName, lane.CenterX, lane.StartZ, lane.GroundY, lane.Exhibits.Count, laneSpawned));
        }

        Say(args, string.Format(CultureInfo.InvariantCulture,
            "CLUTTER GALLERY ready: {0} lane(s), {1} exhibit(s), {2} piece(s) spawned ({3} not laid). Wait ~35 s then run 'road_clutter gallery check' to verify WearNTear stability.",
            lanes.Count, totalExhibits, totalSpawned, totalMissing));
    }

    /// <summary>
    /// Levels the showroom as the stair gallery levels its pad (StairGalleryCommands): one manual road's append
    /// (<see cref="RoadNetworkGenerator.AppendManualRoad"/>) of unpainted lines over every lane's strip at the origin's height
    /// (<see cref="StairGallery.PadLines"/>), a paved line down each lane, and lines at the ground's own height round the strip
    /// (<see cref="StairGallery.ClearLines"/>) so the road clearing clears its vegetation and rocks. The terrain writer writes it,
    /// loaded zones at once, and the network saves it.
    /// </summary>
    private static void Level(Terminal.ConsoleEventArgs args, List<LaneLayout> lanes, Vector3 origin)
    {
        if (!ManualRoads.Admits)
        {
            args.Context.AddString("ERROR: road generation is busy.");
            return;
        }
        WorldGenerator world = WorldGenerator.instance;
        var min = new Vector2(float.MaxValue, float.MaxValue);
        var max = new Vector2(float.MinValue, float.MinValue);
        var lines = new List<RoadSpatialGrid.PlannedPath>();
        foreach (LaneLayout lane in lanes)
        {
            min = Vector2.Min(min, new Vector2(lane.CenterX - LaneStripHalfWidthMeters, lane.StartZ));
            max = Vector2.Max(max, new Vector2(lane.CenterX + LaneStripHalfWidthMeters, lane.EndZ));
            var paved = new List<Vector2>();
            foreach (float z in Steps(lane.StartZ, lane.EndZ, StairGallery.PadPointSpacing)) paved.Add(new Vector2(lane.CenterX, z));
            if (paved.Count >= 2)
                lines.Add(new RoadSpatialGrid.PlannedPath(paved, paved.ConvertAll(_ => lane.GroundY), 2f * PavedRoadHalfWidthMeters,
                    lane.EndZ - lane.StartZ, false));
        }
        lines.AddRange(StairGallery.PadLines((min, max), origin.y));
        lines.AddRange(StairGallery.ClearLines((min, max), (x, z) => RoadNetworkGenerator.GroundBeforeRoads(x, z, world)));
        List<Vector2s> explored = ManualRoads.AppendHeld(() => RoadNetworkGenerator.AppendManualRoad(lines, new List<RoadCrossing>(),
            Array.Empty<RoadStairSpan>(), new Vector2(origin.x, origin.z), RoadSpatialGrid.RoadNetworkVersion, RoadRules.OfNetwork));
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        s_levelledOrigin = origin;
        Say(args, string.Format(CultureInfo.InvariantCulture,
            "CLUTTER GALLERY levelled x {0:F0}..{1:F0} z {2:F0}..{3:F0} at {4:F1}: {5} line(s), {6} explored zone(s) written; lay with 'road_clutter gallery' once its terrain is written",
            min.x, max.x, min.y, max.y, origin.y, lines.Count, explored.Count));
    }

    /// <summary>Values from <paramref name="from"/> to <paramref name="to"/> every <paramref name="step"/>, both ends included.</summary>
    private static IEnumerable<float> Steps(float from, float to, float step)
    {
        int n = Mathf.Max(1, Mathf.CeilToInt((to - from) / step));
        for (int i = 0; i <= n; i++) yield return Mathf.Lerp(from, to, i / (float)n);
    }

    /// <summary>One gallery exhibit, label or header as a clutter group under <see cref="GalleryPack"/>.</summary>
    private static ClutterGroupPlan GalleryGroup(string tag, ClutterRuleSpec? rule, List<PieceBlueprint> blueprints)
    {
        string groupId = GalleryPack + ":" + tag;
        var pieces = new List<ClutterPiecePlan>(blueprints.Count);
        for (int i = 0; i < blueprints.Count; i++)
        {
            PieceBlueprint bp = blueprints[i];
            pieces.Add(new ClutterPiecePlan(
                string.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2}", groupId, bp.PieceId, i), bp.PieceId, bp.Prefab,
                ClutterPieceRole.Prop, bp.Position, bp.YawDegrees, bp.PitchDegrees, bp.RollDegrees, 1f, bp.InitialFuel, bp.SignText, 0f));
        }
        Vector3 anchor = blueprints.Count > 0 ? blueprints[0].Position : Vector3.zero;
        return new ClutterGroupPlan(groupId, GalleryPack, rule?.Id ?? tag, rule?.Category ?? default, ClutterSlotType.Roadside,
            rule?.Priority ?? default, 0UL, ZoneSystem.GetZone(anchor), anchor, 0f, 0f, 0f, 0f, "", pieces);
    }

    /// <summary>Lays <paramref name="group"/>'s pieces by the clutter spawn, each live, or as its object only where its zone is
    /// not loaded. Returns how many were laid; <paramref name="missing"/> how many were not.</summary>
    private static int Lay(ClutterGroupPlan group, List<PieceBlueprint> blueprints, out int missing)
    {
        int laid = 0;
        missing = 0;
        for (int i = 0; i < group.Pieces.Count; i++)
        {
            ClutterPiecePlan piece = group.Pieces[i];
            bool ghost = ZoneSystem.instance == null || !ZoneSystem.instance.IsZoneLoaded(piece.Position);
            if (StructurePlacement.SpawnClutterPiece(group, piece, ghost)) laid++;
            else
            {
                missing++;
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[CLUTTER GALLERY] '{blueprints[i].Prefab}' of '{group.GroupId}' not laid");
            }
        }
        return laid;
    }

    /// <summary>The gallery's live pieces by group id.</summary>
    private static Dictionary<string, int> LiveByGroup()
    {
        var live = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
        {
            if (!IsGalleryPiece(zdo)) continue;
            string group = zdo.GetString(RoadClutterState.ClutterGroupHash, "");
            live[group] = live.TryGetValue(group, out int c) ? c + 1 : 1;
        }
        return live;
    }

    private static bool IsGalleryPiece(ZDO zdo) =>
        zdo.GetInt(RoadClutterState.ClutterMarkerHash) == 1
        && string.Equals(zdo.GetString(RoadClutterState.ClutterPackHash, ""), GalleryPack, StringComparison.Ordinal);

    private static void CheckGallery(Terminal.ConsoleEventArgs args)
    {
        Dictionary<string, int> live = LiveByGroup();
        if (s_trackedExhibits.Count == 0)
        {
            // After a restart: what stands, by exhibit.
            string exhibitPrefix = GalleryPack + ":";
            var byRule = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var kv in live)
            {
                string tag = kv.Key.StartsWith(exhibitPrefix, StringComparison.Ordinal) ? kv.Key.Substring(exhibitPrefix.Length) : kv.Key;
                if (tag.StartsWith("header:", StringComparison.Ordinal) || tag.StartsWith("label:", StringComparison.Ordinal)) continue;
                byRule[tag] = kv.Value;
            }
            if (byRule.Count == 0)
            {
                args.Context.AddString("No active clutter gallery found. Level one with 'road_clutter gallery level [all|<biome>]', then lay it.");
                return;
            }
            Say(args, $"CLUTTER GALLERY check (from saved pieces, {byRule.Count} rule(s) present):");
            foreach (var kv in byRule)
                Say(args, $"  {kv.Key}: {kv.Value} live piece(s)");
            return;
        }

        int okCount = 0;
        int collapsedCount = 0;
        foreach (TrackedExhibit ex in s_trackedExhibits)
        {
            int alive = live.TryGetValue(ex.GroupId, out int c) ? c : 0;
            bool ok = alive == ex.ExpectedCount;
            if (ok) okCount++;
            else collapsedCount++;

            string status = ok ? "OK" : $"COLLAPSED ({alive}/{ex.ExpectedCount})";
            Say(args, string.Format(CultureInfo.InvariantCulture,
                "  [{0,-12}] {1,-38} {2}  @ ({3:F0}, {4:F0})",
                ex.BiomeName, ex.RuleId, status, ex.StationCenter.x, ex.StationCenter.z));
        }

        Say(args, $"CLUTTER GALLERY CHECK: {okCount}/{s_trackedExhibits.Count} exhibits OK, {collapsedCount} collapsed.");
    }

    private static int ClearGallery()
    {
        var toDestroy = new List<ZDO>();
        foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            if (IsGalleryPiece(zdo))
                toDestroy.Add(zdo);
        for (int i = 0; i < toDestroy.Count; i++)
            StructurePlacement.Destroy(toDestroy[i]);
        s_trackedExhibits.Clear();
        return toDestroy.Count;
    }

    private static void Say(Terminal.ConsoleEventArgs args, string line)
    {
        args.Context.AddString(line);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("[CLUTTER GALLERY] " + line);
    }
#endif
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ProceduralRoads;

/// <summary>
/// Live 3D floating dot preview renderer &amp; compact IMGUI HUD status card for the Hoe Road Surveyor.
/// Renders luminous color-coded spheres hovering +0.6 m above the finished road height:
/// emerald (standard roadbed), amber (heavy earthwork &gt; 2.5 m), cyan (bridge), violet (staircase),
/// vertical guide pins at marks, a ground snap ring under the aim point, and a pulsing red X beacon at any refusal spot.
/// The one owner of player road 3D preview &amp; HUD rendering (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadPreview
{
    private static readonly Color StandardColor = new(0.25f, 0.95f, 0.48f, 0.95f);
    private static readonly Color HeavyEarthworkColor = new(1.0f, 0.72f, 0.14f, 0.95f);
    private static readonly Color BridgeColor = new(0.15f, 0.88f, 1.0f, 0.95f);
    private static readonly Color StairColor = new(0.76f, 0.36f, 1.0f, 0.95f);
    private static readonly Color GuidePinColor = new(1.0f, 0.95f, 0.65f, 1.0f);
    private static readonly Color RefusalBeaconColor = new(1.0f, 0.18f, 0.18f, 1.0f);
    private static readonly Color CommittedBuildColor = new(1.0f, 0.88f, 0.28f, 1.0f);
    private static GameObject? s_root;
    private static readonly List<GameObject> s_dotPool = new();
    private static readonly List<GameObject> s_pinPool = new();
    private static GameObject? s_refusalBeacon;
    private static GameObject? s_startMarker;
    private static GameObject? s_endMarker;
    private static GameObject? s_yardGhostRoot;
    private static GameObject? s_yardGhostModel;
    private static Piece? s_yardGhostPiece;
    private static CircleProjector? s_yardGhostProjector;
    private static GameObject? s_yardGhostMarker;
    private static int s_yardGhostBuiltPosts;
    private static float s_yardGhostBuiltRadius;
    private static int s_yardGhostTintState = -1; // -1 unset, 0 invalid, 1 valid
    private static bool s_yardGhostValid;
    private static string s_yardGhostReason = string.Empty;
    private static float s_yardGhostEdgeDistance;
    private static GameObject? s_markGhostRoot;
    private static GameObject? s_markGhostModel;
    private static Piece? s_markGhostPiece;
    private static GameObject? s_markGhostMarker;
    private static int s_markGhostTintState = -1;
    private static bool s_markTooClose;
    private static bool s_loggedPlaceMarkerInfo;
    private static GameObject? s_yardUiRoot;
    private static RectTransform? s_yardUiRect;
    private static TMP_Text? s_yardUiHeaderText;
    private static TMP_Text? s_yardUiSubText;
    private static TMP_Text? s_yardUiMaterialsText;
    private static Button? s_yardUiBuildBtn;
    private static TMP_Text? s_yardUiBuildBtnLabel;
    private static Button? s_yardUiPullBtn;
    private static TMP_Text? s_yardUiPullBtnLabel;
    private static Button? s_yardUiCancelBtn;
    private static TMP_Text? s_yardUiCancelBtnLabel;
    private static PlayerRoadConstructionYardComponent? s_yardUiBoundYard;
    private static GameObject? s_surveyorHudRoot;
    private static TMP_Text? s_surveyorHudTitle;
    private static TMP_Text? s_surveyorHudBody;
    private static TMP_Text? s_surveyorHudControls;
    private static TMP_Text? s_buildHudDescText;
    private static string? s_origBuildHudDesc;
    private static bool s_loggedBuildHudLayout;

    private static Material? s_matStandard;
    private static Material? s_matHeavy;
    private static Material? s_matBridge;
    private static Material? s_matStair;
    private static Material? s_matPin;
    private static Material? s_matRefusal;
    private static Material? s_matCommitted;
    private static GameObject? s_fountainWispPrefab;
    private static bool s_fountainWispSearched;
    private static readonly Dictionary<int, Material> s_tintedWispMaterials = new();
    private static readonly Dictionary<int, Material> s_tintedToOriginalMaterial = new();
    private static readonly Dictionary<int, Color32> s_wispAppliedColor = new();
    private static List<float>? s_wispDistMeters;
    private static List<float>? s_wispEmerge;
    private static List<int>? s_wispPhase; // 0=inactive, 1=emerging, 2=gliding, 3=sinking
    private static List<Vector3>? s_wispSinkAnchor;
    private static List<Color>? s_wispCurrentColor;
    private static HashSet<int>? s_wispMaterialsPrepared;
    private static MaterialPropertyBlock? s_wispMpb;

    private static readonly FieldInfo? s_currentContainerField =
        typeof(InventoryGui).GetField("m_currentContainer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private static PlayerRoadConstructionYardComponent? s_cancelConfirmYard;
    private static float s_cancelConfirmUntil;

    /// <summary>Updates 3D floating dots, guide pins, aim snap ring, and pulsing red refusal beacon each frame.</summary>
    internal static void Tick(bool surveyorActive, Vector3? aimWorldPos)
    {
        Player? localPlayer = Player.m_localPlayer;
        if (localPlayer == null || !PlayerRoadSettings.IsEnabledFast)
        {
            HideOpenYardContainerUi();
            HideSurveyorHudUi();
            HideAll();
            return;
        }

        // Always keep both native Valheim uGUI panels synchronized (Construction Yard chest panel & Road Surveyor HUD).
        UpdateOpenYardContainerUi();
        UpdateNativeSurveyorHudUi();

        IReadOnlyList<PreviewDot> dots = PlayerRoadClientPlanner.PreviewDots;
        IReadOnlyList<PlayerRoadConstructionYardComponent.YardPreviewDot>? yardDots = null;
        IReadOnlyList<Vector2>? yardStakes = null;
        if (dots.Count == 0)
            PlayerRoadConstructionYardComponent.GetNearestPreviewData(localPlayer, PlayerRoadConstructionYard.YardPreviewRadius, out yardDots, out yardStakes);
        bool hasYardPreview = yardDots != null && yardDots.Count > 0;
        bool show = surveyorActive || PlayerRoadClientPlanner.HasActivePlan || hasYardPreview;
        if (!show)
        {
            if (s_root != null && s_root.activeSelf && TickAllWispsSinking(Time.deltaTime))
            {
                // Keep root alive briefly while remaining wisps glide smoothly underground, hiding all other markers.
                HideNonWispMarkers();
                return;
            }
            HideAll();
            return;
        }

        EnsureRootAndMaterials();
        if (s_root != null && !s_root.activeSelf) s_root.SetActive(true);

        // 1. Firefly-like Valheim Wisp Fountain wisps looping smoothly along the road centerline, emerging from
        // underground and sinking back into the earth instead of popping/flashing when the route shifts.
        float tNow = Time.time;
        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        if (dots.Count > 0)
        {
            bool buildingLocked = PlayerRoadClientPlanner.IsLocked;
            int wispCount = ComputeWispCount(dots.Count);
            EnsurePoolSize(s_dotPool, wispCount, isPin: false);
            float routeMeters = Math.Max(0.5f, (dots.Count - 1) * PlayerRoadClientPlanner.PreviewDotSpacing);
            float maxU = Math.Max(1, dots.Count - 1);
            TickWispPool(
                wispCount, routeMeters, maxU, tNow, dt, buildingLocked,
                samplePath: (float u, out Vector3 tangent, out Color col, out Material? fallbackMat, out bool isLiveTail) =>
                {
                    Vector3 p = SamplePreviewDotPath(dots, u, out tangent, out PreviewDotKind kind, out Color blendedCol, out isLiveTail);
                    col = buildingLocked ? CommittedBuildColor : blendedCol;
                    fallbackMat = buildingLocked ? s_matCommitted : MaterialFor(kind);
                    return p;
                });
        }
        else if (hasYardPreview)
        {
            int wispCount = ComputeWispCount(yardDots!.Count);
            EnsurePoolSize(s_dotPool, wispCount, isPin: false);
            float routeMeters = Math.Max(0.5f, (yardDots.Count - 1) * PlayerRoadClientPlanner.PreviewDotSpacing);
            float maxU = Math.Max(1, yardDots.Count - 1);
            TickWispPool(
                wispCount, routeMeters, maxU, tNow, dt, buildingLocked: false,
                samplePath: (float u, out Vector3 tangent, out Color col, out Material? fallbackMat, out bool isLiveTail) =>
                {
                    Vector3 p = SampleYardDotPath(yardDots, u, out tangent, out bool overWater);
                    col = overWater ? BridgeColor : CommittedBuildColor;
                    fallbackMat = overWater ? s_matBridge : s_matCommitted;
                    isLiveTail = false;
                    return p;
                });
        }
        else
        {
            TickAllWispsSinking(dt);
        }

        bool buildingLockedOrIdle = PlayerRoadClientPlanner.IsLocked;

        // 2. Placed surveyor stakes (Core Wood mast + inline road guy-wires + barrel/crate + swirling fountain wisps).
        //    Persist after Construction Yard placement until the road is built or the yard is cancelled!
        bool showingYardStakes = PlayerRoadClientPlanner.Marks.Count == 0 && yardStakes != null && yardStakes.Count > 0;
        IReadOnlyList<Vector2> marks = showingYardStakes ? yardStakes! : PlayerRoadClientPlanner.Marks;
        Color stakeWispColor = showingYardStakes ? CommittedBuildColor : GuidePinColor;
        EnsurePoolSize(s_pinPool, marks.Count, isPin: true);
        WorldGenerator? world = WorldGenerator.instance;
        for (int i = 0; i < s_pinPool.Count; i++)
        {
            GameObject go = s_pinPool[i];
            if (i < marks.Count)
            {
                Vector2 m = marks[i];
                float y = world != null ? RoadNetworkGenerator.GroundBeforeRoads(m.x, m.y, world) : Player.m_localPlayer.transform.position.y;
                if (RoadSpatialGrid.TryGetRoadHeightWithin(m, PlayerRoadPolicy.AnchorSnapRadius, out float rh))
                    y = Mathf.Max(y, rh);
                go.SetActive(true);
                go.transform.position = new Vector3(m.x, y, m.y);
                float markYaw = showingYardStakes && yardDots != null
                    ? ComputeRoadYawNearPoint(yardDots, d => d.Position, m)
                    : ComputeRoadYawNearPoint(dots, d => d.Position, m);
                go.transform.rotation = Quaternion.Euler(0f, markYaw, 0f);
                AnimateMarkerSwirlWisps(go, stakeWispColor, isDestination: false, tNow, i * 2.13f);
            }
            else if (go.activeSelf)
            {
                go.SetActive(false);
            }
        }

        // 2b. Start-of-Road surveyor stake where the extension meets the existing road (offset cleanly off the road shoulder)
        //     + End-of-Road surveyor post (shown only when NOT actively aiming a mark ghost and no pinned stake already sits at the tip).
        bool placingYard = surveyorActive && PlayerRoadClientPlanner.IsPlacingYard && !buildingLockedOrIdle;
        bool placingMark = surveyorActive && !buildingLockedOrIdle && !placingYard && !PlayerRoadClientPlanner.IsTetherPaused;
        UpdateStartOfRoadMarker(dots, yardDots, marks, buildingLockedOrIdle, tNow, world);
        UpdateEndOfRoadMarker(dots, yardDots, marks, suppressForLiveGhost: placingMark, buildingLockedOrIdle, tNow, world);

        // 3. A red light beam at any refusal spot.
        RoadExtensionRefusal? refusal = PlayerRoadClientPlanner.Refusal;
        if (s_refusalBeacon != null)
        {
            if (refusal?.RefusalPoint is Vector2 refPt)
            {
                float y = world != null ? RoadNetworkGenerator.GroundBeforeRoads(refPt.x, refPt.y, world) : Player.m_localPlayer.transform.position.y;
                s_refusalBeacon.SetActive(true);
                s_refusalBeacon.transform.position = new Vector3(refPt.x, y, refPt.y);
            }
            else if (s_refusalBeacon.activeSelf)
            {
                s_refusalBeacon.SetActive(false);
            }
        }

        UpdateMarkPlacementGhost(placingMark, aimWorldPos, dots, world);
        UpdateYardPlacementGhost(placingYard, aimWorldPos);
    }

    private static void UpdateMarkPlacementGhost(bool placingMark, Vector3? aimWorldPos, IReadOnlyList<PreviewDot> dots, WorldGenerator? world)
    {
        if (s_root == null) return;
        if (!placingMark || !aimWorldPos.HasValue)
        {
            s_markTooClose = false;
            if (s_markGhostRoot != null && s_markGhostRoot.activeSelf) s_markGhostRoot.SetActive(false);
            if (s_markGhostMarker != null && s_markGhostMarker.activeSelf) s_markGhostMarker.SetActive(false);
            return;
        }

        if (s_markGhostRoot == null)
        {
            s_markGhostRoot = new GameObject("GuideMarkPlacementGhost");
            s_markGhostRoot.transform.SetParent(s_root.transform, false);
            s_markGhostModel = null;
            s_markGhostPiece = null;
            s_markGhostTintState = -1;
        }

        Vector3 aim = aimWorldPos.Value;
        Vector2 aim2 = new(aim.x, aim.z);
        float gy = world != null ? RoadNetworkGenerator.GroundBeforeRoads(aim.x, aim.z, world) : aim.y;
        if (RoadSpatialGrid.TryGetRoadHeightWithin(aim2, PlayerRoadPolicy.AnchorSnapRadius, out float rh))
            gy = Mathf.Max(gy, rh);

        Vector3 ghostPos = new(aim.x, gy, aim.z);
        if (!s_markGhostRoot.activeSelf) s_markGhostRoot.SetActive(true);
        s_markGhostRoot.transform.position = ghostPos;
        float yaw = dots.Count >= 2
            ? ComputeRoadYawNearPoint(dots, d => d.Position, aim2)
            : (Player.m_localPlayer != null ? Player.m_localPlayer.transform.eulerAngles.y : 0f);
        Quaternion ghostRot = Quaternion.Euler(0f, yaw, 0f);
        s_markGhostRoot.transform.rotation = ghostRot;

        s_markGhostPiece = s_markGhostRoot.GetComponent<Piece>() ?? s_markGhostRoot.AddComponent<Piece>();

        if (s_markGhostModel == null)
        {
            for (int c = s_markGhostRoot.transform.childCount - 1; c >= 0; c--)
                UnityEngine.Object.DestroyImmediate(s_markGhostRoot.transform.GetChild(c).gameObject);

            s_markGhostModel = PlayerRoadConstructionYardComponent.BuildSurveyorPostVisuals(s_markGhostRoot.transform, isDestination: false);
            MaterialMan.instance?.RegisterRenderers(s_markGhostRoot, refresh: true);
            s_markGhostTintState = -1;
        }

        if (s_markGhostMarker == null)
            s_markGhostMarker = CreateVanillaPlaceMarker(s_root.transform, scale: 1.0f);

        bool markValid = PlayerRoadClientPlanner.WhyNoStakeAt(aim2, out _) == null;
        s_markTooClose = PlayerRoadClientPlanner.TooCloseToLastStake(aim2);

        int desiredTint = markValid ? 1 : 0;
        if (s_markGhostPiece != null && s_markGhostTintState != desiredTint)
        {
            s_markGhostTintState = desiredTint;
            MaterialMan.instance?.RegisterRenderers(s_markGhostRoot, refresh: true);
            s_markGhostPiece.SetInvalidPlacementHeightlight(!markValid);
        }

        SyncPlaceMarkerTransform(s_markGhostMarker, ghostPos, ghostRot, visible: markValid);
    }

    private static void UpdateYardPlacementGhost(bool placingYard, Vector3? aimWorldPos)
    {
        if (s_yardGhostRoot == null) return;
        PlayerRoadYardPlan? yardPlan = PlayerRoadClientPlanner.ActiveYardPlan;
        if (!placingYard || yardPlan == null || !aimWorldPos.HasValue)
        {
            if (s_yardGhostRoot.activeSelf) s_yardGhostRoot.SetActive(false);
            if (s_yardGhostMarker != null && s_yardGhostMarker.activeSelf) s_yardGhostMarker.SetActive(false);
            return;
        }

        Vector3 center = aimWorldPos.Value;
        Vector2 aim2 = new(center.x, center.z);
        s_yardGhostValid = PlayerRoadClientPlanner.EvaluateYardPlacement(aim2, out _, out s_yardGhostEdgeDistance, out s_yardGhostReason);

        if (!s_yardGhostRoot.activeSelf) s_yardGhostRoot.SetActive(true);
        float ghostYaw = PlayerRoadYardLayout.ComputeYawTowardRoad(aim2, PlayerRoadClientPlanner.CoarsePath);
        Quaternion ghostRot = Quaternion.Euler(0f, ghostYaw, 0f);
        s_yardGhostRoot.transform.position = center;
        s_yardGhostRoot.transform.rotation = ghostRot;

        s_yardGhostPiece = s_yardGhostRoot.GetComponent<Piece>() ?? s_yardGhostRoot.AddComponent<Piece>();

        // Rebuild the authentic 3D Construction Yard ghost (real vanilla wood, ropes, crane, cart + native CircleProjector)
        // when yard size changes or upgrading from an older ghost on hot-reload.
        bool needsModel = s_yardGhostModel == null
            || s_yardGhostBuiltPosts != yardPlan.PostOffsets.Count
            || Mathf.Abs(s_yardGhostBuiltRadius - yardPlan.Radius) > 0.05f;
        if (needsModel)
        {
            for (int c = s_yardGhostRoot.transform.childCount - 1; c >= 0; c--)
                UnityEngine.Object.DestroyImmediate(s_yardGhostRoot.transform.GetChild(c).gameObject);

            s_yardGhostProjector = null;
            if (s_yardGhostMarker != null) UnityEngine.Object.Destroy(s_yardGhostMarker);
            s_yardGhostMarker = null;

            // 1. Real Construction Yard 3D visuals with their authentic vanilla materials (exact same look as built).
            s_yardGhostModel = PlayerRoadConstructionYardComponent.BuildHammerGhostModel(s_yardGhostRoot.transform, yardPlan);

            // 2. Valheim's exact Workbench dashed terrain ring (CircleProjector).
            AttachVanillaCircleProjector(s_yardGhostRoot.transform, yardPlan.Radius + 1.0f);

            // Register all dynamically spawned child renderers with MaterialMan so Piece.SetInvalidPlacementHeightlight
            // turns EVERY post, crane, rope, and cart bright Valheim Workbench-red when invalid (radius/slope/water/Stonecutter)!
            MaterialMan.instance?.RegisterRenderers(s_yardGhostRoot, refresh: true);

            s_yardGhostBuiltPosts = yardPlan.PostOffsets.Count;
            s_yardGhostBuiltRadius = yardPlan.Radius;
            s_yardGhostTintState = -1;
        }

        // Keep the rising yellow Hammer dots (Player.m_placeMarker) as a sibling outside Piece so
        // Piece.SetInvalidPlacementHeightlight never alters the particle renderer material!
        if (s_yardGhostMarker == null && s_root != null)
            s_yardGhostMarker = CreateVanillaPlaceMarker(s_root.transform, scale: 1.45f);

        // Reuse Valheim's exact Piece.SetInvalidPlacementHeightlight(bool): natural built look when valid, red glow when invalid!
        int desiredTint = s_yardGhostValid ? 1 : 0;
        if (s_yardGhostPiece != null && s_yardGhostTintState != desiredTint)
        {
            s_yardGhostTintState = desiredTint;
            MaterialMan.instance?.RegisterRenderers(s_yardGhostRoot, refresh: true);
            s_yardGhostPiece.SetInvalidPlacementHeightlight(!s_yardGhostValid);
            ApplyCircleProjectorTint(s_yardGhostProjector, !s_yardGhostValid);
        }

        SyncPlaceMarkerTransform(s_yardGhostMarker, center, ghostRot, visible: s_yardGhostValid);
    }

    private static void ApplyCircleProjectorTint(CircleProjector? projector, bool invalid)
    {
        if (projector == null) return;
        Color col = invalid ? new Color(1.0f, 0.22f, 0.18f, 0.92f) : Color.white;
        var mpb = new MaterialPropertyBlock();
        foreach (Renderer r in projector.GetComponentsInChildren<Renderer>(includeInactive: true))
        {
            r.GetPropertyBlock(mpb);
            mpb.SetColor("_Color", col);
            mpb.SetColor("_TintColor", col);
            r.SetPropertyBlock(mpb);
        }
    }

    private static GameObject? CreateVanillaPlaceMarker(Transform parent, float scale)
    {
        Player? localPlayer = Player.m_localPlayer;
        GameObject? src = localPlayer != null ? (localPlayer.m_placeMarker ?? localPlayer.m_placementMarkerInstance) : null;
        if (src == null) return null;

        GameObject marker = UnityEngine.Object.Instantiate(src, parent, worldPositionStays: false);
        marker.name = "VanillaPlaceMarker";
        marker.transform.localPosition = Vector3.zero;
        marker.transform.localRotation = Quaternion.identity;
        marker.transform.localScale = Vector3.one * scale;
        marker.SetActive(true);

        int psCount = 0;
        int rendCount = 0;
        foreach (Transform t in marker.GetComponentsInChildren<Transform>(includeInactive: true))
        {
            t.gameObject.layer = 0;
            if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        }
        foreach (ParticleSystem ps in marker.GetComponentsInChildren<ParticleSystem>(includeInactive: true))
        {
            psCount++;
            ps.Play(withChildren: true);
        }
        foreach (Renderer r in marker.GetComponentsInChildren<Renderer>(includeInactive: true))
        {
            rendCount++;
            r.enabled = true;
        }

        if (!s_loggedPlaceMarkerInfo)
        {
            s_loggedPlaceMarkerInfo = true;
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
                $"[PlayerRoadPreview] Cloned Player.m_placeMarker '{src.name}': children={marker.transform.childCount}, particleSystems={psCount}, renderers={rendCount}");
        }
        return marker;
    }

    private static void SyncPlaceMarkerTransform(GameObject? marker, Vector3 worldPos, Quaternion worldRot, bool visible)
    {
        if (marker == null) return;
        if (!visible)
        {
            if (marker.activeSelf) marker.SetActive(false);
            return;
        }
        bool justEnabled = !marker.activeSelf;
        if (justEnabled) marker.SetActive(true);
        marker.transform.position = worldPos;
        marker.transform.rotation = worldRot;
        if (justEnabled)
        {
            foreach (ParticleSystem ps in marker.GetComponentsInChildren<ParticleSystem>(includeInactive: true))
            {
                if (!ps.isPlaying) ps.Play(withChildren: true);
            }
        }
    }

    private static void AttachVanillaCircleProjector(Transform parent, float radius)
    {
        if (ZNetScene.instance == null) return;
        GameObject? bench = ZNetScene.instance.GetPrefab("piece_workbench")
            ?? ZNetScene.instance.GetPrefab("piece_stonecutter");
        if (bench == null) return;
        CircleProjector? srcProj = bench.GetComponentInChildren<CircleProjector>(includeInactive: true);
        if (srcProj == null) return;

        GameObject projObj = UnityEngine.Object.Instantiate(srcProj.gameObject, parent, worldPositionStays: false);
        projObj.name = "YardVanillaCircleProjector";
        projObj.transform.localPosition = Vector3.zero;
        projObj.transform.localRotation = Quaternion.identity;
        projObj.SetActive(true);
        if (projObj.TryGetComponent(out CircleProjector cp))
        {
            cp.m_radius = radius;
            cp.m_nrOfSegments = Mathf.Clamp(Mathf.RoundToInt(radius * 5f), 20, 44);
            s_yardGhostProjector = cp;
        }
    }

    private static void HideSurveyorHudUi()
    {
        if (s_surveyorHudRoot != null && s_surveyorHudRoot.activeSelf)
            s_surveyorHudRoot.SetActive(false);
        HoeRoadSurveyor.SetDynamicPieceDescription(null);
        if (s_buildHudDescText != null && s_origBuildHudDesc != null)
        {
            s_buildHudDescText.text = s_origBuildHudDesc;
            s_origBuildHudDesc = null;
        }
    }

    private static void UpdateNativeSurveyorHudUi()
    {
        Hud? hud = Hud.instance;
        Player? player = Player.m_localPlayer;
        if (hud == null || hud.m_rootObject == null || player == null || !PlayerRoadSettings.IsEnabledFast
            || Hud.IsUserHidden() || Menu.IsVisible() || InventoryGui.IsVisible()
            || Minimap.IsOpen() || StoreGui.IsVisible() || TextInput.IsVisible())
        {
            HideSurveyorHudUi();
            return;
        }

        // Only display the Road Surveyor info while Hoe -> Survey Road is selected (or while committing/building).
        bool surveyorSelected = HoeRoadSurveyor.IsSurveyModeActive;
        bool showHud = surveyorSelected || PlayerRoadClientPlanner.IsLocked;
        if (!showHud)
        {
            HideSurveyorHudUi();
            return;
        }

        // Dock directly inside Valheim's bottom-center "Survey Road" overlay (hud.m_buildHud) when selected,
        // or bottom-center of hud.m_rootObject as a compact progress bar if Hoe is put away while building.
        RectTransform? buildOverlayHost = surveyorSelected ? FindBuildHudOverlayHost(hud) : null;
        Transform desiredParent = buildOverlayHost != null ? (Transform)buildOverlayHost : hud.m_rootObject.transform;
        bool dockedInBuildHud = buildOverlayHost != null;

        if (s_surveyorHudRoot == null
            || s_surveyorHudRoot.transform.parent != desiredParent
            || s_surveyorHudRoot.name != (dockedInBuildHud ? "PR_RoadSurveyorBottom" : "PR_RoadSurveyorFloating"))
        {
            BuildNativeSurveyorHudUi(hud, desiredParent, dockedInBuildHud);
        }
        if (s_surveyorHudRoot == null) return;
        if (!s_surveyorHudRoot.activeSelf) s_surveyorHudRoot.SetActive(true);

        if (surveyorSelected && !PlayerRoadClientPlanner.IsLocked
            && HoeRoadSurveyor.HasActivePlayerYard(player, out ZDO? activeYardZdo, out PlayerRoadConstructionYardComponent? activeYardComp)
            && activeYardZdo != null)
        {
            PopulateActiveYardLockoutHud(player, activeYardZdo, activeYardComp, dockedInBuildHud);
            return;
        }

        int pinCount = PlayerRoadClientPlanner.Marks.Count;
        bool tetherPaused = PlayerRoadClientPlanner.IsTetherPaused;
        bool placingYard = surveyorSelected && PlayerRoadClientPlanner.IsPlacingYard;
        bool placingStake = surveyorSelected && !placingYard && !tetherPaused && !PlayerRoadClientPlanner.IsLocked;
        string modeLabel = PlayerRoadClientPlanner.PendingYardPosition.HasValue
            ? "<color=#FFD966>Raising the Construction Yard</color>"
            : PlayerRoadClientPlanner.IsLocked
            ? "<color=#FFD966>Laying the Road</color>"
            : placingYard
            ? "<color=#FFD966>Placing Construction Yard</color>"
            : placingStake
            ? (pinCount == 0
                ? "<color=#FFD966>Placing a Survey Stake</color>"
                : string.Format(CultureInfo.InvariantCulture, "<color=#FFD966>Placing a Survey Stake ({0} placed)</color>", pinCount))
            : string.Format(CultureInfo.InvariantCulture, "<color=#88DDFF>Walking the Route ({0} survey stake{1})</color>", pinCount, pinCount == 1 ? "" : "s");

        PlayerRoadSettings settings = (PlayerRoadClientPlanner.CachedSnapshot?.Policy ?? PlayerRoadSettings.Current).Sanitized();
        string pinKey = HoeRoadSurveyor.PinPromptLabel();
        string tetherKey = HoeRoadSurveyor.TetherPromptLabel();
        string clearKey = HoeRoadSurveyor.ClearPromptLabel();
        string buildKey = HoeRoadSurveyor.BuildPromptLabel();
        bool confirmOwnArmed = PlayerRoadClientPlanner.IsConfirmOwnZonesArmed && !PlayerRoadClientPlanner.IsLocked;
        bool yardRequiredGlobal = HoeRoadSurveyor.RequiresConstructionYard(player);

        // Refused, with the planner still at work: on another way round, or on where the player aims now.
        bool lookingOn = PlayerRoadClientPlanner.State == ClientPlanState.Refused && PlayerRoadClientPlanner.IsRefreshingLive;
        string updatingSuffix = PlayerRoadClientPlanner.IsRefreshingLive ? " <color=#B8B8B8>(scouting...)</color>" : string.Empty;
        string readyLenSuffix = PlayerRoadClientPlanner.Cost is { } readyCost
            ? string.Format(CultureInfo.InvariantCulture, " ({0:F0} m)", readyCost.TotalLengthMeters)
            : string.Empty;
        string statusShort = placingYard
            ? (s_yardGhostValid
                ? "<color=#80FF98><b>Ready to Place</b></color>"
                : $"<color=#FF7878><b>Cannot Place</b></color> — {s_yardGhostReason}")
            : PlayerRoadClientPlanner.IsLocked
            ? (PlayerRoadClientPlanner.PendingYardPosition.HasValue
                ? "<color=#FFDD55><b>Measuring the ground...</b></color>"
                : $"<color=#FFDD55><b>{PlayerRoadClientPlanner.BuildProgressStatus()}</b></color>")
            : PlayerRoadClientPlanner.State switch
            {
                ClientPlanState.RequestingSnapshot => "Surveying the land...",
                ClientPlanState.Planning => "Scouting a path...",
                ClientPlanState.Ready => $"<color=#80FF98><b>The way is clear{readyLenSuffix}</b></color>{updatingSuffix}",
                ClientPlanState.Refused => lookingOn
                    ? "<color=#FFD966><b>Seeking another way...</b></color>"
                    : "<color=#FF7878><b>The way is barred</b></color>",
                ClientPlanState.Submitting => "<color=#FFDD66><b>Laying the road...</b></color>",
                ClientPlanState.Committed => "<color=#80FF98><b>The road is built!</b></color>",
                _ => string.IsNullOrEmpty(PlayerRoadClientPlanner.StatusBanner)
                    ? (placingStake
                        ? $"Walk from a road and press <color=#FFD966><b>[{pinKey}]</b></color> to place a survey stake."
                        : $"Press <color=#FFD966><b>[{tetherKey}]</b></color> to place survey stakes.")
                    : PlayerRoadClientPlanner.StatusBanner,
            };

        var body = new System.Text.StringBuilder(192);
        string liveDesc = $"{modeLabel}\n{statusShort}";
        if (dockedInBuildHud)
        {
            // Drive Valheim's own Piece.m_description so Hud.UpdateBuild renders our live Mode + Status natively!
            HoeRoadSurveyor.SetDynamicPieceDescription(liveDesc);
            if (s_buildHudDescText != null) s_buildHudDescText.text = liveDesc;
        }
        else
        {
            HoeRoadSurveyor.SetDynamicPieceDescription(null);
            if (s_surveyorHudTitle != null)
                s_surveyorHudTitle.text = $"Survey Road  •  {modeLabel}";
            body.Append(statusShort);
        }

        if (confirmOwnArmed)
        {
            string confirmHint = placingYard
                ? $"<color=#FFBB44><b>Close to your own buildings. [{pinKey}] to place it anyway, [{buildKey}] to go back.</b></color>"
                : yardRequiredGlobal
                    ? $"<color=#FFBB44><b>Close to your own buildings. Press [{buildKey}] again to go on, or move a stake.</b></color>"
                    : $"<color=#FFBB44><b>Close to your own buildings. Press [{buildKey}] again to build anyway, or move a stake.</b></color>";
            if (body.Length > 0) body.Append('\n');
            body.Append(confirmHint);
        }

        if (placingYard && PlayerRoadClientPlanner.Cost is { } yardCost)
        {
            if (body.Length > 0) body.Append('\n');
            body.Append($"Materials: <color=#FFD966><b>{yardCost.FormatSummary()}</b></color>");
        }
        else if (placingStake && s_markTooClose)
        {
            if (body.Length > 0) body.Append('\n');
            body.Append($"<color=#FF8888>{RoadExtensionMessages.StakesTooClose(PlayerRoadClientPlanner.MinPinSpacingMeters)}</color>");
        }
        else if (PlayerRoadClientPlanner.State == ClientPlanState.Ready && PlayerRoadClientPlanner.Cost is { } cost)
        {
            if (body.Length > 0) body.Append('\n');
            string costChunk;
            if (HoeRoadSurveyor.RequiresConstructionYard(player))
            {
                bool affordable = PlayerRoadFunding.HasMaterialsCached(player, cost, out _);
                string costColor = affordable ? "#80FF98" : "#FFCC66";
                costChunk = $"Materials: <color={costColor}><b>{cost.FormatSummary()}</b></color>";
            }
            else
            {
                costChunk = $"Cost: <color=#80FF98><b>Free</b></color> <color=#B8B8B8>({cost.FormatSummary()})</color>";
            }
            body.Append(costChunk)
                .Append("   <size=88%><color=#40F27A>●</color> Road  <color=#FFB824>●</color> Earth  <color=#26E0FF>●</color> Bridge  <color=#C25CFF>●</color> Stair</size>");
        }
        else if (PlayerRoadClientPlanner.State == ClientPlanState.Refused && PlayerRoadClientPlanner.Refusal is { } refusal)
        {
            if (body.Length > 0) body.Append('\n');
            body.Append($"<color=#FF8888>{refusal.Message}</color>");
            if (lookingOn)
                body.Append("\n<color=#FFD966>Wait for another way, or lead the road around it.</color>");
            else if (refusal.Code is RoadExtensionRefusalCode.TooSteep or RoadExtensionRefusalCode.EarthworkTooDeep)
                body.Append("\nNo other way was found. Lead the road around it.");
        }

        if (s_surveyorHudBody != null)
        {
            bool hasBody = body.Length > 0;
            if (s_surveyorHudBody.gameObject.activeSelf != hasBody) s_surveyorHudBody.gameObject.SetActive(hasBody);
            if (hasBody) s_surveyorHudBody.text = body.ToString();
        }

        string controlsLine;
        if (PlayerRoadClientPlanner.IsLocked)
        {
            controlsLine = "<color=#FFDD55>The road is being laid...</color>";
        }
        else if (placingYard)
        {
            string placePrompt = confirmOwnArmed
                ? $"<color=#FFBB44><b>[{pinKey}] Place Construction Yard Anyway</b></color>"
                : $"<color=#FFD966><b>[{pinKey}]</b></color> Place Construction Yard";
            controlsLine = $"{placePrompt}   <color=#FFD966><b>[{buildKey}]</b></color> Cancel";
        }
        else
        {
            string stakeControl;
            string buildPart = string.Empty;
            if (pinCount == 0)
            {
                // 0 stakes: default Place Stake mode only (no Inspect Road / Place Yard until at least 1 stake is placed).
                stakeControl = $"<color=#FFD966><b>[{pinKey}]</b></color> Place Survey Stake";
            }
            else
            {
                stakeControl = placingStake
                    ? $"<color=#FFD966><b>[{pinKey}]</b></color> Place Survey Stake   <color=#FFD966><b>[{tetherKey}]</b></color> Walk the Route"
                    : $"<color=#FFD966><b>[{tetherKey}]</b></color> Place Survey Stake";
                string primaryAction = confirmOwnArmed
                    ? (yardRequiredGlobal ? "Place Construction Yard Anyway" : "Build Anyway")
                    : (yardRequiredGlobal ? "Place Construction Yard" : "Build Road");
                string primaryControl = confirmOwnArmed
                    ? $"<color=#FFBB44><b>[{buildKey}] {primaryAction}</b></color>"
                    : $"<color=#FFD966><b>[{buildKey}]</b></color> {primaryAction}";
                if (PlayerRoadClientPlanner.State == ClientPlanState.Ready)
                    buildPart = $"{primaryControl}   ";
            }

            // Unified [Del] control — ONLY shown when there is actually something to undo!
            string deleteControl = string.Empty;
            if (pinCount > 0)
            {
                deleteControl = $"<color=#FFD966><b>[{clearKey}]</b></color> Undo";
                // With one stake, undoing it clears everything already.
                if (pinCount > 1 && !HoeRoadSurveyor.IsGamepadActive())
                    deleteControl += $"   <color=#FFD966><b>[Shift+{clearKey}]</b></color> Clear";
            }
            else
            {
                int undoRem = PlayerRoadClientPlanner.GetSelfUndoRemainingSeconds(settings, out bool undoUnlimited);
                if (undoUnlimited || undoRem > 0)
                {
                    if (PlayerRoadClientPlanner.IsSelfUndoArmed)
                        deleteControl = $"   <color=#FF8844><b>[{clearKey}] Tear Up Last Road?</b></color>";
                    else if (undoUnlimited)
                        deleteControl = $"   <color=#FFD966><b>[{clearKey}]</b></color> Tear Up Last Road";
                    else
                    {
                        string timerText = undoRem >= 60
                            ? string.Format(CultureInfo.InvariantCulture, "{0}m {1:D2}s", undoRem / 60, undoRem % 60)
                            : string.Format(CultureInfo.InvariantCulture, "{0}s", undoRem);
                        deleteControl = $"   <color=#FFD966><b>[{clearKey}]</b></color> Tear Up Last Road ({timerText})";
                    }
                }
            }
            // Two lines: the stakes, then what is done with the road so far.
            controlsLine = pinCount > 0 ? $"{stakeControl}\n{buildPart}{deleteControl}" : $"{stakeControl}{deleteControl}";
        }

        if (s_surveyorHudControls != null)
            s_surveyorHudControls.text = controlsLine;
    }

    private static void PopulateActiveYardLockoutHud(Player player, ZDO yardZdo, PlayerRoadConstructionYardComponent? loadedYard, bool dockedInBuildHud)
    {
        string where = PlayerRoadConstructionYard.FormatYardWhere(player.transform.position, yardZdo.GetPosition());
        float len = yardZdo.GetFloat(PlayerRoadConstructionYard.LengthHash, 0f);
        Dictionary<string, int> required;
        Dictionary<string, int> deposited;
        bool isFunded;
        if (loadedYard != null && loadedYard.TryGetMaterialProgress(out float liveLen, out required, out deposited, out isFunded, out _))
        {
            if (liveLen > 0f) len = liveLen;
        }
        else
        {
            required = PlayerRoadConstructionYard.DecodeDict(yardZdo.GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty));
            deposited = PlayerRoadConstructionYard.DecodeDict(yardZdo.GetString(PlayerRoadConstructionYard.DepositedHash, string.Empty));
            isFunded = required.Count > 0 && PlayerRoadYardLedger.IsFullyFunded(required, deposited);
        }

        string statusText = isFunded
            ? "<color=#80FF98><b>The Construction Yard is ready!</b></color>"
            : "<color=#FFDD55><b>The Construction Yard needs materials</b></color>";
        if (dockedInBuildHud)
        {
            string activeDesc = string.Format(CultureInfo.InvariantCulture, "{0}\n{1} ({2:F0} m)", statusText, where, len);
            HoeRoadSurveyor.SetDynamicPieceDescription(activeDesc);
            if (s_buildHudDescText != null) s_buildHudDescText.text = activeDesc;
        }
        else if (s_surveyorHudTitle != null)
        {
            HoeRoadSurveyor.SetDynamicPieceDescription(null);
            s_surveyorHudTitle.text = $"Survey Road  •  {statusText}";
        }

        var body = new System.Text.StringBuilder(256);
        if (required.Count > 0)
        {
            var matParts = new List<string>(required.Count);
            foreach (var kv in required)
            {
                int have = deposited.TryGetValue(kv.Key, out int h) ? h : 0;
                string col = have >= kv.Value ? "#80FF98" : "#FFCC66";
                matParts.Add(string.Format(CultureInfo.InvariantCulture, "<color={0}>{1}: {2}/{3}</color>",
                    col, PlayerRoadCost.DisplayNameFor(kv.Key), have, kv.Value));
            }
            body.Append("Materials: ").Append(string.Join("   ", matParts));
        }
        PlayerRoadConstructionYard.IsExpired(yardZdo, PlayerRoadSettings.Current, out long remSec);
        if (remSec >= 0L)
        {
            if (body.Length > 0) body.Append("   •   ");
            body.Append($"<color=#CCCCCC>Expires in {PlayerRoadConstructionYard.FormatExpiryRemaining(remSec)}</color>");
        }

        if (s_surveyorHudBody != null)
        {
            s_surveyorHudBody.gameObject.SetActive(body.Length > 0);
            s_surveyorHudBody.text = body.ToString();
        }

        string clearKey = HoeRoadSurveyor.ClearPromptLabel();
        string useKey = HoeRoadSurveyor.IsGamepadActive() ? "X" : "E";
        string cancelPrompt = HoeRoadSurveyor.IsCancelYardArmed
            ? $"<color=#FF8844><b>[{clearKey}] Press Again to Take It Down!</b></color>"
            : $"<color=#FFD966><b>[{clearKey}]</b></color> Take Down Construction Yard";
        if (s_surveyorHudControls != null)
            s_surveyorHudControls.text = $"{cancelPrompt}   •   <color=#CCCCCC>[{useKey}] at the yard to build</color>";
    }

    private static RectTransform? FindBuildHudOverlayHost(Hud hud)
    {
        s_buildHudDescText = null;
        if (hud.m_buildHud == null || !hud.m_buildHud.activeInHierarchy) return null;

        // Find the bottom-center piece info panel inside Hud.m_buildHud (the smoky box showing "Survey Road" + description).
        TMP_Text? desc = hud.m_pieceDescription;
        TMP_Text? title = hud.m_buildSelection;
        if (desc == null || title == null)
        {
            foreach (TMP_Text t in hud.m_buildHud.GetComponentsInChildren<TMP_Text>(includeInactive: true))
            {
                if (!t.gameObject.activeInHierarchy) continue;
                if (t.transform.IsChildOf(s_surveyorHudRoot != null ? s_surveyorHudRoot.transform : null)) continue;
                string n = t.gameObject.name;
                if (desc == null && n.IndexOf("desc", StringComparison.OrdinalIgnoreCase) >= 0)
                    desc = t;
                else if (title == null && (n.IndexOf("name", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("selected", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("title", StringComparison.OrdinalIgnoreCase) >= 0))
                    title = t;
            }
        }
        s_buildHudDescText = desc;

        // Walk up from desc/title to find the smoky panel container RectTransform (width ~300..700 px).
        Transform? cursor = desc != null ? desc.transform.parent : (title != null ? title.transform.parent : hud.m_buildHud.transform);
        RectTransform? best = null;
        while (cursor != null && cursor != hud.m_rootObject.transform)
        {
            if (cursor is RectTransform rt && rt.rect.width >= 260f && rt.rect.width <= 900f && rt.rect.height >= 80f)
            {
                best = rt;
                if (rt.GetComponent<Image>() != null) break;
            }
            cursor = cursor.parent;
        }
        if (!s_loggedBuildHudLayout)
        {
            s_loggedBuildHudLayout = true;
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
                $"[PlayerRoadPreview] BuildHud host={(best != null ? best.name : "null")} rect={(best != null ? best.rect.ToString() : "n/a")} desc={(desc != null ? desc.name : "null")} font={(desc != null && desc.font != null ? desc.font.name : "null")}");
        }
        return best;
    }

    private static TMP_Text? ResolveVanillaTmpTemplate(Hud hud, bool preferHeader)
    {
        if (preferHeader && hud.m_buildSelection != null && hud.m_buildSelection.font != null) return hud.m_buildSelection;
        if (!preferHeader && hud.m_pieceDescription != null && hud.m_pieceDescription.font != null) return hud.m_pieceDescription;
        if (s_buildHudDescText != null && s_buildHudDescText.font != null) return s_buildHudDescText;
        if (hud.m_buildHud != null)
        {
            foreach (TMP_Text t in hud.m_buildHud.GetComponentsInChildren<TMP_Text>(includeInactive: true))
            {
                if (t.font != null && (s_surveyorHudRoot == null || !t.transform.IsChildOf(s_surveyorHudRoot.transform)))
                    return t;
            }
        }
        if (hud.m_hoverName != null && hud.m_hoverName.font != null) return hud.m_hoverName;
        if (InventoryGui.instance != null)
        {
            if (preferHeader && InventoryGui.instance.m_containerName != null && InventoryGui.instance.m_containerName.font != null)
                return InventoryGui.instance.m_containerName;
            if (InventoryGui.instance.m_containerWeight != null && InventoryGui.instance.m_containerWeight.font != null)
                return InventoryGui.instance.m_containerWeight;
        }
        return null;
    }

    private static void BuildNativeSurveyorHudUi(Hud hud, Transform parent, bool dockedInBuildHud)
    {
        if (s_surveyorHudRoot != null)
        {
            UnityEngine.Object.Destroy(s_surveyorHudRoot);
            s_surveyorHudRoot = null;
        }

        string rootName = dockedInBuildHud ? "PR_RoadSurveyorBottom" : "PR_RoadSurveyorFloating";
        var root = new GameObject(rootName, typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        root.transform.SetParent(parent, worldPositionStays: false);
        RectTransform rt = root.GetComponent<RectTransform>();
        s_surveyorHudRoot = root;

        VerticalLayoutGroup vlg = root.GetComponent<VerticalLayoutGroup>();
        vlg.childAlignment = TextAnchor.LowerCenter;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        ContentSizeFitter fitter = root.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        TMP_Text? titleTemplate = ResolveVanillaTmpTemplate(hud, preferHeader: true);
        TMP_Text? bodyTemplate = ResolveVanillaTmpTemplate(hud, preferHeader: false) ?? titleTemplate;

        if (dockedInBuildHud)
        {
            // Sit cleanly inside the empty lower half of Valheim's native bottom-center "Survey Road" overlay box!
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, 8f);
            rt.sizeDelta = new Vector2(-16f, 64f);
            vlg.padding = new RectOffset(10, 10, 4, 4);
            vlg.spacing = 4f;
            s_surveyorHudTitle = null;
        }
        else
        {
            // Compact bottom-center Valheim smoky bar (only used if Hoe is put away while a road is actively building).
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, 44f);
            rt.sizeDelta = new Vector2(460f, 76f);
            vlg.padding = new RectOffset(16, 16, 10, 10);
            vlg.spacing = 4f;

            Image bgImg = root.AddComponent<Image>();
            Image? srcPanel = FindHudBuildPanelBackground(hud);
            if (srcPanel != null && srcPanel.sprite != null)
            {
                bgImg.sprite = srcPanel.sprite;
                bgImg.type = srcPanel.type;
                bgImg.material = srcPanel.material;
                bgImg.pixelsPerUnitMultiplier = srcPanel.pixelsPerUnitMultiplier;
                Color c = srcPanel.color;
                bgImg.color = new Color(c.r, c.g, c.b, Mathf.Max(c.a, 0.84f));
            }
            else
            {
                bgImg.color = new Color(0.06f, 0.05f, 0.04f, 0.84f);
            }
            bgImg.raycastTarget = false;

            s_surveyorHudTitle = CreateNativeTmpLabel(
                root.transform, "Title", titleTemplate,
                fontSize: 16.5f, alignment: TextAlignmentOptions.Center,
                color: titleTemplate != null ? titleTemplate.color : new Color(1.0f, 0.78f, 0.36f, 1f));
            s_surveyorHudTitle.fontStyle = FontStyles.Bold;
        }

        // Subtle warm gold hairline separator matching Valheim's native tooltips & build panels.
        var divider = new GameObject("Divider", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        divider.transform.SetParent(root.transform, false);
        Image divImg = divider.GetComponent<Image>();
        divImg.color = new Color(0.84f, 0.64f, 0.28f, 0.42f);
        divImg.raycastTarget = false;
        LayoutElement divLe = divider.GetComponent<LayoutElement>();
        divLe.minHeight = 1f;
        divLe.preferredHeight = 1f;

        s_surveyorHudBody = CreateNativeTmpLabel(
            root.transform, "Body", bodyTemplate,
            fontSize: 13.5f, alignment: TextAlignmentOptions.Center,
            color: Color.white);
        s_surveyorHudBody.lineSpacing = 3f;

        s_surveyorHudControls = CreateNativeTmpLabel(
            root.transform, "Controls", bodyTemplate,
            fontSize: 12.5f, alignment: TextAlignmentOptions.Center,
            color: new Color(0.90f, 0.91f, 0.93f, 1f));
        s_surveyorHudControls.lineSpacing = 2f;
    }

    private static Image? FindHudBuildPanelBackground(Hud hud)
    {
        if (hud.m_buildHud != null)
        {
            foreach (Image img in hud.m_buildHud.GetComponentsInChildren<Image>(includeInactive: true))
            {
                if (img.sprite == null) continue;
                string n = img.gameObject.name;
                if (n.IndexOf("bkg", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("panel", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("darken", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("bg", StringComparison.OrdinalIgnoreCase) >= 0)
                    return img;
            }
            foreach (Image img in hud.m_buildHud.GetComponentsInChildren<Image>(includeInactive: true))
            {
                if (img.sprite != null && img.rectTransform.rect.width > 120f && img.rectTransform.rect.height > 40f)
                    return img;
            }
        }
        if (InventoryGui.instance != null && InventoryGui.instance.m_container != null)
            return FindContainerBackgroundImage(InventoryGui.instance.m_container);
        return null;
    }

    internal static void Clear()
    {
        if (s_root != null) UnityEngine.Object.Destroy(s_root);
        s_root = null;
        s_dotPool.Clear();
        s_pinPool.Clear();
        s_yardGhostModel = null;
        s_yardGhostRoot = null;
        s_yardGhostPiece = null;
        s_yardGhostProjector = null;
        s_yardGhostMarker = null;
        s_yardGhostBuiltPosts = 0;
        s_yardGhostBuiltRadius = 0f;
        s_yardGhostTintState = -1;
        s_markGhostRoot = null;
        s_markGhostModel = null;
        s_markGhostPiece = null;
        s_markGhostMarker = null;
        s_markGhostTintState = -1;
        if (s_yardUiRoot != null) UnityEngine.Object.Destroy(s_yardUiRoot);
        s_yardUiRoot = null;
        s_yardUiRect = null;
        s_yardUiHeaderText = null;
        s_yardUiSubText = null;
        s_yardUiMaterialsText = null;
        s_yardUiBuildBtn = null;
        s_yardUiBuildBtnLabel = null;
        s_yardUiPullBtn = null;
        s_yardUiPullBtnLabel = null;
        s_yardUiCancelBtn = null;
        s_yardUiCancelBtnLabel = null;
        s_yardUiBoundYard = null;
        if (s_surveyorHudRoot != null) UnityEngine.Object.Destroy(s_surveyorHudRoot);
        s_surveyorHudRoot = null;
        s_surveyorHudTitle = null;
        s_surveyorHudBody = null;
        s_surveyorHudControls = null;
        s_refusalBeacon = null;
        s_startMarker = null;
        s_endMarker = null;
        s_fountainWispPrefab = null;
        s_fountainWispSearched = false;
        foreach (Material m in s_tintedWispMaterials.Values)
            if (m != null) UnityEngine.Object.Destroy(m);
        s_tintedWispMaterials.Clear();
        s_tintedToOriginalMaterial.Clear();
        s_wispAppliedColor.Clear();
        s_wispDistMeters?.Clear();
        s_wispEmerge?.Clear();
        s_wispPhase?.Clear();
        s_wispSinkAnchor?.Clear();
        s_wispCurrentColor?.Clear();
        s_wispMaterialsPrepared?.Clear();
        PlayerRoadConstructionYardComponent.ClearPreviewCache();
    }

    private static void HideNonWispMarkers()
    {
        for (int i = 0; i < s_pinPool.Count; i++)
            if (s_pinPool[i] != null && s_pinPool[i].activeSelf) s_pinPool[i].SetActive(false);
        if (s_refusalBeacon != null && s_refusalBeacon.activeSelf) s_refusalBeacon.SetActive(false);
        if (s_startMarker != null && s_startMarker.activeSelf) s_startMarker.SetActive(false);
        if (s_endMarker != null && s_endMarker.activeSelf) s_endMarker.SetActive(false);
        if (s_yardGhostRoot != null && s_yardGhostRoot.activeSelf) s_yardGhostRoot.SetActive(false);
        if (s_yardGhostMarker != null && s_yardGhostMarker.activeSelf) s_yardGhostMarker.SetActive(false);
        if (s_markGhostRoot != null && s_markGhostRoot.activeSelf) s_markGhostRoot.SetActive(false);
        if (s_markGhostMarker != null && s_markGhostMarker.activeSelf) s_markGhostMarker.SetActive(false);
    }

    private static void UpdateStartOfRoadMarker(
        IReadOnlyList<PreviewDot> dots,
        IReadOnlyList<PlayerRoadConstructionYardComponent.YardPreviewDot>? yardDots,
        IReadOnlyList<Vector2> marks,
        bool buildingLocked,
        float tNow,
        WorldGenerator? world)
    {
        if (s_root == null) return;
        Vector3? junction = null;
        Vector2 forward2 = Vector2.up;
        Color wispCol = StandardColor;

        if (dots.Count >= 2)
        {
            junction = dots[0].Position;
            Vector3 next = dots[1].Position;
            Vector2 d = new(next.x - junction.Value.x, next.z - junction.Value.z);
            if (d.sqrMagnitude > 0.001f) forward2 = d.normalized;
            wispCol = buildingLocked
                ? CommittedBuildColor
                : (PlayerRoadClientPlanner.State == ClientPlanState.Refused ? RefusalBeaconColor : StandardColor);
        }
        else if (yardDots != null && yardDots.Count >= 2)
        {
            junction = yardDots[0].Position;
            Vector3 next = yardDots[1].Position;
            Vector2 d = new(next.x - junction.Value.x, next.z - junction.Value.z);
            if (d.sqrMagnitude > 0.001f) forward2 = d.normalized;
            wispCol = CommittedBuildColor;
        }

        if (!junction.HasValue)
        {
            if (s_startMarker != null && s_startMarker.activeSelf) s_startMarker.SetActive(false);
            return;
        }

        // Place the start stake on the grass shoulder beside the junction, clear of BOTH the existing paved road
        // and the new planned roadbed (stepping forward out of a T-junction + sideways off the new road's centerline).
        Vector2 right2 = new(forward2.y, -forward2.x);
        float halfW = RoadConstants.RoadWidth * 0.5f;
        float existingRoadClearance = halfW + 0.90f;
        Vector2 j2 = new(junction.Value.x, junction.Value.z);

        Vector2 chosen = j2 + forward2 * (halfW + 1.8f) + right2 * (halfW + 1.35f);
        bool foundClear = false;
        bool foundLand = false;
        Vector2 firstLand = chosen;
        for (int step = 0; step < 3 && !foundClear; step++)
        {
            float fwdOff = halfW + (step == 0 ? 1.8f : (step == 1 ? 3.8f : 6.0f));
            float sideOff = halfW + (step == 0 ? 1.35f : 1.55f);
            for (int side = 0; side < 2; side++)
            {
                float sign = side == 0 ? 1f : -1f;
                Vector2 cand = j2 + forward2 * fwdOff + right2 * (sign * sideOff);
                if (world != null && !RoadWater.Walked(world, cand)) continue;
                if (!foundLand)
                {
                    firstLand = cand;
                    foundLand = true;
                }
                if (RoadSpatialGrid.TryGetRoadHeightWithin(cand, existingRoadClearance, out _)) continue;
                chosen = cand;
                foundClear = true;
                break;
            }
        }
        if (!foundClear && foundLand)
            chosen = firstLand;

        // Don't double-up if a pinned guide mark already sits right next to the start stake.
        for (int i = 0; i < marks.Count; i++)
        {
            if (Vector2.Distance(marks[i], chosen) < 2.2f)
            {
                if (s_startMarker != null && s_startMarker.activeSelf) s_startMarker.SetActive(false);
                return;
            }
        }

        float gy = world != null
            ? RoadNetworkGenerator.GroundBeforeRoads(chosen.x, chosen.y, world)
            : (junction.Value.y - PlayerRoadClientPlanner.PreviewDotHoverHeight);
        if (RoadSpatialGrid.TryGetRoadHeightWithin(chosen, PlayerRoadPolicy.AnchorSnapRadius, out float rh))
            gy = Mathf.Max(gy, rh);

        if (s_startMarker == null)
            s_startMarker = CreateSurveyStakeMarker(s_root.transform, "RoadStartPost", isDestination: false);

        if (!s_startMarker.activeSelf) s_startMarker.SetActive(true);
        s_startMarker.transform.position = new Vector3(chosen.x, gy, chosen.y);
        float roadYaw = Mathf.Atan2(forward2.x, forward2.y) * Mathf.Rad2Deg;
        s_startMarker.transform.rotation = Quaternion.Euler(0f, roadYaw, 0f);
        AnimateMarkerSwirlWisps(s_startMarker, wispCol, isDestination: false, tNow, seedOffset: 4.19f);
    }

    private static void UpdateEndOfRoadMarker(
        IReadOnlyList<PreviewDot> dots,
        IReadOnlyList<PlayerRoadConstructionYardComponent.YardPreviewDot>? yardDots,
        IReadOnlyList<Vector2> marks,
        bool suppressForLiveGhost,
        bool buildingLocked,
        float tNow,
        WorldGenerator? world)
    {
        if (s_root == null) return;
        if (suppressForLiveGhost)
        {
            if (s_endMarker != null && s_endMarker.activeSelf) s_endMarker.SetActive(false);
            return;
        }

        Vector3? endPos = null;
        float roadYaw = 0f;
        Color wispCol = StandardColor;
        if (dots.Count > 0)
        {
            Vector3 p = dots[dots.Count - 1].Position;
            float gy = world != null ? RoadNetworkGenerator.GroundBeforeRoads(p.x, p.z, world) : (p.y - PlayerRoadClientPlanner.PreviewDotHoverHeight);
            if (RoadSpatialGrid.TryGetRoadHeightWithin(new Vector2(p.x, p.z), PlayerRoadPolicy.AnchorSnapRadius, out float rh))
                gy = Mathf.Max(gy, rh);
            endPos = new Vector3(p.x, gy, p.z);
            if (dots.Count >= 2)
            {
                Vector3 prev = dots[dots.Count - 2].Position;
                Vector2 dir = new(p.x - prev.x, p.z - prev.z);
                if (dir.sqrMagnitude > 0.001f) roadYaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
            }
            wispCol = buildingLocked
                ? CommittedBuildColor
                : (PlayerRoadClientPlanner.State == ClientPlanState.Refused ? RefusalBeaconColor : StandardColor);
        }
        else if (yardDots != null && yardDots.Count > 0)
        {
            Vector3 p = yardDots[yardDots.Count - 1].Position;
            float gy = world != null ? RoadNetworkGenerator.GroundBeforeRoads(p.x, p.z, world) : (p.y - PlayerRoadClientPlanner.PreviewDotHoverHeight);
            endPos = new Vector3(p.x, gy, p.z);
            if (yardDots.Count >= 2)
            {
                Vector3 prev = yardDots[yardDots.Count - 2].Position;
                Vector2 dir = new(p.x - prev.x, p.z - prev.z);
                if (dir.sqrMagnitude > 0.001f) roadYaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
            }
            wispCol = CommittedBuildColor;
        }

        if (endPos.HasValue && marks.Count > 0)
        {
            // If a pinned checkpoint stake already marks the route's end (including right after Tether ON -> OFF),
            // don't spawn a duplicate end-of-road stake next to it!
            Vector2 end2 = new(endPos.Value.x, endPos.Value.z);
            for (int i = 0; i < marks.Count; i++)
            {
                if (Vector2.Distance(marks[i], end2) <= 8.5f)
                {
                    if (s_endMarker != null && s_endMarker.activeSelf) s_endMarker.SetActive(false);
                    return;
                }
            }
        }

        if (!endPos.HasValue)
        {
            if (s_endMarker != null && s_endMarker.activeSelf) s_endMarker.SetActive(false);
            return;
        }

        if (s_endMarker == null)
            s_endMarker = CreateSurveyStakeMarker(s_root.transform, "RoadEndPost", isDestination: true);

        if (!s_endMarker.activeSelf) s_endMarker.SetActive(true);
        s_endMarker.transform.position = endPos.Value;
        s_endMarker.transform.rotation = Quaternion.Euler(0f, roadYaw, 0f);
        AnimateMarkerSwirlWisps(s_endMarker, wispCol, isDestination: true, tNow, seedOffset: 0.37f);
    }

    private static float ComputeRoadYawNearPoint<T>(IReadOnlyList<T> dots, Func<T, Vector3> at, Vector2 point)
    {
        if (dots.Count < 2) return 0f;
        int bestIdx = 0;
        float bestSq = float.PositiveInfinity;
        for (int i = 0; i < dots.Count; i++)
        {
            Vector3 p = at(dots[i]);
            float dx = p.x - point.x;
            float dz = p.z - point.y;
            float dSq = dx * dx + dz * dz;
            if (dSq < bestSq)
            {
                bestSq = dSq;
                bestIdx = i;
            }
        }
        int i0 = Math.Max(0, bestIdx - 1);
        int i1 = Math.Min(dots.Count - 1, bestIdx + 1);
        Vector3 a = at(dots[i0]);
        Vector3 b = at(dots[i1]);
        Vector2 dir = new(b.x - a.x, b.z - a.z);
        return dir.sqrMagnitude > 0.001f ? Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg : 0f;
    }

    private static void AnimateMarkerSwirlWisps(GameObject markerRoot, Color color, bool isDestination, float tNow, float seedOffset)
    {
        Transform? swirlRoot = markerRoot.transform.Find("MarkerSwirlWisps");
        if (swirlRoot == null) return;
        int count = swirlRoot.childCount;
        float baseY = isDestination ? 2.15f : 1.70f;
        float minR = isDestination ? 0.42f : 0.34f;
        float maxR = isDestination ? 0.82f : 0.62f;

        for (int i = 0; i < count; i++)
        {
            GameObject wisp = swirlRoot.GetChild(i).gameObject;
            if (!wisp.activeSelf) wisp.SetActive(true);

            // Fountain-like swirling 3D orbital loops around the upper mast (varied speeds, radii, and vertical helices).
            float dir = (i & 1) == 0 ? 1f : -1f;
            float omega = (1.35f + (i % 3) * 0.38f) * dir;
            float angle = tNow * omega + seedOffset + i * (Mathf.PI * 2f / Math.Max(1, count));
            float radius = Mathf.Lerp(minR, maxR, 0.5f + 0.5f * Mathf.Sin(tNow * (0.95f + i * 0.27f) + seedOffset + i * 1.4f));
            float yOff = baseY
                + 0.48f * Mathf.Sin(tNow * (1.25f + i * 0.31f) + seedOffset + i * 2.1f)
                + 0.16f * Mathf.Cos(tNow * 2.6f + i * 1.7f);

            wisp.transform.localPosition = new Vector3(Mathf.Cos(angle) * radius, yOff, Mathf.Sin(angle) * radius);

            bool isNativeWisp = wisp.name.StartsWith("RoadWisp_", StringComparison.Ordinal);
            float scale = isNativeWisp ? (isDestination ? 1.05f : 0.92f) : 0.14f;
            if (isNativeWisp && Player.m_localPlayer != null)
            {
                float viewDist = Vector3.Distance(Player.m_localPlayer.transform.position, wisp.transform.position);
                if (viewDist > 25f)
                    scale *= Mathf.Lerp(1f, 1.55f, Mathf.Clamp01((viewDist - 25f) / 90f));
            }
            wisp.transform.localScale = Vector3.one * scale;
            ApplyWispTint(wisp, color, isNativeWisp ? null : s_matPin);
        }
    }

    private static GameObject CreateSurveyStakeMarker(Transform parent, string name, bool isDestination)
    {
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);

        // Tall Viking surveyor mast (Core Wood + inline Longship guy-wire ropes to ground stakes + barrel/crate accent).
        PlayerRoadConstructionYardComponent.BuildSurveyorPostVisuals(root.transform, isDestination);

        // Fountain-style swirling wisps orbiting the top of the surveyor post.
        var swirlRoot = new GameObject("MarkerSwirlWisps");
        swirlRoot.transform.SetParent(root.transform, false);
        int swirlCount = isDestination ? 4 : 3;
        for (int i = 0; i < swirlCount; i++)
        {
            GameObject wisp = CreateRoadWisp(swirlRoot.transform, (isDestination ? 900 : 700) + i);
            wisp.SetActive(true);
        }

        return root;
    }

    private delegate Vector3 WispPathSampler(float u, out Vector3 tangent, out Color color, out Material? fallbackMat, out bool isLiveTail);

    private static void EnsureWispTrackingSize(int needed)
    {
        s_wispDistMeters ??= new List<float>();
        s_wispEmerge ??= new List<float>();
        s_wispPhase ??= new List<int>();
        s_wispSinkAnchor ??= new List<Vector3>();
        s_wispCurrentColor ??= new List<Color>();
        while (s_wispDistMeters.Count < needed) s_wispDistMeters.Add(0f);
        while (s_wispEmerge.Count < needed) s_wispEmerge.Add(0f);
        while (s_wispPhase.Count < needed) s_wispPhase.Add(0);
        while (s_wispSinkAnchor.Count < needed) s_wispSinkAnchor.Add(Vector3.zero);
        while (s_wispCurrentColor.Count < needed) s_wispCurrentColor.Add(Color.clear);
    }

    private static bool TickAllWispsSinking(float dt)
    {
        EnsureWispTrackingSize(s_dotPool.Count);
        List<float> wispEmerge = s_wispEmerge!;
        List<int> wispPhase = s_wispPhase!;
        List<Vector3> wispSinkAnchor = s_wispSinkAnchor!;
        bool anyStillVisible = false;
        const float sinkRate = 1.45f; // ~0.7 s smooth descent underground
        const float undergroundDrop = 1.85f;
        for (int i = 0; i < s_dotPool.Count; i++)
        {
            GameObject go = s_dotPool[i];
            if (go == null || !go.activeSelf)
            {
                wispPhase[i] = 0;
                wispEmerge[i] = 0f;
                continue;
            }
            if (wispPhase[i] != 3)
            {
                wispPhase[i] = 3;
                wispSinkAnchor[i] = go.transform.position;
                if (wispEmerge[i] <= 0.01f) wispEmerge[i] = 1f;
            }
            wispEmerge[i] = Mathf.Max(0f, wispEmerge[i] - dt * sinkRate);
            float eased = Mathf.SmoothStep(0f, 1f, wispEmerge[i]);
            Vector3 anchor = wispSinkAnchor[i];
            go.transform.position = new Vector3(anchor.x, anchor.y - (1f - eased) * undergroundDrop, anchor.z);
            if (wispEmerge[i] <= 0.001f)
            {
                wispPhase[i] = 0;
                ClearWispTrails(go);
                go.SetActive(false);
            }
            else
            {
                anyStillVisible = true;
            }
        }
        return anyStillVisible;
    }

    private static void TickWispPool(
        int wispCount,
        float routeMeters,
        float maxU,
        float tNow,
        float dt,
        bool buildingLocked,
        WispPathSampler samplePath)
    {
        EnsureWispTrackingSize(s_dotPool.Count);
        List<float> wispDistMeters = s_wispDistMeters!;
        List<float> wispEmerge = s_wispEmerge!;
        List<int> wispPhase = s_wispPhase!;
        List<Vector3> wispSinkAnchor = s_wispSinkAnchor!;
        List<Color> wispCurrentColor = s_wispCurrentColor!;
        float metersPerU = routeMeters / Math.Max(0.01f, maxU);
        const float emergeRate = 1.35f; // ~0.75 s gentle rise out of the ground before gliding
        const float sinkRate = 1.45f;   // ~0.70 s gentle dive underground before despawning/respawning
        const float undergroundDrop = 1.85f;

        for (int i = 0; i < s_dotPool.Count; i++)
        {
            GameObject go = s_dotPool[i];
            if (go == null) continue;
            bool isWisp = go.name.StartsWith("RoadWisp_", StringComparison.Ordinal);

            // Pool slots beyond current wispCount sink gently into the earth instead of snapping off.
            if (i >= wispCount)
            {
                if (!go.activeSelf)
                {
                    wispPhase[i] = 0;
                    wispEmerge[i] = 0f;
                    continue;
                }
                if (wispPhase[i] != 3)
                {
                    wispPhase[i] = 3;
                    wispSinkAnchor[i] = go.transform.position;
                    if (wispEmerge[i] <= 0.01f) wispEmerge[i] = 1f;
                }
                wispEmerge[i] = Mathf.Max(0f, wispEmerge[i] - dt * sinkRate);
                float sinkEase = Mathf.SmoothStep(0f, 1f, wispEmerge[i]);
                Vector3 anchor = wispSinkAnchor[i];
                go.transform.position = new Vector3(anchor.x, anchor.y - (1f - sinkEase) * undergroundDrop, anchor.z);
                if (wispEmerge[i] <= 0.001f)
                {
                    wispPhase[i] = 0;
                    ClearWispTrails(go);
                    go.SetActive(false);
                }
                continue;
            }

            float speedMult = Mathf.Lerp(0.65f, 1.45f, WispHash01(i, 1));
            int phase = wispPhase[i];

            // Newly activated wisp: spawn underground at a stable count-independent golden-ratio position and rise up first!
            if (!go.activeSelf || phase == 0)
            {
                float goldenFrac = Mathf.Repeat((i + 1) * 0.61803399f + (WispHash01(i, 2) - 0.5f) * 0.08f, 1f);
                wispDistMeters[i] = goldenFrac * routeMeters;
                wispEmerge[i] = 0f;
                wispPhase[i] = 1;
                phase = 1;
                go.SetActive(true);
            }

            if (phase == 3)
            {
                wispEmerge[i] = Mathf.Max(0f, wispEmerge[i] - dt * sinkRate);
                float sinkEase = Mathf.SmoothStep(0f, 1f, wispEmerge[i]);
                Vector3 anchor = wispSinkAnchor[i];
                go.transform.position = new Vector3(anchor.x, anchor.y - (1f - sinkEase) * undergroundDrop, anchor.z);
                if (wispEmerge[i] <= 0.001f)
                {
                    wispPhase[i] = 1;
                    wispEmerge[i] = 0f;
                    ClearWispTrails(go);
                }
                continue;
            }

            float emerge = wispEmerge[i];
            if (phase == 1)
            {
                emerge = Mathf.Min(1f, emerge + dt * emergeRate);
                wispEmerge[i] = emerge;
                if (emerge >= 0.999f)
                {
                    wispPhase[i] = 2;
                    phase = 2;
                }
            }

            // Organic overlapping firefly patrol loops around a count-independent golden-ratio anchor along the road.
            float anchorFrac = Mathf.Repeat((i + 1) * 0.61803399f, 1f);
            float loopHalf = Mathf.Min(routeMeters * 0.45f, Mathf.Lerp(5.5f, 10.5f, WispHash01(i, 5)));
            float centerM = Mathf.Lerp(loopHalf, Mathf.Max(loopHalf, routeMeters - loopHalf), anchorFrac);
            float loopOmega = Mathf.Lerp(0.45f, 0.80f, WispHash01(i, 7));
            float angle = tNow * loopOmega * speedMult + WispHash01(i, 8) * (Mathf.PI * 2f);
            float lateralBias = Mathf.Sin(angle) * 0.22f;
            float dist = Mathf.Clamp(centerM + Mathf.Cos(angle) * loopHalf, 0f, routeMeters);
            wispDistMeters[i] = dist;
            float u = dist / Math.Max(0.01f, metersPerU);

            ComputeWispFlutter(i, tNow, lateralBias, out float sway, out float bob);
            Vector3 basePos = samplePath(u, out Vector3 tangent, out Color col, out Material? fallbackMat, out bool isLiveTail);
            Vector3 right = new(tangent.z, 0f, -tangent.x);
            if (right.sqrMagnitude < 0.0001f) right = Vector3.right;
            else right.Normalize();

            float easedEmerge = Mathf.SmoothStep(0f, 1f, emerge);
            float yOffset = bob - (1f - easedEmerge) * undergroundDrop;
            Vector3 targetPos = basePos + right * sway + new Vector3(0f, yOffset, 0f);

            if (emerge < 0.08f)
            {
                // Snap silently while still buried underground so trails never streak across the map.
                go.transform.position = targetPos;
                ClearWispTrails(go);
            }
            else if ((go.transform.position - targetPos).sqrMagnitude > 36f)
            {
                // Large route jump (e.g. player switched sides of road): gracefully sink old spot and re-emerge on new route.
                wispPhase[i] = 3;
                wispSinkAnchor[i] = go.transform.position;
                continue;
            }
            else
            {
                float follow = 1f - Mathf.Exp(-dt * 8.5f);
                Vector3 cur = go.transform.position;
                go.transform.position = new Vector3(
                    Mathf.Lerp(cur.x, targetPos.x, follow),
                    Mathf.Lerp(cur.y, targetPos.y, Mathf.Min(1f, follow * 1.35f)),
                    Mathf.Lerp(cur.z, targetPos.z, follow));
            }

            float baseScale = isWisp
                ? (buildingLocked ? 1.05f : (isLiveTail ? 0.90f : 1.0f))
                : (buildingLocked ? 0.16f : (isLiveTail ? 0.13f : 0.15f));
            float pulse = isWisp ? 0.07f : 0.02f;
            float pulseFreq = Mathf.Lerp(3.2f, 5.6f, WispHash01(i, 19));
            float pulsePhase = WispHash01(i, 20) * (Mathf.PI * 2f);
            float scale = (baseScale + pulse * Mathf.Sin(tNow * pulseFreq + pulsePhase)) * Mathf.Lerp(0.35f, 1f, easedEmerge);
            // Gently boost scale at long viewing distances (>25 m) so wisps remain clearly readable far down the route.
            if (isWisp && Player.m_localPlayer != null)
            {
                float viewDist = Vector3.Distance(Player.m_localPlayer.transform.position, go.transform.position);
                if (viewDist > 25f)
                    scale *= Mathf.Lerp(1f, 1.55f, Mathf.Clamp01((viewDist - 25f) / 90f));
            }
            go.transform.localScale = Vector3.one * scale;

            // Smoothly fade wisp & trailing dust color when crossing between regular road, bridge, stairs, and earthwork.
            Color curCol = wispCurrentColor[i];
            if (curCol.a <= 0.001f || emerge < 0.08f)
            {
                curCol = col;
            }
            else
            {
                float colorBlend = 1f - Mathf.Exp(-dt * 4.8f);
                curCol = Color.Lerp(curCol, col, colorBlend);
            }
            wispCurrentColor[i] = curCol;
            ApplyWispTint(go, curCol, isWisp ? null : fallbackMat);
        }
    }

    private static void ComputeWispFlutter(int index, float tNow, float lateralBias, out float lateralMeters, out float bobOffsetMeters)
    {
        // Tighter organic centerline flutter (+/-0.90 m max) so wisps stray naturally while clearly tracing the road center.
        float lf1 = Mathf.Lerp(0.45f, 0.82f, WispHash01(index, 9));
        float la1 = Mathf.Lerp(0.36f, 0.52f, WispHash01(index, 10));
        float lp1 = WispHash01(index, 11) * (Mathf.PI * 2f);

        float lf2 = Mathf.Lerp(1.18f, 1.85f, WispHash01(index, 12));
        float la2 = Mathf.Lerp(0.18f, 0.28f, WispHash01(index, 13));
        float lp2 = WispHash01(index, 14) * (Mathf.PI * 2f);

        float lf3 = Mathf.Lerp(2.35f, 3.55f, WispHash01(index, 15));
        float la3 = Mathf.Lerp(0.06f, 0.12f, WispHash01(index, 16));
        float lp3 = WispHash01(index, 17) * (Mathf.PI * 2f);

        float rawLateral = lateralBias
            + la1 * Mathf.Sin(tNow * lf1 + lp1)
            + la2 * Mathf.Sin(tNow * lf2 + lp2)
            + la3 * Mathf.Sin(tNow * lf3 + lp3);
        lateralMeters = Mathf.Clamp(rawLateral, -0.90f, 0.90f);

        float vf1 = Mathf.Lerp(0.61f, 1.07f, WispHash01(index, 21));
        float va1 = Mathf.Lerp(0.22f, 0.32f, WispHash01(index, 22));
        float vp1 = WispHash01(index, 23) * (Mathf.PI * 2f);

        float vf2 = Mathf.Lerp(1.67f, 2.53f, WispHash01(index, 24));
        float va2 = Mathf.Lerp(0.10f, 0.16f, WispHash01(index, 25));
        float vp2 = WispHash01(index, 26) * (Mathf.PI * 2f);

        float vf3 = Mathf.Lerp(3.17f, 4.39f, WispHash01(index, 27));
        float va3 = Mathf.Lerp(0.04f, 0.08f, WispHash01(index, 28));
        float vp3 = WispHash01(index, 29) * (Mathf.PI * 2f);

        float rawBob = 0.22f
            + va1 * Mathf.Sin(tNow * vf1 + vp1)
            + va2 * Mathf.Sin(tNow * vf2 + vp2)
            + va3 * Mathf.Sin(tNow * vf3 + vp3);
        bobOffsetMeters = Mathf.Clamp(rawBob, -0.25f, 0.72f);
    }

    private static void HideAll()
    {
        if (s_root != null && s_root.activeSelf) s_root.SetActive(false);
    }

    private static void EnsureRootAndMaterials()
    {
        if (s_root == null)
        {
            s_root = new GameObject("ProceduralRoads_PlayerPreview");
            UnityEngine.Object.DontDestroyOnLoad(s_root);

            s_matStandard = MakeGlowMaterial(StandardColor);
            s_matHeavy = MakeGlowMaterial(HeavyEarthworkColor);
            s_matBridge = MakeGlowMaterial(BridgeColor);
            s_matStair = MakeGlowMaterial(StairColor);
            s_matPin = MakeGlowMaterial(GuidePinColor);
            s_matRefusal = MakeGlowMaterial(RefusalBeaconColor);
            s_matCommitted = MakeGlowMaterial(CommittedBuildColor);

            s_refusalBeacon = CreateRefusalBeacon(s_root.transform);
            if (s_refusalBeacon != null) s_refusalBeacon.SetActive(false);

            s_yardGhostRoot = new GameObject("YardPlacementGhost");
            s_yardGhostRoot.transform.SetParent(s_root.transform, false);
            s_yardGhostRoot.SetActive(false);
        }
    }

    private static void EnsurePoolSize(List<GameObject> pool, int needed, bool isPin)
    {
        if (s_root == null) return;
        // Upgrade any legacy sphere dots or older wisp pool items in-place (supports live hot-reload) to authentic piece_wisplure wisps.
        if (!isPin && ZNetScene.instance != null)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i] != null && !pool[i].name.StartsWith("RoadWisp_", StringComparison.Ordinal))
                {
                    s_wispAppliedColor.Remove(pool[i].GetInstanceID());
                    UnityEngine.Object.Destroy(pool[i]);
                    pool[i] = CreateRoadWisp(s_root.transform, i);
                }
            }
        }
        while (pool.Count < needed)
        {
            if (isPin)
            {
                GameObject go = CreateSurveyStakeMarker(s_root.transform, $"GuideMarkPost_{pool.Count}", isDestination: false);
                go.SetActive(false);
                pool.Add(go);
            }
            else
            {
                pool.Add(CreateRoadWisp(s_root.transform, pool.Count));
            }
        }
    }

    internal static int ComputeWispCount(int dotCount)
    {
        if (dotCount <= 1) return dotCount;
        // Lush firefly density (~3x original): ~1 wisp per 2.33 m of preview route, clamped to 15..132.
        float routeMeters = (dotCount - 1) * PlayerRoadClientPlanner.PreviewDotSpacing;
        return Mathf.Clamp(Mathf.RoundToInt(routeMeters / 2.33f), 15, 132);
    }

    private static float WispHash01(int index, int salt)
    {
        uint x = unchecked((uint)(index + 1) * 0x9E3779B9u ^ (uint)(salt + 17) * 0x85EBCA6Bu);
        x ^= x >> 16;
        x = unchecked(x * 0x7FEB352Du);
        x ^= x >> 15;
        x = unchecked(x * 0x846CA68Bu);
        x ^= x >> 16;
        return (x & 0x00FFFFFFu) / 16777215f;
    }

    private static Vector3 SamplePreviewDotPath(
        IReadOnlyList<PreviewDot> dots,
        float u,
        out Vector3 tangent,
        out PreviewDotKind kind,
        out Color blendedColor,
        out bool isLiveTail)
    {
        int last = dots.Count - 1;
        if (last <= 0)
        {
            tangent = Vector3.forward;
            kind = dots[0].Kind;
            blendedColor = ColorFor(kind);
            isLiveTail = dots[0].IsLiveTail;
            return dots[0].Position;
        }
        int i0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, last - 1);
        int i1 = i0 + 1;
        float t = Mathf.Clamp01(u - i0);
        Vector3 p0 = dots[i0].Position;
        Vector3 p1 = dots[i1].Position;
        tangent = p1 - p0;
        int nearest = t < 0.5f ? i0 : i1;
        kind = dots[nearest].Kind;
        Color c0 = ColorFor(dots[i0].Kind);
        Color c1 = ColorFor(dots[i1].Kind);
        blendedColor = dots[i0].Kind == dots[i1].Kind ? c0 : Color.Lerp(c0, c1, t);
        isLiveTail = dots[nearest].IsLiveTail;
        return Vector3.Lerp(p0, p1, t);
    }

    private static Vector3 SampleYardDotPath(
        IReadOnlyList<PlayerRoadConstructionYardComponent.YardPreviewDot> dots,
        float u,
        out Vector3 tangent,
        out bool overWater)
    {
        int last = dots.Count - 1;
        if (last <= 0)
        {
            tangent = Vector3.forward;
            overWater = dots[0].OverWater;
            return dots[0].Position;
        }
        int i0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, last - 1);
        int i1 = i0 + 1;
        float t = Mathf.Clamp01(u - i0);
        Vector3 p0 = dots[i0].Position;
        Vector3 p1 = dots[i1].Position;
        tangent = p1 - p0;
        overWater = (t < 0.5f ? dots[i0] : dots[i1]).OverWater;
        return Vector3.Lerp(p0, p1, t);
    }

    private static void ClearWispTrails(GameObject go)
    {
        TrailRenderer[] trails = go.GetComponentsInChildren<TrailRenderer>(includeInactive: true);
        for (int i = 0; i < trails.Length; i++)
            trails[i].Clear();
    }

    private static GameObject? ResolveFountainWispPrefab()
    {
        if (s_fountainWispSearched && s_fountainWispPrefab != null
            && s_fountainWispPrefab.name.IndexOf("Ember", StringComparison.OrdinalIgnoreCase) < 0)
            return s_fountainWispPrefab;
        ZNetScene? scene = ZNetScene.instance;
        if (scene == null || scene.m_prefabs == null || scene.m_prefabs.Count == 0) return null;
        s_fountainWispSearched = true;

        // Authoritative lookup: read m_wispPrefab directly off Valheim's Mistlands Wisp Fountain (piece_wisplure)
        // so we never accidentally pick Ashlands' piece_EternalPyre (LuredFaderEmber).
        GameObject? fountain = scene.GetPrefab("piece_wisplure");
        if (fountain != null)
        {
            WispSpawner? fountainSpawner = fountain.GetComponentInChildren<WispSpawner>(includeInactive: true);
            if (fountainSpawner != null && fountainSpawner.m_wispPrefab != null)
            {
                s_fountainWispPrefab = fountainSpawner.m_wispPrefab;
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
                    $"[PlayerRoadPreview] Resolved authentic Wisp Fountain prefab '{s_fountainWispPrefab.name}' from '{fountain.name}'.");
                return s_fountainWispPrefab;
            }
        }

        // Fallback scan across other WispSpawner prefabs, explicitly skipping Ashlands embers.
        for (int i = 0; i < scene.m_prefabs.Count; i++)
        {
            GameObject? prefab = scene.m_prefabs[i];
            if (prefab == null) continue;
            if (prefab.name.IndexOf("Pyre", StringComparison.OrdinalIgnoreCase) >= 0) continue;
            WispSpawner? spawner = prefab.GetComponentInChildren<WispSpawner>(includeInactive: true);
            if (spawner != null && spawner.m_wispPrefab != null
                && spawner.m_wispPrefab.name.IndexOf("Ember", StringComparison.OrdinalIgnoreCase) < 0)
            {
                s_fountainWispPrefab = spawner.m_wispPrefab;
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug(
                    $"[PlayerRoadPreview] Resolved authentic Wisp Fountain prefab '{s_fountainWispPrefab.name}' from '{prefab.name}'.");
                return s_fountainWispPrefab;
            }
        }

        s_fountainWispPrefab = scene.GetPrefab("Wisp") ?? scene.GetPrefab("demister_ball");
        return s_fountainWispPrefab;
    }

    private static GameObject CreateRoadWisp(Transform parent, int index)
    {
        GameObject? src = ResolveFountainWispPrefab();
        if (src != null)
        {
            bool isDemisterFallback = string.Equals(src.name, "demister_ball", StringComparison.Ordinal);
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
            if (clone != null)
            {
                clone.name = $"RoadWisp_{index}";
                StripWispGameplayComponents(clone, keepSubtleLight: (index % 14) == 0);
                TuneWispForRoadPreview(clone, shrinkDemisterFallback: isDemisterFallback);
                clone.SetActive(false);
                return clone;
            }
        }

        GameObject fallback = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        fallback.name = $"PreviewDot_{index}";
        fallback.transform.SetParent(parent, false);
        StripCollider(fallback);
        fallback.SetActive(false);
        return fallback;
    }

    /// <summary>Keeps native Wisp Fountain (<see cref="WispSpawner.m_wispPrefab"/>) visuals at their authentic delicate size while capping particles for smooth 45-56 wisp streams.</summary>
    private static void TuneWispForRoadPreview(GameObject root, bool shrinkDemisterFallback)
    {
        foreach (ParticleSystem ps in root.GetComponentsInChildren<ParticleSystem>(includeInactive: true))
        {
            ParticleSystem.MainModule main = ps.main;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            if (shrinkDemisterFallback) main.startSizeMultiplier *= 0.36f;
            main.maxParticles = Math.Min(main.maxParticles, 10);
        }
        foreach (LODGroup lod in root.GetComponentsInChildren<LODGroup>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(lod);
        foreach (TrailRenderer tr in root.GetComponentsInChildren<TrailRenderer>(includeInactive: true))
        {
            if (shrinkDemisterFallback) tr.widthMultiplier = Mathf.Min(tr.widthMultiplier, 0.09f);
            tr.time = Mathf.Min(tr.time, 0.75f);
            tr.minVertexDistance = 0.16f;
        }
    }

    private static void StripWispGameplayComponents(GameObject root, bool keepSubtleLight)
    {
        foreach (Demister d in root.GetComponentsInChildren<Demister>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(d);
        foreach (LuredWisp w in root.GetComponentsInChildren<LuredWisp>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(w);
        foreach (ParticleSystemForceField f in root.GetComponentsInChildren<ParticleSystemForceField>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(f);
        foreach (ZSyncTransform zt in root.GetComponentsInChildren<ZSyncTransform>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(zt);
        foreach (ItemDrop id in root.GetComponentsInChildren<ItemDrop>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(id);
        foreach (ZNetView znv in root.GetComponentsInChildren<ZNetView>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(znv);
        bool keptOneLight = false;
        foreach (Light lt in root.GetComponentsInChildren<Light>(includeInactive: true))
        {
            if (keepSubtleLight && !keptOneLight)
            {
                keptOneLight = true;
                lt.shadows = LightShadows.None;
                lt.range = Mathf.Min(lt.range, 3.0f);
                lt.intensity = Mathf.Min(lt.intensity, 1.1f);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(lt);
            }
        }
        foreach (Collider c in root.GetComponentsInChildren<Collider>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(c);
        foreach (Rigidbody rb in root.GetComponentsInChildren<Rigidbody>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(rb);
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(includeInactive: true))
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
    }

    private static Material GetTintedWispMaterial(Material material, Color color, bool neutralBaseForVertexColor = false)
    {
        // Always key and clone from the authentic original prefab material, never an already-tinted clone,
        // so wisps crossing road/bridge/stair/earthwork segments reuse cached materials with zero drift or leaks.
        if (s_tintedToOriginalMaterial.TryGetValue(material.GetInstanceID(), out Material? orig) && orig != null)
            material = orig;

        Color32 c32 = color;
        int key = unchecked((material.GetInstanceID() * 397) ^ ((c32.r << 16) | (c32.g << 8) | c32.b) ^ (neutralBaseForVertexColor ? 0x77BB77 : 0));
        if (s_tintedWispMaterials.TryGetValue(key, out Material? cached) && cached != null)
            return cached;

        // Preserve the original material's luminance & alpha so additive particle shaders never blow out to HDR white!
        var tinted = new Material(material);
        if (tinted.HasProperty("_Color"))
        {
            Color origCol = tinted.GetColor("_Color");
            float lum = Mathf.Clamp(origCol.maxColorComponent, 0.15f, 1.0f);
            Color baseRgb = neutralBaseForVertexColor ? new Color(lum, lum, lum) : (color * lum);
            tinted.SetColor("_Color", new Color(baseRgb.r, baseRgb.g, baseRgb.b, origCol.a));
        }
        if (tinted.HasProperty("_TintColor"))
        {
            Color origTint = tinted.GetColor("_TintColor");
            float lum = Mathf.Clamp(origTint.maxColorComponent, 0.15f, 1.0f);
            Color baseRgb = neutralBaseForVertexColor ? new Color(lum, lum, lum) : (color * lum);
            tinted.SetColor("_TintColor", new Color(baseRgb.r, baseRgb.g, baseRgb.b, origTint.a));
        }
        if (!neutralBaseForVertexColor && tinted.HasProperty("_EmissionColor"))
        {
            Color origEm = tinted.GetColor("_EmissionColor");
            float emLum = origEm.maxColorComponent;
            if (emLum > 0.01f)
                tinted.SetColor("_EmissionColor", color * Mathf.Min(emLum, 1.35f));
        }

        s_tintedWispMaterials[key] = tinted;
        s_tintedToOriginalMaterial[tinted.GetInstanceID()] = material;
        return tinted;
    }

    private static void ApplyWispTint(GameObject go, Color color, Material? fallbackSphereMat)
    {
        int id = go.GetInstanceID();
        Color32 c32 = color;
        if (s_wispAppliedColor.TryGetValue(id, out Color32 applied)
            && applied.r == c32.r && applied.g == c32.g && applied.b == c32.b)
            return;
        s_wispAppliedColor[id] = c32;

        if (fallbackSphereMat != null)
        {
            // Fallback primitive sphere only: never overwrite an authentic Wisp Fountain prefab's translucent shader with Unlit/Color!
            foreach (MeshRenderer mr in go.GetComponentsInChildren<MeshRenderer>(includeInactive: true))
                mr.sharedMaterial = fallbackSphereMat;
        }
        else
        {
            s_wispMaterialsPrepared ??= new HashSet<int>();
            s_wispMpb ??= new MaterialPropertyBlock();
            if (s_wispMaterialsPrepared.Add(id))
            {
                // Prepare neutral-white alpha-preserving materials once per wisp instance so smooth color cross-fading
                // never clones new materials per frame while stripping Valheim's baked blue tint cleanly.
                foreach (ParticleSystemRenderer psr in go.GetComponentsInChildren<ParticleSystemRenderer>(includeInactive: true))
                {
                    if (psr.sharedMaterial != null)
                        psr.sharedMaterial = GetTintedWispMaterial(psr.sharedMaterial, Color.white, neutralBaseForVertexColor: true);
                    if (psr.trailMaterial != null)
                        psr.trailMaterial = GetTintedWispMaterial(psr.trailMaterial, Color.white, neutralBaseForVertexColor: true);
                }
                foreach (TrailRenderer tr in go.GetComponentsInChildren<TrailRenderer>(includeInactive: true))
                {
                    if (tr.sharedMaterial != null)
                        tr.sharedMaterial = GetTintedWispMaterial(tr.sharedMaterial, Color.white, neutralBaseForVertexColor: true);
                }
            }
            foreach (MeshRenderer mr in go.GetComponentsInChildren<MeshRenderer>(includeInactive: true))
            {
                Material? sm = mr.sharedMaterial;
                if (sm == null) continue;
                mr.GetPropertyBlock(s_wispMpb);
                if (sm.HasProperty("_Color"))
                {
                    Color origCol = sm.GetColor("_Color");
                    s_wispMpb.SetColor("_Color", new Color(color.r, color.g, color.b, origCol.a));
                }
                if (sm.HasProperty("_TintColor"))
                {
                    Color origTint = sm.GetColor("_TintColor");
                    s_wispMpb.SetColor("_TintColor", new Color(color.r, color.g, color.b, origTint.a));
                }
                if (sm.HasProperty("_EmissionColor"))
                    s_wispMpb.SetColor("_EmissionColor", color * 1.4f);
                mr.SetPropertyBlock(s_wispMpb);
            }
            foreach (Light lt in go.GetComponentsInChildren<Light>(includeInactive: true))
                lt.color = color;
        }

        // Preserve every ParticleSystem's and TrailRenderer's original alpha channels & alpha keys verbatim
        // (only shifting RGB hue) so faint ambient halo emitters never get cranked up into opaque clouds!
        GradientColorKey[] tintColorKeys =
        {
            new GradientColorKey(Color.Lerp(color, Color.white, 0.35f), 0f),
            new GradientColorKey(color, 0.45f),
            new GradientColorKey(color, 1f),
        };

        foreach (ParticleSystem ps in go.GetComponentsInChildren<ParticleSystem>(includeInactive: true))
        {
            ParticleSystem.MainModule main = ps.main;
            ParticleSystem.MinMaxGradient origStart = main.startColor;
            main.startColor = RetintMinMaxGradientPreservingAlpha(origStart, color, tintColorKeys);

            ParticleSystem.ColorOverLifetimeModule colLife = ps.colorOverLifetime;
            if (colLife.enabled)
                colLife.color = RetintMinMaxGradientPreservingAlpha(colLife.color, color, tintColorKeys);
        }

        foreach (TrailRenderer tr in go.GetComponentsInChildren<TrailRenderer>(includeInactive: true))
        {
            Gradient origTrail = tr.colorGradient;
            GradientAlphaKey[] alphaKeys = origTrail != null && origTrail.alphaKeys != null && origTrail.alphaKeys.Length > 0
                ? origTrail.alphaKeys
                : new[] { new GradientAlphaKey(tr.startColor.a, 0f), new GradientAlphaKey(tr.endColor.a, 1f) };
            var trailGrad = new Gradient();
            trailGrad.SetKeys(tintColorKeys, alphaKeys);
            tr.colorGradient = trailGrad;
            tr.startColor = new Color(color.r, color.g, color.b, tr.startColor.a);
            tr.endColor = new Color(color.r, color.g, color.b, tr.endColor.a);
        }
    }

    private static ParticleSystem.MinMaxGradient RetintMinMaxGradientPreservingAlpha(
        ParticleSystem.MinMaxGradient orig,
        Color rgb,
        GradientColorKey[] tintColorKeys)
    {
        switch (orig.mode)
        {
            case ParticleSystemGradientMode.Color:
                return new ParticleSystem.MinMaxGradient(new Color(rgb.r, rgb.g, rgb.b, orig.color.a));
            case ParticleSystemGradientMode.TwoColors:
                return new ParticleSystem.MinMaxGradient(
                    new Color(rgb.r, rgb.g, rgb.b, orig.colorMin.a),
                    new Color(Color.Lerp(rgb, Color.white, 0.3f).r, Color.Lerp(rgb, Color.white, 0.3f).g, Color.Lerp(rgb, Color.white, 0.3f).b, orig.colorMax.a));
            case ParticleSystemGradientMode.Gradient:
                return new ParticleSystem.MinMaxGradient(RetintGradientPreservingAlpha(orig.gradient, tintColorKeys));
            case ParticleSystemGradientMode.TwoGradients:
                return new ParticleSystem.MinMaxGradient(
                    RetintGradientPreservingAlpha(orig.gradientMin, tintColorKeys),
                    RetintGradientPreservingAlpha(orig.gradientMax, tintColorKeys));
            case ParticleSystemGradientMode.RandomColor:
                return new ParticleSystem.MinMaxGradient(RetintGradientPreservingAlpha(orig.gradient, tintColorKeys))
                {
                    mode = ParticleSystemGradientMode.RandomColor,
                };
            default:
                return new ParticleSystem.MinMaxGradient(new Color(rgb.r, rgb.g, rgb.b, orig.color.a));
        }
    }

    private static Gradient RetintGradientPreservingAlpha(Gradient? orig, GradientColorKey[] tintColorKeys)
    {
        var g = new Gradient();
        GradientAlphaKey[] alphas = orig != null && orig.alphaKeys != null && orig.alphaKeys.Length > 0
            ? orig.alphaKeys
            : new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) };
        g.SetKeys(tintColorKeys, alphas);
        return g;
    }

    private static Color ColorFor(PreviewDotKind kind) => kind switch
    {
        PreviewDotKind.HeavyEarthwork => HeavyEarthworkColor,
        PreviewDotKind.Bridge => BridgeColor,
        PreviewDotKind.Stair => StairColor,
        PreviewDotKind.Refused => RefusalBeaconColor,
        _ => StandardColor,
    };

    /// <summary>The prefab whose light beam marks a refusal, and the beam in it: the altar at the heart of a charred fortress.</summary>
    private const string BeamPrefab = "Charred_altar_bellfragment", BeamInPrefab = "new/BellHolder_Beam";

    /// <summary>The fortress altar's light beam, red and a quarter of its size: from a point on the ground, seen over trees and
    /// hills. Null where the game has no such beam.</summary>
    private static GameObject? CreateRefusalBeacon(Transform parent)
    {
        GameObject? altar = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(BeamPrefab) : null;
        Transform? source = altar != null ? altar.transform.Find(BeamInPrefab) : null;
        if (source == null || !source.TryGetComponent(out MeshRenderer from) || from.sharedMaterial == null)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadPreview] No light beam in {BeamPrefab}: a refused road's spot is not marked.");
            return null;
        }
        GameObject beam = UnityEngine.Object.Instantiate(source.gameObject, parent, false);
        beam.name = "RefusalBeacon";
        beam.transform.localScale = source.localScale * 0.25f;
        beam.transform.localRotation = Quaternion.identity;
        StripCollider(beam);
        var red = new Material(from.sharedMaterial);
        Color colour = RefusalBeaconColor;
        colour.a = red.color.a;
        red.color = colour;
        beam.GetComponent<MeshRenderer>().sharedMaterial = red;
        return beam;
    }

    private static void StripCollider(GameObject go)
    {
        if (go.TryGetComponent(out Collider col)) UnityEngine.Object.Destroy(col);
        if (go.TryGetComponent(out Renderer r))
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
    }

    internal static Material? MakeGlowMaterial(Color color)
    {
        Shader? shader = Shader.Find("Unlit/Color")
            ?? Shader.Find("Sprites/Default")
            ?? Shader.Find("Standard")
            ?? Shader.Find("Hidden/Internal-Colored");
        if (shader == null) return null;
        return new Material(shader) { color = color };
    }

    private static Material? MaterialFor(PreviewDotKind kind) => kind switch
    {
        PreviewDotKind.HeavyEarthwork => s_matHeavy,
        PreviewDotKind.Bridge => s_matBridge,
        PreviewDotKind.Stair => s_matStair,
        PreviewDotKind.Refused => s_matRefusal,
        _ => s_matStandard,
    };

    private static void HideOpenYardContainerUi()
    {
        if (s_yardUiRoot != null && s_yardUiRoot.activeSelf)
            s_yardUiRoot.SetActive(false);
        s_yardUiBoundYard = null;
    }

    private static void UpdateOpenYardContainerUi()
    {
        InventoryGui? gui = InventoryGui.instance;
        if (gui == null || !InventoryGui.IsVisible() || !gui.IsContainerOpen() || gui.m_container == null)
        {
            HideOpenYardContainerUi();
            return;
        }

        Container? container = s_currentContainerField?.GetValue(gui) as Container;
        if (container == null || !container.TryGetComponent(out PlayerRoadConstructionYardComponent yard)
            || !yard.TryGetMaterialProgress(out float len, out Dictionary<string, int> required, out Dictionary<string, int> deposited, out bool funded, out bool settling))
        {
            HideOpenYardContainerUi();
            return;
        }

        if (s_yardUiRoot == null || s_yardUiRoot.transform.parent != gui.m_container)
            BuildNativeYardContainerUi(gui);

        if (s_yardUiRoot == null) return;
        s_yardUiBoundYard = yard;
        if (!s_yardUiRoot.activeSelf) s_yardUiRoot.SetActive(true);

        string badge = settling
            ? "<color=#FFDD55>Laying the road...</color>"
            : (funded ? "<color=#80FF98>Ready to Build</color>" : "<color=#FFCC66>Materials Needed</color>");

        if (s_yardUiHeaderText != null)
            s_yardUiHeaderText.text = string.Format(CultureInfo.InvariantCulture, "ROAD PLAN ({0:F0} m)", len);

        if (s_yardUiSubText != null)
        {
            string expiryPart = (!settling && yard.TryGetExpiryRemainingSeconds(out long expSec) && expSec >= 0L)
                ? string.Format(CultureInfo.InvariantCulture, "  •  <color=#CCCCCC>Expires in {0}</color>",
                    PlayerRoadYardLayout.FormatExpiryRemaining(expSec))
                : string.Empty;
            s_yardUiSubText.text = $"{badge}{expiryPart}";
        }

        if (s_yardUiMaterialsText != null)
        {
            var sb = new System.Text.StringBuilder();
            bool first = true;
            foreach (var kv in required)
            {
                if (!first) sb.Append('\n');
                first = false;
                int have = deposited.TryGetValue(kv.Key, out int d) ? d : 0;
                int need = kv.Value;
                string name = PlayerRoadCost.DisplayNameFor(kv.Key);
                if (have >= need)
                {
                    int surplus = have - need;
                    string extra = surplus > 0
                        ? string.Format(CultureInfo.InvariantCulture, " <color=#B8B8B8>(+{0} extra dropped)</color>", surplus)
                        : string.Empty;
                    sb.AppendFormat(CultureInfo.InvariantCulture, "<color=#80FF98>✓  {0}:  {1} / {2}</color>{3}", name, have, need, extra);
                }
                else
                {
                    sb.AppendFormat(CultureInfo.InvariantCulture, "<color=#FFD27A>•  {0}:  {1} / {2}</color>  <color=#D8D8D8>(need {3} more)</color>",
                        name, have, need, need - have);
                }
            }
            s_yardUiMaterialsText.text = sb.ToString();
        }

        if (s_yardUiRect != null)
        {
            int rows = Math.Max(1, required.Count);
            float h = 114f + rows * 24f;
            if (Mathf.Abs(s_yardUiRect.sizeDelta.y - h) > 0.5f)
                s_yardUiRect.sizeDelta = new Vector2(0f, h);
        }

        bool gamepad = HoeRoadSurveyor.IsGamepadActive();
        bool canBuild = funded && !settling;
        if (s_yardUiBuildBtn != null) s_yardUiBuildBtn.interactable = canBuild;
        if (s_yardUiBuildBtnLabel != null)
        {
            string buildBase = settling ? "Building..." : (funded ? "Build Road" : "Need Materials");
            s_yardUiBuildBtnLabel.text = gamepad && canBuild ? $"[LB+A] {buildBase}" : buildBase;
            s_yardUiBuildBtnLabel.color = canBuild ? new Color(0.75f, 1.0f, 0.78f, 1f) : new Color(0.68f, 0.68f, 0.68f, 1f);
        }

        bool canPull = !funded && !settling;
        if (s_yardUiPullBtn != null) s_yardUiPullBtn.interactable = canPull;
        if (s_yardUiPullBtnLabel != null)
        {
            s_yardUiPullBtnLabel.text = gamepad && canPull ? "[LB+X] Pull Nearby" : "Pull Nearby";
            s_yardUiPullBtnLabel.color = canPull ? Color.white : new Color(0.62f, 0.62f, 0.62f, 1f);
        }

        bool confirmCancel = ReferenceEquals(s_cancelConfirmYard, yard) && Time.unscaledTime <= s_cancelConfirmUntil;
        if (s_yardUiCancelBtn != null) s_yardUiCancelBtn.interactable = !settling;
        if (s_yardUiCancelBtnLabel != null)
        {
            string cancelBase = confirmCancel ? "Take It Down?" : "Take Down";
            s_yardUiCancelBtnLabel.text = gamepad && !settling ? $"[LB+B] {cancelBase}" : cancelBase;
            s_yardUiCancelBtnLabel.color = confirmCancel ? new Color(1.0f, 0.55f, 0.48f, 1f) : new Color(1.0f, 0.84f, 0.78f, 1f);
        }

        // Controller shortcuts while the Construction Yard chest UI is open.
        if (gamepad && !settling)
        {
            if (canBuild && HoeRoadSurveyor.IsGamepadChordDown("JoyButtonA"))
                OnYardUiBuildClicked();
            else if (canPull && HoeRoadSurveyor.IsGamepadChordDown("JoyButtonX"))
                OnYardUiPullClicked();
            else if (HoeRoadSurveyor.IsGamepadChordDown("JoyButtonB"))
                OnYardUiCancelClicked();
        }
    }

    private static void BuildNativeYardContainerUi(InventoryGui gui)
    {
        if (s_yardUiRoot != null)
        {
            UnityEngine.Object.Destroy(s_yardUiRoot);
            s_yardUiRoot = null;
        }
        if (gui.m_container == null) return;

        var root = new GameObject("PR_ConstructionYardPanel", typeof(RectTransform));
        root.transform.SetParent(gui.m_container, worldPositionStays: false);
        RectTransform rt = root.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(1f, 0f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -6f);
        rt.sizeDelta = new Vector2(0f, 140f);
        s_yardUiRoot = root;
        s_yardUiRect = rt;

        // 1. Clone Valheim's exact wood-grain panel background & dark border from InventoryGui.m_container.
        Image? srcBkg = FindContainerBackgroundImage(gui.m_container);
        Image bgImg = root.AddComponent<Image>();
        if (srcBkg != null && srcBkg.sprite != null)
        {
            bgImg.sprite = srcBkg.sprite;
            bgImg.type = srcBkg.type;
            bgImg.color = srcBkg.color;
            bgImg.material = srcBkg.material;
            bgImg.pixelsPerUnitMultiplier = srcBkg.pixelsPerUnitMultiplier;
        }
        else
        {
            bgImg.color = new Color(0.11f, 0.08f, 0.06f, 0.94f);
        }
        bgImg.raycastTarget = true;

        // Subtle dark warm frame overlay matching Valheim's container border tone so text pops crisply over wood grain.
        var tintObj = new GameObject("InnerContrast", typeof(RectTransform), typeof(Image));
        tintObj.transform.SetParent(root.transform, false);
        RectTransform tintRt = tintObj.GetComponent<RectTransform>();
        tintRt.anchorMin = Vector2.zero;
        tintRt.anchorMax = Vector2.one;
        tintRt.offsetMin = new Vector2(4f, 4f);
        tintRt.offsetMax = new Vector2(-4f, -4f);
        Image tintImg = tintObj.GetComponent<Image>();
        tintImg.color = new Color(0.03f, 0.02f, 0.015f, 0.42f);
        tintImg.raycastTarget = false;

        TMP_Text? titleTemplate = gui.m_containerName;
        TMP_Text? bodyTemplate = gui.m_containerWeight != null ? gui.m_containerWeight : gui.m_containerName;

        // 2. Header title (matching CONSTRUCTION YARD Norse gold header).
        s_yardUiHeaderText = CreateNativeTmpLabel(
            root.transform, "HeaderText", titleTemplate,
            fontSize: 18f, alignment: TextAlignmentOptions.Center,
            color: titleTemplate != null ? titleTemplate.color : new Color(1.0f, 0.78f, 0.36f, 1f));
        RectTransform hRt = s_yardUiHeaderText.rectTransform;
        hRt.anchorMin = new Vector2(0f, 1f);
        hRt.anchorMax = new Vector2(1f, 1f);
        hRt.pivot = new Vector2(0.5f, 1f);
        hRt.anchoredPosition = new Vector2(0f, -8f);
        hRt.sizeDelta = new Vector2(-24f, 24f);

        // 3. Status + Expiry subtitle line.
        s_yardUiSubText = CreateNativeTmpLabel(
            root.transform, "StatusSubText", bodyTemplate,
            fontSize: 13.5f, alignment: TextAlignmentOptions.Center,
            color: Color.white);
        RectTransform sRt = s_yardUiSubText.rectTransform;
        sRt.anchorMin = new Vector2(0f, 1f);
        sRt.anchorMax = new Vector2(1f, 1f);
        sRt.pivot = new Vector2(0.5f, 1f);
        sRt.anchoredPosition = new Vector2(0f, -31f);
        sRt.sizeDelta = new Vector2(-24f, 20f);

        // 4. Material Have / Need checklist.
        s_yardUiMaterialsText = CreateNativeTmpLabel(
            root.transform, "MaterialsText", bodyTemplate,
            fontSize: 15f, alignment: TextAlignmentOptions.TopLeft,
            color: Color.white);
        s_yardUiMaterialsText.lineSpacing = 6f;
        RectTransform mRt = s_yardUiMaterialsText.rectTransform;
        mRt.anchorMin = new Vector2(0f, 0f);
        mRt.anchorMax = new Vector2(1f, 1f);
        mRt.offsetMin = new Vector2(18f, 52f);
        mRt.offsetMax = new Vector2(-18f, -54f);

        // 5. Native Valheim action button bar cloned directly from InventoryGui.m_takeAllButton.
        var btnRow = new GameObject("ButtonRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
        btnRow.transform.SetParent(root.transform, false);
        RectTransform rowRt = btnRow.GetComponent<RectTransform>();
        rowRt.anchorMin = new Vector2(0f, 0f);
        rowRt.anchorMax = new Vector2(1f, 0f);
        rowRt.pivot = new Vector2(0.5f, 0f);
        rowRt.anchoredPosition = new Vector2(0f, 10f);
        rowRt.sizeDelta = new Vector2(-24f, 34f);

        HorizontalLayoutGroup hlg = btnRow.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 8f;
        hlg.childAlignment = TextAnchor.MiddleCenter;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = true;
        hlg.childForceExpandHeight = true;

        Button? btnTemplate = gui.m_takeAllButton ?? gui.m_stackAllButton;
        s_yardUiBuildBtn = CreateNativeValheimButton(btnRow.transform, "BuildRoadBtn", btnTemplate, "Build Road", OnYardUiBuildClicked, out s_yardUiBuildBtnLabel);
        s_yardUiPullBtn = CreateNativeValheimButton(btnRow.transform, "PullNearbyBtn", btnTemplate, "Pull Nearby", OnYardUiPullClicked, out s_yardUiPullBtnLabel);
        s_yardUiCancelBtn = CreateNativeValheimButton(btnRow.transform, "CancelRoadBtn", btnTemplate, "Take Down", OnYardUiCancelClicked, out s_yardUiCancelBtnLabel);

        // Wire explicit horizontal D-pad/stick navigation across the 3 Construction Yard action buttons.
        if (s_yardUiBuildBtn != null && s_yardUiPullBtn != null && s_yardUiCancelBtn != null)
        {
            s_yardUiBuildBtn.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnRight = s_yardUiPullBtn, selectOnUp = gui.m_takeAllButton };
            s_yardUiPullBtn.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnLeft = s_yardUiBuildBtn, selectOnRight = s_yardUiCancelBtn, selectOnUp = gui.m_takeAllButton };
            s_yardUiCancelBtn.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnLeft = s_yardUiPullBtn, selectOnUp = gui.m_stackAllButton ?? gui.m_takeAllButton };
        }
    }

    private static Image? FindContainerBackgroundImage(RectTransform container)
    {
        Transform? bkg = container.Find("Bkg") ?? container.Find("bkg") ?? container.Find("Background");
        if (bkg != null && bkg.TryGetComponent(out Image bkgImg) && bkgImg.sprite != null)
            return bkgImg;
        if (container.TryGetComponent(out Image selfImg) && selfImg.sprite != null)
            return selfImg;
        foreach (Image img in container.GetComponentsInChildren<Image>(includeInactive: true))
        {
            if (img.sprite != null && img.rectTransform.rect.width > 120f && img.rectTransform.rect.height > 80f)
                return img;
        }
        return null;
    }

    private static TMP_Text CreateNativeTmpLabel(Transform parent, string name, TMP_Text? template, float fontSize, TextAlignmentOptions alignment, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.SetActive(false);
        go.transform.SetParent(parent, false);
        TextMeshProUGUI txt = go.AddComponent<TextMeshProUGUI>();
        if (template != null)
        {
            txt.font = template.font;
            txt.fontSharedMaterial = template.fontSharedMaterial;
            txt.fontStyle = template.fontStyle;
        }
        txt.fontSize = fontSize;
        txt.alignment = alignment;
        txt.color = color;
        txt.richText = true;
        txt.textWrappingMode = TextWrappingModes.Normal;
        txt.raycastTarget = false;
        go.SetActive(true);
        return txt;
    }

    private static Button CreateNativeValheimButton(
        Transform parent,
        string name,
        Button? template,
        string initialLabel,
        UnityEngine.Events.UnityAction onClick,
        out TMP_Text? labelText)
    {
        GameObject btnObj;
        if (template != null)
        {
            btnObj = UnityEngine.Object.Instantiate(template.gameObject, parent, worldPositionStays: false);
            btnObj.name = name;
            foreach (UIGamePad gp in btnObj.GetComponentsInChildren<UIGamePad>(includeInactive: true))
                UnityEngine.Object.DestroyImmediate(gp);
            Transform? hint = btnObj.transform.Find("gamepad_hint");
            if (hint != null) UnityEngine.Object.DestroyImmediate(hint.gameObject);
            if (btnObj.TryGetComponent(out LayoutElement existingLe))
                UnityEngine.Object.DestroyImmediate(existingLe);
        }
        else
        {
            btnObj = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            btnObj.transform.SetParent(parent, false);
            btnObj.GetComponent<Image>().color = new Color(0.18f, 0.16f, 0.14f, 0.95f);
            TMP_Text fallbackTxt = CreateNativeTmpLabel(btnObj.transform, "Text", null, 14f, TextAlignmentOptions.Center, Color.white);
            fallbackTxt.rectTransform.anchorMin = Vector2.zero;
            fallbackTxt.rectTransform.anchorMax = Vector2.one;
            fallbackTxt.rectTransform.offsetMin = Vector2.zero;
            fallbackTxt.rectTransform.offsetMax = Vector2.zero;
        }

        btnObj.SetActive(true);
        LayoutElement le = btnObj.AddComponent<LayoutElement>();
        le.flexibleWidth = 1f;
        le.preferredHeight = 34f;

        Button btn = btnObj.GetComponent<Button>();
        btn.onClick = new Button.ButtonClickedEvent();
        btn.onClick.AddListener(onClick);

        labelText = btnObj.GetComponentInChildren<TMP_Text>(includeInactive: true);
        if (labelText != null)
        {
            labelText.text = initialLabel;
            labelText.fontSize = 14f;
            labelText.enableAutoSizing = true;
            labelText.fontSizeMin = 10f;
            labelText.fontSizeMax = 14.5f;
        }
        return btn;
    }

    private static void OnYardUiBuildClicked()
    {
        PlayerRoadConstructionYardComponent? yard = s_yardUiBoundYard;
        if (yard == null) return;
        s_cancelConfirmYard = null;
        yard.RequestBuildRoad(Player.m_localPlayer);
    }

    private static void OnYardUiPullClicked()
    {
        PlayerRoadConstructionYardComponent? yard = s_yardUiBoundYard;
        if (yard == null) return;
        s_cancelConfirmYard = null;
        yard.PullNearbyMaterials(Player.m_localPlayer, out string pullMsg);
        if (!string.IsNullOrEmpty(pullMsg))
            Player.m_localPlayer?.Message(MessageHud.MessageType.Center, pullMsg);
    }

    private static void OnYardUiCancelClicked()
    {
        PlayerRoadConstructionYardComponent? yard = s_yardUiBoundYard;
        if (yard == null) return;
        bool confirmCancel = ReferenceEquals(s_cancelConfirmYard, yard) && Time.unscaledTime <= s_cancelConfirmUntil;
        if (confirmCancel)
        {
            s_cancelConfirmYard = null;
            yard.RequestCancelYard(Player.m_localPlayer);
        }
        else
        {
            s_cancelConfirmYard = yard;
            s_cancelConfirmUntil = Time.unscaledTime + 4f;
        }
    }

}

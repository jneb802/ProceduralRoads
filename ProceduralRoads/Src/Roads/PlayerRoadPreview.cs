using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ProceduralRoads;

/// <summary>
/// What the Hoe's Survey Road and Construction Yard show: the survey stakes, the rope along the route (<see cref="RouteMarks"/>), the ghost of the next stake
/// or of the yard at the aim, a yard's connection with its road, a red light beam at a refusal's spot, and the panels.
/// The one owner of player road 3D preview &amp; HUD rendering (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadPreview
{
    private static readonly Color RefusalBeaconColor = RouteKinds.ColorOf(PreviewDotKind.Refused);
    private static GameObject? s_root;
    /// <summary>Whether any of it stands in the world now.</summary>
    internal static bool IsShown => s_root != null && s_root.activeSelf;
    private static readonly List<GameObject> s_pinPool = new();
    private static GameObject? s_refusalBeacon;
    private static readonly RefusalBeam s_refusalBeam = new();
    /// <summary>The green lights at the places near a refused spot that a road goes to (<see cref="PlayerRoadClientPlanner.NearbyFound"/>).</summary>
    private static readonly List<GameObject> s_nearbyBeams = new();
    private static GameObject? s_startMarker;
    private static GameObject? s_endMarker;
    private static GameObject? s_markGhostRoot;
    private static GameObject? s_markGhostModel;
    private static Piece? s_markGhostPiece;
    private static GameObject? s_markGhostMarker;
    private static int s_markGhostTintState = -1;
    private static bool s_markTooClose;
    /// <summary>The route shown ends where the player aimed before: one to where they aim now is still searched for.</summary>
    private static bool s_routeBehind;
    /// <summary>Non-null when the current aim point cannot accept a stake even though a route is Ready (keeps HUD consistent with the red ghost).</summary>
    private static string? s_markBlockReason;
    /// <summary>True when the current aim cannot accept a stake right now (suppresses native HUD cost boxes).</summary>
    internal static bool SuppressesNativeCostBoxes => s_markTooClose || s_routeBehind || s_markBlockReason != null;
    private static bool s_loggedPlaceMarkerInfo;
    private static GameObject? s_surveyorHudRoot;
    private static GameObject? s_surveyorHudDivider;
    private static TMP_Text? s_surveyorHudTitle;
    private static TMP_Text? s_surveyorHudBody;
    private static TMP_Text? s_surveyorHudControls;
    private static TMP_Text? s_buildHudDescText;
    /// <summary>The game's box the survey's lines are in, and its size as the game has it (<see cref="FitBuildBox"/>); null while it is the game's own.</summary>
    private static RectTransform? s_buildBox;
    private static Vector2 s_buildBoxSize;
    private static readonly SurveyPanel.Fitted s_buildBoxFitted = new();
    private static readonly Vector3[] s_corners = new Vector3[4];
    private static bool s_loggedBuildHudLayout;

    private static Material? s_matBeacon, s_matNearby;

    /// <summary>Updates the stakes, the rope, the ghost, the refusal's beam and the panels each frame.</summary>
    internal static void Tick(bool surveyorActive, Vector3? aimWorldPos)
    {
        Player? localPlayer = Player.m_localPlayer;
        if (localPlayer == null || !PlayerRoadSettings.IsEnabledFast)
        {
            HideSurveyorHudUi();
            HideAll();
            return;
        }

        UpdateNativeSurveyorHudUi();

        // The route surveyed, or with none that of the yard whose road is near by.
        IReadOnlyList<PreviewDot> dots = PlayerRoadClientPlanner.PreviewDots, surveyed = dots;
        bool yard = dots.Count == 0;
        IReadOnlyList<Vector2>? yardStakes = null;
        if (yard)
        {
            RoadSuppliesComponent.GetShownRoad(localPlayer, out IReadOnlyList<PreviewDot>? yardDots, out yardStakes);
            dots = yardDots ?? dots;
        }
        bool hasYardPreview = yard && dots.Count > 0;
        bool show = surveyorActive || PlayerRoadClientPlanner.HasActivePlan || hasYardPreview;
        if (!show)
        {
            HideAll();
            return;
        }

        EnsureRootAndMaterials();
        if (s_root != null && !s_root.activeSelf) s_root.SetActive(true);

        bool buildingLockedOrIdle = PlayerRoadClientPlanner.IsLocked;

        // A stake or a post speaks of the road staked, or of the yard's; those of a road that only follows the aim say nothing.
        bool speaks = hasYardPreview || PlayerRoadClientPlanner.Marks.Count > 0;

        // 2. Placed surveyor stakes (Core Wood mast + inline road guy-wires; progressive crates/barrel/material pile on yard stakes as materials arrive).
        bool showingYardStakes = PlayerRoadClientPlanner.Marks.Count == 0 && yardStakes != null && yardStakes.Count > 0;
        IReadOnlyList<Vector2> marks = showingYardStakes ? yardStakes! : PlayerRoadClientPlanner.Marks;
        IReadOnlyList<PreviewDot> along = showingYardStakes ? dots : surveyed;
        int stakePropStage = 0;
        string stakePropMaterial = string.Empty;
        if (showingYardStakes)
            RoadSuppliesComponent.GetShownRoadProgress(out stakePropStage, out stakePropMaterial);
        RouteGround.Watch();
        EnsureStakes(marks.Count);
        WorldGenerator? world = WorldGenerator.instance;
        for (int i = 0; i < s_pinPool.Count; i++)
        {
            GameObject go = s_pinPool[i];
            if (i < marks.Count)
            {
                Vector2 m = marks[i];
                go.GetComponent<SurveyStake>().Is(i, showingYardStakes, speaks);
                Put(go, RouteGround.Stake(m), YawOfStake(i, along, m));
                // Once the crane & supply boxes are built at the last stake, hide the duplicate regular stake visual there.
                bool atLiveYard = showingYardStakes && HasLiveYardNear(m);
                if (atLiveYard && go.activeSelf) go.SetActive(false);
                RoadSuppliesComponent.UpdateStakeStagingProps(go, i, (showingYardStakes && !atLiveYard) ? stakePropStage : 0, stakePropMaterial);
            }
            else if (go.activeSelf)
            {
                RoadSuppliesComponent.UpdateStakeStagingProps(go, i, 0, string.Empty);
                go.SetActive(false);
            }
        }

        // 2b. Start-of-Road surveyor stake where the extension meets the existing road (offset cleanly off the road shoulder)
        //     + End-of-Road surveyor post (shown only when NOT actively aiming a mark ghost and no pinned stake already sits at the tip).
        bool placingMark = surveyorActive && !buildingLockedOrIdle && !HoeRoadSurveyor.ShowsStakedOnly(localPlayer);
        bool aimed = RouteMarkPlaces.EndsAtTheAim(dots, placingMark, yard);
        int start = UpdateStartOfRoadMarker(dots, marks);
        int end = UpdateEndOfRoadMarker(dots, marks, suppressForLiveGhost: aimed);
        if (s_startMarker != null)
        {
            s_startMarker.GetComponent<SurveyStake>().Is(SurveyStake.RoadStart, yard, speaks);
            RoadSuppliesComponent.UpdateStakeStagingProps(
                s_startMarker, -1, (showingYardStakes && s_startMarker.activeSelf) ? stakePropStage : 0, stakePropMaterial);
        }
        if (s_endMarker != null) s_endMarker.GetComponent<SurveyStake>().Is(SurveyStake.RoadEnd, yard, speaks);

        // 3. A red light beam at a refusal spot that holds and is not where the player stands (RefusalBeam).
        RoadExtensionRefusal? refusal = PlayerRoadClientPlanner.Refusal;
        if (s_refusalBeacon != null)
        {
            Vector3 viewer = Player.m_localPlayer.transform.position;
            if (s_refusalBeam.Stands(refusal?.RefusalPoint, new Vector2(viewer.x, viewer.z), Time.time) && refusal?.RefusalPoint is Vector2 refPt)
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

        ShowNearby(localPlayer.transform.position, world);

        UpdateMarkPlacementGhost(placingMark, aimWorldPos, surveyed);
        ShowRouteMarks(dots, yard, marks.Count, start, end, aimed);
        RouteMarks.ShowPosts(dots, localPlayer.transform.position, speaks, yard);
    }

    private static bool HasLiveYardNear(Vector2 pt)
    {
        IReadOnlyList<RoadSuppliesComponent> active = RoadSuppliesComponent.ActiveYards;
        for (int i = 0; i < active.Count; i++)
        {
            if (active[i] == null) continue;
            Vector3 p = active[i].transform.position;
            float dx = p.x - pt.x, dz = p.z - pt.y;
            if (dx * dx + dz * dz <= 6.25f) return true;
        }
        return false;
    }

    private static void ShowNearby(Vector3 viewer, WorldGenerator? world)
    {
        IReadOnlyList<Vector2> found = PlayerRoadClientPlanner.NearbyFound;
        while (s_root != null && s_nearbyBeams.Count < found.Count)
        {
            if (CreateBeam(s_root.transform, "NearbyBeam", RouteKinds.ColorOf(PreviewDotKind.Standard), 0.12f, ref s_matNearby) is not { } made) return;
            s_nearbyBeams.Add(made);
        }
        for (int i = 0; i < s_nearbyBeams.Count; i++)
        {
            bool shown = i < found.Count && Vector2.Distance(found[i], new Vector2(viewer.x, viewer.z)) >= NearbySpots.ShownFrom;
            if (s_nearbyBeams[i].activeSelf != shown) s_nearbyBeams[i].SetActive(shown);
            if (shown) s_nearbyBeams[i].transform.position = new Vector3(found[i].x, world != null ? RoadNetworkGenerator.GroundBeforeRoads(found[i].x, found[i].y, world) : viewer.y, found[i].y);
        }
    }

    /// <summary>Shows a stake <paramref name="at"/> its place, turned so, and what is about it on its own ground; nothing is written again that is so already.</summary>
    private static void Put(GameObject stake, Vector3 at, float yaw)
    {
        if (!stake.activeSelf) stake.SetActive(true);
        Transform stands = stake.transform;
        bool moved = stands.position != at || Mathf.Abs(Mathf.DeltaAngle(stands.eulerAngles.y, yaw)) > 0.05f;
        if (moved) stands.SetPositionAndRotation(at, Quaternion.Euler(0f, yaw, 0f));
        if (stake.TryGetComponent(out StakeFeet feet)) feet.Stand(moved);
    }

    /// <summary>How each stake placed is turned, and by which road.</summary>
    private static readonly List<(Vector2 at, IReadOnlyList<PreviewDot>? along, int dots, float yaw)> s_stakeYaws = new();

    private static float YawOfStake(int i, IReadOnlyList<PreviewDot> along, Vector2 at)
    {
        while (s_stakeYaws.Count <= i) s_stakeYaws.Add(default);
        var known = s_stakeYaws[i];
        if (known.at != at || !ReferenceEquals(known.along, along) || known.dots != along.Count)
            s_stakeYaws[i] = known = (at, along, along.Count, ComputeRoadYawNearPoint(along, at));
        return known.yaw;
    }

    private static void UpdateMarkPlacementGhost(bool placingMark, Vector3? aimWorldPos, IReadOnlyList<PreviewDot> dots)
    {
        if (s_root == null) return;
        if (!placingMark || !aimWorldPos.HasValue)
        {
            s_markTooClose = s_routeBehind = false;
            s_markBlockReason = null;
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
        Vector3 ghostPos = RouteGround.AimedStake(aim2);
        float yaw = dots.Count >= 2
            ? ComputeRoadYawNearPoint(dots, aim2)
            : (Player.m_localPlayer != null ? Player.m_localPlayer.transform.eulerAngles.y : 0f);
        Quaternion ghostRot = Quaternion.Euler(0f, yaw, 0f);
        s_markGhostPiece = s_markGhostRoot.GetComponent<Piece>() ?? s_markGhostRoot.AddComponent<Piece>();

        if (s_markGhostModel == null)
        {
            RoadSuppliesComponent.DestroyRopeMeshes(s_markGhostRoot);
            for (int c = s_markGhostRoot.transform.childCount - 1; c >= 0; c--)
                UnityEngine.Object.DestroyImmediate(s_markGhostRoot.transform.GetChild(c).gameObject);

            s_markGhostModel = RoadSuppliesComponent.BuildSurveyorPostVisuals(s_markGhostRoot.transform, isDestination: false);
            MaterialMan.instance?.RegisterRenderers(s_markGhostRoot, refresh: true);
            s_markGhostTintState = -1;
        }

        Put(s_markGhostRoot, ghostPos, yaw);

        if (s_markGhostMarker == null)
            s_markGhostMarker = CreateVanillaPlaceMarker(s_root.transform, scale: 1.0f);

        string? blockReason = PlayerRoadClientPlanner.WhyNoStakeAt(aim2, out _);
        bool markValid = blockReason == null;
        s_markTooClose = PlayerRoadClientPlanner.TooCloseToLastStake(aim2);
        s_routeBehind = !markValid && !s_markTooClose && PlayerRoadClientPlanner.IsRefreshingLive && !PlayerRoadClientPlanner.RouteReaches(aim2);
        s_markBlockReason = !markValid && !s_markTooClose && !s_routeBehind ? blockReason : null;

        int desiredTint = markValid ? 1 : 0;
        if (s_markGhostPiece != null && s_markGhostTintState != desiredTint)
        {
            s_markGhostTintState = desiredTint;
            MaterialMan.instance?.RegisterRenderers(s_markGhostRoot, refresh: true);
            s_markGhostPiece.SetInvalidPlacementHeightlight(!markValid);
        }

        SyncPlaceMarkerTransform(s_markGhostMarker, ghostPos, ghostRot, visible: markValid);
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

        foreach (Transform t in marker.GetComponentsInChildren<Transform>(includeInactive: true))
        {
            t.gameObject.layer = 0;
            if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        }
        foreach (ParticleSystem ps in marker.GetComponentsInChildren<ParticleSystem>(includeInactive: true))
            ps.Play(withChildren: true);
        foreach (Renderer r in marker.GetComponentsInChildren<Renderer>(includeInactive: true))
            r.enabled = true;

        if (DevBuild.Built && !s_loggedPlaceMarkerInfo)
        {
            s_loggedPlaceMarkerInfo = true;
            int psCount = marker.GetComponentsInChildren<ParticleSystem>(includeInactive: true).Length;
            int rendCount = marker.GetComponentsInChildren<Renderer>(includeInactive: true).Length;
            DevBuild.Say(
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

    private static void HideSurveyorHudUi()
    {
        if (s_surveyorHudRoot != null && s_surveyorHudRoot.activeSelf)
            s_surveyorHudRoot.SetActive(false);
        GiveBackBuildBox();
        HoeRoadSurveyor.SetDynamicPieceDescription(null);
    }

    private static void UpdateNativeSurveyorHudUi()
    {
        Hud? hud = Hud.instance;
        Player? player = Player.m_localPlayer;
        if (hud == null || hud.m_rootObject == null || player == null || !PlayerRoadSettings.IsEnabledFast
            || Hud.IsUserHidden() || Hud.IsPieceSelectionVisible() || Menu.IsVisible() || InventoryGui.IsVisible()
            || Minimap.IsOpen() || StoreGui.IsVisible() || TextInput.IsVisible())
        {
            HideSurveyorHudUi();
            return;
        }

        // Only display the Road Surveyor info while Mark Road is selected (or while committing/building).
        bool surveyorSelected = HoeRoadSurveyor.IsSurveyModeActive;
        bool showHud = surveyorSelected || PlayerRoadClientPlanner.IsLocked;
        if (!showHud)
        {
            HideSurveyorHudUi();
            return;
        }

        // Dock directly inside Valheim's bottom-center overlay of the piece selected (hud.m_buildHud) when selected,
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
            && HoeRoadSurveyor.HasActiveOrKnownPlayerYard(player, out Vector3 activeYardPos))
        {
            HoeRoadSurveyor.HasActivePlayerYard(player, out ZDO? activeYardZdo);
            PopulateActiveYardLockoutHud(player, activeYardZdo, activeYardPos, dockedInBuildHud);
            FitBuildBox(hud, buildOverlayHost);
            return;
        }

        int pinCount = PlayerRoadClientPlanner.Marks.Count;
        bool placingStake = surveyorSelected && !PlayerRoadClientPlanner.IsLocked && !HoeRoadSurveyor.ShowsStakedOnly(player);
        string modeLabel = PlayerRoadClientPlanner.IsUndoInFlight
            ? "<color=#FFD966>Tearing Up Last Road</color>"
            : PlayerRoadClientPlanner.PendingYardPosition.HasValue
            ? "<color=#FFD966>Setting Up Road Supplies</color>"
            : PlayerRoadClientPlanner.IsLocked
            ? "<color=#FFD966>Laying the Road</color>"
            : pinCount == 0
            ? "<color=#FFD966>Placing a Survey Stake</color>"
            : placingStake
            ? string.Format(CultureInfo.InvariantCulture, "<color=#FFD966>Placing a Survey Stake ({0} placed)</color>", pinCount)
            : string.Format(CultureInfo.InvariantCulture, "<color=#88DDFF>At a Survey Stake ({0} placed)</color>", pinCount);

        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        string pinKey = HoeRoadSurveyor.PinPromptLabel();
        string removeKey = HoeRoadSurveyor.RemovePromptLabel();
        string useKey = HoeRoadSurveyor.UsePromptLabel();
        bool confirmOwnArmed = PlayerRoadClientPlanner.IsConfirmOwnZonesArmed && !PlayerRoadClientPlanner.IsLocked;
        bool yardRequiredGlobal = HoeRoadSurveyor.RequiresConstructionYard(player);

        // Refused, with the planner still at work: on another way round, or on where the player aims now.
        bool lookingOn = PlayerRoadClientPlanner.State == ClientPlanState.Refused && PlayerRoadClientPlanner.IsRefreshingLive;
        (string lookingTitle, string lookingHint) = RoadExtensionMessages.LookingOn(lookingOn && PlayerRoadSearchReport.Now().LooksCloser);
        string updatingSuffix = PlayerRoadClientPlanner.SeeksBetter ? " <color=#B8B8B8>(seeking a better way...)</color>"
            : PlayerRoadClientPlanner.IsRefreshingLive ? " <color=#B8B8B8>(scouting...)</color>" : string.Empty;
        string readyLenSuffix = PlayerRoadClientPlanner.Cost is { } readyCost
            ? string.Format(CultureInfo.InvariantCulture, " ({0:F0} m)", readyCost.TotalLengthMeters)
            : string.Empty;
        bool aimsTooClose = placingStake && s_markTooClose;
        // The headline over the lines names what a refusal is for, and they do not say it again.
        bool headed = PlayerRoadClientPlanner.State == ClientPlanState.Refused && !lookingOn && !PlayerRoadClientPlanner.IsLocked;
        string statusShort = PlayerRoadClientPlanner.IsLocked
            ? (PlayerRoadClientPlanner.PendingYardPosition.HasValue
                ? "<color=#FFDD55><b>Measuring the ground...</b></color>"
                : $"<color=#FFDD55><b>{PlayerRoadClientPlanner.BuildProgressStatus()}</b></color>")
            : PlayerRoadClientPlanner.State switch
            {
                ClientPlanState.RequestingSnapshot => "Surveying the land...",
                ClientPlanState.Planning => "Scouting a path...",
                ClientPlanState.Ready when placingStake && s_routeBehind => "<color=#FFD966><b>Scouting a path to here...</b></color>",
                ClientPlanState.Ready when placingStake && s_markBlockReason != null => "<color=#FF7878><b>Cannot place stake here</b></color>",
                ClientPlanState.Ready => $"<color=#80FF98><b>The way is clear{readyLenSuffix}</b></color>{updatingSuffix}",
                ClientPlanState.Refused => lookingOn
                    ? $"<color=#FFD966><b>{lookingTitle}</b></color>"
                    : $"<color=#FF7878><b>{(aimsTooClose ? RoadExtensionMessages.StakesTooCloseHeadline : RoadExtensionMessages.Headline(PlayerRoadClientPlanner.Refusal))}</b></color>",
                ClientPlanState.Submitting => "<color=#FFDD66><b>Laying the road...</b></color>",
                ClientPlanState.Committed => "<color=#80FF98><b>The road is built!</b></color>",
                _ => string.IsNullOrEmpty(PlayerRoadClientPlanner.StatusBanner)
                    ? $"Walk from a road and press <color=#FFD966><b>[{pinKey}]</b></color> to place a survey stake."
                    : PlayerRoadClientPlanner.StatusBanner,
            };

        var body = new System.Text.StringBuilder(192);
        bool besideCost = false;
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
                s_surveyorHudTitle.text = $"Mark Road  •  {modeLabel}";
            body.Append(statusShort);
        }

        if (confirmOwnArmed)
        {
            string confirmHint = $"<color=#FFBB44><b>Close to your own buildings. Press [{useKey}] at the {(yardRequiredGlobal ? "last stake" : "stake")} again to go on, or lead it another way.</b></color>";
            if (body.Length > 0) body.Append('\n');
            body.Append(confirmHint);
        }

        if (aimsTooClose)
        {
            if (body.Length > 0) body.Append('\n');
            body.Append($"<color=#FF8888>{(headed ? RoadExtensionMessages.StakesApart(PlayerRoadClientPlanner.MinPinSpacingMeters) : RoadExtensionMessages.StakesTooClose(PlayerRoadClientPlanner.MinPinSpacingMeters))}</color>");
        }
        else if (placingStake && s_markBlockReason != null && PlayerRoadClientPlanner.State == ClientPlanState.Ready)
        {
            if (body.Length > 0) body.Append('\n');
            body.Append($"<color=#FF8888>{s_markBlockReason}</color>");
        }
        else if (PlayerRoadClientPlanner.State == ClientPlanState.Ready && !(placingStake && s_routeBehind) && PlayerRoadClientPlanner.Cost is { } cost)
        {
            bool inNativeBoxes = dockedInBuildHud && HoeRoadSurveyor.ShouldShowNativeRoadCost(hud, player, out _);
            if (PlayerRoadClientPlanner.BetterNote.Length > 0)
            {
                if (body.Length > 0) body.Append('\n');
                body.Append($"<color=#80FF98>{PlayerRoadClientPlanner.BetterNote}</color>");
            }
            if (!inNativeBoxes)
            {
                if (body.Length > 0) body.Append('\n');
                string costChunk = yardRequiredGlobal ? MaterialsLine(player, cost)
                    : $"Cost: <color=#80FF98><b>Free</b></color> <color=#B8B8B8>({cost.FormatSummary()})</color>";
                body.Append(costChunk);
                besideCost = true;
            }
        }
        else if (PlayerRoadClientPlanner.State == ClientPlanState.Refused && PlayerRoadClientPlanner.Refusal is { } refusal)
        {
            if (body.Length > 0) body.Append('\n');
            if (lookingOn)
                body.Append($"<color=#FFD966>{lookingHint}</color>");
            else
            {
                string[] said = RoadExtensionMessages.Said(refusal, PlayerRoadClientPlanner.EveryWayTried, headed).Split('\n');
                body.Append($"<color=#FF8888>{said[0]}</color>");
                for (int i = 1; i < said.Length; i++) body.Append('\n').Append(said[i]);
            }
            if (RoadExtensionMessages.Nearby(PlayerRoadClientPlanner.NearbyFound.Count) is { Length: > 0 } nearby) body.Append($"\n<color=#80FF98>{nearby}</color>");
        }

        if (s_surveyorHudBody != null)
        {
            AddLegend(body, s_surveyorHudBody, besideCost);
            bool hasBody = body.Length > 0;
            if (s_surveyorHudBody.gameObject.activeSelf != hasBody) s_surveyorHudBody.gameObject.SetActive(hasBody);
            if (hasBody) s_surveyorHudBody.text = body.ToString();
        }

        string controlsLine;
        if (PlayerRoadClientPlanner.IsLocked)
        {
            controlsLine = PlayerRoadClientPlanner.IsUndoInFlight
                ? "<color=#FFDD55>Tearing up your last road...</color>"
                : PlayerRoadClientPlanner.PendingYardPosition.HasValue
                    ? "<color=#FFDD55>Setting up Road Supplies...</color>"
                    : "<color=#FFDD55>The road is being laid...</color>";
        }
        else if (pinCount > 0)
        {
            string act = StakeSays.Build(confirmOwnArmed);
            bool ready = PlayerRoadClientPlanner.State == ClientPlanState.Ready && !(placingStake && s_routeBehind);
            string useControl = !ready ? string.Empty
                : yardRequiredGlobal ? $"<color=#CCCCCC>Press [{useKey}] at the last stake to set up Road Supplies</color>"
                : confirmOwnArmed ? $"<color=#FFBB44><b>[{useKey}] at a stake: {act}</b></color>" : $"<color=#FFD966><b>[{useKey}]</b></color> at a stake: {act}";
            controlsLine = $"<color=#FFD966><b>[{removeKey}]</b></color> at a stake: Remove{(ready ? "\n" : string.Empty)}{useControl}";
        }
        else
        {
            string tearUpControl = string.Empty;
            int undoRem = PlayerRoadClientPlanner.GetSelfUndoRemainingSeconds(settings, out bool undoUnlimited);
            if (undoUnlimited || undoRem > 0)
            {
                if (PlayerRoadClientPlanner.IsSelfUndoArmed)
                    tearUpControl = $"<color=#FF8844><b>[{removeKey}] Tear Up Last Road?</b></color>";
                else if (undoUnlimited)
                    tearUpControl = $"<color=#FFD966><b>[{removeKey}]</b></color> Tear Up Last Road";
                else
                {
                    string timerText = undoRem >= 60
                        ? string.Format(CultureInfo.InvariantCulture, "{0}m {1:D2}s", undoRem / 60, undoRem % 60)
                        : string.Format(CultureInfo.InvariantCulture, "{0}s", undoRem);
                    tearUpControl = $"<color=#FFD966><b>[{removeKey}]</b></color> Tear Up Last Road ({timerText})";
                }
            }
            controlsLine = tearUpControl;
        }

        if (s_surveyorHudControls != null)
        {
            bool hasControls = !string.IsNullOrEmpty(controlsLine);
            if (s_surveyorHudControls.gameObject.activeSelf != hasControls) s_surveyorHudControls.gameObject.SetActive(hasControls);
            if (hasControls) s_surveyorHudControls.text = controlsLine;
        }
        FitBuildBox(hud, buildOverlayHost);
    }

    /// <summary>Makes the game's box <paramref name="box"/> as high as its own lines and the survey's need (<see cref="SurveyPanel"/>); it grows
    /// from its foot, and the game's lines go up with its top.</summary>
    private static void FitBuildBox(Hud hud, RectTransform? box)
    {
        if (s_buildBox != box) GiveBackBuildBox();
        if (box == null || s_surveyorHudRoot == null) return;
        if (s_buildBox == null) (s_buildBox, s_buildBoxSize) = (box, box.sizeDelta);
        var lines = (RectTransform)s_surveyorHudRoot.transform;
        bool hasLines = (s_surveyorHudBody != null && s_surveyorHudBody.gameObject.activeSelf)
            || (s_surveyorHudControls != null && s_surveyorHudControls.gameObject.activeSelf);
        if (s_surveyorHudDivider != null && s_surveyorHudDivider.activeSelf != hasLines) s_surveyorHudDivider.SetActive(hasLines);
        if (!s_buildBoxFitted.Due(lines, box.rect.size, hud.m_buildSelection != null ? hud.m_buildSelection.text : null, s_buildHudDescText != null ? s_buildHudDescText.text : null,
                TextOf(s_surveyorHudTitle), TextOf(s_surveyorHudBody), TextOf(s_surveyorHudControls), Costs(out float costs))) return;
        // At once: this frame's text is drawn in a box that fits it.
        LayoutRebuilder.ForceRebuildLayoutImmediate(lines);
        float own = box.rect.height - (box.sizeDelta.y - s_buildBoxSize.y), over = 0f;
        Reach(hud.m_buildSelection);
        Reach(s_buildHudDescText);
        lines.anchoredPosition = new Vector2(0f, SurveyPanel.LinesFrom(costs));
        float linesHeight = hasLines ? LayoutUtility.GetPreferredHeight(lines) : 0f;
        float height = SurveyPanel.Height(own, over, linesHeight, costs);
        var size = new Vector2(s_buildBoxSize.x, s_buildBoxSize.y + (height - own));
        if (Mathf.Abs(size.y - box.sizeDelta.y) > 0.1f) box.sizeDelta = size;

        static string? TextOf(TMP_Text? text) => text != null && text.gameObject.activeSelf ? text.text : null;
        // How many things the game shows that the piece costs, and how far they reach up from the box's foot.
        int Costs(out float top)
        {
            top = 0f;
            int shown = 0;
            foreach (GameObject item in hud.m_requirementItems)
            {
                if (item == null || !item.activeSelf || !item.transform.IsChildOf(box)) continue;
                ((RectTransform)item.transform).GetWorldCorners(s_corners);
                top = Mathf.Max(top, box.InverseTransformPoint(s_corners[1]).y - box.rect.yMin);
                shown++;
            }
            return shown;
        }
        void Reach(TMP_Text? text)
        {
            if (text == null || !text.transform.IsChildOf(box)) return;
            text.rectTransform.GetWorldCorners(s_corners);
            over = Mathf.Max(over, box.rect.yMax - box.InverseTransformPoint(s_corners[0]).y);
            // More lines than it has room for run on under it.
            if (string.IsNullOrEmpty(text.text)) return;
            if (text.havePropertiesChanged) text.ForceMeshUpdate();
            Vector3 foot = text.rectTransform.TransformPoint(new Vector3(0f, text.textBounds.min.y, 0f));
            over = Mathf.Max(over, box.rect.yMax - box.InverseTransformPoint(foot).y);
        }
    }

    /// <summary>The game's box as high as the game has it.</summary>
    private static void GiveBackBuildBox()
    {
        if (s_buildBox != null) s_buildBox.sizeDelta = s_buildBoxSize;
        s_buildBox = null;
        s_buildBoxFitted.Forget();
    }

    /// <summary>While a rope stands, what the dyes of its ribbons are of: <paramref name="beside"/> what the text ends with, or on a line of its own.</summary>
    private static void AddLegend(System.Text.StringBuilder body, TMP_Text label, bool beside)
    {
        if (RouteMarks.Stands) body.Append(beside ? "   " : body.Length > 0 ? "\n" : "").Append(RouteKinds.Legend(LegendRibbon.On(label)));
    }

    /// <summary>What a road takes to build: green where the player has it with them.</summary>
    private static string MaterialsLine(Player player, PlayerRoadCostBreakdown cost) =>
        $"Materials: <color={(PlayerRoadFunding.Holds(player, cost) ? "#80FF98" : "#FFCC66")}><b>{cost.FormatSummary()}</b></color>";

    /// <summary>The headline of the survey's panel: in the game's own description of the piece selected, or over the panel where that is not shown.</summary>
    private static void SetHeadline(string description, string title, bool dockedInBuildHud)
    {
        HoeRoadSurveyor.SetDynamicPieceDescription(dockedInBuildHud ? description : null);
        if (dockedInBuildHud)
        {
            if (s_buildHudDescText != null) s_buildHudDescText.text = description;
        }
        else if (s_surveyorHudTitle != null) s_surveyorHudTitle.text = title;
    }

    private static void PopulateActiveYardLockoutHud(Player player, ZDO? yardZdo, Vector3 yardPos, bool dockedInBuildHud)
    {
        Dictionary<string, int> required;
        Dictionary<string, int> deposited;
        bool isFunded = false;
        string invalid = string.Empty;
        if (yardZdo != null)
        {
            RoadSuppliesComponent.ReadProgress(yardZdo, out required, out deposited, out isFunded);
            invalid = RoadSupplies.InvalidReason(yardZdo);
        }
        else
        {
            required = new Dictionary<string, int>();
            deposited = new Dictionary<string, int>();
        }

        Vector3 pPos = player.transform.position;
        float dist = Vector2.Distance(new Vector2(pPos.x, pPos.z), new Vector2(yardPos.x, yardPos.z));
        string whereTag = dist > 20f
            ? $" ({RoadExtensionMessages.WherePhrase(new Vector2(pPos.x, pPos.z), new Vector2(yardPos.x, yardPos.z), out _, out _, out _, capAtBeam: false)})"
            : string.Empty;
        string statusText = !string.IsNullOrEmpty(invalid)
            ? $"<color=#FF8888><b>Road Supplies{whereTag}: road is blocked</b></color>"
            : isFunded
            ? $"<color=#80FF98><b>Road Supplies{whereTag} are ready!</b></color>"
            : yardZdo != null
            ? $"<color=#FFDD55><b>Road Supplies{whereTag} need materials</b></color>"
            : $"<color=#FFDD55><b>You have active Road Supplies{whereTag}</b></color>";
        SetHeadline(statusText, $"Mark Road  •  {statusText}", dockedInBuildHud);

        var body = new System.Text.StringBuilder(256);
        if (!string.IsNullOrEmpty(invalid))
        {
            body.Append("<color=#FF8888>").Append(invalid).Append("</color>");
        }
        else if (required.Count > 0)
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
        if (s_surveyorHudBody != null)
        {
            AddLegend(body, s_surveyorHudBody, beside: required.Count > 0);
            s_surveyorHudBody.gameObject.SetActive(body.Length > 0);
            s_surveyorHudBody.text = body.ToString();
        }

        if (s_surveyorHudControls != null)
        {
            if (!s_surveyorHudControls.gameObject.activeSelf) s_surveyorHudControls.gameObject.SetActive(true);
            s_surveyorHudControls.text = "<color=#CCCCCC>Put the Hoe away: fill Road Supplies and use the Road Crane to build.\nTear down Road Supplies with a Hoe or Hammer to recover your materials.</color>";
        }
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
        if (DevBuild.Built && !s_loggedBuildHudLayout)
        {
            s_loggedBuildHudLayout = true;
            DevBuild.Say(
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
            // At the foot of the game's own "Survey Road" box, which is made as high as they need (FitBuildBox).
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, SurveyPanel.Foot);
            rt.sizeDelta = new Vector2(-SurveyPanel.Sides, 64f);
            vlg.padding = new RectOffset(SurveyPanel.PadAside, SurveyPanel.PadAside, SurveyPanel.PadOver, SurveyPanel.PadOver);
            vlg.spacing = SurveyPanel.Spacing;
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
        s_surveyorHudDivider = divider;
        divider.transform.SetParent(root.transform, false);
        Image divImg = divider.GetComponent<Image>();
        divImg.color = new Color(0.84f, 0.64f, 0.28f, 0.42f);
        divImg.raycastTarget = false;
        LayoutElement divLe = divider.GetComponent<LayoutElement>();
        divLe.minHeight = SurveyPanel.Divider;
        divLe.preferredHeight = SurveyPanel.Divider;

        s_surveyorHudBody = CreateNativeTmpLabel(
            root.transform, "Body", bodyTemplate,
            fontSize: SurveyPanel.BodySize, alignment: TextAlignmentOptions.Center,
            color: Color.white);
        s_surveyorHudBody.lineSpacing = SurveyPanel.BodyLineSpacing;

        s_surveyorHudControls = CreateNativeTmpLabel(
            root.transform, "Controls", bodyTemplate,
            fontSize: SurveyPanel.ControlsSize, alignment: TextAlignmentOptions.Center,
            color: new Color(0.90f, 0.91f, 0.93f, 1f));
        s_surveyorHudControls.lineSpacing = SurveyPanel.ControlsLineSpacing;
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
        // At once: the ghosts tell the game's MaterialMan as they go (MaterialManNotifier), and as a world is left the next scene's, which
        // never knew them, stands in its place by the end of the frame.
        if (s_root != null)
        {
            RoadSuppliesComponent.DestroyRopeMeshes(s_root);
            UnityEngine.Object.DestroyImmediate(s_root);
        }
        s_root = null;
        if (s_matBeacon != null) UnityEngine.Object.Destroy(s_matBeacon);
        s_matBeacon = null;
        if (s_matNearby != null) UnityEngine.Object.Destroy(s_matNearby);
        s_matNearby = null;
        s_nearbyBeams.Clear();
        s_stakeYaws.Clear();
        foreach (SurveyStakePlace.Kept place in s_stakeAt) place.Forget();
        s_pinPool.Clear();
        s_markGhostRoot = null;
        s_markGhostModel = null;
        s_markGhostPiece = null;
        s_markGhostMarker = null;
        s_markGhostTintState = -1;
        if (s_surveyorHudRoot != null) UnityEngine.Object.Destroy(s_surveyorHudRoot);
        GiveBackBuildBox();
        s_surveyorHudRoot = null;
        s_surveyorHudTitle = null;
        s_surveyorHudBody = null;
        s_surveyorHudControls = null;
        s_surveyorHudDivider = null;
        s_buildHudDescText = null;
        s_refusalBeacon = null;
        s_startMarker = null;
        s_endMarker = null;
#if DEBUG
        s_marked = Array.Empty<PreviewDot>();
#endif
        RouteMarks.Clear();
        LegendRibbon.Clear();
        RoadSuppliesComponent.ClearPreviewCache();
    }

    private static readonly List<(Vector3 at, float yaw)> s_stakes = new();

    /// <summary>The rope along the route surveyed, or along the road of the yard near by; tied to the stakes
    /// as they are shown this frame: the placed ones, and those of the road's <paramref name="start"/> and <paramref name="end"/>
    /// (<see cref="UpdateStartOfRoadMarker"/>), the aimed one for its end where the road is <paramref name="aimed"/> there.</summary>
    private static void ShowRouteMarks(IReadOnlyList<PreviewDot> dots, bool yard, int placed, int start, int end, bool aimed)
    {
        if (s_root == null) return;
        s_stakes.Clear();
        static (Vector3, float) Of(GameObject stake) => (stake.transform.position, stake.transform.eulerAngles.y);
        for (int i = 0; i < placed; i++) s_stakes.Add(Of(s_pinPool[i]));
        int Shown(int which, GameObject? own)
        {
            if (which >= 0) return which;
            if (own == null || !own.activeSelf) return -1;
            s_stakes.Add(Of(own));
            return s_stakes.Count - 1;
        }
        start = Shown(start, s_startMarker);
        end = Shown(end, end == OwnStake ? s_endMarker : aimed ? s_markGhostRoot : null);
#if DEBUG
        s_marked = dots;
#endif
        var (clearances, zones) = yard ? (Array.Empty<RockClearance>(), null) : PlayerRoadClientPlanner.Rocks;
        RouteMarks.Show(s_root.transform, dots, s_stakes, start, end, clearances, zones);
    }

#if DEBUG
    private static IReadOnlyList<PreviewDot> s_marked = Array.Empty<PreviewDot>();

    /// <summary>What the route's markers cost to draw (<see cref="RouteMarks.Count"/>).</summary>
    internal static string CountRouteMarks() => RouteMarks.Count(s_marked);
#endif

    private static bool Paved(Vector2 at) => RoadSpatialGrid.TryGetRoadHeightWithin(at, SurveyStakePlace.Clear, out _);

    /// <summary>The place of the stake at the start of the route shown, and at its end.</summary>
    private static readonly SurveyStakePlace.Kept[] s_stakeAt = { new(), new() };
    private static readonly Func<Vector2, bool> s_walked = p => WorldGenerator.instance is not { } world || RoadWater.Walked(world, p, RoadRules.OfNetwork.OfAManualRoad());
    private static readonly Func<Vector2, bool> s_paved = Paved;

    private static Vector2? StakeBeside(IReadOnlyList<PreviewDot> dots, bool fromEnd) =>
        s_stakeAt[fromEnd ? 1 : 0].Beside(dots, fromEnd, RoadSpatialGrid.RoadNetworkVersion, s_walked, s_paved);

    /// <summary>What marks one of the road's ends, beside a placed stake's number: the marker of its own, or nothing shown.</summary>
    private const int OwnStake = -1, NoStake = -2;

    /// <summary>Shows the stake at the road's start; returns the placed one that stands for it, or <see cref="OwnStake"/>, or <see cref="NoStake"/>.</summary>
    private static int UpdateStartOfRoadMarker(
        IReadOnlyList<PreviewDot> dots,
        IReadOnlyList<Vector2> marks)
    {
        if (s_root == null) return NoStake;
        Vector3? junction = null;
        Vector2 forward2 = Vector2.up;

        if (dots.Count >= 2)
        {
            junction = dots[0].Position;
            Vector3 next = dots[1].Position;
            Vector2 d = new(next.x - junction.Value.x, next.z - junction.Value.z);
            if (d.sqrMagnitude > 0.001f) forward2 = d.normalized;
        }

        if (!junction.HasValue)
        {
            if (s_startMarker != null && s_startMarker.activeSelf) s_startMarker.SetActive(false);
            return NoStake;
        }

        if (StakeBeside(dots, fromEnd: false) is not Vector2 chosen)
        {
            if (s_startMarker != null && s_startMarker.activeSelf) s_startMarker.SetActive(false);
            return NoStake;
        }

        // Don't double-up if a pinned guide mark already sits right next to the start stake.
        for (int i = 0; i < marks.Count; i++)
        {
            if (Vector2.Distance(marks[i], chosen) < 2.2f)
            {
                if (s_startMarker != null && s_startMarker.activeSelf) s_startMarker.SetActive(false);
                return i;
            }
        }

        if (s_startMarker == null)
            s_startMarker = CreateSurveyStakeMarker(s_root.transform, "RoadStartPost", isDestination: false);

        Put(s_startMarker, RouteGround.Stake(chosen), Mathf.Atan2(forward2.x, forward2.y) * Mathf.Rad2Deg);
        return OwnStake;
    }

    /// <summary>Shows the stake at the road's end; returns as <see cref="UpdateStartOfRoadMarker"/> does.</summary>
    private static int UpdateEndOfRoadMarker(
        IReadOnlyList<PreviewDot> dots,
        IReadOnlyList<Vector2> marks,
        bool suppressForLiveGhost)
    {
        if (s_root == null) return NoStake;
        if (suppressForLiveGhost)
        {
            if (s_endMarker != null && s_endMarker.activeSelf) s_endMarker.SetActive(false);
            return NoStake;
        }

        Vector3? endPos = null;
        float roadYaw = 0f;
        if (dots.Count > 0)
        {
            Vector3 p = dots[dots.Count - 1].Position;
            endPos = RouteGround.Stake(new Vector2(p.x, p.z));
            if (dots.Count >= 2)
            {
                Vector3 prev = dots[dots.Count - 2].Position;
                Vector2 dir = new(p.x - prev.x, p.z - prev.z);
                if (dir.sqrMagnitude > 0.001f) roadYaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
            }
        }

        if (endPos.HasValue && marks.Count > 0)
        {
            // If a pinned checkpoint stake already marks the route's end,
            // don't spawn a duplicate end-of-road stake next to it — pick the nearest placed stake within reach.
            Vector2 end2 = new(endPos.Value.x, endPos.Value.z);
            int nearestIdx = -1;
            float nearestDist = RouteMarkPlaces.EndStakeReach;
            for (int i = 0; i < marks.Count; i++)
            {
                float d = Vector2.Distance(marks[i], end2);
                if (d <= nearestDist)
                {
                    nearestDist = d;
                    nearestIdx = i;
                }
            }
            if (nearestIdx >= 0)
            {
                if (s_endMarker != null && s_endMarker.activeSelf) s_endMarker.SetActive(false);
                return nearestIdx;
            }
        }

        // An end on a road laid before is marked beside it.
        if (endPos.HasValue && Paved(new Vector2(endPos.Value.x, endPos.Value.z)))
        {
            Vector2? beside = StakeBeside(dots, fromEnd: true);
            endPos = beside is Vector2 b ? RouteGround.Stake(b) : null;
        }

        if (!endPos.HasValue)
        {
            if (s_endMarker != null && s_endMarker.activeSelf) s_endMarker.SetActive(false);
            return NoStake;
        }

        if (s_endMarker == null)
            s_endMarker = CreateSurveyStakeMarker(s_root.transform, "RoadEndPost", isDestination: true);

        Put(s_endMarker, endPos.Value, roadYaw);
        return OwnStake;
    }

    private static float ComputeRoadYawNearPoint(IReadOnlyList<PreviewDot> dots, Vector2 point)
    {
        if (dots.Count < 2) return 0f;
        int bestIdx = 0;
        float bestSq = float.PositiveInfinity;
        for (int i = 0; i < dots.Count; i++)
        {
            Vector3 p = dots[i].Position;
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
        Vector3 a = dots[i0].Position;
        Vector3 b = dots[i1].Position;
        Vector2 dir = new(b.x - a.x, b.z - a.z);
        return dir.sqrMagnitude > 0.001f ? Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg : 0f;
    }

    private static GameObject CreateSurveyStakeMarker(Transform parent, string name, bool isDestination)
    {
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);

        // Tall Viking surveyor mast (Core Wood + inline Longship guy-wire ropes to ground stakes + barrel/crate accent).
        GameObject shown = RoadSuppliesComponent.BuildSurveyorPostVisuals(root.transform, isDestination);
        SurveyStake.AddTo(root, RoadSuppliesComponent.BeamRadius(shown.transform, RoadSuppliesComponent.SurveyorMast), SurveyStake.High);
        return root;
    }

    private static void HideAll()
    {
        RouteMarks.Stop();
        if (s_root != null && s_root.activeSelf) s_root.SetActive(false);
    }

    private static void EnsureRootAndMaterials()
    {
        if (s_root == null)
        {
            s_root = new GameObject("ProceduralRoads_PlayerPreview");
            UnityEngine.Object.DontDestroyOnLoad(s_root);

            s_refusalBeacon = CreateBeam(s_root.transform, "RefusalBeacon", RefusalBeaconColor, 0.25f, ref s_matBeacon);
            if (s_refusalBeacon != null) s_refusalBeacon.SetActive(false);
        }
    }

    private static void EnsureStakes(int needed)
    {
        while (s_root != null && s_pinPool.Count < needed)
        {
            GameObject go = CreateSurveyStakeMarker(s_root.transform, $"GuideMarkPost_{s_pinPool.Count}", isDestination: false);
            go.SetActive(false);
            s_pinPool.Add(go);
        }
    }

    /// <summary>The prefab whose light beam marks a spot, and the beam in it: the altar at the heart of a charred fortress.</summary>
    private const string BeamPrefab = "Charred_altar_bellfragment", BeamInPrefab = "new/BellHolder_Beam";

    /// <summary>The fortress altar's light beam in <paramref name="colour"/> and a <paramref name="share"/> of its size, its <paramref name="material"/> made once: from a point on the ground, seen
    /// over trees and hills. Null where the game has no such beam.</summary>
    private static GameObject? CreateBeam(Transform parent, string name, Color colour, float share, ref Material? material)
    {
        GameObject? altar = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(BeamPrefab) : null;
        Transform? source = altar != null ? altar.transform.Find(BeamInPrefab) : null;
        if (source == null || !source.TryGetComponent(out MeshRenderer from) || from.sharedMaterial == null)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadPreview] No light beam in {BeamPrefab}: the spots of a survey are not marked.");
            return null;
        }
        GameObject beam = UnityEngine.Object.Instantiate(source.gameObject, parent, false);
        beam.name = name;
        beam.transform.localScale = source.localScale * share;
        beam.transform.localRotation = Quaternion.identity;
        StripCollider(beam);
        if (material == null)
        {
            material = new Material(from.sharedMaterial);
            colour.a = material.color.a;
            material.color = colour;
        }
        beam.GetComponent<MeshRenderer>().sharedMaterial = material;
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
}

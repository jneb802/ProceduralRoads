using System;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Integrates the native "Survey Road" tool into Valheim's Hoe piece table (<see cref="PieceTables.Hoe"/>).
/// Off by default: when <c>[PlayerRoadExtensions] Enabled = false</c>, the Hoe behaves identically to vanilla Valheim.
/// When enabled, selecting "Survey Road" on the Hoe intercepts placement clicks to place survey stakes,
/// triggers client-side background planning (<see cref="PlayerRoadClientPlanner"/>), renders live 3D floating dots
/// (<see cref="PlayerRoadPreview"/>), and builds a free road at once or places the Construction Yard of one that costs materials.
/// The one owner of Hoe Road Surveyor UX &amp; input handling (docs/OWNERS.md).
/// </summary>
public static class HoeRoadSurveyor
{
    public const string PiecePrefabName = "ProceduralRoads_SurveyRoad";

    private static bool s_registered;
    private static Piece? s_surveyPiece;
    private static bool s_active;
    private static bool s_wasActiveLastTick;
    private static Vector3? s_lastAimPoint;
    private static Vector3? s_lastYardAimPoint;
    private static float s_cancelYardArmedUntil;

    private const string DefaultPieceDescription = "Mark out a new road from the roads of this island, and raise a Construction Yard to build it.";

    public static bool IsSurveyModeActive => s_active;
    internal static bool IsCancelYardArmed => s_cancelYardArmedUntil > Time.unscaledTime;

    internal static void SetDynamicPieceDescription(string? text)
    {
        if (s_surveyPiece == null) return;
        string desired = string.IsNullOrEmpty(text) ? DefaultPieceDescription : text!;
        if (!string.Equals(s_surveyPiece.m_description, desired, StringComparison.Ordinal))
            s_surveyPiece.m_description = desired;
    }

    internal static bool HasActivePlayerYard(Player? player, out ZDO? yardZdo, out PlayerRoadConstructionYardComponent? loadedYard)
    {
        yardZdo = null;
        loadedYard = null;
        if (player == null) return false;
        return PlayerRoadConstructionYard.TryFindActiveYardForPlayer(
            player.GetPlayerID(),
            PlayerRoadSync.LocalPlayerId(),
            out yardZdo,
            out loadedYard,
            useCache: true);
    }

    /// <summary>Hooks Jotunn's vanilla prefab availability event to register the Hoe piece and Construction Yard prefab.</summary>
    internal static void Install()
    {
        if (s_registered) return;
        s_registered = true;
        PrefabManager.OnVanillaPrefabsAvailable += OnVanillaPrefabsAvailable;
    }

    private static void OnVanillaPrefabsAvailable()
    {
        try
        {
            PlayerRoadConstructionYard.RegisterPrefab();
            RegisterHoePiece();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[HoeRoadSurveyor] Failed to register Hoe Survey Road piece: {ex.Message}");
        }
    }

    private static void RegisterHoePiece()
    {
        if (s_surveyPiece != null) return;

        var prefab = new GameObject(PiecePrefabName);
        prefab.SetActive(false);

        // Visual placement ghosts (Viking Surveyor Post / Construction Yard) are rendered by PlayerRoadPreview
        // using Valheim's Hammer-style Piece + m_placeMarker visuals, so the virtual Hoe piece stays empty.
        Piece piece = prefab.AddComponent<Piece>();
        piece.m_name = "Survey Road";
        piece.m_description = DefaultPieceDescription;
        piece.m_canBeRemoved = false;
        piece.m_groundOnly = true;
        piece.m_noInWater = true;
        piece.m_clipEverything = true;

        piece.m_icon = LoadSurveyIcon();

        var cfg = new PieceConfig
        {
            Name = "Survey Road",
            Description = DefaultPieceDescription,
            PieceTable = PieceTables.Hoe,
            Category = "Misc",
            Enabled = true,
            // Enforced dynamically via server-synced PlayerRoadSettings.RequireCraftingStation in PlayerPlacePiecePatch.
            CraftingStation = string.Empty,
        };

        var customPiece = new CustomPiece(prefab, fixReference: false, cfg);
        PieceManager.Instance.AddPiece(customPiece);
        s_surveyPiece = piece;
        prefab.SetActive(true);
    }

    private static Sprite? LoadSurveyIcon()
    {
        try
        {
            using System.IO.Stream? stream = typeof(HoeRoadSurveyor).Assembly
                .GetManifestResourceStream("ProceduralRoads.icons.survey_road.png");
            if (stream != null)
            {
                using var ms = new System.IO.MemoryStream();
                stream.CopyTo(ms);
                byte[] bytes = ms.ToArray();
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (Jotunn.Utils.AssetUtils.LoadImage(tex, bytes))
                {
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = FilterMode.Bilinear;
                    return Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f));
                }
                UnityEngine.Object.Destroy(tex);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"[HoeRoadSurveyor] Embedded icon load failed, using fallback: {ex.Message}");
        }

        GameObject? iconSource = PrefabManager.Instance.GetPrefab("mud_road_v2") ?? PrefabManager.Instance.GetPrefab("paved_road_v2");
        if (iconSource != null && iconSource.TryGetComponent(out Piece vanillaPiece) && vanillaPiece.m_icon != null)
            return vanillaPiece.m_icon;
        return null;
    }

    /// <summary>Updates active Hoe surveyor state, handles hotkeys, and updates the 3D preview each frame.</summary>
    internal static void Tick()
    {
        bool enabled = PlayerRoadSettings.IsEnabledFast;
        Player? player = Player.m_localPlayer;
        if (s_surveyPiece != null && s_surveyPiece.m_enabled != enabled)
        {
            s_surveyPiece.m_enabled = enabled;
            if (player != null) player.UpdateAvailablePiecesList();
        }

        if (!enabled)
        {
            if (s_active || PlayerRoadClientPlanner.HasActivePlan)
            {
                s_active = false;
                s_lastAimPoint = null;
                s_lastYardAimPoint = null;
                PlayerRoadClientPlanner.Clear();
                PlayerRoadPreview.Tick(false, null);
            }
            return;
        }

        PlayerRoadClientPlanner.Tick();

        if (player == null || player.IsDead())
        {
            s_active = false;
            s_lastAimPoint = null;
            s_lastYardAimPoint = null;
            PlayerRoadClientPlanner.UpdateLiveTarget(null, surveyorActive: false);
            PlayerRoadPreview.Tick(false, null);
            return;
        }

        PlayerRoadSettings settings = PlayerRoadSettings.Current;

        // Keep Survey Road permanently known in survival mode so toggling Free Build (nocost) OFF never removes it
        // from the Hoe's PieceTable or leaves the player stuck on "Nothing to build".
        if (s_surveyPiece != null && player.m_knownRecipes != null && !player.m_knownRecipes.Contains(s_surveyPiece.m_name))
        {
            player.m_knownRecipes.Add(s_surveyPiece.m_name);
            player.UpdateAvailablePiecesList();
        }

        Piece? selected = player.InPlaceMode() ? player.GetSelectedPiece() : null;
        if (selected == null && player.InPlaceMode() && s_surveyPiece != null && player.m_buildPieces != null
            && (s_wasActiveLastTick || PlayerRoadClientPlanner.HasActivePlan))
        {
            player.UpdateAvailablePiecesList();
            if (player.m_buildPieces.GetPieceIndex(s_surveyPiece, out Vector2Int surveyIdx, out _))
            {
                player.m_buildPieces.SetSelected(surveyIdx);
                player.SetupPlacementGhost();
                selected = player.GetSelectedPiece();
            }
        }
        s_active = selected != null && IsSurveyPiece(selected);
        s_wasActiveLastTick = s_active;
        if (!s_active && PlayerRoadClientPlanner.IsPlacingYard)
            PlayerRoadClientPlanner.SetPlacingYard(false);

        if (s_active && player.m_placementGhost != null)
        {
            // Permanently strip any legacy neon SurveyPin cylinder from the live ghost (including across ECR hot-reloads);
            // PlayerRoadPreview renders authentic Hammer-style ghosts when Tether is ON or placing a Construction Yard.
            foreach (Renderer r in player.m_placementGhost.GetComponentsInChildren<Renderer>(includeInactive: true))
                r.enabled = false;
        }

        float cursorMaxRange = player.IsDebugFlying() ? 24f : 11f;
        if (s_active && PlayerRoadClientPlanner.IsPlacingYard)
        {
            // Construction Yard ghost tracks the crosshair on terrain strictly (never snapping to player torso).
            s_lastYardAimPoint = TryRaycastCursorGround(player, cursorMaxRange, out Vector3 yardHit)
                ? yardHit
                : null;
            s_lastAimPoint = s_lastYardAimPoint;
        }
        else if (s_active)
        {
            s_lastYardAimPoint = null;
            if (player.m_placementGhost != null && player.m_placementGhost.activeSelf)
                s_lastAimPoint = player.m_placementGhost.transform.position;
            else if (TryRaycastCursorGround(player, cursorMaxRange, out Vector3 surveyHit))
                s_lastAimPoint = surveyHit;
            else
                s_lastAimPoint = null;
        }
        else
        {
            s_lastAimPoint = null;
            s_lastYardAimPoint = null;
        }

        if (s_cancelYardArmedUntil > 0f && Time.unscaledTime >= s_cancelYardArmedUntil)
            s_cancelYardArmedUntil = 0f;

        bool hasActiveYard = s_active && !PlayerRoadClientPlanner.IsLocked && HasActivePlayerYard(player, out _, out _);
        if (!hasActiveYard)
            s_cancelYardArmedUntil = 0f;

        if (hasActiveYard)
        {
            if (PlayerRoadClientPlanner.IsPlacingYard)
                PlayerRoadClientPlanner.SetPlacingYard(false);
            if (PlayerRoadClientPlanner.HasActivePlan)
                PlayerRoadClientPlanner.Clear();
            PlayerRoadClientPlanner.UpdateLiveTarget(null, surveyorActive: false);
        }
        else if (!PlayerRoadClientPlanner.IsPlacingYard)
        {
            // With 0 stakes placed, always default to Place Stake mode (live tether ON).
            if (s_active && PlayerRoadClientPlanner.Marks.Count == 0 && PlayerRoadClientPlanner.IsTetherPaused)
                PlayerRoadClientPlanner.ToggleTether();

            // Follow the Hoe aim ring when grounded, or directly beneath the player while flying/looking up.
            // While placing a Construction Yard ghost, freeze the planned road's live tether so aiming the yard doesn't drag the road.
            Vector3 liveWorld = s_lastAimPoint ?? player.transform.position;
            Vector2? liveTarget = s_active ? new Vector2(liveWorld.x, liveWorld.z) : null;
            PlayerRoadClientPlanner.UpdateLiveTarget(liveTarget, s_active);
        }

        if (s_active)
            HandleHotkeys(player, settings);

        Vector3? previewAim = hasActiveYard
            ? null
            : (PlayerRoadClientPlanner.IsPlacingYard ? s_lastYardAimPoint : s_lastAimPoint);
        PlayerRoadPreview.Tick(s_active, previewAim);
    }

    private static bool TryRaycastCursorGround(Player player, float maxRangeFromPlayer, out Vector3 hitPos)
    {
        hitPos = Vector3.zero;
        Camera? cam = Camera.main;
        if (cam == null && GameCamera.instance != null)
            cam = GameCamera.instance.GetComponent<Camera>();
        if (cam == null) return false;

        Vector3 camPos = cam.transform.position;
        Vector3 camFwd = cam.transform.forward;
        float camToPlayer = Vector3.Distance(camPos, player.transform.position);
        float maxRayDist = camToPlayer + maxRangeFromPlayer + 2f;

        int mask = LayerMask.GetMask("terrain", "Default", "Default_small", "piece");
        RaycastHit[] hits = Physics.RaycastAll(camPos, camFwd, maxRayDist, mask, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return false;

        float bestDist = float.PositiveInfinity;
        bool found = false;
        Vector3 playerPos = player.transform.position;
        for (int i = 0; i < hits.Length; i++)
        {
            RaycastHit h = hits[i];
            if (h.collider == null || h.distance >= bestDist) continue;
            Transform ht = h.collider.transform;
            if (ht.IsChildOf(player.transform)) continue;
            if (Vector3.Distance(h.point, playerPos) > maxRangeFromPlayer) continue;
            bestDist = h.distance;
            hitPos = h.point;
            found = true;
        }
        return found;
    }

    private static KeyCode ResolveKey(BepInEx.Configuration.ConfigEntry<string>? entry, KeyCode fallback)
    {
        string? raw = entry?.Value;
        if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse(raw!.Trim(), ignoreCase: true, out KeyCode parsed) && parsed != KeyCode.None)
            return parsed;
        return fallback;
    }

    internal static string KeyLabel(BepInEx.Configuration.ConfigEntry<string>? entry, KeyCode fallback)
    {
        KeyCode key = ResolveKey(entry, fallback);
        return key == KeyCode.Delete ? "Del" : key.ToString();
    }

    internal static bool IsGamepadActive() => ZInput.IsGamepadActive();

    internal static string PinPromptLabel() => IsGamepadActive() ? "RT" : "LMB";
    internal static string TetherPromptLabel() => IsGamepadActive() ? "LB+X" : KeyLabel(ProceduralRoadsPlugin.PlayerRoadKeyToggleTether, KeyCode.T);
    internal static string BuildPromptLabel() => IsGamepadActive() ? "LB+A" : KeyLabel(ProceduralRoadsPlugin.PlayerRoadKeyBuild, KeyCode.G);
    internal static string ClearPromptLabel() => IsGamepadActive() ? "LB+B" : KeyLabel(ProceduralRoadsPlugin.PlayerRoadKeyClear, KeyCode.Delete);

    internal static bool IsGamepadChordDown(string joyButton) =>
        ZInput.IsGamepadActive() && ZInput.GetButton("JoyAltKeys") && ZInput.GetButtonDown(joyButton);

    private static bool IsShortcutDown(BepInEx.Configuration.ConfigEntry<string>? entry, KeyCode fallback) =>
        Input.GetKeyDown(ResolveKey(entry, fallback));

    private static void HandleHotkeys(Player player, PlayerRoadSettings settings)
    {
        if (Chat.instance != null && Chat.instance.HasFocus()) return;
        if (Console.IsVisible() || Menu.IsVisible() || TextInput.IsVisible() || Minimap.IsOpen() || InventoryGui.IsVisible()) return;

        if (PlayerRoadClientPlanner.IsLocked) return;

        if (HasActivePlayerYard(player, out ZDO? activeYardZdo, out PlayerRoadConstructionYardComponent? activeYardComp) && activeYardZdo != null)
        {
            string where = PlayerRoadConstructionYard.FormatYardWhere(player.transform.position, activeYardZdo.GetPosition());
            string clearKey = ClearPromptLabel();
            bool cancelPressed = IsShortcutDown(ProceduralRoadsPlugin.PlayerRoadKeyClear, KeyCode.Delete)
                || Input.GetKeyDown(KeyCode.Backspace)
                || IsGamepadChordDown("JoyButtonB");
            if (cancelPressed)
            {
                if (IsCancelYardArmed)
                {
                    s_cancelYardArmedUntil = 0f;
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                        $"[HoeRoadSurveyor] Confirmed active Construction Yard cancel ({activeYardZdo.m_uid}, {where}).");
                    PlayerRoadConstructionYard.RequestCancelActiveYard(activeYardZdo, activeYardComp, player);
                }
                else
                {
                    s_cancelYardArmedUntil = Time.unscaledTime + 6f;
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                        $"[HoeRoadSurveyor] Armed active Construction Yard cancel ({activeYardZdo.m_uid}, {where}).");
                    player.Message(MessageHud.MessageType.Center,
                        PlayerRoadClientPlanner.WrapCenterMessage(
                            $"Press [{clearKey}] again within 6 s to take down your Construction Yard {where}. Its materials are stacked beside it."));
                }
            }
            else if (IsShortcutDown(ProceduralRoadsPlugin.PlayerRoadKeyBuild, KeyCode.G)
                || IsGamepadChordDown("JoyButtonA"))
            {
                player.Message(MessageHud.MessageType.TopLeft,
                    $"You already have a Construction Yard {where}. Build its road or take it down first.");
            }
            return;
        }

        if (IsShortcutDown(ProceduralRoadsPlugin.PlayerRoadKeyToggleTether, KeyCode.T) || IsGamepadChordDown("JoyButtonX"))
        {
            if (PlayerRoadClientPlanner.IsPlacingYard)
                PlayerRoadClientPlanner.SetPlacingYard(false);

            if (PlayerRoadClientPlanner.Marks.Count == 0)
            {
                if (PlayerRoadClientPlanner.IsTetherPaused)
                    PlayerRoadClientPlanner.ToggleTether();
                return;
            }

            bool paused = PlayerRoadClientPlanner.ToggleTether();
            string pinKey = PinPromptLabel();
            string tetherKey = TetherPromptLabel();
            player.Message(MessageHud.MessageType.TopLeft, paused
                ? $"Walk the route to look it over, or press [{tetherKey}] to place more survey stakes."
                : $"Press [{pinKey}] to place survey stakes, or [{tetherKey}] to walk the route.");
        }
        else if (IsShortcutDown(ProceduralRoadsPlugin.PlayerRoadKeyClear, KeyCode.Delete)
            || IsShortcutDown(ProceduralRoadsPlugin.PlayerRoadKeyUndo, KeyCode.U)
            || Input.GetKeyDown(KeyCode.Backspace)
            || IsGamepadChordDown("JoyButtonB")
            || IsGamepadChordDown("JoyButtonY"))
        {
            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (shiftHeld && PlayerRoadClientPlanner.HasActivePlan)
            {
                PlayerRoadClientPlanner.Clear();
                player.Message(MessageHud.MessageType.TopLeft, "All survey stakes pulled up.");
            }
            else if (PlayerRoadClientPlanner.Marks.Count > 0)
            {
                if (PlayerRoadClientPlanner.UndoMark())
                    player.Message(MessageHud.MessageType.TopLeft, "Pulled up the last survey stake.");
            }
            else if (PlayerRoadClientPlanner.HasActivePlan)
            {
                PlayerRoadClientPlanner.Clear();
                player.Message(MessageHud.MessageType.TopLeft, "All survey stakes pulled up.");
            }
            else
            {
                PlayerRoadSettings effectiveSettings = (PlayerRoadClientPlanner.CachedSnapshot?.Policy ?? settings).Sanitized();
                if (PlayerRoadClientPlanner.TryTriggerSelfUndo(effectiveSettings, out string undoMsg) && !string.IsNullOrEmpty(undoMsg))
                    player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(undoMsg));
            }
        }
        else if (IsShortcutDown(ProceduralRoadsPlugin.PlayerRoadKeyBuild, KeyCode.G) || IsGamepadChordDown("JoyButtonA"))
        {
            if (PlayerRoadClientPlanner.IsPlacingYard)
            {
                PlayerRoadClientPlanner.SetPlacingYard(false);
                player.Message(MessageHud.MessageType.TopLeft, "Back to surveying the road.");
                return;
            }
            if (PlayerRoadClientPlanner.Marks.Count > 0 && PlayerRoadClientPlanner.State == ClientPlanState.Ready)
            {
                if (RequiresConstructionYard(player))
                {
                    string buildKey = BuildPromptLabel();
                    string placeKey = PinPromptLabel();
                    PlayerRoadClientPlanner.SetPlacingYard(true);
                    player.Message(MessageHud.MessageType.TopLeft,
                        PlayerRoadClientPlanner.IsConfirmOwnZonesArmed
                            ? $"This road runs close to your own buildings. Aim beside the route and press [{placeKey}] to place the Construction Yard anyway, or [{buildKey}] to go back."
                            : $"Aim beside the route and press [{placeKey}] to place the Construction Yard, or [{buildKey}] to go back.");
                    return;
                }
                if (!HasRequiredCraftingStation(player, settings))
                {
                    player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(RoadExtensionMessages.CraftingStationRequired().Message));
                    return;
                }
                PlayerRoadClientPlanner.ConfirmCommit(useConstructionYard: false, null, out string msg);
                player.Message(MessageHud.MessageType.TopLeft, msg);
            }
        }
    }

    /// <summary>Whether the planned road is paid for through a Construction Yard: every road that costs anything.</summary>
    internal static bool RequiresConstructionYard(Player? player) =>
        !PlayerRoadFunding.IsFreeBuild(player)
        && (PlayerRoadClientPlanner.Cost == null || !PlayerRoadClientPlanner.Cost.IsFree);

    internal static bool IsSurveyPiece(Piece? piece)
    {
        if (piece == null) return false;
        string name = piece.gameObject.name;
        return name.StartsWith(PiecePrefabName, StringComparison.Ordinal);
    }

    internal static bool HasRequiredCraftingStation(Player player, PlayerRoadSettings settings) =>
        HasRequiredCraftingStationAt(player.transform.position, player, settings);

    /// <summary>Checks Valheim's exact vanilla crafting station build radius (<see cref="CraftingStation.HaveBuildStationInRange"/>) at <paramref name="worldPos"/>.</summary>
    internal static bool HasRequiredCraftingStationAt(Vector3 worldPos, Player? player, PlayerRoadSettings settings)
    {
        if (!settings.RequireCraftingStation) return true;
        if (PlayerRoadFunding.IsFreeBuild(player)) return true;
        CraftingStation? station = CraftingStation.HaveBuildStationInRange("$" + PlayerRoadSettings.RequiredCraftingStationPrefab, worldPos)
            ?? CraftingStation.HaveBuildStationInRange(PlayerRoadSettings.RequiredCraftingStationPrefab, worldPos);
        return station != null;
    }

    /// <summary>
    /// Harmony prefix intercepting Hoe placement in <see cref="Player.TryPlacePiece"/> BEFORE build statistics or
    /// stamina consumption run: places a survey stake instead of spawning a prefab and returns false with <c>__result = false</c>.
    /// </summary>
    [HarmonyPatch(typeof(Player), nameof(Player.TryPlacePiece))]
    private static class PlayerTryPlacePiecePatch
    {
        private static bool Prefix(Player __instance, Piece piece, ref bool __result)
        {
            if (!IsSurveyPiece(piece)) return true;

            __result = false;
            HandleSurveyPlacementClick(__instance);
            return false;
        }
    }

    /// <summary>Safety fallback blocking direct <see cref="Player.PlacePiece"/> calls for the virtual Survey Road piece.</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.PlacePiece))]
    private static class PlayerPlacePiecePatch
    {
        private static bool Prefix(Player __instance, Piece piece)
        {
            if (!IsSurveyPiece(piece)) return true;
            return false;
        }
    }

    private static void HandleSurveyPlacementClick(Player player)
    {
        PlayerRoadSettings settings = PlayerRoadSettings.Current;
        if (!settings.Enabled)
        {
            player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(RoadExtensionMessages.Disabled().Message));
            return;
        }

        if (PlayerRoadClientPlanner.IsLocked)
        {
            player.Message(MessageHud.MessageType.TopLeft, "The road is being laid. Wait until it is done.");
            return;
        }

        if (HasActivePlayerYard(player, out ZDO? activeYardZdo, out _) && activeYardZdo != null)
        {
            string where = PlayerRoadConstructionYard.FormatYardWhere(player.transform.position, activeYardZdo.GetPosition());
            string clearKey = ClearPromptLabel();
            player.Message(MessageHud.MessageType.Center,
                PlayerRoadClientPlanner.WrapCenterMessage(
                    $"You already have a Construction Yard {where}. Build its road first, or press [{clearKey}] twice to take the yard down."));
            return;
        }

        if (PlayerRoadClientPlanner.IsPlacingYard)
        {
            Vector3? yardAim = s_lastYardAimPoint;
            if (!yardAim.HasValue)
            {
                player.Message(MessageHud.MessageType.Center,
                    PlayerRoadClientPlanner.WrapCenterMessage("Aim at the ground beside the route to place the Construction Yard."));
                return;
            }
            var yardPt = new Vector2(yardAim.Value.x, yardAim.Value.z);
            if (PlayerRoadClientPlanner.ConfirmCommit(useConstructionYard: true, yardPt, out string msg))
                player.Message(MessageHud.MessageType.TopLeft, msg);
            else
                player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(msg));
            return;
        }

        if (PlayerRoadClientPlanner.IsTetherPaused)
        {
            string tetherKey = TetherPromptLabel();
            string buildKey = BuildPromptLabel();
            string action = RequiresConstructionYard(player) ? "place the Construction Yard" : "build";
            player.Message(MessageHud.MessageType.TopLeft,
                $"Press [{tetherKey}] to place survey stakes, or [{buildKey}] to {action}.");
            return;
        }

        Vector3? aimOpt = s_lastAimPoint;
        if (!aimOpt.HasValue)
        {
            player.Message(MessageHud.MessageType.Center,
                PlayerRoadClientPlanner.WrapCenterMessage("Aim at the ground to place a survey stake."));
            return;
        }

        Vector3 aim = aimOpt.Value;
        var pt = new Vector2(aim.x, aim.z);
        if (!PlayerRoadClientPlanner.AddMark(pt, out string? feedback))
        {
            if (!string.IsNullOrEmpty(feedback))
                player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(feedback));
        }
        else
        {
            Vector2 stake = PlayerRoadClientPlanner.Marks[PlayerRoadClientPlanner.Marks.Count - 1];
            PlayerRoadConstructionYardComponent.PlayVanillaPlaceEffect(new Vector3(stake.x, aim.y, stake.y), Quaternion.identity);
            // Stay in Place Stake mode (toggle) so players can smoothly place multiple stakes in a row!
            string tetherKey = TetherPromptLabel();
            string buildKey = BuildPromptLabel();
            string action = RequiresConstructionYard(player) ? "place the Construction Yard" : "build";
            player.Message(MessageHud.MessageType.TopLeft,
                $"Survey stake {PlayerRoadClientPlanner.Marks.Count} of {settings.MaxGuideMarks} placed. Walk on to place more, [{tetherKey}] to walk the route, or [{buildKey}] to {action}.");
        }
    }
}

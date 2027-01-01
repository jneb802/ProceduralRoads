using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// <see cref="IPlaced"/> hook on the Hoe's "Mark Road" piece: records the survey stake natively inside
/// <see cref="Player.PlacePiece"/> (preserving vanilla Hoe swing, stamina, tool wear, and placement effects)
/// and immediately discards the temporary piece GameObject.
/// </summary>
internal sealed class SurveyStakePlaced : MonoBehaviour, IPlaced
{
    public void OnPlaced()
    {
        HoeRoadSurveyor.OnStakePiecePlaced(transform.position);
        UnityEngine.Object.Destroy(gameObject);
    }
}

/// <summary>
/// The single "Mark Road" piece player roads add to Valheim's Hoe (<see cref="PieceTables.Hoe"/>), enabled by default.
/// When <c>[PlayerRoadExtensions] Enabled = false</c>, the Hoe behaves identically to vanilla Valheim.
/// When enabled, "Mark Road" places and removes survey stakes by the game's own buttons for a piece, and
/// client-side background planning (<see cref="PlayerRoadClientPlanner"/>) shows the road through them (<see cref="PlayerRoadPreview"/>).
/// Interacting with the last stake (<see cref="SurveyStake"/>) sets up Road Supplies there (or builds the road directly when free).
/// The one owner of Hoe Road Surveyor UX &amp; input handling (docs/OWNERS.md).
/// </summary>
public static class HoeRoadSurveyor
{
    public const string PiecePrefabName = "ProceduralRoads_SurveyRoad";

    private static bool s_registered;
    private static Piece? s_surveyPiece;
    private static Piece? s_paveRoadPiece;
    private static bool s_active;
    private static Vector3? s_lastAimPoint;
    private static GameObject? s_hiddenGhost;
    /// <summary>Validated placement context stashed by <see cref="PlayerTryPlacePiecePatch"/> for the synchronous <see cref="IPlaced.OnPlaced"/> callback inside <see cref="Player.PlacePiece"/>.</summary>
    private static Vector2? s_pendingStakePoint;

    internal static void Reset()
    {
        s_active = false;
        s_lastAimPoint = null;
        s_hiddenGhost = null;
        s_pendingStakePoint = null;
        s_warned = default;
        s_clearPlanArmedUntil = 0f;
        s_wasEnabled = false;
        s_wasUnlocked = false;
        ClearHudCostCache();
    }

    private const string DefaultPieceDescription = "Mark out a new road from the roads of this island. Interact with the last stake to build it.";
    /// <summary>Extra placement reach for survey stakes so marking paths across slopes and rocks feels comfortable.</summary>
    private const int StakePlacedFurther = 8;

    public static bool IsSurveyModeActive => s_active;

    internal static void SetDynamicPieceDescription(string? text)
    {
        if (s_surveyPiece == null) return;
        string desired = string.IsNullOrEmpty(text) ? DefaultPieceDescription : text!;
        if (!string.Equals(s_surveyPiece.m_description, desired, StringComparison.Ordinal)) s_surveyPiece.m_description = desired;
    }

    internal static bool HasActivePlayerYard(Player? player, out ZDO? yardZdo)
    {
        yardZdo = null;
        if (player == null) return false;
        return RoadSuppliesSite.TryFindActiveYardForPlayer(
            player.GetPlayerID(),
            PlayerRoadSync.LocalPlayerId(),
            out yardZdo,
            useCache: true);
    }

    /// <summary>True when <paramref name="player"/> has an active Road Yard loaded/synced OR reported by the server via <see cref="PlayerRoadClientPlanner.OwnYardAt"/>.</summary>
    internal static bool HasActiveOrKnownPlayerYard(Player? player, out Vector3 yardPos)
    {
        yardPos = default;
        if (player == null) return false;
        if (HasActivePlayerYard(player, out ZDO? zdo) && zdo != null)
        {
            yardPos = zdo.GetPosition();
            return true;
        }
        if (PlayerRoadClientPlanner.OwnYardAt is Vector2 known)
        {
            yardPos = new Vector3(known.x, player.transform.position.y, known.y);
            return true;
        }
        return false;
    }

    /// <summary>Hooks Jotunn's vanilla prefab availability event to register the Hoe's pieces and Construction Yard prefab.</summary>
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
            PlayerRoadCost.PrimeFromGamePrefabs();
            s_surveyPiece ??= RegisterSurveyPiece();
            RoadSuppliesSite.RegisterPrefab();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[HoeRoadSurveyor] Failed to register the Hoe's pieces: {ex.Message}");
        }
    }

    private static Piece RegisterSurveyPiece()
    {
        var prefab = new GameObject(PiecePrefabName);
        prefab.SetActive(false);

        // The placement ghost is rendered by PlayerRoadPreview (matching the surveyor post style);
        // SurveyStakePlaced receives IPlaced.OnPlaced() natively inside Player.PlacePiece.
        Piece piece = prefab.AddComponent<Piece>();
        piece.m_name = "Mark Road";
        piece.m_description = DefaultPieceDescription;
        piece.m_canBeRemoved = false;
        piece.m_groundOnly = false;
        piece.m_noInWater = true;
        piece.m_clipEverything = true;
        piece.m_extraPlacementDistance = StakePlacedFurther;
        piece.m_icon = LoadIcon("survey_road");
        RoadSuppliesSite.CopyPlaceEffect(piece);
        prefab.AddComponent<SurveyStakePlaced>();

        var cfg = new PieceConfig
        {
            Name = "Mark Road",
            Description = DefaultPieceDescription,
            PieceTable = PieceTables.Hoe,
            Category = "Misc",
            Enabled = true,
            CraftingStation = string.Empty,
        };

        var customPiece = new CustomPiece(prefab, fixReference: false, cfg);
        PieceManager.Instance.AddPiece(customPiece);
        piece.m_enabled = false;
        prefab.SetActive(true);
        return piece;
    }

    /// <summary>
    /// Whether <paramref name="player"/> has unlocked "Mark Road" on the Hoe: gated behind the exact same progression
    /// as vanilla Valheim's "Pave road" (<c>paved_road_v2</c>: Stone + Stonecutter / Iron age, or Free Build / <c>NoWorkbench</c>).
    /// Survey stakes can still be placed anywhere once unlocked; a Stonecutter is only required when setting up Road Supplies.
    /// </summary>
    internal static bool IsSurveyUnlocked(Player? player)
    {
        if (player == null) return false;
        if (PlayerRoadFunding.IsFreeBuild(player)) return true;
        s_paveRoadPiece ??= PrefabManager.Instance.GetPrefab("paved_road_v2")?.GetComponent<Piece>();
        if (s_paveRoadPiece != null)
        {
            if (player.HaveRequirements(s_paveRoadPiece, Player.RequirementMode.IsKnown)) return true;
            if (player.m_knownRecipes != null && player.m_knownRecipes.Contains(s_paveRoadPiece.m_name)) return true;
            return false;
        }
        if (ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoWorkbench))
            return true;
        return player.m_knownStations != null
            && (player.m_knownStations.ContainsKey("$" + PlayerRoadSettings.RequiredCraftingStationPrefab)
                || player.m_knownStations.ContainsKey(PlayerRoadSettings.RequiredCraftingStationPrefab));
    }

    /// <summary>A picture that comes with the mod, by its file's name; null where it cannot be read.</summary>
    internal static Texture2D? LoadPicture(string name, bool mipChain)
    {
        try
        {
            using System.IO.Stream? stream = typeof(HoeRoadSurveyor).Assembly
                .GetManifestResourceStream($"ProceduralRoads.icons.{name}.png");
            if (stream != null)
            {
                using var ms = new System.IO.MemoryStream();
                stream.CopyTo(ms);
                byte[] bytes = ms.ToArray();
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain);
                if (Jotunn.Utils.AssetUtils.LoadImage(tex, bytes))
                {
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = FilterMode.Bilinear;
                    return tex;
                }
                UnityEngine.Object.Destroy(tex);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[HoeRoadSurveyor] Embedded picture {name} not loaded, using fallback: {ex.Message}");
        }

        return null;
    }

    private static Sprite? LoadIcon(string picture)
    {
        if (LoadPicture(picture, mipChain: false) is Texture2D icon)
            return Sprite.Create(icon, new Rect(0f, 0f, icon.width, icon.height), new Vector2(0.5f, 0.5f));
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
        bool unlocked = enabled && player != null && IsSurveyUnlocked(player);
        Offer(s_surveyPiece, unlocked);

        // All there is to see of a survey and of the yards' roads goes as the feature is turned off, whatever the player holds.
        if (!enabled && s_wasEnabled)
        {
            s_active = false;
            s_lastAimPoint = null;
            if (!PlayerRoadClientPlanner.IsLocked)
                PlayerRoadClientPlanner.Clear();
            RoadSuppliesSite.ClearYardMapPin();
            PlayerRoadPreview.Tick(false, null);
        }
        s_wasEnabled = enabled;
        if (!enabled)
        {
            s_wasUnlocked = false;
            return;
        }

        PlayerRoadClientPlanner.Tick();

        if (player == null || player.IsDead())
        {
            s_active = false;
            s_lastAimPoint = null;
            PlayerRoadClientPlanner.UpdateLiveTarget(null, surveyorActive: false);
            PlayerRoadPreview.Tick(false, null);
            return;
        }

        if (!unlocked)
        {
            if (s_wasUnlocked)
            {
                s_active = false;
                s_lastAimPoint = null;
                if (!PlayerRoadClientPlanner.IsLocked)
                    PlayerRoadClientPlanner.Clear();
            }
            s_wasUnlocked = false;
            PlayerRoadClientPlanner.UpdateLiveTarget(null, surveyorActive: false);
            PlayerRoadPreview.Tick(false, null);
            return;
        }
        s_wasUnlocked = true;

        // Unlock Mark Road natively alongside Pave road in survival (Free Build shows enabled pieces without spoiling progression).
        if (!PlayerRoadFunding.IsFreeBuild(player))
            Know(s_surveyPiece);

        Piece? selected = player.InPlaceMode() ? player.GetSelectedPiece() : null;
        if (selected == null && player.InPlaceMode() && PlayerRoadClientPlanner.HasActivePlan && s_surveyPiece != null && player.m_buildPieces != null)
        {
            player.UpdateAvailablePiecesList();
            if (player.m_buildPieces.GetPieceIndex(s_surveyPiece, out Vector2Int index, out _))
            {
                player.m_buildPieces.SetSelected(index);
                player.SetupPlacementGhost();
                selected = player.GetSelectedPiece();
            }
        }
        s_active = selected != null && IsSurveyPiece(selected);

        if (s_active && player.m_placementGhost != null)
        {
            if (!ReferenceEquals(s_hiddenGhost, player.m_placementGhost))
            {
                s_hiddenGhost = player.m_placementGhost;
                foreach (Renderer r in player.m_placementGhost.GetComponentsInChildren<Renderer>(includeInactive: true))
                    r.enabled = false;
            }
        }
        else if (s_hiddenGhost != null)
        {
            s_hiddenGhost = null;
        }

        float cursorMaxRange = player.IsDebugFlying() ? 16f : 11f;
        // At a stake there is no other to place: the road is shown as it is staked, for the player to use.
        bool atStake = s_active && ShowsStakedOnly(player);
        if (!s_active || atStake)
            s_lastAimPoint = null;
        else if (player.m_placementGhost != null && player.m_placementGhost.activeSelf)
            s_lastAimPoint = player.m_placementGhost.transform.position;
        else if (TryRaycastCursorGround(player, cursorMaxRange, out Vector3 surveyHit))
            s_lastAimPoint = surveyHit;
        else
            s_lastAimPoint = null;

        bool hasActiveYard = s_active && !PlayerRoadClientPlanner.IsLocked && HasActiveOrKnownPlayerYard(player, out _);
        if (hasActiveYard)
        {
            if (PlayerRoadClientPlanner.HasActivePlan)
                PlayerRoadClientPlanner.Clear();
            PlayerRoadClientPlanner.UpdateLiveTarget(null, surveyorActive: false);
        }
        else if (atStake)
        {
            PlayerRoadClientPlanner.UpdateLiveTarget(null, surveyorActive: false);
        }
        else
        {
            // Follow the Hoe aim ring when grounded, or directly beneath the player while flying/looking up.
            Vector3 liveWorld = s_lastAimPoint ?? player.transform.position;
            Vector2? liveTarget = s_active ? new Vector2(liveWorld.x, liveWorld.z) : null;
            PlayerRoadClientPlanner.UpdateLiveTarget(liveTarget, s_active);
        }

        PlayerRoadPreview.Tick(s_active, hasActiveYard ? null : s_lastAimPoint);

        void Offer(Piece? piece, bool available)
        {
            if (piece == null || piece.m_enabled == available) return;
            piece.m_enabled = available;
            if (player != null) player.UpdateAvailablePiecesList();
        }
        void Know(Piece? piece)
        {
            if (piece != null && player.m_knownRecipes != null && !player.m_knownRecipes.Contains(piece.m_name))
                player.AddKnownPiece(piece);
        }
    }
    private static bool s_wasEnabled;
    private static bool s_wasUnlocked;

    private static readonly RaycastHit[] s_raycastHits = new RaycastHit[64];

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
        int hitCount = Physics.RaycastNonAlloc(camPos, camFwd, s_raycastHits, maxRayDist, mask, QueryTriggerInteraction.Ignore);
        if (hitCount <= 0) return false;

        float bestDist = float.PositiveInfinity;
        bool found = false;
        Vector3 playerPos = player.transform.position;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit h = s_raycastHits[i];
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

    internal static bool IsGamepadActive() => ZInput.IsGamepadActive();

    internal static string PinPromptLabel() => GameKeyLabel("Attack");
    internal static string UsePromptLabel() => GameKeyLabel("Use");
    internal static string RemovePromptLabel() => GameKeyLabel("Remove");
    /// <summary>The key held with Use for the other thing a use does, as the game names it (Tameable.GetHoverText).</summary>
    internal static string OtherUseKey() => ZInput.IsNonClassicFunctionality() && IsGamepadActive() ? "AltKeys" : "AltPlace";
    /// <summary>Whether that is held, as the game asks it (Player.Update): for what it does not tell, as a Switch.</summary>
    internal static bool OtherUseHeld() =>
        ZInput.IsNonClassicFunctionality() && IsGamepadActive() ? ZInput.GetButton("JoyAltKeys") : ZInput.GetButton("AltPlace") || ZInput.GetButton("JoyAltPlace");
    /// <summary>The game's own name for one of its keys, as the player has it bound, on the keyboard or the gamepad.</summary>
    private static string GameKeyLabel(string button) => Localization.instance != null ? Localization.instance.Localize("$KEY_" + button) : button;

    private static float s_clearPlanArmedUntil;
    private const float ClearPlanConfirmSeconds = 5f;

    /// <summary>
    /// Handles Valheim's native Remove button while "Mark Road" is selected on the Hoe (when not hovering a stake or Road Supplies):
    /// with stakes placed, double-press within 5 s clears the whole survey plan remotely; with no stakes placed, double-press within 5 s
    /// tears up the player's last built road.
    /// </summary>
    private static bool TryHandleSurveyRemove(Player player)
    {
        if (player != Player.m_localPlayer || !s_active || PlayerRoadClientPlanner.IsLocked) return false;
        if (Chat.instance != null && Chat.instance.HasFocus()) return false;
        if (Console.IsVisible() || Menu.IsVisible() || TextInput.IsVisible() || Minimap.IsOpen() || InventoryGui.IsVisible()) return false;
        if (HasActiveOrKnownPlayerYard(player, out _)) return false;

        if (PlayerRoadClientPlanner.Marks.Count > 0)
        {
            if (Time.unscaledTime <= s_clearPlanArmedUntil)
            {
                s_clearPlanArmedUntil = 0f;
                PlayerRoadClientPlanner.Clear();
                RoadSuppliesSite.PlayWoodDestroyEffect(player.transform.position);
                player.Message(MessageHud.MessageType.TopLeft, "Survey plan cleared.");
            }
            else
            {
                s_clearPlanArmedUntil = Time.unscaledTime + ClearPlanConfirmSeconds;
                int count = PlayerRoadClientPlanner.Marks.Count;
                player.Message(MessageHud.MessageType.Center,
                    PlayerRoadClientPlanner.WrapCenterMessage($"Press [{RemovePromptLabel()}] again within {ClearPlanConfirmSeconds:F0} s to clear your survey plan ({count} {(count == 1 ? "stake" : "stakes")})."));
            }
            return true;
        }

        if (PlayerRoadClientPlanner.TryTriggerSelfUndo(PlayerRoadSettings.Current.Sanitized(), out string undoMsg))
        {
            if (!string.IsNullOrEmpty(undoMsg))
                player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(undoMsg));
            return true;
        }
        return false;
    }

    /// <summary>Whether the planned road is paid for through a Construction Yard: every road that costs anything, which the server's settings say while no
    /// price is known.</summary>
    internal static bool RequiresConstructionYard(Player? player) =>
        !PlayerRoadFunding.IsFreeBuild(player)
        && !(PlayerRoadClientPlanner.Cost is { } cost ? cost.IsFree : PlayerRoadSettings.Current.CostMultiplier <= 0f);

    internal static bool IsSurveyPiece(Piece? piece) => IsPiece(piece, PiecePrefabName);
    private static bool IsPiece(Piece? piece, string prefabName) => piece != null && piece.gameObject.name.StartsWith(prefabName, StringComparison.Ordinal);

    internal static bool HasRequiredCraftingStation(Player player) =>
        HasRequiredCraftingStationAt(player.transform.position, player);

    /// <summary>Checks Valheim's exact vanilla crafting station build radius (<see cref="CraftingStation.HaveBuildStationInRange"/>) at <paramref name="worldPos"/>,
    /// honouring <see cref="GlobalKeys.NoWorkbench"/> and Free Build just as <see cref="Player.HaveRequirements"/> does.</summary>
    internal static bool HasRequiredCraftingStationAt(Vector3 worldPos, Player? player)
    {
        if (PlayerRoadFunding.IsFreeBuild(player)) return true;
        if (ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoWorkbench)) return true;
        CraftingStation? station = CraftingStation.HaveBuildStationInRange("$" + PlayerRoadSettings.RequiredCraftingStationPrefab, worldPos)
            ?? CraftingStation.HaveBuildStationInRange(PlayerRoadSettings.RequiredCraftingStationPrefab, worldPos);
        return station != null;
    }

    /// <summary>
    /// Pre-validates custom road-surveyor constraints before letting Valheim's native <see cref="Player.TryPlacePiece"/>
    /// and <see cref="Player.PlacePiece"/> run (so Hoe swing, stamina, durability, atomic resource consumption, creator
    /// assignment, and <see cref="IPlaced.OnPlaced"/> all execute through Valheim's own build pipeline).
    /// </summary>
    [HarmonyPatch(typeof(Player), nameof(Player.TryPlacePiece))]
    private static class PlayerTryPlacePiecePatch
    {
        private static bool Prefix(Player __instance, Piece piece, ref bool __result)
        {
            if (!IsSurveyPiece(piece)) return true;

            s_pendingStakePoint = null;
            PlayerRoadSettings settings = PlayerRoadSettings.Current;
            if (!MayPlace(__instance, settings))
            {
                __result = false;
                return false;
            }
            if (!PrepareStakePlacement(__instance, out Vector2 stakePt))
            {
                __result = false;
                return false;
            }
            s_pendingStakePoint = stakePt;
            return true;
        }

        private static void Postfix()
        {
            s_pendingStakePoint = null;
        }
    }

    /// <summary>Whether the staked road is shown alone, with nothing to the player's aim: they look at one of its stakes, or for a moment at one of its posts.</summary>
    internal static bool ShowsStakedOnly(Player player) =>
        PlayerRoadClientPlanner.Marks.Count > 0 && SurveyStake.IsLookedOver(player);

    /// <summary>Whether <paramref name="player"/> is the one playing here and holds the tool Survey Road is on, and no other mod's or the game's.</summary>
    private static bool HoldsTheHoe(Player player) =>
        player == Player.m_localPlayer && s_surveyPiece != null && player.m_buildPieces != null && player.m_buildPieces.m_pieces.Contains(s_surveyPiece.gameObject);

    /// <summary>Populates Valheim's native build HUD cost boxes (<see cref="Hud.m_requirementItems"/>) with the planned road's
    /// materials while "Mark Road" is active, so road costs appear in the game's own icon boxes instead of duplicated prose.</summary>
    [HarmonyPatch(typeof(Hud), nameof(Hud.SetupPieceInfo))]
    private static class HudSetupPieceInfoPatch
    {
        private static readonly Color YardNeedColor = new Color32(255, 217, 115, 255);

        private static void Postfix(Hud __instance, Piece piece)
        {
            if (piece == null || !IsSurveyPiece(piece) || __instance.m_requirementItems == null) return;
            Player? player = Player.m_localPlayer;
            if (player == null || Hud.IsPieceSelectionVisible()) return;
            if (!ShouldShowNativeRoadCost(__instance, player, out PlayerRoadCostBreakdown? cost) || cost == null)
                return;

            Piece.Requirement[] reqs = CachedRoadRequirements(cost);
            int shown = Math.Min(reqs.Length, __instance.m_requirementItems.Length);
            for (int i = 0; i < __instance.m_requirementItems.Length; i++)
            {
                GameObject slot = __instance.m_requirementItems[i];
                if (slot == null) continue;
                if (i >= shown)
                {
                    slot.SetActive(false);
                    continue;
                }
                slot.SetActive(true);
                InventoryGui.SetupRequirement(slot.transform, reqs[i], player, craft: false, quality: 0);
                // Road materials are hauled to a Road Yard cart rather than carried all at once: white when held, calm gold when still needed.
                Transform? amtTf = slot.transform.Find("res_amount");
                if (amtTf != null && amtTf.TryGetComponent(out TMPro.TMP_Text amtText))
                {
                    int held = player.GetInventory().CountItems(reqs[i].m_resItem.m_itemData.m_shared.m_name);
                    amtText.color = held >= reqs[i].m_amount ? Color.white : YardNeedColor;
                }
            }
        }
    }

    private static PlayerRoadCostBreakdown? s_cachedCostForHud;
    private static Piece.Requirement[] s_cachedHudReqs = Array.Empty<Piece.Requirement>();

    internal static void ClearHudCostCache()
    {
        s_cachedCostForHud = null;
        s_cachedHudReqs = Array.Empty<Piece.Requirement>();
    }

    private static Piece.Requirement[] CachedRoadRequirements(PlayerRoadCostBreakdown cost)
    {
        if (ReferenceEquals(s_cachedCostForHud, cost)) return s_cachedHudReqs;
        s_cachedCostForHud = cost;
        if (ObjectDB.instance == null || cost.Items.Count == 0)
        {
            s_cachedHudReqs = Array.Empty<Piece.Requirement>();
            return s_cachedHudReqs;
        }
        var list = new List<Piece.Requirement>(cost.Items.Count);
        for (int i = 0; i < cost.Items.Count; i++)
        {
            PlayerRoadMaterial mat = cost.Items[i];
            if (mat.Count <= 0) continue;
            GameObject? prefab = ObjectDB.instance.GetItemPrefab(mat.PrefabName);
            if (prefab != null && prefab.TryGetComponent(out ItemDrop drop))
                list.Add(new Piece.Requirement { m_resItem = drop, m_amount = mat.Count });
        }
        s_cachedHudReqs = list.ToArray();
        return s_cachedHudReqs;
    }

    /// <summary>Single owner deciding whether the planned road's materials appear in Valheim's native <see cref="Hud.m_requirementItems"/> boxes
    /// (shared by <see cref="HudSetupPieceInfoPatch"/> and <see cref="PlayerRoadPreview"/> so icon boxes and prose never disagree).</summary>
    internal static bool ShouldShowNativeRoadCost(Hud? hud, Player player, out PlayerRoadCostBreakdown? cost)
    {
        cost = null;
        if (hud == null || hud.m_requirementItems == null) return false;
        if (!RequiresConstructionYard(player) || PlayerRoadClientPlanner.IsLocked || HasActivePlayerYard(player, out _)) return false;
        if (PlayerRoadClientPlanner.State != ClientPlanState.Ready || PlayerRoadClientPlanner.Cost is not { IsFree: false } readyCost) return false;
        if (!ShowsStakedOnly(player) && PlayerRoadPreview.SuppressesNativeCostBoxes) return false;
        Piece.Requirement[] reqs = CachedRoadRequirements(readyCost);
        if (reqs.Length != readyCost.Items.Count || reqs.Length > hud.m_requirementItems.Length) return false;
        cost = readyCost;
        return true;
    }

    /// <summary>The player looks at the stake or post they aim at. What else the game has for them to use there, before it or behind it, goes first; with the Hoe in hand
    /// that is nothing, as with any tool that builds.</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.UpdateHover))]
    private static class PlayerUpdateHoverPatch
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            GameObject? there = __instance.m_hovering;
            SurveyStake? stake = !PlayerRoadPreview.IsShown || __instance.IsDead() || __instance.m_doodadController != null || __instance.InPlaceMode() && !HoldsTheHoe(__instance) && !HoldsAHammer(__instance)
                || there != null && there.GetComponentInParent<Interactable>() != null ? null : SurveyStake.Aimed(__instance);
            SurveyStake.Looks(stake);
            if (stake != null) __instance.m_hovering = stake.gameObject;
        }
    }

    /// <summary>The gamepad's Use button also opens the build menu in one of the game's layouts: at a survey stake of a road that is built there it uses the stake.</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.UpdateBuildGuiInput))]
    private static class PlayerUpdateBuildGuiInputPatch
    {
        private static bool Prefix(Player __instance) =>
            !(ZInput.GetButtonDown("JoyUse") && (HoldsTheHoe(__instance) || HoldsAHammer(__instance)) && __instance.GetHoverObject() is { } hovered && hovered != null && hovered.TryGetComponent(out SurveyStake stake) && (stake.IsUsedToBuild(__instance) || stake.RemovesAll && ZInput.GetButton("JoyAltKeys")));
    }

    /// <summary>Where the tool may remove pieces, the game's Remove takes the stake or Road Construction Yard looked at instead of what stands behind it.</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.RemovePiece))]
    private static class PlayerRemovePiecePatch
    {
        private static bool Prefix(Player __instance, ref bool __result)
        {
            if (!TryRemoveStake(__instance) && !TryRemoveYard(__instance)) return true;
            __result = false;
            return false;
        }
    }

    /// <summary>Where the tool may not remove pieces (the Hoe), the game notes the press of Remove and leaves it: a looked-at stake or Road Construction Yard takes it;
    /// otherwise with Mark Road selected, double-press Remove clears the survey plan remotely (with stakes placed) or tears up the last built road (with no stakes placed).</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.UpdatePlacement))]
    private static class PlayerUpdatePlacementPatch
    {
        private const float PressLasts = 0.2f;

        private static void Postfix(Player __instance, bool takeInput)
        {
            if (!takeInput || Time.time - __instance.m_removePressedTime >= PressLasts || Hud.IsPieceSelectionVisible()) return;
            if (TryRemoveStake(__instance) || TryRemoveYard(__instance))
            {
                s_clearPlanArmedUntil = 0f;
                __instance.m_removePressedTime = -9999f;
                return;
            }
            if (TryHandleSurveyRemove(__instance))
                __instance.m_removePressedTime = -9999f;
        }
    }

    /// <summary>Whether <paramref name="player"/> holds a tool that removes pieces, as the Hammer.</summary>
    private static bool HoldsAHammer(Player player) => player.InPlaceMode() && player.m_buildPieces != null && player.m_buildPieces.m_canRemovePieces;

    /// <summary>Whether the game's Remove takes the player's stakes now: with Mark Road selected, or the Hammer in hand.</summary>
    internal static bool RemovesStakes(Player player) => player == Player.m_localPlayer && (s_active || HoldsAHammer(player));

    /// <summary>Whether the game's Remove tears down a Road Construction Yard now: with the Hoe or Hammer in hand.</summary>
    internal static bool RemovesYard(Player player) => player == Player.m_localPlayer && (HoldsTheHoe(player) || HoldsAHammer(player));

    /// <summary>Tears down the Road Construction Yard the player looks at (crane or supply boxes) when holding a Hoe or Hammer.</summary>
    private static bool TryRemoveYard(Player player) =>
        RemovesYard(player)
        && player.GetHoverObject() is { } hovered && hovered != null
        && hovered.GetComponentInParent<RoadSuppliesComponent>() is { } yard && yard != null
        && yard.TryRemoveByPlayer(player);

    /// <summary>Removes what goes with the stake the player looks at, where they hold a tool for it; false where nothing does.</summary>
    private static bool TryRemoveStake(Player player) =>
        RemovesStakes(player) && SurveyStake.LookedAt(player) is { IsSurveyed: true } stake && RemoveAt(player, stake, all: false);

    /// <summary>Removes what goes with <paramref name="stake"/> (<see cref="PlayerRoadClientPlanner.RemovalAt"/>), or with <paramref name="all"/> the whole plan; false where nothing does.</summary>
    internal static bool RemoveAt(Player player, SurveyStake stake, bool all)
    {
        Vector3 at = stake.transform.position;
        int go = PlayerRoadClientPlanner.RemoveAt(stake.Number, all);
        if (go == 0) return false;
        RoadSuppliesSite.PlayWoodDestroyEffect(at);
        player.Message(MessageHud.MessageType.TopLeft, go == 1 ? "Survey stake removed." : $"{go} survey stakes removed.");
        return true;
    }

    /// <summary>Whether <paramref name="player"/> may place a survey stake now; told why not.</summary>
    private static bool MayPlace(Player player, PlayerRoadSettings settings)
    {
        if (!settings.Enabled)
        {
            player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(RoadExtensionMessages.Disabled().Message));
            return false;
        }

        if (!IsSurveyUnlocked(player))
            return false;

        if (PlayerRoadClientPlanner.IsLocked)
        {
            player.Message(MessageHud.MessageType.TopLeft, "The road is being laid. Wait until it is done.");
            return false;
        }

        if (HasActiveOrKnownPlayerYard(player, out Vector3 activeYardPos))
        {
            HasYardStanding(activeYardPos);
            return false;
        }
        return true;

        // A player may have only one Road Yard at a time: point them back to it (turning toward it in no-map mode).
        void HasYardStanding(Vector3 at)
        {
            Vector3 p = player.transform.position;
            string where = RoadExtensionMessages.WherePhrase(new Vector2(p.x, p.z), new Vector2(at.x, at.z), out _, out _, out _, capAtBeam: false);
            player.Message(MessageHud.MessageType.Center,
                PlayerRoadClientPlanner.WrapCenterMessage($"You already have Road Supplies {where}. {RoadSuppliesSite.HowToGiveUp}"));
            if (Minimap.instance != null && Minimap.instance.m_mode == Minimap.MapMode.None)
            {
                Vector3 toYard = new(at.x - player.transform.position.x, 0f, at.z - player.transform.position.z);
                if (toYard.sqrMagnitude > 100f)
                    player.SetLookDir(toYard.normalized, 3.5f);
            }
        }
    }

    /// <summary>What a stake placed again would do, and until when it does.</summary>
    private static (string what, float until) s_warned;
    private const float WarnedForSeconds = 10f;

    /// <summary>Whether the player places a stake again after the warning of <paramref name="what"/> it does; else they are warned.</summary>
    private static bool PlacedAgain(Player player, string what, string warning)
    {
        if (s_warned.what == what && Time.unscaledTime < s_warned.until)
        {
            s_warned = default;
            return true;
        }
        s_warned = (what, Time.unscaledTime + WarnedForSeconds);
        player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(warning));
        return false;
    }

    /// <summary>Validates stake placement rules before letting <see cref="Player.TryPlacePiece"/> run natively.</summary>
    private static bool PrepareStakePlacement(Player player, out Vector2 pt)
    {
        pt = default;
        if (ShowsStakedOnly(player))
        {
            player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage((SurveyStake.LookedAt(player) is { Number: SurveyStake.RopePost } ? "The rope of your road stands here." : "A survey stake stands here.") + " Look past it to place another."));
            return false;
        }

        Vector3? aimOpt = s_lastAimPoint ?? (player.m_placementGhost != null && player.m_placementGhost.activeSelf ? player.m_placementGhost.transform.position : (Vector3?)null);
        if (!aimOpt.HasValue)
        {
            player.Message(MessageHud.MessageType.Center,
                PlayerRoadClientPlanner.WrapCenterMessage("Aim at the ground to place a survey stake."));
            return false;
        }

        Vector3 aim = aimOpt.Value;
        pt = new Vector2(aim.x, aim.z);
        if (PlayerRoadClientPlanner.PlanIsOutOfReach(pt, out float away))
        {
            int stakes = PlayerRoadClientPlanner.Marks.Count;
            if (!PlacedAgain(player, "plan", FormattableString.Invariant($"This removes your road plan {away:F0} m away ({stakes} {(stakes == 1 ? "stake" : "stakes")}). Press [{PinPromptLabel()}] again to clear it and start a new road here."))) return false;
            PlayerRoadClientPlanner.Clear();
            player.Message(MessageHud.MessageType.Center, "Your old road plan is gone. Mark out the new road.");
            return false;
        }
        if (!PlayerRoadClientPlanner.CanAddMark(pt, out string? feedback))
        {
            if (!string.IsNullOrEmpty(feedback))
                player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(feedback));
            return false;
        }
        return true;
    }

    /// <summary>Called synchronously by <see cref="SurveyStakePlaced.OnPlaced"/> inside <see cref="Player.PlacePiece"/>.</summary>
    internal static void OnStakePiecePlaced(Vector3 worldPos)
    {
        Player? player = Player.m_localPlayer;
        if (player == null) return;
        Vector2 pt = s_pendingStakePoint ?? new Vector2(worldPos.x, worldPos.z);
        s_pendingStakePoint = null;
        if (!PlayerRoadClientPlanner.AddMark(pt, out string? feedback))
        {
            if (!string.IsNullOrEmpty(feedback))
                player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(feedback));
            return;
        }
        PlayerRoadSettings settings = PlayerRoadSettings.Current;
        int markCount = PlayerRoadClientPlanner.Marks.Count;
        string nextStep = markCount == 1 && PlayerRoadClientPlanner.Mode == PlayerRoadMode.OutwardFromRoad
            ? "Walk away from the road to scout its path."
            : RequiresConstructionYard(player)
                ? $"Walk on to place more, or press [{UsePromptLabel()}] at the last stake to set up Road Supplies."
                : $"Walk on to place more, or press [{UsePromptLabel()}] at a stake to build the road.";
        player.Message(MessageHud.MessageType.TopLeft, $"Survey stake {markCount} of {settings.MaxGuideMarks} placed. {nextStep}");
    }
}

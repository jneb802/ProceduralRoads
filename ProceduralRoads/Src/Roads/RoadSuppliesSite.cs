using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Whether a player pays for a road, and has what it takes.</summary>
public static partial class PlayerRoadFunding
{
    /// <summary>Returns true when Valheim's Free Build / Hammer world modifier (<c>NoBuildCost</c>) or debug <c>nocost</c> (<c>B</c>) is active.</summary>
    public static bool IsFreeBuild(Player? player)
    {
        if (player != null && player.NoCostCheat()) return true;
        return ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoBuildCost);
    }

    /// <summary>Whether <paramref name="player"/> has all of a road's price with them.</summary>
    internal static bool Holds(Player player, PlayerRoadCostBreakdown cost)
    {
        foreach (PlayerRoadMaterial need in cost.Items)
            if (CountInInventory(player.GetInventory(), need.PrefabName) < need.Count) return false;
        return true;
    }
}

/// <summary>
/// The Construction Yard (<c>ProceduralRoads_RoadSupplies</c>): a chest like any other, put down beside a planned road, whose
/// ZDO keeps the planned route (<see cref="PlayerRoadCommitRequest"/>) and its price. Anyone may fill it; once it holds the price the
/// road can be built from it. It stands until then, or until someone tears it down as any chest: then everything in it drops where it stood.
/// The one owner of player road construction yards (docs/OWNERS.md).
/// </summary>
public static class RoadSuppliesSite
{
    public const string PrefabName = RoadSupplies.PrefabName;
    public static int PrefabHash => RoadSupplies.PrefabHash;
    /// <summary>How near (metres) any part of a Construction Yard's road the player sees its rope and stakes.</summary>
    public const float RoadShownWithin = 140f;

    internal static int ReqBytesHash => RoadSupplies.ReqBytesHash;
    internal static int RequiredHash => RoadSupplies.RequiredHash;
    internal static int DepositedHash => RoadSupplies.DepositedHash;

    private static bool s_registered;
    private static long s_cachedPlayerYardUid;
    private static ZDOID s_cachedPlayerYardId;
    /// <summary>The search for the player's yard in the world's ZDOs: its place, and the yards found so far.</summary>
    private static int s_yardSearchIndex;
    private static readonly List<ZDO> s_searchedYards = new();

    private static bool s_yardScanCompleted;
    private static long s_yardScanCompletedForUid;
    private static Minimap.PinData? s_yardMapPin;
    private static Vector3 s_yardMapPinPos;
    private static float s_nextMapPinSyncTime;

    internal static void InvalidateActivePlayerYardCache()
    {
        s_cachedPlayerYardId = ZDOID.None;
        s_yardSearchIndex = 0;
        s_searchedYards.Clear();
        s_yardScanCompleted = false;
        s_nextMapPinSyncTime = 0f;
    }

    /// <summary>Removes the dynamic Road Yard minimap pin (called on world unload or when the player's yard is gone).</summary>
    internal static void ClearYardMapPin()
    {
        if (s_yardMapPin != null && Minimap.instance != null)
            Minimap.instance.RemovePin(s_yardMapPin);
        s_yardMapPin = null;
        s_yardMapPinPos = default;
        s_nextMapPinSyncTime = 0f;
    }

    /// <summary>Keeps a single non-saved (<c>save: false</c>) Hammer minimap pin synced with the local player's active Road Yard, removing it automatically once the yard is gone.</summary>
    internal static void SyncYardMapPin(Player? player, bool force = false)
    {
        if (player == null || Minimap.instance == null) return;
        if (!force && Time.unscaledTime < s_nextMapPinSyncTime) return;
        s_nextMapPinSyncTime = Time.unscaledTime + 0.5f;

        Vector3? target = null;
        if (TryFindActiveYardForPlayer(player.GetPlayerID(), PlayerRoadSync.LocalPlayerId(), out ZDO? yardZdo, useCache: true) && yardZdo != null)
            target = yardZdo.GetPosition();
        else if (PlayerRoadClientPlanner.OwnYardAt is Vector2 known)
            target = new Vector3(known.x, 0f, known.y);

        if (target is Vector3 pos)
        {
            if (s_yardMapPin != null && Vector2.Distance(new Vector2(s_yardMapPinPos.x, s_yardMapPinPos.z), new Vector2(pos.x, pos.z)) < 1f)
                return;
            if (s_yardMapPin != null) Minimap.instance.RemovePin(s_yardMapPin);
            s_yardMapPin = Minimap.instance.AddPin(pos, Minimap.PinType.Icon2, "Road Supplies", save: false, isChecked: false);
            s_yardMapPinPos = pos;
        }
        else if (s_yardMapPin != null && (HasCompletedYardScan(player.GetPlayerID()) || force))
        {
            Minimap.instance.RemovePin(s_yardMapPin);
            s_yardMapPin = null;
            s_yardMapPinPos = default;
        }
    }

    /// <summary>True once the iterative world ZDO scan for <paramref name="playerUid"/> has finished at least one pass (or a loaded yard was found).</summary>
    internal static bool HasCompletedYardScan(long playerUid) => s_yardScanCompleted && s_yardScanCompletedForUid == playerUid;

    /// <summary>
    /// Finds an active (unsettled) Construction Yard belonging to <paramref name="playerUid"/> / <paramref name="playerId"/>
    /// across loaded yards and (optionally) distant <see cref="ZDOMan"/> records so players are limited to one active
    /// construction site at a time even across islands or relogs.
    /// </summary>
    private static bool MatchesYardOwner(ZDO z, long playerUid, string? playerId)
    {
        if (RoadSupplies.IsSettling(z.m_uid)) return false;
        long zUid = z.GetLong(ZDOVars.s_creator, 0L);
        if (playerUid != 0L && zUid == playerUid) return true;
        if (!string.IsNullOrEmpty(playerId))
        {
            string zId = z.GetString(RoadSupplies.CreatorIdHash, string.Empty);
            if (string.Equals(zId, playerId, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    internal static bool TryFindActiveYardForPlayer(
        long playerUid,
        string? playerId,
        out ZDO? yardZdo,
        bool useCache = false)
    {
        yardZdo = null;

        IReadOnlyList<RoadSuppliesComponent> active = RoadSuppliesComponent.ActiveYards;
        for (int i = active.Count - 1; i >= 0; i--)
        {
            RoadSuppliesComponent comp = active[i];
            if (comp == null || !comp.isActiveAndEnabled) continue;
            ZNetView? nv = comp.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) continue;
            ZDO z = nv.GetZDO();
            if (MatchesYardOwner(z, playerUid, playerId))
            {
                yardZdo = z;
                s_cachedPlayerYardId = z.m_uid;
                s_cachedPlayerYardUid = playerUid;
                return true;
            }
        }

        if (ZDOMan.instance == null || !useCache) return false;
        if (s_yardScanCompleted && s_yardScanCompletedForUid == playerUid && s_cachedPlayerYardId.IsNone())
            return false;
        if (s_cachedPlayerYardUid != playerUid || s_cachedPlayerYardId.IsNone())
        {
            // Asked once per session/invalidation: a yard outside loaded zones is looked for a slice of the world's ZDOs at a time.
            if (!RoadSupplies.ScanWorldYards(s_searchedYards, ref s_yardSearchIndex)) return false;
            s_yardSearchIndex = 0;
            s_cachedPlayerYardUid = playerUid;
            ZDOID foundId = ZDOID.None;
            for (int i = 0; i < s_searchedYards.Count; i++)
            {
                if (MatchesYardOwner(s_searchedYards[i], playerUid, playerId))
                {
                    foundId = s_searchedYards[i].m_uid;
                    break;
                }
            }
            s_cachedPlayerYardId = foundId;
            s_searchedYards.Clear();
            s_yardScanCompleted = true;
            s_yardScanCompletedForUid = playerUid;
            if (s_cachedPlayerYardId.IsNone()) return false;
        }
        ZDO? cached = ZDOMan.instance.GetZDO(s_cachedPlayerYardId);
        if (cached != null && RoadSupplies.IsYard(cached) && MatchesYardOwner(cached, playerUid, playerId))
        {
            yardZdo = cached;
            return true;
        }
        s_cachedPlayerYardId = ZDOID.None;
        return false;
    }

    internal const string HowToGiveUp = RoadSupplies.HowToGiveUp;

    private static Piece? s_registeredPiece;

    internal static void CopyPlaceEffect(Piece target)
    {
        GameObject? refPrefab = PrefabManager.Instance.GetPrefab("wood_pole_log")
            ?? PrefabManager.Instance.GetPrefab("piece_workbench")
            ?? PrefabManager.Instance.GetPrefab("wood_pole2");
        if (refPrefab != null && refPrefab.TryGetComponent(out Piece src) && src.m_placeEffect != null)
            target.m_placeEffect = src.m_placeEffect;
    }

    internal static void PlayWoodPlaceEffect(Vector3 pos, Quaternion rot)
    {
        if (s_registeredPiece != null && s_registeredPiece.m_placeEffect != null)
            s_registeredPiece.m_placeEffect.Create(pos, rot);
    }

    internal static void PlayWoodDestroyEffect(Vector3 pos)
    {
        GameObject? refPrefab = PrefabManager.Instance.GetPrefab("piece_chest_wood")
            ?? PrefabManager.Instance.GetPrefab("wood_pole_log");
        if (refPrefab != null && refPrefab.TryGetComponent(out WearNTear srcWear) && srcWear.m_destroyedEffect != null)
        {
            srcWear.m_destroyedEffect.Create(pos, Quaternion.identity);
            return;
        }
        PlayWoodPlaceEffect(pos, Quaternion.identity);
    }

    internal static Piece? RegisterPrefab()
    {
        if (s_registered) return s_registeredPiece;
        s_registered = true;

        var root = new GameObject(PrefabName);
        root.SetActive(false);
        int pieceLayer = LayerMask.NameToLayer("piece");
        if (pieceLayer >= 0) root.layer = pieceLayer;

        // Compact central wooden fallback post with warm lantern/beacon cap (shown only if vanilla Cart prefab fails).
        GameObject post = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        post.name = "YardFallbackPost";
        post.transform.SetParent(root.transform, false);
        post.transform.localScale = new Vector3(0.11f, 0.72f, 0.11f);
        post.transform.localPosition = new Vector3(0f, 0.72f, 0f);
        if (pieceLayer >= 0) post.layer = pieceLayer;
        SetTint(post, new Color(0.46f, 0.31f, 0.17f));

        GameObject cap = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        cap.name = "YardFallbackBeacon";
        cap.transform.SetParent(root.transform, false);
        cap.transform.localScale = new Vector3(0.22f, 0.22f, 0.22f);
        cap.transform.localPosition = new Vector3(0f, 1.52f, 0f);
        if (pieceLayer >= 0) cap.layer = pieceLayer;
        SetTint(cap, new Color(1.0f, 0.82f, 0.22f));

        var nview = root.AddComponent<ZNetView>();
        nview.m_persistent = true;

        var piece = root.AddComponent<Piece>();
        piece.m_name = "Road Supplies";
        piece.m_description = string.Empty;
        piece.m_canBeRemoved = true;
        piece.m_groundOnly = true;
        piece.m_noInWater = true;
        piece.m_clipEverything = true;
        piece.m_allowedInDungeons = false;
        piece.m_resources = Array.Empty<Piece.Requirement>();
        piece.m_craftingStation = null;
        CopyPlaceEffect(piece);

        WearNTear wear = root.AddComponent<WearNTear>();
        RoadSupplies.AsAChest(wear);
        GameObject? chestRef = PrefabManager.Instance.GetPrefab("piece_chest_wood");
        if (chestRef != null && chestRef.TryGetComponent(out WearNTear chestWear) && chestWear.m_destroyedEffect != null)
            wear.m_destroyedEffect = chestWear.m_destroyedEffect;
        root.AddComponent<RoadSuppliesComponent>();

        // Container lives on the supply-boxes child (via m_rootObjectOverride), so ONLY the supply boxes open it
        // and Valheim's native 4 m auto-close distance measures from the boxes themselves.
        var cartHost = new GameObject(RoadSuppliesComponent.CartHostName);
        cartHost.transform.SetParent(root.transform, false);
        cartHost.transform.localPosition = new Vector3(RoadSuppliesLayout.DefaultCartLocalOffset.x, 0f, RoadSuppliesLayout.DefaultCartLocalOffset.y);
        if (pieceLayer >= 0) cartHost.layer = pieceLayer;
        cartHost.AddComponent<RoadSuppliesChest>();
        var container = cartHost.AddComponent<Container>();
        container.m_rootObjectOverride = nview;
        container.m_name = RoadSuppliesComponent.BoxesHoverName;
        container.m_width = RoadSuppliesLayout.ChestColumns;
        container.m_height = 4;
        container.m_privacy = Container.PrivacySetting.Public;
        container.m_checkGuardStone = true;
        container.m_autoDestroyEmpty = false;
        if (chestRef != null && chestRef.TryGetComponent(out Container chestSrc))
        {
            if (chestSrc.m_openEffects != null) container.m_openEffects = chestSrc.m_openEffects;
            if (chestSrc.m_closeEffects != null) container.m_closeEffects = chestSrc.m_closeEffects;
        }

        // Registered as a networked prefab (NOT a Hoe piece): built by interacting with the last survey stake (20 Wood + Stonecutter).
        PrefabManager.Instance.AddPrefab(new CustomPrefab(root, fixReference: false));
        if (PrefabManager.Instance.GetPrefab(RoadSupplies.Wood) is { } wood && wood != null && wood.TryGetComponent(out ItemDrop woodDrop))
            piece.m_resources = new[] { new Piece.Requirement { m_resItem = woodDrop, m_amount = RoadSupplies.WoodToBuild, m_recover = true } };
        root.SetActive(true);
        s_registeredPiece = piece;
        return piece;
    }

    /// <summary>Computes the site yaw (degrees) along the road at the last stake.</summary>
    internal static float ComputeSiteYawAtStake(Vector2 stakePos, IReadOnlyList<Vector2>? coarsePath)
    {
        if (coarsePath != null && coarsePath.Count >= 2)
        {
            Vector2 end = coarsePath[coarsePath.Count - 1];
            Vector2 prev = coarsePath[coarsePath.Count - 2];
            Vector2 d = end - prev;
            if (d.sqrMagnitude > 0.001f)
                return Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg;
        }
        return RoadSuppliesLayout.ComputeYawTowardRoad(stakePos, coarsePath);
    }

    /// <summary>
    /// Spawns a slim last-stake Road Yard (crane at the last stake + parked supply boxes on the flatter side) authoritatively
    /// on the server through the single <see cref="RoadSupplies.Spawn"/> path.
    /// </summary>
    internal static bool TryFinalizePlacedYard(
        PlayerRoadCommitRequest request,
        Vector2 at,
        PlayerRoadVerificationResult verified,
        long creatorUid,
        out string message,
        Func<Vector2, long, string?>? checkBlocked = null)
    {
        message = string.Empty;
        if (verified.Cost == null || verified.Plan == null)
        {
            message = "The world is not ready yet. Try again in a moment.";
            return false;
        }
        // Derive site position strictly from the verified last stake.
        if (request.GuideMarks != null && request.GuideMarks.Count > 0)
            at = request.GuideMarks[request.GuideMarks.Count - 1];
        var reqDict = verified.Cost.Items.ToDictionary(i => i.PrefabName, i => i.Count, StringComparer.Ordinal);
        float siteYaw = ComputeSiteYawAtStake(at, request.CoarsePath);
        if (!RoadSupplies.Spawn(new RoadSupplies.SpawnArgs
            {
                CreatorId = request.PlayerId,
                CreatorUid = creatorUid,
                Position = at,
                Yaw = siteYaw,
                RouteBytes = request.Serialize(),
                DotsBytes = verified.Dots != null ? RouteDots.Write(verified.Dots) : Array.Empty<byte>(),
                Bill = reqDict,
                PreloadBillIntoChest = false,
                UseGroundBeforeRoads = false,
                PreferredPeerUid = request.PeerId,
                CheckBlocked = checkBlocked,
            }, out _, out message))
        {
            return false;
        }
        message = $"Road Supplies set up. Bring materials to the boxes: {verified.Cost.FormatSummary()}.";
        return true;
    }

    internal static Dictionary<string, int> DecodeDict(string? raw) => RoadSupplies.Decode(raw);

    private static void SetTint(GameObject go, Color color)
    {
        if (go.TryGetComponent(out Renderer rend))
        {
            Material? mat = PlayerRoadPreview.MakeGlowMaterial(color);
            if (mat != null) rend.sharedMaterial = mat;
        }
    }
}

/// <summary>
/// Hover/interact front on the yard's cart child (<see cref="RoadSuppliesComponent.CartHostName"/>),
/// sitting before <see cref="Container"/> so ONLY the parked cart opens the chest while fence posts and piles stay non-interactive.
/// </summary>
internal sealed class RoadSuppliesChest : MonoBehaviour, Interactable, Hoverable
{
    private RoadSuppliesComponent? _yard;

    private RoadSuppliesComponent? Yard => _yard != null ? _yard : (_yard = GetComponentInParent<RoadSuppliesComponent>());

    public string GetHoverName() => RoadSuppliesComponent.BoxesHoverName;
    public string GetHoverText() => Yard != null ? Yard.GetCartHoverText() : GetHoverName();
    public float GetHoverOffset() => 0f;
    public bool Interact(Humanoid user, bool hold, bool alt) => Yard != null && Yard.InteractCart(user, hold, alt);
    public bool UseItem(Humanoid user, ItemDrop.ItemData item) => false;
}

/// <summary>
/// A slim Road Yard standing at the last survey stake (built by interacting with the last stake for 20 Wood + Stonecutter):
/// a wooden hoist crane at the stake (<see cref="UseCrane"/>), a compact cluster of supply boxes on the flatter side
/// (<see cref="RoadSuppliesChest"/>), and vanilla material piles that grow beside it as materials arrive (no perimeter fence,
/// ropes, yard dirt, or wheeled cart). Tear down with a Hammer to recover its 20 Wood and real vanilla material piles.
/// </summary>
public sealed class RoadSuppliesComponent : MonoBehaviour
{
    internal const string CartHostName = "RoadSuppliesBoxes";
    internal const string CraneHoverName = "Road Crane";
    internal const string BoxesHoverName = "Road Supplies";
    internal const string ChestSyncRpc = "PR_YardChestSync";
    private static readonly List<RoadSuppliesComponent> s_activeYards = new();
    internal static IReadOnlyList<RoadSuppliesComponent> ActiveYards => s_activeYards;
    /// <summary>The roads of the yards this client has seen since it came into the world, for their ropes and stakes: kept while a yard far away is
    /// not loaded, until its object is gone (re-read whenever <see cref="RoadSupplies.RouteRevHash"/>, dots length, or invalid state changes).</summary>
    private static readonly Dictionary<ZDOID, (int routeRev, int dotsLen, bool invalid, List<PreviewDot> dots, List<Vector2> stakes)> s_roads = new();
    /// <summary>The yard whose road is shown, and when it is chosen again.</summary>
    private static ZDOID s_shownYard = ZDOID.None;
    private static float s_chosenUntil;
    private const float ChoiceSeconds = 0.5f;
    private static Material? s_ropeMaterial;
    private static bool s_ropeUvAlongU = true;
    private static float s_ropeCrossMin;
    private static float s_ropeCrossMax = 1f;
    private static float s_ropeTilePerMeter = 1.65f;
    private static Texture2D? s_ropeTexture;
    private const float VisualSyncInterval = 0.25f;

    private ZNetView? _nview;
    private Container? _container;
    private GameObject? _craneVisuals;
    private GameObject? _pileVisuals;
    private Vector2 _cartLocalOffset = RoadSuppliesLayout.DefaultCartLocalOffset;
    private float _cartLocalYaw = RoadSuppliesLayout.DefaultCartLocalYaw;
    private string? _renderedRequired;
    private string? _renderedDeposited;
    private int _renderedBoxStage = -1;
    private uint _lastVisualDataRev;
    private bool _hasVisualDataRev;
    private float _nextVisualCheckTime;
    private bool _settleRequested;
    private bool _progressDirty = true;
    private bool _fundedBaselineSet;
    private bool _wasFunded;
    private bool _wasInUse;
    private (byte[] items, string deposited, uint dataRev, ushort ownerRev)? _pendingChestSync;

    /// <summary>True only while a newly spawned site is still missing its authoritative token.</summary>
    internal bool IsVerifying => _nview != null && _nview.IsValid() && string.IsNullOrEmpty(_nview.GetZDO().GetString(RoadSupplies.TokenHash, string.Empty));

    /// <summary>How thick a survey stake's mast is (<see cref="SpawnCraneBeam"/>'s scale).</summary>
    internal const float SurveyorMastThickness = 0.40f;
    internal const string SurveyorMast = "SurveyorMast";

    /// <summary>
    /// Builds a collider-free Viking surveyor post marker in the same Core Wood + Longship rope style
    /// as the Construction Yard: tall mast, short crossbar, and two small ground stakes along the
    /// local +/-Z road line with taut 3D catenary guy-wire ropes (no barrels or crates on survey stakes).
    /// </summary>
    internal static GameObject BuildSurveyorPostVisuals(Transform parent, bool isDestination)
    {
        int ignoreRaycast = LayerMask.NameToLayer("Ignore Raycast");
        if (ignoreRaycast < 0) ignoreRaycast = 2;

        if (!parent.TryGetComponent(out StakeFeet feet)) feet = parent.gameObject.AddComponent<StakeFeet>();
        feet.Clear();
        var postRoot = new GameObject(isDestination ? "SurveyorEndPostVisuals" : "SurveyorMarkPostVisuals");
        postRoot.transform.SetParent(parent, false);
        postRoot.layer = ignoreRaycast;

        float mastHeight = 2.65f;
        float mastThick = SurveyorMastThickness;
        float stakeDist = 1.15f;
        float ropeTieY = mastHeight - 0.30f;

        // 1. Tall thin Core Wood mast (matching our Construction Yard crane style) with uniform size across all stakes.
        SpawnCraneBeam(postRoot.transform, SurveyorMast, new Vector3(0f, -0.30f, 0f), new Vector3(0f, mastHeight, 0f), mastThick, ignoreRaycast);

        // Short crossbar near the top of the mast (classic Viking surveyor / trail marker silhouette).
        SpawnCraneBeam(
            postRoot.transform,
            "SurveyorCrossbar",
            new Vector3(-0.32f, mastHeight - 0.24f, 0f),
            new Vector3(0.32f, mastHeight - 0.24f, 0f),
            0.22f,
            ignoreRaycast);

        // 2. Two small angled Core Wood ground stakes along the local +/-Z road line with Longship rope guy-wires.
        Material? ropeMat = GetOrCreateRopeMaterial();
        for (int s = 0; s < 2; s++)
        {
            float sign = s == 0 ? 1f : -1f;
            Vector3 stakeFoot = new(0f, -0.18f, sign * stakeDist);
            Vector3 stakeTop = new(0f, 0.36f, sign * (stakeDist + 0.14f));
            SpawnCraneBeam(postRoot.transform, $"SurveyorStake_{s}", stakeFoot, stakeTop, 0.20f, ignoreRaycast);

            Vector3 ropeTop = new(0f, ropeTieY, sign * 0.05f);
            Vector3 ropeBot = new(0f, 0.28f, sign * (stakeDist + 0.09f));
            Transform wire = new GameObject($"SurveyorGuyWire_{s}").transform;
            wire.SetParent(postRoot.transform, false);
            wire.localPosition = ropeTop;
            AddCatenaryRopeMesh(
                wire,
                "Rope",
                Vector3.zero,
                ropeBot - ropeTop,
                sag: 0.04f,
                radius: 0.024f,
                lengthSegments: 5,
                ropeMat: ropeMat,
                pieceLayer: ignoreRaycast);
            if (postRoot.transform.Find($"SurveyorStake_{s}") is { } peg) feet.Add(peg, new Vector2(0f, sign * stakeDist), wire, ropeBot);
        }

        // Strip colliders so players can run/aim right through survey markers freely while keeping authentic sunlit shadows.
        foreach (Collider col in postRoot.GetComponentsInChildren<Collider>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(col);
        SetLayerRecursive(postRoot, ignoreRaycast);
        RouteMarks.Still(postRoot);
        return postRoot;
    }

    private void Awake()
    {
        _nview = GetComponent<ZNetView>();
        _cartHost = transform.Find(CartHostName);
        _container = _cartHost != null ? _cartHost.GetComponent<Container>() : GetComponentInChildren<Container>();
        if (_nview == null || !_nview.IsValid()) return;
        _nview.Register<ZPackage>(ChestSyncRpc, RPC_YardChestSync);
        if (TryGetComponent(out WearNTear wear) && _container != null)
            RoadSupplies.ReadsBeforeItDrops(wear, _container);
        // Awake before the chest is: it makes its inventory, and reads what it holds, at this size.
        if (_container != null) RoadSupplies.Size(_nview.GetZDO(), _container);
    }

    private void RPC_YardChestSync(long sender, ZPackage? pkg)
    {
        if (pkg == null || _nview == null || !_nview.IsValid() || sender != _nview.GetZDO().GetOwner()) return;
        try
        {
            byte[] items = pkg.ReadByteArray() ?? Array.Empty<byte>();
            string deposited = pkg.ReadString() ?? string.Empty;
            uint dataRev = pkg.ReadUInt();
            ushort ownerRev = (ushort)Math.Min(ushort.MaxValue, pkg.ReadUInt());
            _pendingChestSync = (items, deposited, dataRev, ownerRev);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[RoadSupplies] Failed to read chest sync RPC from {sender}: {ex.Message}");
        }
    }

    internal bool TryConsumePendingChestSync(out byte[] items, out string deposited, out uint dataRev, out ushort ownerRev)
    {
        if (_pendingChestSync is var (pendingItems, pendingDeposited, pendingDataRev, pendingOwnerRev))
        {
            _pendingChestSync = null;
            items = pendingItems;
            deposited = pendingDeposited;
            dataRev = pendingDataRev;
            ownerRev = pendingOwnerRev;
            return true;
        }
        items = Array.Empty<byte>();
        deposited = string.Empty;
        dataRev = 0u;
        ownerRev = 0;
        return false;
    }

    internal void ClearPendingChestSync() => _pendingChestSync = null;

    private void Start()
    {
        if (_nview == null || !_nview.IsValid()) return;
        if (_container != null && _container.GetInventory() is { } chest)
            chest.m_onChanged += () =>
            {
                if (_container.m_loading) return;
                _chestChanged = true;
                _progressDirty = true;
            };
        ReadChest();
        RefreshYardVisuals(force: true);
    }

    private void Update()
    {
        if (_nview == null || !_nview.IsValid()) return;
        if (_chestChanged) GiveBackWhatIsNotNeeded();
        if (_container != null)
        {
            if (!_container.IsInUse() && _nview.GetZDO().DataRevision != _container.m_lastRevision)
                ReadChest();
            if (_nview.IsOwner())
            {
                bool inUseNow = _container.IsInUse();
                if (!_wasInUse && inUseNow)
                {
                    PlayerRoadSync.FlushYardZdoNow(_nview.GetZDO().m_uid);
                }
                else if (_wasInUse && !inUseNow)
                {
                    ZDO zdo = _nview.GetZDO();
                    _container.Save();
                    RoadSupplies.KeepProgress(zdo, _container.GetInventory(), Price(zdo));
                    RoadSupplies.EndUseLeft(zdo, _container);
                    PlayerRoadSync.FlushYardZdoNow(zdo.m_uid);
                }
                _wasInUse = inUseNow;
            }
            else
            {
                _wasInUse = false;
            }
        }
        if (Time.unscaledTime < _nextVisualCheckTime) return;
        _nextVisualCheckTime = Time.unscaledTime + VisualSyncInterval;
        TickDeferredColliders();
        SyncContainerToZdoAndCheckSettle();
        RefreshYardVisuals(force: false);
    }

    // ---- The ground it stands on ----

    /// <summary>Where the site's parts were put on the ground, how high that was, and whether the game's terrain was there.</summary>
    private readonly Dictionary<Vector2, (float height, bool live)> _stoodOn = new();
    private bool _groundChanged, _allLive;
    private readonly GroundedParts _craneParts = new(), _pileParts = new();
    private readonly List<Collider> _deferredColliders = new();
    private Transform? _cartHost;
    private GameObject? _cartVisuals;

    /// <summary>Temporarily disables solid colliders on newly spawned decorative piles or side crates that overlap a standing player so physics never shoves them around.</summary>
    private void DeferOverlappingColliders(GameObject? obj)
    {
        if (obj == null) return;
        List<Player> players = Player.GetAllPlayers();
        if (players == null || players.Count == 0) return;
        foreach (Collider col in obj.GetComponentsInChildren<Collider>(includeInactive: false))
        {
            if (col == null || !col.enabled || col.isTrigger) continue;
            if (IsNearAnyPlayer(col.bounds.center, players, 1.25f))
            {
                col.enabled = false;
                _deferredColliders.Add(col);
            }
        }
    }

    private void TickDeferredColliders()
    {
        if (_deferredColliders.Count == 0) return;
        List<Player> players = Player.GetAllPlayers();
        for (int i = _deferredColliders.Count - 1; i >= 0; i--)
        {
            Collider col = _deferredColliders[i];
            if (col == null)
            {
                _deferredColliders.RemoveAt(i);
                continue;
            }
            if (players == null || players.Count == 0 || !IsNearAnyPlayer(col.transform.position, players, 1.50f))
            {
                col.enabled = true;
                _deferredColliders.RemoveAt(i);
            }
        }
    }

    private static bool IsNearAnyPlayer(Vector3 worldPos, List<Player> players, float radius)
    {
        float rSq = radius * radius;
        for (int i = 0; i < players.Count; i++)
        {
            Player p = players[i];
            if (p == null) continue;
            Vector3 pp = p.transform.position;
            float dx = worldPos.x - pp.x, dz = worldPos.z - pp.z;
            if (dx * dx + dz * dz <= rSq) return true;
        }
        return false;
    }

    /// <summary>Puts the site's crane, supply boxes, and material piles cleanly onto the ground there is.</summary>
    private void StandOnGround()
    {
        _groundChanged = false;
        _stoodOn.Clear();
        Func<float, float, float> now = RoadSuppliesGround.Now(), ground = Remembered(now);
        _craneParts.Stand(transform, ground);
        if (_cartHost != null)
        {
            Vector3 worldBox = transform.TransformPoint(new Vector3(_cartLocalOffset.x, 0f, _cartLocalOffset.y));
            _cartHost.position = new Vector3(worldBox.x, ground(worldBox.x, worldBox.z), worldBox.z);
            _cartHost.rotation = Quaternion.Euler(0f, transform.eulerAngles.y + _cartLocalYaw, 0f);
        }
        _pileParts.Stand(transform, ground);
    }

    /// <summary>The ground <paramref name="now"/>, remembered where it is asked for: where the parts stand.</summary>
    private Func<float, float, float> Remembered(Func<float, float, float> now)
    {
        _allLive = true;
        return (x, z) =>
        {
            bool live = RoadSuppliesGround.IsLive(x, z, out float height);
            if (!live) height = now(x, z);
            _stoodOn[new Vector2(x, z)] = (height, live);
            _allLive &= live;
            return height;
        };
    }

    /// <summary>Another number whenever any terrain here is made anew, dug or levelled.</summary>
    internal static int GroundVersion { get; private set; }

    /// <summary>The terrain of the zone at <paramref name="zoneCentre"/> is made anew, dug or levelled: the yards that reach into it look at theirs again.</summary>
    internal static void GroundChanges(Vector3 zoneCentre)
    {
        GroundVersion++;
        const float reach = RoadConstants.ZoneSize * 0.5f + RoadSuppliesLayout.LargeDiameter;
        foreach (RoadSuppliesComponent yard in s_activeYards)
        {
            Vector3 off = yard.transform.position - zoneCentre;
            if (Mathf.Abs(off.x) <= reach && Mathf.Abs(off.z) <= reach) yard._groundChanged = true;
        }
    }

    /// <summary>Whether the ground is no longer as the yard's parts were put on it: it was changed, or the game's terrain there has loaded since.</summary>
    private bool GroundIsAnother()
    {
        if (!_groundChanged && _allLive) return false;
        _groundChanged = false;
        foreach (var part in _stoodOn)
            if (RoadSuppliesGround.IsLive(part.Key.x, part.Key.y, out float height) && (!part.Value.live || Mathf.Abs(height - part.Value.height) > 0.01f)) return true;
        return false;
    }

    /// <summary>Counts required road materials currently inside the yard's Valheim <see cref="Container"/> inventory.</summary>
    internal Dictionary<string, int> ReadContainerCounts(Dictionary<string, int> required)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        Inventory? inv = _container != null ? _container.GetInventory() : null;
        if (inv == null) return counts;
        foreach (var kv in required)
        {
            int have = PlayerRoadFunding.CountInInventory(inv, kv.Key);
            if (have > 0) counts[kv.Key] = have;
        }
        return counts;
    }

    private void SyncContainerToZdoAndCheckSettle()
    {
        if (_nview == null || !_nview.IsValid() || _container == null) return;
        ZDO zdo = _nview.GetZDO();
        if (_progressDirty || _container.IsInUse())
        {
            _progressDirty = false;
            RoadSupplies.KeepProgress(zdo, _container.GetInventory(), Price(zdo));
            bool nowFunded = HoldsAll(zdo, out _, out _);
            if (_fundedBaselineSet && !_wasFunded && nowFunded && string.IsNullOrEmpty(RoadSupplies.InvalidReason(zdo)))
            {
                RoadSuppliesSite.PlayWoodPlaceEffect(transform.position, transform.rotation);
                if (Player.m_localPlayer is { } local && Vector3.Distance(local.transform.position, transform.position) <= 12f)
                    local.Message(MessageHud.MessageType.TopLeft, "Road Supplies ready — use the crane to build!");
            }
            _wasFunded = nowFunded;
            _fundedBaselineSet = true;
        }
        RoadSupplies.EndUseLeft(zdo, _container);
    }

    /// <summary>Whether something was moved into the chest or out of it since that was looked at.</summary>
    private bool _chestChanged;

    /// <summary>The chest takes only what its road still needs: the rest goes back to the player who put it in, in the next frame, once the game or another mod is done moving it.</summary>
    private void GiveBackWhatIsNotNeeded()
    {
        _chestChanged = false;
        if (_nview == null || !_nview.IsValid() || !_nview.IsOwner() || _container == null || _container.GetInventory() is not { } chest) return;
        ZDO zdo = _nview.GetZDO();
        if (Player.m_localPlayer is not { } player || RoadSupplies.IsSettling(zdo.m_uid)) return;
        // Never auto-eject stored materials from a yard whose route is blocked; the player needs to empty or Hammer it safely.
        if (!string.IsNullOrEmpty(RoadSupplies.InvalidReason(zdo))) return;
        float closeDist = InventoryGui.instance != null ? InventoryGui.instance.m_autoCloseDistance + 1f : 5f;
        if (Vector3.Distance(_container.transform.position, player.transform.position) > closeDist) return;

        List<(ItemDrop.ItemData item, int over)> back = RoadSupplies.Excess(Price(zdo), chest);
        foreach (var (item, over) in back)
        {
            ItemDrop.ItemData given = item.Clone();
            given.m_stack = over;
            chest.RemoveItem(item, over);
            // What finds no room is left in the stack given.
            if (!player.GetInventory().AddItem(given)) PlayerRoadFunding.DropAll(player.transform.position + player.transform.forward, new[] { given });
        }
        _chestChanged = false;
        if (back.Count == 0) return;
        string what = back[0].item.m_shared.m_name;
        bool needs = Price(zdo).Keys.Any(name => PlayerRoadFunding.MatchesPrefab(back[0].item, name));
        player.Message(MessageHud.MessageType.Center, needs ? $"The road needs no more {what}." : $"The road needs no {what}.");
    }

    private string _priceRead = string.Empty;
    private Dictionary<string, int> _price = new(StringComparer.Ordinal);
    private bool _priceLoaded;

    /// <summary>The road's price as the yard's object says it: read again only as that changes.</summary>
    private Dictionary<string, int> Price(ZDO zdo)
    {
        string raw = zdo.GetString(RoadSuppliesSite.RequiredHash, string.Empty);
        if (_priceLoaded && raw == _priceRead) return _price;
        (_priceRead, _price, _priceLoaded) = (raw, RoadSuppliesSite.DecodeDict(raw), true);
        return _price;
    }

    /// <summary>What the chest holds of the price: what is in it here, else what the yard's object last said. Whether that is all of it.</summary>
    private bool HoldsAll(ZDO zdo, out Dictionary<string, int> price, out Dictionary<string, int> holds)
    {
        ReadChest();
        price = Price(zdo);
        holds = _container != null && _container.GetInventory() != null
            ? ReadContainerCounts(price)
            : RoadSuppliesSite.DecodeDict(zdo.GetString(RoadSuppliesSite.DepositedHash, string.Empty));
        return price.Count > 0 && PlayerRoadYardLedger.IsFullyFunded(price, holds);
    }

    // ---- The crane ----

    /// <summary>Whether <paramref name="player"/> can have the road built now: its chest holds the price, or they build free.</summary>
    private bool MayBuild(Player? player, ZDO zdo, out Dictionary<string, int> price, out Dictionary<string, int> holds) =>
        HoldsAll(zdo, out price, out holds) || PlayerRoadFunding.IsFreeBuild(player);

    /// <summary>How wide and how high about the mast the player's look finds the crane: its beams alone are thin.</summary>
    private const float CraneWide = 0.9f, CraneHigh = 3f;
    /// <summary>From how high up: what lies at the mast is picked up as anywhere.</summary>
    private const float CraneFrom = 0.6f;

    /// <summary>Makes the crane one the player uses apart from the rest of the yard, by the game's Switch. It is found by a look at its beams or near its mast: the box there is a
    /// trigger on the layer of dropped items, which the game's look meets, and neither a body, a piece being placed nor the camera does.</summary>
    private void MakeCraneUsable((GameObject crane, Vector3 foot)? built)
    {
        if (built is not var (crane, foot)) return;
        var use = crane.AddComponent<Switch>();
        use.m_name = CraneHoverName;
        use.m_hoverOffset = GetHoverOffset();
        use.m_onHover = CraneText;
        use.m_onUse = (_, user, item) => item == null && user is Player player && Reaches(player, UseCrane(player));
        crane.layer = LayerMask.NameToLayer("item");
        var box = crane.AddComponent<BoxCollider>();
        box.isTrigger = true;
        box.center = foot + Vector3.up * ((CraneFrom + CraneHigh) * 0.5f);
        box.size = new Vector3(CraneWide, CraneHigh - CraneFrom, CraneWide);
    }

    private string CraneText()
    {
        if (Waits() is { } waits) return waits;
        ZDO zdo = _nview!.GetZDO();
        Player? local = Player.m_localPlayer;
        string removeLine = local != null && HoeRoadSurveyor.RemovesYard(local)
            ? StakeSays.Prompt("Remove", "Remove Supplies & Plan")
            : StakeSays.Hint("[$KEY_Remove] Remove Supplies & Plan (with Hoe or Hammer)");
        string invalid = RoadSupplies.InvalidReason(zdo);
        if (!string.IsNullOrEmpty(invalid))
        {
            return Localized($"{CraneHoverName}\n<color=#FF8888>{RoadExtensionMessages.RoadNoLongerBuildable}\n{PlayerRoadClientPlanner.WrapCenterMessage(invalid)}</color>{removeLine}");
        }
        string says = MayBuild(local, zdo, out var price, out var holds)
            ? $"{CraneHoverName}{StakeSays.Prompt("Use", StakeSays.Build(anyway: false))}{removeLine}"
            : $"{CraneHoverName}\n<color=#FFDD66>{PlayerRoadClientPlanner.WrapCenterMessage(RoadSupplies.StillNeeds(price, holds))}</color>" + StakeSays.Hint("To build the road, fill Road Supplies") + removeLine;
        return Localized(says);
    }

    private bool IsContainerInUse(ZDO zdo) =>
        _container != null && (_nview!.IsOwner() ? _container.IsInUse() : zdo.GetInt(ZDOVars.s_inUse) == 1);

    /// <summary>Tears down this Road Construction Yard when <paramref name="player"/> presses Remove with a Hoe or Hammer on its crane or supply boxes,
    /// mirroring Valheim's <see cref="Player.RemovePiece"/> (returns 20 Wood + grounded vanilla material piles + destroy VFX/SFX).</summary>
    internal bool TryRemoveByPlayer(Player player)
    {
        if (player == null || _nview == null || !_nview.IsValid()) return false;
        if (TellsToWait(player)) return true;
        if (Location.IsInsideNoBuildLocation(transform.position))
        {
            player.Message(MessageHud.MessageType.Center, "$msg_nobuildzone");
            return true;
        }
        if (!PrivateArea.CheckAccess(transform.position))
        {
            player.Message(MessageHud.MessageType.Center, "$msg_privatezone");
            return true;
        }
        ZDO zdo = _nview.GetZDO();
        if (IsContainerInUse(zdo))
        {
            player.Message(MessageHud.MessageType.Center, "$msg_inuse");
            return true;
        }
        if (TryGetComponent(out Piece piece) && !piece.CanBeRemoved())
        {
            player.Message(MessageHud.MessageType.Center, "$msg_cantremovenow");
            return true;
        }
        if (!TryGetComponent(out WearNTear wear)) return false;
        wear.Remove();
        return true;
    }

    /// <summary>The player builds the yard's road, at its crane: whoever may open its chest, once that holds the price or where they build free, and while no one else has it open. Before that it is no use at all, as its text says what it waits for. The server takes the chest,
    /// counts it and answers (<see cref="RoadSupplies.Build"/>).</summary>
    private bool UseCrane(Player player)
    {
        if (TellsToWait(player)) return true;
        if (!PrivateArea.CheckAccess(transform.position)) return true;
        ZDO zdo = _nview!.GetZDO();
        string invalid = RoadSupplies.InvalidReason(zdo);
        if (!string.IsNullOrEmpty(invalid))
        {
            player.Message(MessageHud.MessageType.Center,
                PlayerRoadClientPlanner.WrapCenterMessage(RoadExtensionMessages.YardInvalidNotice(invalid)));
            return true;
        }
        if (_container == null || IsContainerInUse(zdo))
        {
            player.Message(MessageHud.MessageType.Center, "$msg_inuse");
            return true;
        }
        if (!MayBuild(player, zdo, out var needPrice, out var needHolds))
        {
            RequestValidateIfStale(zdo);
            player.Message(MessageHud.MessageType.Center,
                PlayerRoadClientPlanner.WrapCenterMessage($"{RoadSupplies.StillNeeds(needPrice, needHolds)}. Add them to Road Supplies."));
            return false;
        }
        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            _settleRequested = true;
            RoadSuppliesSite.PlayWoodPlaceEffect(transform.position, transform.rotation);
            PlayerRoadSync.HandleYardBuildOnServer(zdo, player, onRefused: () => _settleRequested = false);
        }
        else
        {
            RoadSuppliesSite.PlayWoodPlaceEffect(transform.position, transform.rotation);
            PlayerRoadSync.SendYardBuild(zdo.m_uid);
        }
        return true;
    }

    private int _lastValidatedVersion = int.MinValue;
    private float _nextValidateAt;

    /// <summary>Asks the server in the background to re-confirm this yard's planned route (and replan or clear ropes if blocked), debounced per network version and 10 s cooldown.</summary>
    private void RequestValidateIfStale(ZDO zdo)
    {
        if (IsVerifying || RoadSupplies.IsSettling(zdo.m_uid)) return;
        int curVer = RoadSpatialGrid.RoadNetworkVersion;
        if (curVer == _lastValidatedVersion && Time.unscaledTime < _nextValidateAt) return;
        _lastValidatedVersion = curVer;
        _nextValidateAt = Time.unscaledTime + PlayerRoadSync.ValidateCooldownSeconds;
        PlayerRoadSync.SendYardValidate(zdo.m_uid);
    }

    private void OnEnable()
    {
        if (_nview == null) _nview = GetComponent<ZNetView>();
        if (_nview == null || !_nview.IsValid()) return;
        if (!s_activeYards.Contains(this))
            s_activeYards.Add(this);
        s_chosenUntil = 0f;
    }

    private void OnDisable()
    {
        s_activeYards.Remove(this);
        s_chosenUntil = 0f;
    }

    private void OnDestroy()
    {
        if (_craneVisuals != null)
        {
            DestroyRopeMeshes(_craneVisuals);
            UnityEngine.Object.Destroy(_craneVisuals);
            _craneVisuals = null;
        }
        if (_pileVisuals != null)
        {
            UnityEngine.Object.Destroy(_pileVisuals);
            _pileVisuals = null;
        }
        if (_cartVisuals != null)
        {
            UnityEngine.Object.Destroy(_cartVisuals);
            _cartVisuals = null;
        }
    }

    /// <summary>
    /// Builds the slim crane at the last stake (<c>(0, 0, 0)</c>) pointing over the parked Cart on the flatter side,
    /// and refreshes the vanilla material piles beside the cart whenever deposited quantities change (no perimeter fence or ropes).
    /// </summary>
    internal void RefreshYardVisuals(bool force)
    {
        if (_nview == null || !_nview.IsValid()) return;
        ZDO zdo = _nview.GetZDO();
        uint dataRev = zdo.DataRevision;
        bool inUse = _container != null && _container.IsInUse();
        if (!force && _hasVisualDataRev && dataRev == _lastVisualDataRev && !inUse && !_progressDirty
            && _craneVisuals != null && _pileVisuals != null)
        {
            if (GroundIsAnother()) StandOnGround();
            return;
        }
        if (_container != null) RoadSupplies.Size(zdo, _container);
        var (cartOff, cartYaw) = RoadSupplies.ReadCartPose(zdo);
        bool poseChanged = Vector2.Distance(cartOff, _cartLocalOffset) > 0.01f || Mathf.Abs(cartYaw - _cartLocalYaw) > 0.1f;
        if (poseChanged)
        {
            _cartLocalOffset = cartOff;
            _cartLocalYaw = cartYaw;
        }
        Dictionary<string, int> required = Price(zdo);
        string reqRaw = _priceRead;
        string depRaw = zdo.GetString(RoadSuppliesSite.DepositedHash, string.Empty);
        if (_container != null && !inUse && dataRev != _container.m_lastRevision)
            ReadChest();
        Dictionary<string, int> deposited = _container != null && _container.GetInventory() != null
            ? ReadContainerCounts(required)
            : RoadSuppliesSite.DecodeDict(depRaw);
        string depKey = RoadSupplies.Encode(deposited);
        _lastVisualDataRev = dataRev;
        _hasVisualDataRev = true;
        bool reqChanged = force || poseChanged || _craneVisuals == null || !string.Equals(reqRaw, _renderedRequired, StringComparison.Ordinal);
        bool depChanged = reqChanged || _pileVisuals == null || !string.Equals(depKey, _renderedDeposited, StringComparison.Ordinal);
        if (!reqChanged && !depChanged)
        {
            if (GroundIsAnother()) StandOnGround();
            return;
        }

        _renderedRequired = reqRaw;
        _renderedDeposited = depKey;

        RoadSuppliesPlan plan = RoadSuppliesLayout.Compute(required, deposited, _cartLocalOffset, _cartLocalYaw);

        int pieceLayer = LayerMask.NameToLayer("piece");
        if (pieceLayer < 0) pieceLayer = gameObject.layer;

        if (reqChanged)
        {
            if (_craneVisuals != null)
            {
                DestroyRopeMeshes(_craneVisuals);
                UnityEngine.Object.Destroy(_craneVisuals);
                _craneVisuals = null;
            }
            var craneRoot = new GameObject("YardCraneRoot");
            craneRoot.transform.SetParent(transform, false);
            craneRoot.layer = pieceLayer;
            _craneVisuals = craneRoot;
            _craneParts.Clear();
            Vector3 cartTarget = new(_cartLocalOffset.x, 0f, _cartLocalOffset.y);
            GameObject crane = BuildWoodenCrane(craneRoot.transform, Vector3.zero, cartTarget, pieceLayer);
            _craneParts.Add(crane.transform, Vector2.zero);
            MakeCraneUsable((crane, Vector3.zero));
        }

        // Compact pile of wooden supply boxes on the flatter side + growing vanilla material piles beside it once materials arrive.
        if (depChanged)
        {
            if (_pileVisuals != null)
            {
                UnityEngine.Object.Destroy(_pileVisuals);
                _pileVisuals = null;
            }
            var piles = new GameObject("YardPiles");
            piles.transform.SetParent(transform, false);
            piles.layer = pieceLayer;
            _pileVisuals = piles;

            float totalFill = ComputeOverallFillFraction(required, deposited);
            int boxStage = SupplyBoxStageFor(totalFill);
            if (_cartHost != null)
            {
                _cartHost.localPosition = new Vector3(_cartLocalOffset.x, 0f, _cartLocalOffset.y);
                _cartHost.localRotation = Quaternion.Euler(0f, _cartLocalYaw, 0f);
            }
            bool rebuildBoxes = force || poseChanged || _cartVisuals == null || _renderedBoxStage != boxStage;
            if (rebuildBoxes)
            {
                if (_cartVisuals != null)
                {
                    UnityEngine.Object.Destroy(_cartVisuals);
                    _cartVisuals = null;
                }
                Transform boxParent = _cartHost != null ? _cartHost : piles.transform;
                GameObject? boxesObj = SpawnSupplyBoxes(boxParent, totalFill, pieceLayer);
                _cartVisuals = _cartHost != null ? boxesObj : null;
                _renderedBoxStage = boxStage;
                SetFallbackBeaconVisible(boxesObj == null);
                if (boxesObj != null)
                {
                    // Never shove a standing player when extra side boxes/barrels grow around the starter box.
                    for (int c = 1; c < boxesObj.transform.childCount; c++)
                        DeferOverlappingColliders(boxesObj.transform.GetChild(c).gameObject);
                }
            }
            _pileParts.Clear();
            _deferredColliders.RemoveAll(c => c == null);

            Vector2? avoidLocal = null;
            if (Player.m_localPlayer is { } localP && Vector3.Distance(localP.transform.position, transform.position) <= 8f)
            {
                Vector3 lp = transform.InverseTransformPoint(localP.transform.position);
                avoidLocal = new Vector2(lp.x, lp.z);
            }
            var occupiedOffsets = new List<Vector2>(plan.PileSlots.Count + 4);

            for (int i = 0; i < plan.PileSlots.Count; i++)
            {
                SupplyPileSlot slot = plan.PileSlots[i];
                if (!slot.IsVisible) continue;
                Vector2 chosenOff = RoadSuppliesLayout.FindClearOffset(slot.LocalOffset, _cartLocalOffset, avoidLocal, occupiedOffsets);
                occupiedOffsets.Add(chosenOff);
                Vector3 localPos = new(chosenOff.x, 0f, chosenOff.y);
                Quaternion rot = Quaternion.Euler(0f, slot.YawDegrees, 0f);
                Vector3 scale = Vector3.one * slot.Scale;

                GameObject? pileObj = SpawnVisualClone(slot.VisualPrefab, piles.transform, localPos, rot, scale, pieceLayer)
                    ?? SpawnVisualClone(RoadSuppliesLayout.FallbackPilePrefab, piles.transform, localPos, rot, scale, pieceLayer);
                if (pileObj == null)
                {
                    pileObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    pileObj.name = $"YardPile_{i}_{slot.MaterialPrefab}";
                    pileObj.transform.SetParent(piles.transform, false);
                    pileObj.transform.localPosition = localPos + new Vector3(0f, 0.35f * slot.Scale, 0f);
                    pileObj.transform.localRotation = rot;
                    pileObj.transform.localScale = new Vector3(0.95f, 0.65f, 0.95f) * slot.Scale;
                    SetLayerRecursive(pileObj, pieceLayer);
                }
                _pileParts.Add(pileObj.transform, chosenOff);
            }

            // Restrained, strictly non-clipping barrel/crate accents beside the supply boxes & material piles once filling up.
            var stagingProps = RoadSuppliesLayout.ComputeStagingProps(plan, totalFill);
            for (int i = 0; i < stagingProps.Count; i++)
            {
                var prop = stagingProps[i];
                Vector2 chosenOff = RoadSuppliesLayout.FindClearOffset(prop.LocalOffset, _cartLocalOffset, avoidLocal, occupiedOffsets);
                occupiedOffsets.Add(chosenOff);
                Vector3 localPos = new(chosenOff.x, 0f, chosenOff.y);
                Quaternion rot = Quaternion.Euler(0f, prop.YawDegrees, 0f);
                Vector3 scale = Vector3.one * prop.Scale;
                GameObject? propObj = null;
                for (int c = 0; c < prop.PrefabCandidates.Length && propObj == null; c++)
                    propObj = SpawnVisualClone(prop.PrefabCandidates[c], piles.transform, localPos, rot, scale, pieceLayer);
                if (propObj == null) continue;
                AlignBottomToGround(propObj, 0f);
                _pileParts.Add(propObj.transform, chosenOff);
            }

            // Once materials start arriving, hang a compact sling crate from the crane's hoist rope above the supply boxes.
            if (totalFill > 0.05f)
            {
                ComputeCraneGeometry(Vector3.zero, new Vector3(_cartLocalOffset.x, 0f, _cartLocalOffset.y), out _, out _, out _, out Vector3 hoistEnd);
                GameObject? slungCrate = SpawnVisualClone("CargoCrate", piles.transform, hoistEnd, Quaternion.Euler(0f, 25f, 0f), Vector3.one * 0.42f, pieceLayer)
                    ?? SpawnVisualClone("dvergrprops_crate", piles.transform, hoistEnd, Quaternion.Euler(0f, 25f, 0f), Vector3.one * 0.42f, pieceLayer);
                if (slungCrate != null)
                {
                    AlignTopToLocalY(slungCrate, hoistEnd.y + 0.04f);
                    _pileParts.Add(slungCrate.transform, Vector2.zero);
                }
            }
        }
        StandOnGround();
        if (depChanged && _pileVisuals != null)
            DeferOverlappingColliders(_pileVisuals);
    }

    private static void ComputeCraneGeometry(Vector3 mastBase, Vector3 cartTarget, out Vector3 mastTop, out Vector3 boomPivot, out Vector3 boomTip, out Vector3 hoistEnd)
    {
        Vector3 inward = cartTarget - mastBase;
        inward.y = 0f;
        float distToCart = inward.magnitude;
        Vector3 dir = distToCart > 0.01f ? inward / distToCart : Vector3.right;

        float reach = Mathf.Clamp(distToCart * 0.72f, 1.45f, 2.35f);
        mastTop = mastBase + new Vector3(0f, 2.75f, 0f);
        boomPivot = mastBase + new Vector3(0f, 1.55f, 0f);
        boomTip = mastBase + dir * reach + new Vector3(0f, 2.68f, 0f);
        hoistEnd = boomTip - new Vector3(0f, 0.92f, 0f);
    }

    /// <summary>
    /// Builds a simple Viking wooden hoist crane out of thin scaled Core Wood (<c>wood_pole_log</c>) and braided hemp
    /// rope: upright mast at the last stake, angled boom reaching toward the parked Cart, diagonal compression strut,
    /// taut top stay rope, and vertical hoist drop rope.
    /// </summary>
    private static GameObject BuildWoodenCrane(Transform parent, Vector3 mastBase, Vector3 cartTarget, int pieceLayer)
    {
        var crane = new GameObject("YardCrane");
        crane.transform.SetParent(parent, false);
        crane.layer = pieceLayer;

        ComputeCraneGeometry(mastBase, cartTarget, out Vector3 mastTop, out Vector3 boomPivot, out Vector3 boomTip, out Vector3 hoistEnd);
        Vector3 mastFoot = mastBase - new Vector3(0f, 0.25f, 0f);
        Vector3 braceBottom = mastBase + new Vector3(0f, 0.92f, 0f);
        Vector3 braceTop = Vector3.Lerp(boomPivot, boomTip, 0.45f);

        SpawnCraneBeam(crane.transform, "CraneMast", mastFoot, mastTop, thicknessScale: 0.46f, pieceLayer);
        SpawnCraneBeam(crane.transform, "CraneBoom", boomPivot, boomTip, thicknessScale: 0.36f, pieceLayer);
        SpawnCraneBeam(crane.transform, "CraneStrut", braceBottom, braceTop, thicknessScale: 0.28f, pieceLayer);

        Material? ropeMat = GetOrCreateRopeMaterial();
        // Top stay rope from mast peak to boom tip + vertical hoist drop rope (real lit 3D rope meshes).
        AddCatenaryRopeMesh(crane.transform, "CraneStayRope", mastTop - new Vector3(0f, 0.10f, 0f), boomTip, sag: 0.03f, radius: 0.034f, lengthSegments: 5, ropeMat: ropeMat, pieceLayer: pieceLayer);
        AddCatenaryRopeMesh(crane.transform, "CraneHoistRope", boomTip, hoistEnd, sag: 0f, radius: 0.032f, lengthSegments: 2, ropeMat: ropeMat, pieceLayer: pieceLayer);
        RouteMarks.Still(crane);
        return crane;
    }

    /// <summary>How far the upright beam <paramref name="name"/> under <paramref name="on"/> (<see cref="SpawnCraneBeam"/>) reaches from its middle, its corners among it.</summary>
    internal static float BeamRadius(Transform on, string name)
    {
        float most = 0f;
        Transform beam = on.Find(name);
        if (beam == null) return most;
        foreach (MeshFilter f in beam.GetComponentsInChildren<MeshFilter>(includeInactive: true))
        {
            if (!f.gameObject.activeSelf) continue;
            foreach (Vector3 v in Outline(f.sharedMesh))
            {
                Vector3 p = on.InverseTransformPoint(f.transform.TransformPoint(v));
                most = Mathf.Max(most, Mathf.Sqrt(p.x * p.x + p.z * p.z));
            }
        }
        return most;
    }

    internal static void SpawnCraneBeam(Transform parent, string name, Vector3 a, Vector3 b, float thicknessScale, int pieceLayer)
    {
        Vector3 delta = b - a;
        float length = delta.magnitude;
        if (length < 0.05f) return;

        Quaternion rot = Quaternion.FromToRotation(Vector3.up, delta / length);
        Vector3 mid = (a + b) * 0.5f;

        GameObject? beam = SpawnVisualClone("wood_pole_log", parent, mid, rot, Vector3.one, pieceLayer)
            ?? SpawnVisualClone("wood_pole2", parent, mid, rot, Vector3.one, pieceLayer);
        if (beam != null)
        {
            beam.name = name;
            // Measure all 8 corners of every child mesh's bounds in beam-local space (Valheim log meshes are often axis-rotated).
            float minY = float.PositiveInfinity;
            float maxY = float.NegativeInfinity;
            MeshFilter[] filters = beam.GetComponentsInChildren<MeshFilter>(includeInactive: true);
            for (int i = 0; i < filters.Length; i++)
            {
                Mesh? mesh = filters[i].sharedMesh;
                if (mesh == null) continue;
                Bounds mb = mesh.bounds;
                Vector3 mn = mb.min;
                Vector3 mx = mb.max;
                for (int cx = 0; cx < 2; cx++)
                    for (int cy = 0; cy < 2; cy++)
                        for (int cz = 0; cz < 2; cz++)
                        {
                            Vector3 corner = new(cx == 0 ? mn.x : mx.x, cy == 0 ? mn.y : mx.y, cz == 0 ? mn.z : mx.z);
                            Vector3 local = beam.transform.InverseTransformPoint(filters[i].transform.TransformPoint(corner));
                            if (local.y < minY) minY = local.y;
                            if (local.y > maxY) maxY = local.y;
                        }
            }
            float rawHeight = (!float.IsPositiveInfinity(minY) && maxY > minY + 0.05f) ? (maxY - minY) : 2f;
            float rawCenterY = (!float.IsPositiveInfinity(minY) && maxY > minY + 0.05f) ? (minY + maxY) * 0.5f : 0f;
            float yScale = Mathf.Clamp(length / rawHeight, 0.12f, 2.2f);
            beam.transform.localScale = new Vector3(thicknessScale, yScale, thicknessScale);
            // Offset along the beam axis so mesh center lands exactly on midpoint (a + b) / 2.
            beam.transform.localPosition = mid - rot * new Vector3(0f, rawCenterY * yScale, 0f);
            return;
        }

        GameObject fallback = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        fallback.name = name;
        fallback.transform.SetParent(parent, false);
        fallback.transform.localPosition = mid;
        fallback.transform.localRotation = rot;
        fallback.transform.localScale = new Vector3(thicknessScale * 0.25f, length * 0.5f, thicknessScale * 0.25f);
        SetLayerRecursive(fallback, pieceLayer);
    }

    /// <summary>
    /// Builds a lightweight 6-sided 3D catenary cylinder mesh with proper cylindrical normals, tangents, UVs, and shadow
    /// casting/receiving so Valheim's lit Longship <c>cart_rope</c> material matches the posts' sunlight &amp; shadows.
    /// </summary>
    private static void AddCatenaryRopeMesh(
        Transform parent,
        string name,
        Vector3 a,
        Vector3 b,
        float sag,
        float radius,
        int lengthSegments,
        Material? ropeMat,
        int pieceLayer)
    {
        int segs = Math.Max(1, lengthSegments);
        var centers = new List<Vector3>(segs + 1);
        for (int s = 0; s <= segs; s++)
        {
            float t = (float)s / segs;
            Vector3 pt = Vector3.Lerp(a, b, t);
            pt.y -= RouteLine.Hang(t, sag);
            centers.Add(pt);
        }
        if (Vector3.Distance(a, b) < 0.02f) return;
        var tube = new RopeTube();
        tube.Add(centers, radius, 6, RopePicture);
        AddRopeMesh(parent, name, tube, ropeMat, pieceLayer);
    }

    /// <summary>How the rope material's picture lies on a rope.</summary>
    internal static RopeTube.Picture RopePicture => new(s_ropeTilePerMeter, s_ropeCrossMin, s_ropeCrossMax, s_ropeUvAlongU);

    /// <summary>Makes <paramref name="mesh"/> the ropes of <paramref name="tube"/>.</summary>
    internal static void SetRopeMesh(Mesh mesh, RopeTube tube)
    {
        mesh.Clear();
        mesh.SetVertices(tube.Points);
        mesh.SetNormals(tube.Normals);
        mesh.SetUVs(0, tube.Uv);
        mesh.SetTriangles(tube.Faces, 0);
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
    }

    /// <summary>What the name of a rope's mesh starts with: whoever takes the rope away takes that as well (<see cref="DestroyRopeMeshes"/>).</summary>
    private const string RopeMesh = "RoadsRope ";

    /// <summary>The meshes made for the ropes under <paramref name="root"/> (<see cref="AddRopeMesh"/>), which do not go with their objects.</summary>
    internal static void DestroyRopeMeshes(GameObject root)
    {
        foreach (MeshFilter rope in root.GetComponentsInChildren<MeshFilter>(includeInactive: true))
            if (rope.sharedMesh != null && rope.sharedMesh.name.StartsWith(RopeMesh, StringComparison.Ordinal)) UnityEngine.Object.Destroy(rope.sharedMesh);
    }

    /// <summary>The ropes of <paramref name="tube"/> as one mesh.</summary>
    internal static MeshRenderer AddRopeMesh(Transform parent, string name, RopeTube tube, Material? ropeMat, int pieceLayer)
    {
        var mesh = new Mesh { name = RopeMesh + name };
        SetRopeMesh(mesh, tube);
        var ropeObj = new GameObject(name);
        ropeObj.transform.SetParent(parent, false);
        ropeObj.layer = pieceLayer;
        var mf = ropeObj.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        var mr = ropeObj.AddComponent<MeshRenderer>();
        if (ropeMat != null) mr.sharedMaterial = ropeMat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        mr.receiveShadows = true;
        return mr;
    }

    private static void AlignTopToLocalY(GameObject obj, float targetTopLocalY)
    {
        float maxLocalY = float.NegativeInfinity;
        MeshFilter[] filters = obj.GetComponentsInChildren<MeshFilter>(includeInactive: false);
        for (int i = 0; i < filters.Length; i++)
        {
            Mesh? mesh = filters[i].sharedMesh;
            if (mesh == null) continue;
            Bounds b = mesh.bounds;
            Vector3 topWorld = filters[i].transform.TransformPoint(new Vector3(b.center.x, b.max.y, b.center.z));
            float topInParent = obj.transform.parent != null
                ? obj.transform.parent.InverseTransformPoint(topWorld).y
                : topWorld.y;
            if (topInParent > maxLocalY) maxLocalY = topInParent;
        }
        if (!float.IsNegativeInfinity(maxLocalY))
        {
            Vector3 lp = obj.transform.localPosition;
            lp.y += targetTopLocalY - maxLocalY;
            obj.transform.localPosition = lp;
        }
    }

    private void SetFallbackBeaconVisible(bool visible)
    {
        Transform? post = transform.Find("YardFallbackPost");
        if (post != null && post.gameObject.activeSelf != visible) post.gameObject.SetActive(visible);
        Transform? beacon = transform.Find("YardFallbackBeacon");
        if (beacon != null && beacon.gameObject.activeSelf != visible) beacon.gameObject.SetActive(visible);
    }

    private static float ComputeOverallFillFraction(Dictionary<string, int> required, Dictionary<string, int> deposited)
    {
        long totalReq = 0L;
        long totalDep = 0L;
        foreach (var kv in required)
        {
            if (kv.Value <= 0) continue;
            totalReq += kv.Value;
            if (deposited.TryGetValue(kv.Key, out int have) && have > 0)
                totalDep += Math.Min(have, kv.Value);
        }
        return totalReq <= 0L ? 0f : Mathf.Clamp01((float)totalDep / totalReq);
    }

    /// <summary>
    /// Spawns Valheim Cart-style wooden cargo boxes (<c>CargoCrate</c>, never wooden chests) on the flatter dry side,
    /// starting as a single cargo box when empty and progressively adding crates, a barrel, and stacked boxes as
    /// <paramref name="fillFraction"/> rises, with colliders on the <c>piece</c> layer so pressing <c>[E]</c> opens the container.
    /// </summary>
    private static GameObject? SpawnSupplyBoxes(Transform parent, float fillFraction, int pieceLayer)
    {
        var cluster = new GameObject("Yard_SupplyBoxes");
        cluster.transform.SetParent(parent, false);
        cluster.transform.localPosition = Vector3.zero;
        cluster.transform.localRotation = Quaternion.identity;
        cluster.layer = pieceLayer;

        GameObject? baseBox = SpawnVisualClone("CargoCrate", cluster.transform, Vector3.zero, Quaternion.identity, Vector3.one * 0.94f, pieceLayer)
            ?? SpawnVisualClone("dvergrprops_crate", cluster.transform, Vector3.zero, Quaternion.identity, Vector3.one * 0.94f, pieceLayer);
        if (baseBox != null) AlignBottomToGround(baseBox, 0f);

        if (fillFraction > 0f)
        {
            GameObject? crateA = SpawnVisualClone("CargoCrate", cluster.transform, new Vector3(-0.76f, 0f, -0.14f), Quaternion.Euler(0f, 18f, 0f), Vector3.one * 0.72f, pieceLayer)
                ?? SpawnVisualClone("dvergrprops_crate", cluster.transform, new Vector3(-0.76f, 0f, -0.14f), Quaternion.Euler(0f, 18f, 0f), Vector3.one * 0.72f, pieceLayer);
            if (crateA != null) AlignBottomToGround(crateA, 0f);
        }

        if (fillFraction >= 0.25f)
        {
            GameObject? barrel = SpawnVisualClone("barrell", cluster.transform, new Vector3(0.74f, 0f, -0.18f), Quaternion.Euler(0f, -24f, 0f), Vector3.one * 0.84f, pieceLayer)
                ?? SpawnVisualClone("piece_chest_barrel", cluster.transform, new Vector3(0.74f, 0f, -0.18f), Quaternion.Euler(0f, -24f, 0f), Vector3.one * 0.84f, pieceLayer)
                ?? SpawnVisualClone("piece_barrel", cluster.transform, new Vector3(0.74f, 0f, -0.18f), Quaternion.Euler(0f, -24f, 0f), Vector3.one * 0.84f, pieceLayer);
            if (barrel != null) AlignBottomToGround(barrel, 0f);
        }

        if (fillFraction >= 0.50f)
        {
            GameObject? crateB = SpawnVisualClone("CargoCrate", cluster.transform, new Vector3(0.18f, 0f, -0.68f), Quaternion.Euler(0f, -12f, 0f), Vector3.one * 0.68f, pieceLayer)
                ?? SpawnVisualClone("dvergrprops_crate", cluster.transform, new Vector3(0.18f, 0f, -0.68f), Quaternion.Euler(0f, -12f, 0f), Vector3.one * 0.68f, pieceLayer);
            if (crateB != null) AlignBottomToGround(crateB, 0f);
        }
        if (fillFraction >= 0.75f)
        {
            GameObject? topCrate = SpawnVisualClone("CargoCrate", cluster.transform, new Vector3(0.04f, 0.78f, -0.04f), Quaternion.Euler(0f, -27f, 0f), Vector3.one * 0.62f, pieceLayer)
                ?? SpawnVisualClone("dvergrprops_crate", cluster.transform, new Vector3(0.04f, 0.78f, -0.04f), Quaternion.Euler(0f, -27f, 0f), Vector3.one * 0.62f, pieceLayer);
            if (topCrate != null) AlignBottomToGround(topCrate, 0.78f);
        }

        if (cluster.transform.childCount == 0)
        {
            UnityEngine.Object.Destroy(cluster);
            return null;
        }
        return cluster;
    }

    /// <summary>The points of a mesh, or the corners about it where the game does not let it be read.</summary>
    private static List<Vector3> Outline(Mesh? mesh)
    {
        var outline = new List<Vector3>();
        if (mesh == null) return outline;
        if (mesh.isReadable) mesh.GetVertices(outline);
        else
            for (int c = 0; c < 8; c++)
                outline.Add(mesh.bounds.center + Vector3.Scale(mesh.bounds.extents, new Vector3((c & 1) * 2 - 1, (c & 2) - 1, (c & 4) / 2 - 1)));
        return outline;
    }

    private static int SupplyBoxStageFor(float fillFraction) =>
        fillFraction <= 0f ? 0 : fillFraction < 0.25f ? 1 : fillFraction < 0.50f ? 2 : fillFraction < 0.75f ? 3 : 4;

    private static void AlignBottomToGround(GameObject obj, float groundLocalY)
    {
        float minLocalY = float.PositiveInfinity;
        MeshFilter[] filters = obj.GetComponentsInChildren<MeshFilter>(includeInactive: false);
        for (int i = 0; i < filters.Length; i++)
        {
            Mesh? mesh = filters[i].sharedMesh;
            if (mesh == null) continue;
            Bounds b = mesh.bounds;
            Vector3 botWorld = filters[i].transform.TransformPoint(new Vector3(b.center.x, b.min.y, b.center.z));
            float botInParent = obj.transform.parent != null
                ? obj.transform.parent.InverseTransformPoint(botWorld).y
                : botWorld.y;
            if (botInParent < minLocalY) minLocalY = botInParent;
        }
        if (!float.IsPositiveInfinity(minLocalY))
        {
            Vector3 lp = obj.transform.localPosition;
            lp.y += groundLocalY - minLocalY;
            obj.transform.localPosition = lp;
        }
    }

    /// <summary>The game's model of <paramref name="prefabName"/> under <paramref name="parent"/>, with no object data of its own; null where there is none.</summary>
    private static GameObject? CloneWithoutData(string prefabName, Transform parent)
    {
        GameObject? src = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefabName) : null;
        if (src == null) return null;
        ZNetView.m_forceDisableInit = true;
        try { return UnityEngine.Object.Instantiate(src, parent, worldPositionStays: false); }
        finally { ZNetView.m_forceDisableInit = false; }
    }

    private static GameObject? SpawnVisualClone(
        string prefabName,
        Transform parent,
        Vector3 localPos,
        Quaternion localRot,
        Vector3 localScale,
        int pieceLayer)
    {
        GameObject? clone = CloneWithoutData(prefabName, parent);
        if (clone == null) return null;

        clone.name = $"Yard_{prefabName}";
        clone.transform.localPosition = localPos;
        clone.transform.localRotation = localRot;
        clone.transform.localScale = localScale;

        StripGameplayComponents(clone);
        SetLayerRecursive(clone, pieceLayer);
        return clone;
    }

    private static void StripGameplayComponents(GameObject root)
    {
        // Strip network/gameplay components while keeping MeshRenderers and Colliders so players can hover/interact with any child piece.
        RemoveAll<ZSyncTransform>(root);
        RemoveAll<ZSyncAnimation>(root);
        RemoveAll<Vagon>(root);
        RemoveAll<Chair>(root);
        RemoveAll<Floating>(root);
        RemoveAll<ImpactEffect>(root);
        RemoveAll<ZSFX>(root);
        RemoveAll<WearNTear>(root);
        RemoveAll<Destructible>(root);
        RemoveAll<DropOnDestroyed>(root);
        RemoveAll<MineRock5>(root);
        RemoveAll<MineRock>(root);
        RemoveAll<Container>(root);
        RemoveAll<Sign>(root);
        RemoveAll<HoverText>(root);
        RemoveAll<ItemDrop>(root);
        RemoveAll<EffectArea>(root);
        RemoveAll<StaticPhysics>(root);
        RemoveAll<Piece>(root);
        RemoveAll<ZNetView>(root);
        RemoveAll<ParticleSystem>(root);
        // Destroy Joints before Rigidbodies so Unity releases physics cleanly without warnings.
        foreach (Joint j in root.GetComponentsInChildren<Joint>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(j);
        foreach (Rigidbody rb in root.GetComponentsInChildren<Rigidbody>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(rb);
    }

    private static void RemoveAll<T>(GameObject root) where T : Component
    {
        T[] found = root.GetComponentsInChildren<T>(includeInactive: true);
        for (int i = 0; i < found.Length; i++)
            UnityEngine.Object.DestroyImmediate(found[i]);
    }

    private static void SetLayerRecursive(GameObject root, int layer)
    {
        root.layer = layer;
        Transform t = root.transform;
        for (int i = 0; i < t.childCount; i++)
            SetLayerRecursive(t.GetChild(i).gameObject, layer);
    }

    internal static void DestroyRopeAssets()
    {
        if (s_ropeMaterial != null) { UnityEngine.Object.Destroy(s_ropeMaterial); s_ropeMaterial = null; }
        if (s_ropeTexture != null) { UnityEngine.Object.Destroy(s_ropeTexture); s_ropeTexture = null; }
    }

    internal static Material? GetOrCreateRopeMaterial()
    {
        if (s_ropeMaterial != null) return s_ropeMaterial;
        Material? shipRope = TryCloneLongshipRopeMaterial();
        if (shipRope != null)
        {
            s_ropeMaterial = shipRope;
            return s_ropeMaterial;
        }
        Shader? shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
        if (shader == null) return null;
        s_ropeTexture ??= CreateBraidedRopeTexture();
        s_ropeMaterial = new Material(shader)
        {
            color = Color.white,
            mainTexture = s_ropeTexture,
        };
        return s_ropeMaterial;
    }

    /// <summary>
    /// Clones Valheim's real Longship (<c>VikingShip</c>, fallback <c>Karve</c>/<c>Raft</c>) rope material/texture
    /// so fence ropes and crane rigging match the vanilla boat ropes natively.
    /// </summary>
    private static Material? TryCloneLongshipRopeMaterial()
    {
        if (ZNetScene.instance == null) return null;
        string[] ships = { "VikingShip", "Karve", "Raft" };
        for (int s = 0; s < ships.Length; s++)
        {
            GameObject? ship = ZNetScene.instance.GetPrefab(ships[s]);
            if (ship == null) continue;
            Renderer[] renderers = ship.GetComponentsInChildren<Renderer>(includeInactive: true);
            Material? foundMat = null;
            Renderer? foundRend = null;
            string foundObj = string.Empty;
            for (int r = 0; r < renderers.Length && foundMat == null; r++)
            {
                Renderer rend = renderers[r];
                if (rend == null) continue;
                Material[] mats = rend.sharedMaterials;
                if (mats == null) continue;
                bool objLooksLikeRope = rend.gameObject.name.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0
                    || rend.gameObject.name.IndexOf("rig", StringComparison.OrdinalIgnoreCase) >= 0;
                for (int m = 0; m < mats.Length; m++)
                {
                    Material? mat = mats[m];
                    if (mat == null) continue;
                    string mName = mat.name ?? string.Empty;
                    // Not every material of a ship has one (its water mask's).
                    Texture? texture = mat.HasProperty("_MainTex") ? mat.mainTexture : null;
                    string tName = texture != null ? texture.name ?? string.Empty : string.Empty;
                    bool isRope = objLooksLikeRope
                        || mName.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0
                        || tName.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isRope && texture != null)
                    {
                        foundMat = mat;
                        foundRend = rend;
                        foundObj = $"{ships[s]}/{rend.gameObject.name} mat={mName} tex={tName}";
                        break;
                    }
                }
            }
            if (foundMat != null)
            {
                if (foundRend != null) InspectShipRopeUvLayout(foundRend.gameObject);
                DevBuild.Say(
                    $"[ConstructionYard] Using vanilla longship rope material: {foundObj} (alongU={s_ropeUvAlongU}, cross=[{s_ropeCrossMin:F3}..{s_ropeCrossMax:F3}], tile={s_ropeTilePerMeter:F2}/m)");
                // Build a clean lit/textured clone using the exact vanilla rope texture & normal map.
                Shader? shader = Shader.Find("Custom/Piece") ?? foundMat.shader ?? Shader.Find("Standard");
                var clone = new Material(foundMat);
                if (shader != null && clone.shader != shader && clone.shader.name.IndexOf("Ship", StringComparison.OrdinalIgnoreCase) >= 0)
                    clone.shader = shader;
                clone.mainTextureScale = new Vector2(1.0f, 1.0f);
                return clone;
            }
        }
        return null;
    }

    /// <summary>
    /// Inspects the vanilla Longship rope mesh's actual UV orientation and cross-section band on <c>rope_d</c>
    /// so our catenary rope tubes tile along the exact same UV axis &amp; strip as the boat's own ropes (no atlas banding).
    /// </summary>
    private static void InspectShipRopeUvLayout(GameObject ropeObj)
    {
        // Valheim's boat rigging (VikingShip/left_bottom mat=cart_rope tex=rope_d) is rendered on a LineRenderer,
        // where rope length ALWAYS runs along U (horizontal) and rope thickness across V (vertical).
        // Defaulting to alongU=true prevents marching across rope_d's dark top/bottom edges (zebra banding).
        s_ropeUvAlongU = true;
        s_ropeCrossMin = 0.08f;
        s_ropeCrossMax = 0.92f;
        s_ropeTilePerMeter = 1.15f;

        if (ropeObj.TryGetComponent(out LineRenderer lr))
        {
            s_ropeUvAlongU = true;
            s_ropeCrossMin = 0.08f;
            s_ropeCrossMax = 0.92f;
            s_ropeTilePerMeter = lr.textureScale.x > 0.05f ? Mathf.Clamp(lr.textureScale.x, 0.35f, 4.0f) : 1.15f;
            return;
        }

        MeshFilter? mf = ropeObj.GetComponent<MeshFilter>();
        Mesh? mesh = mf != null ? mf.sharedMesh : null;
        if (mesh == null) return;
        Vector2[] uvs = mesh.uv;
        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;
        if (uvs == null || verts == null || uvs.Length == 0 || uvs.Length != verts.Length) return;

        float minU = float.PositiveInfinity, maxU = float.NegativeInfinity;
        float minV = float.PositiveInfinity, maxV = float.NegativeInfinity;
        for (int i = 0; i < uvs.Length; i++)
        {
            if (uvs[i].x < minU) minU = uvs[i].x;
            if (uvs[i].x > maxU) maxU = uvs[i].x;
            if (uvs[i].y < minV) minV = uvs[i].y;
            if (uvs[i].y > maxV) maxV = uvs[i].y;
        }

        // Compare UV delta along longer 3D triangle edges to detect whether rope length runs along U or V.
        double sumLenDu = 0.0, sumLenDv = 0.0, sumDist = 0.0;
        if (tris != null && tris.Length >= 3)
        {
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                AccumEdge(a, b);
                AccumEdge(b, c);
                AccumEdge(c, a);
            }
        }

        void AccumEdge(int i0, int i1)
        {
            if ((uint)i0 >= (uint)verts.Length || (uint)i1 >= (uint)verts.Length) return;
            float dist = Vector3.Distance(verts[i0], verts[i1]);
            if (dist < 0.08f) return;
            sumLenDu += Math.Abs(uvs[i1].x - uvs[i0].x);
            sumLenDv += Math.Abs(uvs[i1].y - uvs[i0].y);
            sumDist += dist;
        }

        float spanU = maxU - minU;
        float spanV = maxV - minV;
        bool alongU = (sumLenDu + sumLenDv) > 0.01 ? (sumLenDu > sumLenDv) : (spanU > spanV);
        s_ropeUvAlongU = alongU;

        float crossLo = alongU ? minV : minU;
        float crossHi = alongU ? maxV : maxU;
        float crossSpan = crossHi - crossLo;
        if (crossSpan > 0.005f && crossSpan < 0.98f)
        {
            // Stay safely inside the ship rope's UV strip (inset slightly by 5% to avoid bleeding into adjacent atlas strips).
            float inset = crossSpan * 0.05f;
            s_ropeCrossMin = crossLo + inset;
            s_ropeCrossMax = crossHi - inset;
        }
        if (sumDist > 0.2)
        {
            double alongSum = alongU ? sumLenDu : sumLenDv;
            float rate = (float)(alongSum / sumDist);
            if (rate > 0.1f && rate < 12f)
                s_ropeTilePerMeter = Mathf.Clamp(rate, 0.35f, 4.5f);
        }
    }

    /// <summary>Generates a seamless 64×16 diagonal-twist braided hemp rope texture in memory (zero external asset files).</summary>
    private static Texture2D CreateBraidedRopeTexture()
    {
        const int w = 64;
        const int h = 16;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false)
        {
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
        };
        var pixels = new Color[w * h];
        Color darkGroove = new(0.30f, 0.22f, 0.13f, 1f);
        Color midHemp = new(0.58f, 0.46f, 0.29f, 1f);
        Color lightStrand = new(0.76f, 0.64f, 0.43f, 1f);

        for (int y = 0; y < h; y++)
        {
            float v = (y + 0.5f) / h;
            // Subtle cylindrical shading across the rope's thickness (brighter center, darker edges).
            float cyl = 0.65f + 0.35f * Mathf.Sin(v * Mathf.PI);
            for (int x = 0; x < w; x++)
            {
                float u = (float)x / w;
                // 3-strand diagonal twist repeating seamlessly along u.
                float phase = (u * 4f + v * 1.25f) * Mathf.PI * 2f;
                float strand = 0.5f + 0.5f * Mathf.Sin(phase);
                // Fine fiber ripple along each strand.
                float fiber = 0.5f + 0.5f * Mathf.Sin((u * 24f - v * 6f) * Mathf.PI * 2f);
                Color baseCol = strand < 0.30f
                    ? Color.Lerp(darkGroove, midHemp, strand / 0.30f)
                    : Color.Lerp(midHemp, lightStrand, (strand - 0.30f) / 0.70f);
                float shade = cyl * (0.90f + 0.10f * fiber);
                pixels[y * w + x] = new Color(baseCol.r * shade, baseCol.g * shade, baseCol.b * shade, 1f);
            }
        }
        tex.SetPixels(pixels);
        tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
        return tex;
    }

    internal static void ClearPreviewCache()
    {
        s_roads.Clear();
        RoadSupplies.ClearFailedPreviewDecodes();
        s_shownYard = ZDOID.None;
        s_chosenUntil = 0f;
        s_shownProgressCached = false;
        s_shownProgressYardId = ZDOID.None;
    }

    /// <summary>The dots and the stakes of the road shown of a Construction Yard's: of the yard looked at, else of the one with a part of its road nearest
    /// the player, within <see cref="RoadSuppliesSite.RoadShownWithin"/>; none where there is none.</summary>
    internal static void GetShownRoad(Player player, out IReadOnlyList<PreviewDot>? dots, out IReadOnlyList<Vector2>? stakes)
    {
        dots = null;
        stakes = null;
        // Before its time only when the shown yard disappeared (OnEnable/OnDisable already reset s_chosenUntil when yards load/unload).
        if (Time.unscaledTime >= s_chosenUntil
            || (!s_shownYard.IsNone() && ShownYard() == null))
            ChooseShown(player);
        if (ShownYard() == null || !s_roads.TryGetValue(s_shownYard, out var road)) return;
        (dots, stakes) = (road.dots, road.stakes);
    }

    /// <summary>The object of the yard whose road is shown; null for none, and once it is gone or its road is being laid.</summary>
    private static ZDO? ShownYard() => StandingYard(s_shownYard);

    private static ZDO? StandingYard(ZDOID id) =>
        !id.IsNone() && ZDOMan.instance?.GetZDO(id) is { } zdo && zdo.IsValid() && !RoadSupplies.IsSettling(zdo.m_uid) ? zdo : null;

    private static void ChooseShown(Player player)
    {
        s_chosenUntil = Time.unscaledTime + ChoiceSeconds;
        s_shownYard = ZDOID.None;
        foreach (RoadSuppliesComponent yard in s_activeYards)
            if (yard != null && yard._nview != null && yard._nview.IsValid()) KeepRoadOf(yard._nview.GetZDO());

        ZDOID looked = LookedAt(player) is { } at ? at._nview!.GetZDO().m_uid : ZDOID.None;
        float least = RoadSuppliesSite.RoadShownWithin;
        List<ZDOID>? gone = null;
        List<ZDO>? refresh = null;
        foreach (var known in s_roads)
        {
            ZDO? standingZdo = StandingYard(known.Key);
            if (standingZdo == null)
            {
                (gone ??= new List<ZDOID>()).Add(known.Key);
                continue;
            }
            int revNow = standingZdo.GetInt(RoadSupplies.RouteRevHash, 0);
            int dotsLenNow = standingZdo.GetByteArray(RoadSupplies.DotsHash, null)?.Length ?? 0;
            bool invalidNow = !string.IsNullOrEmpty(RoadSupplies.InvalidReason(standingZdo));
            if (revNow != known.Value.routeRev || dotsLenNow != known.Value.dotsLen || invalidNow != known.Value.invalid)
                (refresh ??= new List<ZDO>()).Add(standingZdo);
        }
        if (gone != null) foreach (ZDOID id in gone) { s_roads.Remove(id); RoadSupplies.ForgetFailedPreviewDecode(id); }
        if (refresh != null) foreach (ZDO z in refresh) KeepRoadOf(z);
        foreach (var known in s_roads)
        {
            float off = known.Key == looked ? 0f : RouteDots.MetersTo(known.Value.dots, player.transform.position);
            if (off > least) continue;
            (s_shownYard, least) = (known.Key, off);
        }
    }

    private static void KeepRoadOf(ZDO zdo)
    {
        if (RoadSupplies.IsSettling(zdo.m_uid)) return;
        int rev = zdo.GetInt(RoadSupplies.RouteRevHash, 0);
        string invalid = RoadSupplies.InvalidReason(zdo);
        bool isInvalid = !string.IsNullOrEmpty(invalid);
        byte[]? dotBytes = zdo.GetByteArray(RoadSupplies.DotsHash, null);
        int dotsLen = dotBytes?.Length ?? 0;
        if (s_roads.TryGetValue(zdo.m_uid, out var existing)
            && existing.routeRev == rev
            && existing.dotsLen == dotsLen
            && existing.invalid == isInvalid)
            return;
        if (isInvalid || dotBytes == null || dotsLen == 0)
        {
            s_roads[zdo.m_uid] = (rev, dotsLen, isInvalid, new List<PreviewDot>(), new List<Vector2>());
            return;
        }
        byte[]? reqBytes = zdo.GetByteArray(RoadSuppliesSite.ReqBytesHash, null);
        if (reqBytes == null || reqBytes.Length == 0) return;
        if (RoadSupplies.TryDecodeYardPreview(zdo.m_uid, reqBytes, dotBytes, out List<PreviewDot>? dots, out List<Vector2>? stakes, out string? warning))
            s_roads[zdo.m_uid] = (rev, dotsLen, false, dots!, stakes!);
        else if (warning != null)
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(warning);
    }

    private static ZDOID s_shownProgressYardId = ZDOID.None;
    private static uint s_shownProgressDataRev;
    private static int s_shownProgressStage;
    private static string s_shownProgressMaterial = string.Empty;
    private static bool s_shownProgressCached;

    /// <summary>What a yard holds of its road's price, as far as this client knows: what is in it where it is loaded, else what its object last said.</summary>
    internal static void ReadProgress(ZDO zdo, out Dictionary<string, int> required, out Dictionary<string, int> deposited, out bool isFunded)
    {
        RoadSuppliesComponent? loaded = null;
        for (int i = 0; i < s_activeYards.Count; i++)
        {
            RoadSuppliesComponent y = s_activeYards[i];
            if (y != null && y._nview != null && y._nview.IsValid() && y._nview.GetZDO() == zdo)
            {
                loaded = y;
                break;
            }
        }
        if (loaded != null)
        {
            isFunded = loaded.HoldsAll(zdo, out required, out deposited);
            return;
        }
        required = RoadSuppliesSite.DecodeDict(zdo.GetString(RoadSuppliesSite.RequiredHash, string.Empty));
        deposited = RoadSuppliesSite.DecodeDict(zdo.GetString(RoadSuppliesSite.DepositedHash, string.Empty));
        isFunded = required.Count > 0 && PlayerRoadYardLedger.IsFullyFunded(required, deposited);
    }

    /// <summary>How far the yard whose road is shown is with its materials, and whether <paramref name="player"/> can have it built: what a stake of that road says.</summary>
    internal static string ShownProgress(Player player, out bool ready)
    {
        ready = false;
        if (ShownYard() is not { } zdo) return string.Empty;
        ReadProgress(zdo, out Dictionary<string, int> required, out Dictionary<string, int> deposited, out bool isFunded);
        ready = isFunded || PlayerRoadFunding.IsFreeBuild(player);
        var parts = new List<string>(required.Count + 1);
        if (isFunded) parts.Add("Ready to build");
        else
            foreach (var kv in required)
                parts.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1}/{2}", PlayerRoadCost.DisplayNameFor(kv.Key), deposited.TryGetValue(kv.Key, out int have) ? have : 0, kv.Value));
        return string.Join(", ", parts);
    }

    /// <summary>The yard <paramref name="player"/> looks at; null for none.</summary>
    private static RoadSuppliesComponent? LookedAt(Player player) =>
        player.GetHoverObject() is { } hovered && hovered != null && hovered.GetComponentInParent<RoadSuppliesComponent>() is { } yard && yard != null
            && yard._nview != null && yard._nview.IsValid() ? yard : null;

    /// <summary>Fill stage (0..3) and primary material prefab for progressive staging props around the other stakes of the currently shown yard's road.</summary>
    internal static void GetShownRoadProgress(out int stage, out string primaryMaterial)
    {
        stage = 0;
        primaryMaterial = string.Empty;
        if (ShownYard() is not { } zdo) return;
        uint rev = zdo.DataRevision;
        if (s_shownProgressCached && s_shownProgressYardId == zdo.m_uid && s_shownProgressDataRev == rev)
        {
            stage = s_shownProgressStage;
            primaryMaterial = s_shownProgressMaterial;
            return;
        }
        ReadProgress(zdo, out Dictionary<string, int> required, out Dictionary<string, int> deposited, out _);
        float fill = ComputeOverallFillFraction(required, deposited);
        stage = StakePropStageFor(fill);
        if (stage > 0)
        {
            int bestHave = -1, bestNeed = -1;
            foreach (var kv in required)
            {
                int have = deposited.TryGetValue(kv.Key, out int h) ? h : 0;
                if (have > bestHave || (have == bestHave && kv.Value > bestNeed))
                {
                    bestHave = have;
                    bestNeed = kv.Value;
                    primaryMaterial = kv.Key;
                }
            }
        }
        s_shownProgressYardId = zdo.m_uid;
        s_shownProgressDataRev = rev;
        s_shownProgressStage = stage;
        s_shownProgressMaterial = primaryMaterial;
        s_shownProgressCached = true;
    }

    internal static int StakePropStageFor(float fillFraction) =>
        fillFraction <= 0f ? 0 : fillFraction < 0.40f ? 1 : fillFraction < 0.75f ? 2 : 3;

    /// <summary>Updates progressive collider-free crates, barrel, and compact material piles around a yard stake as the yard fills (bare at stage 0).</summary>
    internal static void UpdateStakeStagingProps(GameObject stakeRoot, int stakeIndex, int stage, string primaryMaterial)
    {
        if (stakeRoot == null) return;
        StakeStagingProps? holder = stakeRoot.GetComponent<StakeStagingProps>();
        if (stage <= 0)
        {
            if (holder != null) holder.ClearProps();
            return;
        }
        holder ??= stakeRoot.AddComponent<StakeStagingProps>();
        holder.Sync(stakeIndex, stage, primaryMaterial);
    }

    /// <summary>Spawns one grounded collider-free staging prop for a yard stake and returns its GameObject, or null if none of the prefabs exist.</summary>
    internal static GameObject? SpawnStakeStagingProp(Transform parent, Vector3 localOffset, float yawDeg, float scale, params string[] prefabCandidates)
    {
        int ignoreRaycast = LayerMask.NameToLayer("Ignore Raycast");
        if (ignoreRaycast < 0) ignoreRaycast = 2;
        GameObject? prop = null;
        for (int i = 0; i < prefabCandidates.Length && prop == null; i++)
        {
            if (string.IsNullOrEmpty(prefabCandidates[i])) continue;
            prop = SpawnVisualClone(prefabCandidates[i], parent, localOffset, Quaternion.Euler(0f, yawDeg, 0f), Vector3.one * scale, ignoreRaycast);
        }
        if (prop == null) return null;
        foreach (Collider col in prop.GetComponentsInChildren<Collider>(includeInactive: true))
            UnityEngine.Object.DestroyImmediate(col);
        AlignBottomToGround(prop, 0f);
        RouteMarks.Still(prop);
        return prop;
    }

    public string GetHoverName() => "Road Supplies";
    public float GetHoverOffset() => 0.4f;

    private static string Localized(string text) => Localization.instance != null ? Localization.instance.Localize(text) : text;

    /// <summary>What the yard says, whichever part of it is looked at, while none of it can be used; null where it can.</summary>
    private string? Waits()
    {
        if (_nview == null || !_nview.IsValid()) return GetHoverName();
        if (IsVerifying)
            return GetHoverName() + "\n<color=#FFDD66>Measuring the ground...</color>";
        ZDO zdo = _nview.GetZDO();
        if (_settleRequested || RoadSupplies.IsSettling(zdo.m_uid)) return GetHoverName() + "\nLaying the road...";
        return PrivateArea.CheckAccess(transform.position, 0f, flash: false) ? null : Localized(GetHoverName() + "\n$piece_noaccess");
    }

    /// <summary>Tells the player who uses any part of the yard to wait, where they have to.</summary>
    private bool TellsToWait(Player player)
    {
        string? wait = _nview == null || !_nview.IsValid() ? string.Empty
            : IsVerifying ? "Still measuring the ground..."
            : _settleRequested || RoadSupplies.IsSettling(_nview.GetZDO().m_uid) ? "The road is already being laid..." : null;
        if (!string.IsNullOrEmpty(wait)) player.Message(MessageHud.MessageType.Center, wait);
        return wait != null;
    }

    internal string GetCartHoverText()
    {
        if (Waits() is { } waits) return waits;
        ZDO zdo = _nview!.GetZDO();
        string invalid = RoadSupplies.InvalidReason(zdo);
        if (!string.IsNullOrEmpty(invalid))
        {
            var invSb = new StringBuilder(BoxesHoverName);
            invSb.Append($"\n<color=#FF8888>{RoadExtensionMessages.RoadNoLongerBuildable}</color>");
            invSb.Append(StakeSays.Hint("Tear down with a Hoe or Hammer to recover materials"));
            return Localized(invSb.Append(StakeSays.Prompt("Use", "$piece_container_open")).ToString());
        }
        bool ready = MayBuild(Player.m_localPlayer, zdo, out Dictionary<string, int> price, out Dictionary<string, int> holds);
        var sb = new StringBuilder(BoxesHoverName);
        foreach (var kv in price)
        {
            int have = holds.TryGetValue(kv.Key, out int held) ? held : 0;
            string col = have >= kv.Value ? "#80FF98" : "#FFCC66";
            sb.Append(string.Format(CultureInfo.InvariantCulture, "\n<color={0}>{1}: {2}/{3}</color>", col, PlayerRoadCost.DisplayNameFor(kv.Key), have, kv.Value));
        }
        sb.Append(ready
            ? "\n<color=#66FF88>To build the road, use the crane</color>"
            : StakeSays.Hint("To build the road, fill Road Supplies and use the crane"));
        return Localized(sb.Append(StakeSays.Prompt("Use", "$piece_container_open $msg_stackall_hover")).ToString());
    }

    internal bool InteractCart(Humanoid user, bool hold, bool alt)
    {
        if (user is not Player player) return false;
        if (TellsToWait(player)) return Reaches(player, true);
        ZDO zdo = _nview!.GetZDO();
        string invalid = RoadSupplies.InvalidReason(zdo);
        if (!string.IsNullOrEmpty(invalid))
        {
            if (hold) return false;
            player.Message(MessageHud.MessageType.Center,
                PlayerRoadClientPlanner.WrapCenterMessage(RoadExtensionMessages.YardInvalidNotice(invalid)));
            ReadChest();
            return Reaches(player, _container != null && _container.Interact(user, hold: false, alt: false));
        }

        RequestValidateIfStale(zdo);
        if (hold)
        {
            if (_container == null) return false;
            if (!PrivateArea.CheckAccess(transform.position)) return true;
            if (_nview.IsOwner())
            {
                if (_container.IsInUse()) { player.Message(MessageHud.MessageType.Center, "$msg_inuse"); return true; }
                ReadChest();
                return Reaches(player, QuickFeedNeededMaterials(player, zdo));
            }
            return Reaches(player, _container.Interact(user, hold: true, alt: alt));
        }
        ReadChest();
        return Reaches(player, _container != null && _container.Interact(user, hold: false, alt: alt));
    }

    /// <summary>Quick-feeds only still-needed road materials from <paramref name="player"/>'s inventory into the supply boxes on Hold-E (works even when empty).</summary>
    private bool QuickFeedNeededMaterials(Player player, ZDO zdo)
    {
        if (_container == null || _container.GetInventory() is not { } chest) return false;
        Inventory? playerInv = player.GetInventory();
        if (playerInv == null) return false;

        ReadChest();
        Dictionary<string, int> price = Price(zdo);
        if (price.Count == 0) return false;
        Dictionary<string, int> holds = ReadContainerCounts(price);
        var addedParts = new List<string>(price.Count);
        foreach (var kv in price)
        {
            int have = holds.TryGetValue(kv.Key, out int h) ? h : 0;
            int need = kv.Value - have;
            if (need <= 0) continue;
            int carried = PlayerRoadFunding.CountInInventory(playerInv, kv.Key);
            int toMove = Math.Min(need, carried);
            if (toMove <= 0) continue;
            int moved = PlayerRoadFunding.AddTo(chest, kv.Key, toMove);
            if (moved <= 0) continue;
            PlayerRoadFunding.RemoveFromInventory(playerInv, kv.Key, moved);
            addedParts.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1}", moved, PlayerRoadCost.DisplayNameFor(kv.Key)));
        }
        if (addedParts.Count == 0)
        {
            bool ready = HoldsAll(zdo, out _, out _);
            player.Message(MessageHud.MessageType.TopLeft, ready ? "Road Supplies are already full — use the crane to build!" : "No needed materials in your inventory.");
            return false;
        }
        _container.Save();
        _progressDirty = true;
        _container.m_openEffects?.Create(_container.transform.position, _container.transform.rotation);
        player.Message(MessageHud.MessageType.TopLeft, $"Added {string.Join(", ", addedParts)} to Road Supplies.");
        SyncContainerToZdoAndCheckSettle();
        RoadSupplies.KeepProgress(zdo, _container.GetInventory(), price);
        RoadSupplies.EndUseLeft(zdo, _container);
        PlayerRoadSync.FlushYardZdoNow(zdo.m_uid);
        RefreshYardVisuals(force: false);
        return true;
    }

    /// <summary>Has the player reach out where a part of the yard was <paramref name="used"/>, as at any chest, and answers the game that nothing was: it would turn them to the
    /// yard's middle, away from the cart or the crane they look at.</summary>
    private static bool Reaches(Player player, bool used)
    {
        if (used) player.m_zanim.SetTrigger("interact");
        return false;
    }

    /// <summary>Brings the chest up to its object, which it is only once a second by itself: for both owners and non-owners whenever not open locally.</summary>
    internal void ReadChest()
    {
        if (_nview != null && _nview.IsValid() && _container != null && !_container.IsInUse())
        {
            RoadSupplies.Size(_nview.GetZDO(), _container);
            _container.Load();
        }
    }
}

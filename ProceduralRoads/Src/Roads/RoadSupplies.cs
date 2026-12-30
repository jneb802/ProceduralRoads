using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The Construction Yards' chests as the server handles them: a road built and paid from one. A yard stands until then, or until it is torn down.
/// A chest's contents are its owner's (the ZDO's), wherever that is, as every chest's in the game: the server first has the owner hand the chest
/// over (<see cref="Take"/>), then reads it, and pays or empties it in the same frame. So nothing that was just put in or taken out is
/// missed, and what the server takes nobody else has. A yard a player tears down with a hammer is none of this: it ends as a
/// chest does (<see cref="AsAChest"/>).
/// </summary>
internal static class RoadSupplies
{
    /// <summary>What the server needs of the network and of the game's objects.</summary>
    internal interface IWorld
    {
        /// <summary>Whether that peer is connected.</summary>
        bool IsPeer(long peer);
        /// <summary>Asks the peer that owns the yard's chest to hand it over (<see cref="HandOver"/>).</summary>
        void AskFor(ZDO yard, long owner);
        /// <summary>Closes the chest's window, where this game's player has it open.</summary>
        void Close(ZDO yard);
    }

    /// <summary>Verifies a road and builds it: <c>pays</c> is asked right before it is built and answers once, null where it is paid, else why not; <c>reply</c> is told
    /// how it ended, in the same frame as it is built.</summary>
    internal delegate void Commit(PlayerRoadCommitRequest request, long creatorUid, Action<PlayerRoadCostBreakdown, Action<string?>> pays, Action<PlayerRoadCommitResponse> reply);

    internal static IWorld World = null!;

    internal static readonly int ReqBytesHash = "PR_YardReq".GetStableHashCode();
    /// <summary>The road's dots (<see cref="RouteDots"/>).</summary>
    internal static readonly int DotsHash = "PR_YardDots".GetStableHashCode();
    internal static readonly int RequiredHash = "PR_YardRequired".GetStableHashCode();
    /// <summary>How much of each material the chest holds, for every game that does not have it loaded (<see cref="KeepProgress"/>).</summary>
    internal static readonly int DepositedHash = "PR_YardDeposited".GetStableHashCode();
    /// <summary>What the server knows a yard by (<see cref="PlayerRoadLedger.YardOf"/>).</summary>
    internal static readonly int TokenHash = "PR_YardToken".GetStableHashCode();
    /// <summary>The chest's rows, worked out by the server from the price (<see cref="SetPrice"/>).</summary>
    internal static readonly int RowsHash = "PR_YardRows".GetStableHashCode();
    /// <summary>Who placed the yard (player ID string), for client/server lookup.</summary>
    internal static readonly int CreatorIdHash = "PR_YardCreatorId".GetStableHashCode();
    /// <summary>Local supply-box offset (X, Z) and local yaw (degrees) beside the last-stake crane so server and clients place them identically.</summary>
    internal static readonly int CartOffsetXHash = "PR_YardCartX".GetStableHashCode();
    internal static readonly int CartOffsetZHash = "PR_YardCartZ".GetStableHashCode();
    internal static readonly int CartYawHash = "PR_YardCartYaw".GetStableHashCode();
    /// <summary>Non-empty when the yard's planned road can no longer be built or replanned; route ropes are stripped and the player is told to Hammer the yard.</summary>
    internal static readonly int InvalidReasonHash = "PR_YardInvalid".GetStableHashCode();
    /// <summary>Incremented whenever the server replans or invalidates a yard's route so clients refresh or clear its route ropes immediately.</summary>
    internal static readonly int RouteRevHash = "PR_YardRouteRev".GetStableHashCode();
    /// <summary>The single owner of the Road Supplies prefab name, stable hash, and minimum separation between yards.</summary>
    internal const string PrefabName = "ProceduralRoads_RoadSupplies";
    internal static readonly int PrefabHash = PrefabName.GetStableHashCode();
    internal const float MinYardSeparation = 6f;

    /// <summary>Single owner of the iterative world-ZDO scan for standing Road Supplies yards.</summary>
    internal static bool ScanWorldYards(List<ZDO> results, ref int index) =>
        ZDOMan.instance != null && ZDOMan.instance.GetAllZDOsWithPrefabIterative(PrefabName, results, ref index);

    /// <summary>Stamps the local supply-box offset and yaw onto a slim Road Site ZDO.</summary>
    internal static void SetCartPose(ZDO zdo, Vector2 localOffset, float localYaw)
    {
        zdo.Set(CartOffsetXHash, localOffset.x);
        zdo.Set(CartOffsetZHash, localOffset.y);
        zdo.Set(CartYawHash, localYaw);
    }

    /// <summary>Reads the local supply-box offset and yaw from a slim Road Site ZDO (defaulting to <see cref="RoadSuppliesLayout.DefaultCartLocalOffset"/>).</summary>
    internal static (Vector2 offset, float yaw) ReadCartPose(ZDO zdo)
    {
        float x = zdo.GetFloat(CartOffsetXHash, float.NaN);
        float z = zdo.GetFloat(CartOffsetZHash, float.NaN);
        float yaw = zdo.GetFloat(CartYawHash, float.NaN);
        if (float.IsNaN(x) || float.IsNaN(z) || float.IsNaN(yaw))
            return (RoadSuppliesLayout.DefaultCartLocalOffset, RoadSuppliesLayout.DefaultCartLocalYaw);
        return (new Vector2(x, z), yaw);
    }

    /// <summary>Captured geometry and route payload of a Road Site right before its road is built, saved on the commit record so road undo can restore it.</summary>
    internal sealed record SuppliesUndoSource(Vector3 Position, float Yaw, byte[] ReqBytes);

    /// <summary>Whether tearing down a Road Site returns its <see cref="WoodToBuild"/> Wood and spawns recoverable vanilla material piles (skipped when <c>NoBuildCost</c> is active).</summary>
    internal static bool RefundsBuildWood => ZoneSystem.instance == null || !ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoBuildCost);

    /// <summary>Encodes what building a road from a slim Road Site consumed: the road's <paramref name="cost"/> plus the site's own <see cref="WoodToBuild"/> Wood (when <see cref="RefundsBuildWood"/>).</summary>
    internal static string EncodePaidForRoad(PlayerRoadCostBreakdown? cost)
    {
        var paid = new Dictionary<string, int>(StringComparer.Ordinal);
        if (cost != null && !cost.IsFree)
            foreach (PlayerRoadMaterial m in cost.Items)
                if (!string.IsNullOrWhiteSpace(m.PrefabName) && m.Count > 0)
                    paid[m.PrefabName] = paid.TryGetValue(m.PrefabName, out int existing) ? existing + m.Count : m.Count;
        if (RefundsBuildWood && WoodToBuild > 0)
            paid[Wood] = paid.TryGetValue(Wood, out int wood) ? wood + WoodToBuild : WoodToBuild;
        return Encode(paid);
    }

    /// <summary>How long a chest's owner has to hand it over, and how often it is asked.</summary>
    internal const float HandOverSeconds = 8f, AskEverySeconds = 1f;
    internal const string ChestBusy = "Road Supplies could not be reached. Try again in a moment.";
    internal const string LaidAlready = "This road is being laid already.";
    internal const string YardGone = "Road Supplies are gone.";
    private const string WentWrong = "Something went wrong. Try again, and tell an admin if it keeps happening.";
    internal const string NeedsMore = "Road Supplies need more materials.";
    internal const string HowToGiveUp = "Build the road, or tear them down with a Hoe or Hammer first.";

    private sealed class Asked
    {
        internal ZDOID Yard;
        internal Action<ZDO?> Then = null!;
        internal float Until, AskAt;
    }
    private static readonly List<Asked> s_asked = new();
    private static readonly List<Asked> s_askedScratch = new();
    private static readonly HashSet<ZDOID> s_settling = new();
    private static readonly Dictionary<ZDOID, byte[]> s_failedPreviewDecodes = new();
    private const int MaxFailedPreviewCacheEntries = 256;

    internal static void Reset()
    {
        s_asked.Clear();
        s_settling.Clear();
        s_failedPreviewDecodes.Clear();
        s_lookedForGone = false;
        s_known = null;
        s_lookIndex = 0;
        s_standing.Clear();
    }

    internal static void ClearFailedPreviewDecodes() => s_failedPreviewDecodes.Clear();
    internal static void ForgetFailedPreviewDecode(ZDOID yardId) => s_failedPreviewDecodes.Remove(yardId);

    private static byte[] PreviewPayloadFingerprint(byte[]? reqBytes, byte[]? dotBytes)
    {
        byte[] req = reqBytes ?? Array.Empty<byte>();
        byte[] dots = dotBytes ?? Array.Empty<byte>();
        byte[] lengths =
        {
            (byte)req.Length,
            (byte)(req.Length >> 8),
            (byte)(req.Length >> 16),
            (byte)(req.Length >> 24),
            (byte)dots.Length,
            (byte)(dots.Length >> 8),
            (byte)(dots.Length >> 16),
            (byte)(dots.Length >> 24),
        };
        using SHA256 sha = SHA256.Create();
        sha.TransformBlock(lengths, 0, 4, null, 0);
        if (req.Length > 0)
            sha.TransformBlock(req, 0, req.Length, null, 0);
        sha.TransformBlock(lengths, 4, 4, null, 0);
        sha.TransformFinalBlock(dots, 0, dots.Length);
        return sha.Hash!;
    }

    private static bool BytesEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    /// <summary>
    /// Decodes a yard's route preview bytes once per <c>(yardId, payload)</c>, caching failures by SHA-256 fingerprint
    /// of <c>(reqBytes, dotBytes)</c> so a corrupt or tampered <c>PR_YardReq</c>/<c>PR_YardDots</c> payload is not
    /// re-decoded or re-warned across chest uses, deposits, or ownership handovers while the route/dot bytes are unchanged.
    /// </summary>
    internal static bool TryDecodeYardPreview(
        ZDOID yardId,
        byte[] reqBytes,
        byte[] dotBytes,
        out List<PreviewDot>? dots,
        out List<Vector2>? stakes,
        out string? warning)
    {
        dots = null;
        stakes = null;
        warning = null;
        bool hadFailure = s_failedPreviewDecodes.TryGetValue(yardId, out byte[]? failedHash);
        byte[]? fingerprint = hadFailure ? PreviewPayloadFingerprint(reqBytes, dotBytes) : null;
        if (hadFailure && BytesEqual(failedHash!, fingerprint!))
            return false;
        try
        {
            PlayerRoadCommitRequest req = PlayerRoadCommitRequest.Deserialize(reqBytes, string.Empty, 0L);
            dots = RouteDots.Read(dotBytes);
            stakes = new List<Vector2>(req.GuideMarks);
            if (hadFailure) s_failedPreviewDecodes.Remove(yardId);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            fingerprint ??= PreviewPayloadFingerprint(reqBytes, dotBytes);
            if (s_failedPreviewDecodes.Count >= MaxFailedPreviewCacheEntries && !hadFailure)
                s_failedPreviewDecodes.Clear();
            s_failedPreviewDecodes[yardId] = fingerprint;
            warning = $"[RoadSuppliesSite] Could not decode yard route preview: {ex.Message}";
            return false;
        }
    }

    /// <summary>Whether <see cref="Tick"/> has anything to end.</summary>
    internal static bool Waits => s_asked.Count > 0;

    private static bool s_lookedForGone;
    private static List<PlayerRoadYardRecord>? s_known;
    private static int s_lookIndex;
    private static readonly List<ZDO> s_standing = new();

    /// <summary>Once a session, when the network is there and with it the yards the server knew, the world's yards are looked for, a slice of its
    /// objects a frame: the server forgets those that went while it did not see it, and takes up their dirt.</summary>
    private static void ForgetTheGone()
    {
        if (s_lookedForGone || !RoadLifecycleManager.HasNetwork || ZDOMan.instance == null) return;
        s_known ??= PlayerRoadLedger.Yards();
        if (!ScanWorldYards(s_standing, ref s_lookIndex)) return;
        s_lookedForGone = true;
        var standing = new List<(string token, Vector3 pos)>(s_standing.Count);
        for (int i = 0; i < s_standing.Count; i++)
            standing.Add((s_standing[i].GetString(TokenHash, string.Empty), s_standing[i].GetPosition()));
        s_standing.Clear();
        foreach (PlayerRoadYardRecord gone in s_known)
        {
            bool stillStanding = false;
            for (int i = 0; i < standing.Count; i++)
            {
                if (string.Equals(standing[i].token, gone.Token, StringComparison.Ordinal)
                    && PlayerRoadLedger.PositionMatches(gone, standing[i].pos))
                {
                    stillStanding = true;
                    break;
                }
            }
            if (!stillStanding)
                PlayerRoadLedger.ForgetYard(gone.Token);
        }
        s_known = null;
    }

    /// <summary>What building the crane &amp; supply boxes at the last stake costs (recovered on Hammer teardown, consumed when laying the road).</summary>
    internal const string Wood = "Wood";
    internal const int WoodToBuild = 20;

    private static ZDO? Find(ZDOID id) => ZDOMan.instance?.GetZDO(id);

    // ---- A yard is a chest ----

    /// <summary>Makes the yard's prefab end as a chest does when a player tears it down: through the piece's end (WearNTear), which its owner sees to and
    /// which drops everything in the chest (Container.OnDestroyed). Nothing damages it.</summary>
    internal static void AsAChest(WearNTear wear)
    {
        const HitData.DamageModifier none = HitData.DamageModifier.Immune;
        wear.m_health = 1e9f;
        wear.m_damages = new HitData.DamageModifiers
        {
            m_blunt = none, m_slash = none, m_pierce = none, m_chop = none, m_pickaxe = none, m_fire = none,
            m_frost = none, m_lightning = none, m_poison = none, m_spirit = none, m_nonPlayer = none,
        };
        // Neither rain, weight, snow, ash nor fire wears it, and it holds nothing up.
        wear.m_noRoofWear = wear.m_noSupportWear = wear.m_burnable = wear.m_supports = wear.m_autoCreateFragments = wear.m_triggerPrivateArea = false;
        wear.m_snowDamageImmune = wear.m_ashDamageImmune = true;
    }

    /// <summary>A yard torn down converts full material stacks in its chest into real vanilla material piles (<see cref="SpawnMaterialPiles"/>)
    /// right before vanilla <see cref="Container.OnDestroyed"/> drops any remaining smaller stacks. Registered before <see cref="Container.Awake"/>.</summary>
    internal static void ReadsBeforeItDrops(WearNTear wear, Container chest) => wear.m_onDestroyed += () =>
    {
        chest.Load();
        ZNetView? nv = wear.GetComponent<ZNetView>();
        if (nv != null && nv.IsValid() && nv.IsOwner() && chest.GetInventory() is { } inv)
        {
            ZDO zdo = nv.GetZDO();
            if (SpawnMaterialPiles(zdo.GetPosition(), inv, zdo.GetLong(ZDOVars.s_creator, 0L)) > 0)
                chest.Save();
        }
    };

    private const float PileSpiralSpacing = 0.95f;
    private const float PileGoldenAngle = 2.3999632f;

    /// <summary>
    /// Converts full material stacks inside <paramref name="chest"/> (e.g. 50 Stone -&gt; <c>stone_pile</c>, 50 Wood -&gt; <c>wood_stack</c>)
    /// into real grounded vanilla pile pieces around <paramref name="center"/>, removing the converted units from <paramref name="chest"/>.
    /// Reads each pile prefab's own single-resource <see cref="Piece.m_resources"/> recipe so no material is ever lost or duplicated;
    /// smaller remainders and items without a matching recoverable pile prefab remain in <paramref name="chest"/> for normal dropping.
    /// </summary>
    internal static int SpawnMaterialPiles(Vector3 center, Inventory chest, long creatorUid)
    {
        if (ZNetScene.instance == null || !RefundsBuildWood || chest == null) return 0;
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (ItemDrop.ItemData item in chest.GetAllItems())
        {
            if (item == null || item.m_stack <= 0 || item.m_dropPrefab == null) continue;
            string name = Utils.GetPrefabName(item.m_dropPrefab);
            if (string.IsNullOrEmpty(name)) continue;
            totals[name] = totals.TryGetValue(name, out int cur) ? cur + item.m_stack : item.m_stack;
        }
        if (totals.Count == 0) return 0;

        int spawned = 0;
        foreach (KeyValuePair<string, int> kv in totals)
        {
            string pileName = RoadSuppliesLayout.PilePrefabForMaterial(kv.Key);
            if (string.IsNullOrEmpty(pileName) || string.Equals(pileName, RoadSuppliesLayout.FallbackPilePrefab, StringComparison.Ordinal)) continue;
            GameObject? pilePrefab = ZNetScene.instance.GetPrefab(pileName);
            if (pilePrefab == null || !pilePrefab.TryGetComponent(out Piece pilePiece)) continue;
            if (pilePiece.m_resources == null || pilePiece.m_resources.Length != 1) continue;
            Piece.Requirement req = pilePiece.m_resources[0];
            if (!req.m_recover || req.m_amount <= 0 || req.m_resItem == null) continue;
            if (!string.Equals(Utils.GetPrefabName(req.m_resItem.gameObject), kv.Key, StringComparison.Ordinal)) continue;

            int pileCount = kv.Value / req.m_amount;
            if (pileCount <= 0) continue;

            int removed = PlayerRoadFunding.RemoveFromInventory(chest, kv.Key, pileCount * req.m_amount);
            int actualPiles = removed / req.m_amount;
            int unplacedRemainder = removed - actualPiles * req.m_amount;
            if (unplacedRemainder > 0)
                PlayerRoadFunding.AddTo(chest, kv.Key, unplacedRemainder);

            int placedPiles = 0;
            int probeIndex = spawned;
            for (int i = 0; i < actualPiles; i++)
            {
                bool placed = false;
                int maxTries =
#if !ROADS_TESTS
                    24;
#else
                    1;
#endif
                for (int tries = 0; tries < maxTries; tries++)
                {
                    float r = probeIndex == 0 ? 0f : PileSpiralSpacing * Mathf.Sqrt(probeIndex);
                    float angle = probeIndex * PileGoldenAngle;
                    probeIndex++;
                    float px = center.x + Mathf.Cos(angle) * r;
                    float pz = center.z + Mathf.Sin(angle) * r;
#if !ROADS_TESTS
                    float py = RoadSuppliesGround.At(new Vector2(px, pz));
                    if (py <= RoadWater.ShallowLine) continue;
                    Vector3 candidate = new(px, py, pz);
                    if (!PrivateArea.CheckAccess(candidate, 0f, flash: false)) continue;
#else
                    float py = center.y;
                    Vector3 candidate = new(px, py, pz);
                    if (float.IsNaN(py)) continue;
#endif
                    float yaw = (spawned * 53f) % 360f;
                    GameObject go = UnityEngine.Object.Instantiate(pilePrefab, candidate, Quaternion.Euler(0f, yaw, 0f));
                    if (creatorUid != 0L)
                    {
                        if (go.TryGetComponent(out ZNetView pnv) && pnv.IsValid())
                            pnv.GetZDO().Set(ZDOVars.s_creator, creatorUid);
#if !ROADS_TESTS
                        if (go.TryGetComponent(out Piece spawnedPile))
                            spawnedPile.m_creator = creatorUid;
#endif
                    }
                    spawned++;
                    placedPiles++;
                    placed = true;
                    break;
                }
                if (!placed) break;
            }
            int unplacedPiles = actualPiles - placedPiles;
            if (unplacedPiles > 0)
                PlayerRoadFunding.AddTo(chest, kv.Key, unplacedPiles * req.m_amount);
        }
        return spawned;
    }

    internal static bool IsYard(ZDO zdo) => zdo.GetPrefab() == PrefabHash;

    /// <summary>Any object of the world is gone (ZDOMan.m_onZDODestroyed): the server forgets a yard only when BOTH its token and position match, returning its former record if known.</summary>
    internal static PlayerRoadYardRecord? Gone(ZDO zdo)
    {
        if (!IsYard(zdo) || !RoadLifecycleManager.HoldsTheNetwork) return null;
        s_settling.Remove(zdo.m_uid);
        string token = zdo.GetString(TokenHash, string.Empty);
        Vector3 pos = zdo.GetPosition();
        PlayerRoadYardRecord? record = PlayerRoadLedger.YardOf(token, pos);
        if (record != null) PlayerRoadLedger.ForgetYard(token, pos);
        return record;
    }

    // ---- The chest ----

    /// <summary>What of a <paramref name="chest"/> is more than <paramref name="needed"/>, by material, or no such material at all: how much of each item, the last put in first.</summary>
    internal static List<(ItemDrop.ItemData item, int over)> Excess(IReadOnlyDictionary<string, int> needed, Inventory chest)
    {
        var room = needed.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var over = new List<(ItemDrop.ItemData item, int over)>();
        foreach (ItemDrop.ItemData item in chest.GetAllItems())
        {
            string? material = room.Keys.FirstOrDefault(name => PlayerRoadFunding.MatchesPrefab(item, name));
            int kept = material == null ? 0 : Math.Min(room[material], item.m_stack);
            if (material != null) room[material] -= kept;
            if (item.m_stack > kept) over.Add((item, item.m_stack - kept));
        }
        return over;
    }

    /// <summary>The server sets a yard's price, and its chest's size by it: a slot for each stack of the materials and two to spare, in rows of eight
    /// as the game's largest chest. Never smaller than it was: something may lie there.</summary>
    internal static void SetPrice(ZDO zdo, IReadOnlyDictionary<string, int> bill)
    {
        zdo.Set(RequiredHash, Encode(bill));
        zdo.Set(RowsHash, Math.Max(RoadSuppliesLayout.ChestRows(bill, PlayerRoadFunding.StackSize), zdo.GetInt(RowsHash, 0)));
    }

    /// <summary>Non-empty refusal reason stamped on a yard whose route failed validation and replanning.</summary>
    internal static string InvalidReason(ZDO zdo) => zdo.GetString(InvalidReasonHash, string.Empty);

    /// <summary>True when <paramref name="zdo"/> is currently owned by another connected modded peer.</summary>
    internal static bool IsOwnedByAnotherLivePeer(ZDO zdo)
    {
        long owner = zdo.GetOwner(), self = ZDOMan.GetSessionID();
        return owner != self && owner != 0L && World.IsPeer(owner);
    }

    /// <summary>Sends <paramref name="zdo"/> once to <paramref name="preferredPeer"/> when connected, and on a headless dedicated server releases or transfers ownership so client RPCs are never stranded.</summary>
    internal static void ReleaseIfHeadless(ZDO zdo, long preferredPeer = 0L)
    {
#if !ROADS_TESTS
        if (ZDOMan.instance == null) return;
        long self = ZDOMan.GetSessionID();
        bool hasPeer = preferredPeer != 0L && preferredPeer != self && World.IsPeer(preferredPeer);
        if (hasPeer)
            ZDOMan.instance.ForceSendZDO(preferredPeer, zdo.m_uid);
        if (ZNet.instance == null || !ZNet.instance.IsDedicated()) return;
        if (hasPeer)
            zdo.SetOwner(preferredPeer);
        else if (zdo.GetOwner() == self)
            zdo.SetOwner(0L);
#endif
    }

    /// <summary>
    /// Safely mutates a standing yard's ZDO metadata on the server without stealing ownership while a remote player
    /// has the supply boxes open (which would drop their <c>Container.Save()</c> calls). Returns <c>false</c> if
    /// deferred because a remote player currently has the container open.
    /// </summary>
    internal static bool MutateMetadata(ZDO zdo, float now, Action<ZDO> mutate, long handBackToPeer = 0L, Action? onDone = null)
    {
        long owner = zdo.GetOwner(), self = ZDOMan.GetSessionID();
        if (IsOwnedByAnotherLivePeer(zdo) && zdo.GetInt(ZDOVars.s_inUse, 0) != 0)
        {
            onDone?.Invoke();
            return false;
        }
        Take(zdo, now, taken =>
        {
            try
            {
                if (taken == null || IsSettling(taken.m_uid)) return;
                mutate(taken);
                long targetPeer = handBackToPeer != 0L ? handBackToPeer : (owner != self ? owner : 0L);
                ReleaseIfHeadless(taken, targetPeer);
            }
            finally
            {
                onDone?.Invoke();
            }
        });
        return true;
    }

    /// <summary>Marks a yard as unbuildable, stripping its route ropes/posts while keeping the yard and its materials intact for Hammer teardown.</summary>
    internal static void MarkInvalid(ZDO zdo, string reason)
    {
        if (!zdo.IsOwner()) zdo.SetOwner(ZDOMan.GetSessionID());
        zdo.Set(DotsHash, Array.Empty<byte>());
        zdo.Set(InvalidReasonHash, string.IsNullOrWhiteSpace(reason) ? "The way is blocked." : reason.Trim());
        zdo.Set(RouteRevHash, zdo.GetInt(RouteRevHash, 0) + 1);
    }

    /// <summary>
    /// Handles a server yard-validate request when the yard stands inside a foreign ward: if the ward also blocks the yard's own creator,
    /// invalidates the yard (clearing ropes/dots and stamping <see cref="RoadExtensionMessages.YardBlockedByWard"/>) and notifies via
    /// <paramref name="notify"/>; if the ward only blocks a non-creator peer, notifies them without invalidating the owner's yard.
    /// Returns <c>true</c> when blocked by a foreign ward for <paramref name="requesterCreatorUid"/> (handled), <c>false</c> to proceed normally.
    /// </summary>
    internal static bool TryHandleWardBlockedValidate(
        ZDO zdo,
        long requesterCreatorUid,
        float now,
        Func<Vector2, long, bool> isBlockedByForeignWard,
        Action<string> notify,
        long handBackToPeer = 0L,
        Action? onDone = null)
    {
        Vector3 yardPos = zdo.GetPosition();
        Vector2 yardPos2D = new(yardPos.x, yardPos.z);
        if (!isBlockedByForeignWard(yardPos2D, requesterCreatorUid))
            return false;

        PlayerRoadYardRecord? record = PlayerRoadLedger.YardOf(zdo.GetString(TokenHash, string.Empty), yardPos);
        if (record == null || !isBlockedByForeignWard(yardPos2D, record.CreatorUid))
        {
            notify(RoadExtensionMessages.YardBlockedByWard);
            onDone?.Invoke();
            return true;
        }

        if (IsSettling(zdo.m_uid) || !string.IsNullOrEmpty(InvalidReason(zdo)))
        {
            onDone?.Invoke();
            return true;
        }

        MutateMetadata(zdo, now,
            ownedZdo =>
            {
                MarkInvalid(ownedZdo, RoadExtensionMessages.YardBlockedByWard);
                notify(RoadExtensionMessages.YardInvalidNotice(RoadExtensionMessages.YardBlockedByWard));
            },
            handBackToPeer,
            onDone: onDone);
        return true;
    }

    /// <summary>Updates a yard with a freshly verified replanned route, updating the server's authoritative ledger copy as well as ZDO preview ropes/bill (never shrinking cart rows).</summary>
    internal static void ApplyReplannedRoute(ZDO zdo, PlayerRoadCommitRequest updatedReq, PlayerRoadVerificationResult verified)
    {
        if (verified.Cost == null) return;
        if (!zdo.IsOwner()) zdo.SetOwner(ZDOMan.GetSessionID());
        byte[] reqBytes = updatedReq.Serialize();
        PlayerRoadLedger.UpdateYardRoute(zdo.GetString(TokenHash, string.Empty), zdo.GetPosition(), reqBytes);
        zdo.Set(ReqBytesHash, reqBytes);
        if (verified.Dots != null) zdo.Set(DotsHash, RouteDots.Write(verified.Dots));
        var reqDict = verified.Cost.Items.ToDictionary(i => i.PrefabName, i => i.Count, StringComparer.Ordinal);
        SetPrice(zdo, reqDict);
        zdo.Set(InvalidReasonHash, string.Empty);
        zdo.Set(RouteRevHash, zdo.GetInt(RouteRevHash, 0) + 1);
    }

    /// <summary>The chest's rows, the same for every game, at least one.</summary>
    internal static int RowsOf(ZDO zdo) => Math.Max(1, zdo.GetInt(RowsHash, 0));

    /// <summary>Makes a loaded yard's chest as large as the server says, whatever size another mod gave it: before the game reads its contents, as
    /// it drops what lies past the last column, and again while it stands. Rows with something in them stay.</summary>
    internal static void Size(ZDO zdo, Container chest)
    {
        (chest.m_width, chest.m_height) = (RoadSuppliesLayout.ChestColumns, RowsOf(zdo));
        if (chest.GetInventory() is not { } inventory) return;
        int rows = chest.m_height;
        foreach (ItemDrop.ItemData item in inventory.GetAllItems()) rows = Math.Max(rows, item.m_gridPos.y + 1);
        (inventory.m_width, inventory.m_height) = (chest.m_width, rows);
    }

    internal static string Encode(IEnumerable<KeyValuePair<string, int>> counts) =>
        string.Join(",", counts.Where(kv => kv.Value > 0).Select(kv => string.Format(CultureInfo.InvariantCulture, "{0}:{1}", kv.Key, kv.Value)));

    internal static Dictionary<string, int> Decode(string? raw)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        PlayerRoadCost.MergeExtraCostSpec(raw, counts);
        return counts;
    }

    private static Container? Loaded(ZDO zdo) =>
        ZNetScene.instance != null && ZNetScene.instance.FindInstance(zdo) is { } view && view != null ? view.GetComponentInChildren<Container>() : null;

    /// <summary>What a yard's chest holds, once it is this game's (<see cref="Take"/>): the loaded chest brought up to its ZDO, which it is only once a
    /// second by itself, else what the ZDO keeps (a yard outside the zones this game has loaded, as nearly every one is on a dedicated server). Null
    /// where it cannot be read.</summary>
    private static Inventory? Read(ZDO zdo)
    {
        if (Loaded(zdo) is { } chest && chest.GetInventory() is { } inventory)
        {
            Size(zdo, chest);
            chest.Load();
            return inventory;
        }
        var kept = new Inventory("Road Supplies", null, RoadSuppliesLayout.ChestColumns, RowsOf(zdo));
        if (zdo.GetByteArray(ZDOVars.s_items, null) is not { Length: > 0 } items) return kept;
        try
        {
            kept.Load(new ZPackage(items));
            return kept;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[RoadSupplies] Could not read the chest of yard {zdo.m_uid}: {ex.Message}");
            return null;
        }
    }

    private static void Keep(ZDO zdo, Inventory inventory)
    {
        if (Loaded(zdo) is { } chest) { chest.Save(); return; }
        var package = new ZPackage();
        inventory.Save(package);
        zdo.Set(ZDOVars.s_items, package.GetArray());
    }

    /// <summary>A yard's object says what its <paramref name="chest"/> holds of what its road needs, where this game owns it and the road is not being built.</summary>
    internal static void KeepProgress(ZDO zdo, Inventory? chest, IReadOnlyDictionary<string, int>? cachedRequired = null)
    {
        if (chest == null || !zdo.IsOwner() || IsSettling(zdo.m_uid)) return;
        IReadOnlyDictionary<string, int> required = cachedRequired ?? Decode(zdo.GetString(RequiredHash, string.Empty));
        if (required.Count == 0) return;
        string holds = Encode(required.Keys.Select(material => new KeyValuePair<string, int>(material, PlayerRoadFunding.CountInInventory(chest, material))));
        if (zdo.GetString(DepositedHash, string.Empty) != holds) zdo.Set(DepositedHash, holds);
    }

    /// <summary>A chest its owner does not have open is not in use, whatever its object says: a player who left the game with it open was its owner then. The game itself says so
    /// again only once something else of the chest changes.</summary>
    internal static void EndUseLeft(ZDO zdo, Container chest)
    {
        if (zdo.IsOwner() && !chest.IsInUse() && zdo.GetInt(ZDOVars.s_inUse) != 0) zdo.Set(ZDOVars.s_inUse, 0);
    }

    /// <summary>Applies chest items and deposited progress received directly from the previous owner's handoff RPC onto <paramref name="zdo"/> before <see cref="Container.Load"/> runs.</summary>
    internal static void ApplySyncedChest(ZDO zdo, byte[]? items, string? deposited)
    {
        zdo.Set(ZDOVars.s_items, items ?? Array.Empty<byte>());
        zdo.Set(DepositedHash, deposited ?? string.Empty);
    }

    /// <summary>What of a road's <paramref name="price"/> a chest that <paramref name="holds"/> so much still lacks, in the player's words.</summary>
    internal static string StillNeeds(IReadOnlyDictionary<string, int> price, IReadOnlyDictionary<string, int> holds) =>
        "Still needs " + string.Join(", ", price.Select(kv => (kv.Key, lacks: kv.Value - (holds.TryGetValue(kv.Key, out int held) ? held : 0))).Where(m => m.lacks > 0)
            .Select(m => string.Format(CultureInfo.InvariantCulture, "{0} {1}", m.lacks, PlayerRoadCost.DisplayNameFor(m.Key))));

    private static bool Holds(Inventory? chest, Dictionary<string, int> bill) =>
        chest != null && PlayerRoadYardLedger.IsFullyFunded(bill, bill.ToDictionary(kv => kv.Key, kv => PlayerRoadFunding.CountInInventory(chest, kv.Key)));

    /// <summary>Has a yard's chest handed over to the server, and goes on: at once where nobody else owns it, else once its owner has let go of it, all
    /// they did with it before included. Told once: null where the yard is gone meanwhile, its owner does not answer, or it could not be handed over.</summary>
    internal static void Take(ZDO zdo, float now, Action<ZDO?> then)
    {
        var asked = new Asked { Yard = zdo.m_uid, Then = then, Until = now + HandOverSeconds, AskAt = now };
        s_asked.Add(asked);
        GoOn(asked, now);
    }

    /// <summary>Called each frame by the server.</summary>
    internal static void Tick(float now)
    {
        if (s_asked.Count > 0)
        {
            s_askedScratch.Clear();
            s_askedScratch.AddRange(s_asked);
            for (int i = 0; i < s_askedScratch.Count; i++)
                GoOn(s_askedScratch[i], now);
            s_askedScratch.Clear();
        }
        ForgetTheGone();
    }

    /// <summary>A chest asked for goes its way: once it is here, or will not be, whoever asked is told and it is asked for no more, whatever they do then.</summary>
    private static void GoOn(Asked asked, float now)
    {
        ZDO? taken = null;
        try { if (!IsDecided(asked, now, out taken)) return; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Said("The chest of yard " + asked.Yard + " could not be handed over", ex); }
        s_asked.Remove(asked);
        asked.Then(taken);
    }

    private static void Said(string what, Exception ex) => ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[RoadSupplies] {what}: {ex}");

    private static bool IsDecided(Asked asked, float now, out ZDO? taken)
    {
        taken = null;
        if (Find(asked.Yard) is not { } zdo) return true;
        if (IsOwnedByAnotherLivePeer(zdo))
        {
            if (now >= asked.Until) return true;
            if (now < asked.AskAt) return false;
            asked.AskAt = now + AskEverySeconds;
            World.AskFor(zdo, zdo.GetOwner());
            return false;
        }
        zdo.SetOwner(ZDOMan.GetSessionID());
        World.Close(zdo);
        taken = zdo;
        return true;
    }

    /// <summary>The chest's owner hands it over to the server, asked to: its window is closed, so that what its player did is saved, and the server is its owner from
    /// then on, as the game hands a chest to whoever opens it (Container.RPC_RequestOpen). What it holds is said last, for who looks at the yard's road.</summary>
    internal static void HandOver(ZDO zdo, long server)
    {
        if (!zdo.IsOwner() || !IsYard(zdo)) return;
        World.Close(zdo);
        KeepProgress(zdo, Read(zdo));
        zdo.SetOwner(server);
        ZDOMan.instance.ForceSendZDO(server, zdo.m_uid);
    }

    // ---- Built ----

    /// <summary>Whether a yard's road is being verified and built right now on this server (in-memory only, as vanilla's Incinerator.isInUse).</summary>
    internal static bool IsSettling(ZDOID id) => s_settling.Contains(id);

    /// <summary>
    /// Builds the road of a yard from what its chest holds: takes ownership of the chest and checks deposits BEFORE running
    /// verification or pausing background islands, builds strictly from the server's ledger copy of the verified route
    /// (<see cref="PlayerRoadYardRecord.RouteBytes"/>, never untrusted ZDO bytes), and pays synchronously in the commit frame.
    /// </summary>
    internal static void Build(ZDO yard, Func<float> now, Commit commit, Action<string> notify, Action<string, PlayerRoadYardRecord?> refused, Action<PlayerRoadCommitResponse, PlayerRoadYardRecord> built,
        bool free = false, long preferredPeer = 0L) =>
        Build(yard, now, commit, notify, (why, rec, _) => refused(why, rec), built, free, preferredPeer);

    internal static void Build(ZDO yard, Func<float> now, Commit commit, Action<string> notify, Action<string, PlayerRoadYardRecord?, RoadExtensionRefusalCode> refused, Action<PlayerRoadCommitResponse, PlayerRoadYardRecord> built,
        bool free = false, long preferredPeer = 0L)
    {
        ZDOID id = yard.m_uid;
        if (s_settling.Contains(id)) { refused(LaidAlready, null, RoadExtensionRefusalCode.ServerBusy); return; }
        if ((IsOwnedByAnotherLivePeer(yard) && yard.GetInt(ZDOVars.s_inUse, 0) != 0)
            || Loaded(yard)?.IsInUse() == true)
        {
            refused("$msg_inuse", null, RoadExtensionRefusalCode.ServerBusy);
            return;
        }
        if (PlayerRoadLedger.YardOf(yard.GetString(TokenHash, string.Empty), yard.GetPosition()) is not { } record)
        {
            refused("The server does not know who placed these Road Supplies. Tear them down to get their materials back.", null, RoadExtensionRefusalCode.None);
            return;
        }
        PlayerRoadCommitRequest route;
        try
        {
            byte[] ledgerRoute = record.RouteBytes ?? Array.Empty<byte>();
            if (ledgerRoute.Length == 0)
                throw new InvalidOperationException("No verified route recorded in server ledger.");
            route = PlayerRoadCommitRequest.Deserialize(ledgerRoute, record.CreatorId, 0L);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[RoadSupplies] Yard {id} has no readable ledger route: {ex.Message}");
            refused("This route cannot be read. Tear down Road Supplies to get their materials back.", record, RoadExtensionRefusalCode.None);
            return;
        }

        s_settling.Add(id);
        bool ended = false;
        long previousOwner = yard.GetOwner();
        long handBackPeer = preferredPeer != 0L ? preferredPeer : (previousOwner != ZDOMan.GetSessionID() ? previousOwner : 0L);
        // The one end: the yard is let go of before anyone is told.
        void End(Action clear, Action tell)
        {
            if (ended) return;
            ended = true;
            s_settling.Remove(id);
            try { clear(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Said($"Yard {id} could not be cleared after its road was asked for", ex); }
            try { tell(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Said($"How the road of yard {id} ended could not be told", ex); }
        }
        void Refuse(string why, RoadExtensionRefusalCode code = RoadExtensionRefusalCode.None) => End(() =>
        {
            if (Find(id) is { } standing) ReleaseIfHeadless(standing, handBackPeer);
        }, () => refused(why, record, code));

        // Why a chest asked for did not come.
        string NotCome() => Find(id) == null ? YardGone : ChestBusy;
        Inventory? chest = null;
        var bill = new Dictionary<string, int>(StringComparer.Ordinal);

        void ChargeOwned(ZDO live, PlayerRoadCostBreakdown cost, Action<string?> paid)
        {
            if (Loaded(live)?.IsInUse() == true) { paid("$msg_inuse"); return; }
            try
            {
                chest = Read(live);
                if (chest == null) { paid(ChestBusy); return; }
                if (Holds(chest, bill)) { paid(null); return; }
                SetPrice(live, bill);
                paid(RoadExtensionMessages.InsufficientMaterials(cost.FormatSummary()).Message);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Said($"The chest of yard {id} could not be counted", ex);
                paid(ChestBusy);
            }
        }

        // Payment check at commit time: synchronous when the server still holds ownership or the ZDO is unowned/disconnected;
        // cleanly re-requests handover if another live peer picked up ownership while verification waited in the queue.
        void Pays(PlayerRoadCostBreakdown cost, Action<string?> paid)
        {
            if (!free) bill = cost.Items.ToDictionary(i => i.PrefabName, i => i.Count, StringComparer.Ordinal);
            if (Find(id) is not { } live) { paid(YardGone); return; }
            if (live.IsOwner())
            {
                ChargeOwned(live, cost, paid);
                return;
            }
            if (IsOwnedByAnotherLivePeer(live))
            {
                if (live.GetInt(ZDOVars.s_inUse, 0) != 0)
                {
                    paid("$msg_inuse");
                    return;
                }
                Take(live, now(), taken =>
                {
                    if (taken == null) { paid(NotCome()); return; }
                    if (!taken.IsOwner()) { paid(ChestBusy); return; }
                    ChargeOwned(taken, cost, paid);
                });
                return;
            }
            // Unowned (0) or previous owner disconnected: reclaim synchronously without waiting.
            live.SetOwner(ZDOMan.GetSessionID());
            World.Close(live);
            ChargeOwned(live, cost, paid);
        }

        // Complete chest handover and deposit pre-check BEFORE verification and BEFORE holding islands/ManualRoads.Busy.
        Take(yard, now(), taken =>
        {
            if (taken == null)
            {
                Refuse(NotCome());
                return;
            }
            try
            {
                chest = Read(taken);
                if (chest == null) { Refuse(ChestBusy); return; }
                if (!free)
                {
                    Dictionary<string, int> stampedBill = Decode(taken.GetString(RequiredHash, string.Empty));
                    if (stampedBill.Count > 0 && !Holds(chest, stampedBill))
                    {
                        Refuse(NeedsMore, RoadExtensionRefusalCode.InsufficientMaterials);
                        return;
                    }
                }
                notify("Measuring the ground and laying the road...");
                commit(new PlayerRoadCommitRequest
                {
                    PlayerId = record.CreatorId,
                    NetworkVersion = RoadSpatialGrid.RoadNetworkVersion,
                    Mode = route.Mode,
                    AnchorPoint = route.AnchorPoint,
                    GuideMarks = route.GuideMarks,
                    CoarsePath = route.CoarsePath,
                    StairSteps = route.StairSteps,
                    UseConstructionYard = false,
                    BuildDots = true,
                    ConfirmOwnZones = true,
                }, record.CreatorUid, Pays, response =>
                {
                    if (!response.Accepted)
                    {
                        Refuse(Find(id) == null ? $"The road could not be built. {response.Message}" : $"The road could not be built. {response.Message} The materials are still in the yard.", response.RefusalCode);
                        return;
                    }
                    // The road stands, paid for in this frame (Pays): the yard goes, whatever becomes of its leftovers.
                    End(() =>
                    {
                        try { if (chest != null && Find(id) is { } paid) PayAndDropTheRest(paid, chest, bill, route.CoarsePath); }
                        finally { if (Find(id) is { } done) Destroy(done); }
                    }, () => built(response, record));
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Said($"The road of yard {id} failed", ex);
                Refuse(WentWrong);
            }
        });
    }

    private static void PayAndDropTheRest(ZDO zdo, Inventory chest, Dictionary<string, int> bill, IReadOnlyList<Vector2> road)
    {
        foreach (var kv in bill) PlayerRoadFunding.RemoveFromInventory(chest, kv.Key, kv.Value);
        // As high as the yard: the game lifts what lies under the ground onto it.
        // The yard's own WoodToBuild is consumed into the built road (and recorded in PaidMaterials for undo).
        // Convert full leftover stacks into real vanilla material piles beside the road, dropping any smaller remainders.
        Vector3 yard = zdo.GetPosition();
        Vector2 at = PlayerRoadPolicy.BesideRoad(new Vector2(yard.x, yard.z), road);
        Vector3 dropCenter = new(at.x, yard.y, at.y);
        SpawnMaterialPiles(dropCenter, chest, zdo.GetLong(ZDOVars.s_creator, 0L));
        var left = new List<ItemDrop.ItemData>(chest.GetAllItems());
        chest.RemoveAll();
        Keep(zdo, chest);
        PlayerRoadFunding.DropAll(dropCenter, left);
    }

    /// <summary>Inputs for the single <see cref="Spawn"/> path shared by initial placement and undo restoration.</summary>
    internal sealed class SpawnArgs
    {
        internal string CreatorId = string.Empty;
        internal long CreatorUid;
        internal Vector2 Position;
        internal float Yaw;
        internal byte[] RouteBytes = Array.Empty<byte>();
        internal byte[] DotsBytes = Array.Empty<byte>();
        internal Dictionary<string, int> Bill = new(StringComparer.Ordinal);
        internal bool PreloadBillIntoChest;
        internal bool UseGroundBeforeRoads;
        internal long PreferredPeerUid;
        internal Func<Vector2, long, string?>? CheckBlocked;
    }

    /// <summary>
    /// Single authoritative yard spawn path used by both <see cref="RoadSuppliesSite.TryFinalizePlacedYard"/> and
    /// <see cref="TryRestoreYardFromUndo"/>: enforces chest-row cap, one yard per player, <see cref="MinYardSeparation"/> m
    /// yard spacing, foreign build/ward checks, dry-ground water check, server ledger route registration, and optional chest preloading.
    /// </summary>
    internal static bool Spawn(SpawnArgs args, out ZDO? spawnedZdo, out string message)
    {
        spawnedZdo = null;
        message = string.Empty;
        if (ZDOMan.instance == null || ZNetScene.instance == null)
        {
            message = "The world is not ready yet. Try again in a moment.";
            return false;
        }
        if (RoadSuppliesLayout.ChestRows(args.Bill, PlayerRoadFunding.StackSize) > RoadSuppliesLayout.MostChestRows)
        {
            message = RoadSuppliesLayout.TooMuchForAYard;
            return false;
        }
        if (PlayerRoadLedger.YardOfPlayer(args.CreatorId, args.CreatorUid) is { } standing)
        {
            string where = RoadExtensionMessages.WherePhrase(args.Position, new Vector2(standing.X, standing.Z), out _, out _, out _, capAtBeam: false);
            message = $"You already have Road Supplies {where}. {HowToGiveUp}";
            return false;
        }
        foreach (PlayerRoadYardRecord other in PlayerRoadLedger.Yards())
        {
            float dx = other.X - args.Position.x, dz = other.Z - args.Position.y;
            if (dx * dx + dz * dz < MinYardSeparation * MinYardSeparation)
            {
                message = "Other Road Supplies already stand right here.";
                return false;
            }
        }
        if (args.CheckBlocked?.Invoke(args.Position, args.CreatorUid) is { Length: > 0 } blocked)
        {
            message = blocked;
            return false;
        }

        GameObject? prefab = ZNetScene.instance.GetPrefab(PrefabName);
        if (prefab == null)
        {
            message = "Road Supplies cannot be set up. Is every mod up to date?";
            return false;
        }

        Func<float, float, float>? ground = null;
        float groundY;
        if (args.UseGroundBeforeRoads)
        {
            groundY = WorldGenerator.instance != null
                ? RoadNetworkGenerator.GroundBeforeRoads(args.Position.x, args.Position.y, WorldGenerator.instance)
#if !ROADS_TESTS
                : (ground = RoadSuppliesGround.Now())(args.Position.x, args.Position.y);
#else
                : RoadWater.ShallowLine + 1f;
#endif
        }
        else
        {
#if !ROADS_TESTS
            ground = RoadSuppliesGround.Now();
            groundY = ground(args.Position.x, args.Position.y);
#else
            groundY = WorldGenerator.instance != null
                ? RoadNetworkGenerator.GroundBeforeRoads(args.Position.x, args.Position.y, WorldGenerator.instance)
                : RoadWater.ShallowLine + 1f;
#endif
        }
        if (groundY <= RoadWater.ShallowLine)
        {
            message = "Road Supplies cannot be set up in water.";
            return false;
        }

        Vector3 pos = new(args.Position.x, groundY, args.Position.y);
        Quaternion rot = Quaternion.Euler(0f, args.Yaw, 0f);
#if !ROADS_TESTS
        RoadSuppliesLayout.ChooseCartPlacement(args.Position, args.Yaw, ground ?? RoadSuppliesGround.Now(), out Vector2 cartOff, out float cartYaw);
#else
        RoadSuppliesLayout.ChooseCartPlacement(args.Position, args.Yaw, ground, out Vector2 cartOff, out float cartYaw);
#endif

        GameObject go = UnityEngine.Object.Instantiate(prefab, pos, rot);
        ZNetView? nview = go.GetComponent<ZNetView>();
        if (nview == null || nview.GetZDO() == null)
        {
            UnityEngine.Object.Destroy(go);
            message = "Road Supplies cannot be set up here. Try again.";
            return false;
        }
        ZDO zdo = nview.GetZDO();
        zdo.SetOwner(ZDOMan.GetSessionID());
        zdo.SetPosition(pos);
        zdo.SetRotation(rot);
        if (args.RouteBytes.Length > 0) zdo.Set(ReqBytesHash, args.RouteBytes);
        if (args.DotsBytes.Length > 0) zdo.Set(DotsHash, args.DotsBytes);
        zdo.Set(RouteRevHash, 1);
        SetPrice(zdo, args.Bill);
        SetCartPose(zdo, cartOff, cartYaw);
        zdo.Set(TokenHash, PlayerRoadLedger.AddYard(args.CreatorId, args.CreatorUid, pos, args.RouteBytes));
        zdo.Set(DepositedHash, string.Empty);
        zdo.Set(CreatorIdHash, args.CreatorId);
        zdo.Set(ZDOVars.s_creator, args.CreatorUid);
#if !ROADS_TESTS
        if (go.TryGetComponent(out Piece spawnedPiece))
            spawnedPiece.m_creator = args.CreatorUid;
#endif
        zdo.Set(InvalidReasonHash, string.Empty);

        if (args.PreloadBillIntoChest)
        {
            Container? chest = go.GetComponentInChildren<Container>();
            if (chest != null && chest.GetInventory() is { } inv)
            {
                Size(zdo, chest);
                inv.RemoveAll();
                foreach (KeyValuePair<string, int> kv in args.Bill)
                {
                    int added = PlayerRoadFunding.AddTo(inv, kv.Key, kv.Value);
                    if (added < kv.Value)
                        PlayerRoadFunding.DropAtPosition(pos, kv.Key, kv.Value - added);
                }
                chest.Save();
                KeepProgress(zdo, inv);
            }
            else if (args.Bill.Count > 0)
            {
                var invFallback = new Inventory("Road Supplies", null, RoadSuppliesLayout.ChestColumns, RowsOf(zdo));
                foreach (KeyValuePair<string, int> kv in args.Bill)
                {
                    int added = PlayerRoadFunding.AddTo(invFallback, kv.Key, kv.Value);
                    if (added < kv.Value)
                        PlayerRoadFunding.DropAtPosition(pos, kv.Key, kv.Value - added);
                }
                Keep(zdo, invFallback);
                KeepProgress(zdo, invFallback);
            }
        }

#if !ROADS_TESTS
        if (go.TryGetComponent(out RoadSuppliesComponent yardComp))
            yardComp.RefreshYardVisuals(force: true);
        if (!args.PreloadBillIntoChest)
            RoadSuppliesSite.PlayWoodPlaceEffect(pos, rot);
        RoadSuppliesSite.InvalidateActivePlayerYardCache();
#endif
        ReleaseIfHeadless(zdo, args.PreferredPeerUid);
        spawnedZdo = zdo;
        return true;
    }

    /// <summary>
    /// Re-spawns Road Supplies from a committed road's <see cref="PlayerRoadUndoSnapshot"/> through <see cref="Spawn"/>:
    /// enforces water, yard spacing, chest-row cap, and foreign build/ward checks (returning <c>false</c> so the caller
    /// falls back cleanly to refunding materials if the old spot is now blocked).
    /// </summary>
    internal static bool TryRestoreYardFromUndo(PlayerExtensionRecord rec, out ZDO? restoredZdo, long notifyPeerUid = 0L, Func<Vector2, long, string?>? checkBlocked = null)
    {
        restoredZdo = null;
        if (rec.UndoSnapshot is not { HasYard: true } snap) return false;
        return Spawn(new SpawnArgs
        {
            CreatorId = rec.CreatorId,
            CreatorUid = snap.YardCreatorUid,
            Position = new Vector2(snap.YardX, snap.YardZ),
            Yaw = snap.YardYaw,
            RouteBytes = snap.YardReqBytes ?? Array.Empty<byte>(),
            DotsBytes = snap.YardDotsBytes ?? Array.Empty<byte>(),
            Bill = Decode(snap.YardCartMaterials),
            PreloadBillIntoChest = true,
            UseGroundBeforeRoads = true,
            PreferredPeerUid = notifyPeerUid,
            CheckBlocked = checkBlocked,
        }, out restoredZdo, out _);
    }

    internal static void Destroy(ZDO zdo)
    {
        // Only its owner removes a ZDO.
        zdo.SetOwner(ZDOMan.GetSessionID());
        if (ZNetScene.instance != null && ZNetScene.instance.FindInstance(zdo) is { } view && view != null) ZNetScene.instance.Destroy(view.gameObject);
        else ZDOMan.instance.DestroyZDO(zdo);
    }
}

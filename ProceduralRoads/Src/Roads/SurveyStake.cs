using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A survey stake or a post of the rope between them that the player can look at, as the game has it for its own things: a stake they placed, one of the staked road's
/// two ends, a post, or any of these of a Construction Yard's road. It says how the road stands (<see cref="StakeSays"/>); used, it builds the staked road where that costs
/// nothing (<see cref="PlayerRoadClientPlanner.BuildFromStake"/>) or says why it cannot yet, and does nothing else. The stakes
/// themselves are <see cref="PlayerRoadPreview"/>'s, the posts <see cref="RopePosts"/>'.
/// </summary>
public sealed class SurveyStake : MonoBehaviour, Hoverable, Interactable
{
    /// <summary>A stake at the road's far end or where it leaves the network, which the player did not place, and a post of the rope.</summary>
    internal const int RoadEnd = -1, RopePost = -2, RoadStart = -3;

    /// <summary>How high a stake is to look at.</summary>
    internal const float High = 2.7f;
    /// <summary>How much further than it looks a stake or post is met, metres.</summary>
    private const float Margin = 0.05f;
    private const float HoverOffset = 0.4f;

    private static readonly List<SurveyStake> s_shown = new();
    private static readonly RaycastHit[] s_raycastHits = new RaycastHit[16];
    private float _thick, _high;
    private bool _ofYard, _speaks;

    /// <summary>The stake's number from 0 among those the player placed, or <see cref="RoadEnd"/>, <see cref="RoadStart"/> or <see cref="RopePost"/>.</summary>
    internal int Number { get; private set; } = RoadEnd;
    /// <summary>Whether the player placed it.</summary>
    internal bool IsPlaced => Number >= 0;
    /// <summary>Whether it stands on the road the player surveys, not on a Construction Yard's.</summary>
    internal bool IsSurveyed => !_ofYard;

    /// <summary>Makes <paramref name="marker"/>, a stake or a post as it is shown, one to be looked at and used, as thick from its middle and as high as it looks. It has nothing
    /// the game's own rays or bodies meet (<see cref="Aimed"/>).</summary>
    internal static SurveyStake AddTo(GameObject marker, float thick, float high)
    {
        var made = marker.AddComponent<SurveyStake>();
        (made._thick, made._high) = (thick + Margin, high);
        return made;
    }

    private void OnEnable() => s_shown.Add(this);
    private void OnDisable() => s_shown.Remove(this);

    /// <summary>What it stands for this frame. <paramref name="used"/>: whether there is a road for it to speak of, one staked or a yard's.</summary>
    internal void Is(int number, bool ofYard, bool used)
    {
        Number = number;
        _ofYard = ofYard;
        _speaks = used;
    }

    /// <summary>From how far a player's eyes the game lets them use it, metres.</summary>
    internal static float ReachOf(Player player) => player.m_maxInteractDistance + HoverOffset;

    /// <summary>The stake or post the player looks at within their reach, before them and with nothing solid in between; null for none. Whether something else there goes before
    /// it is the caller's.</summary>
    internal static SurveyStake? Aimed(Player player)
    {
        if (GameCamera.instance == null || s_shown.Count == 0) return null;
        Transform camera = GameCamera.instance.transform;
        (Vector3 from, Vector3 way, Vector3 eye) = (camera.position, camera.forward, player.m_eye.position);
        SurveyStake? met = null;
        float least = float.PositiveInfinity;
        foreach (SurveyStake stake in s_shown)
        {
            if (!stake._speaks || StakeAim.Meets(from, way, stake.transform.position, stake._thick, stake._high) is not float along || along >= least) continue;
            Vector3 off = from + way * along - eye;
            if (off.magnitude < ReachOf(player) && Vector3.Dot(off, way) > 0f) (met, least) = (stake, along);
        }
        if (met == null) return null;
        int hitCount = Physics.RaycastNonAlloc(from, way, s_raycastHits, least, player.m_interactMask);
        for (int i = 0; i < hitCount; i++)
        {
            Collider? col = s_raycastHits[i].collider;
            if (col != null && (col.attachedRigidbody == null || col.attachedRigidbody.gameObject != player.gameObject)) return null;
        }
        return met;
    }

    /// <summary>The stake or post of the road surveyed the player looks at; null for none.</summary>
    internal static SurveyStake? LookedAt(Player? player) =>
        player != null && player.GetHoverObject() is { } hovered && hovered != null && hovered.TryGetComponent(out SurveyStake stake) && stake.IsSurveyed ? stake : null;

    /// <summary>How long a post is looked at before the road is shown as it is staked: the crosshair crosses the rope on its way over the ground.</summary>
    private const float LooksOver = 0.5f;
    private static (Vector3 at, float since)? s_looks;

    internal static void Reset() => s_looks = null;

    /// <summary>The player looks at <paramref name="stake"/> this frame, or at none.</summary>
    internal static void Looks(SurveyStake? stake)
    {
        if (stake == null) s_looks = null;
        else if (s_looks is not var (at, _) || at != stake.transform.position) s_looks = (stake.transform.position, Time.unscaledTime);
    }

    /// <summary>Whether the player looks the staked road over: at a stake they placed, or for a moment at a post of its rope or at one of its ends.</summary>
    internal static bool IsLookedOver(Player player) =>
        LookedAt(player) is { } stake && (stake.IsPlaced || s_looks is var (_, since) && Time.unscaledTime - since >= LooksOver);

    public string GetHoverName() => "Survey Stake";
    public float GetHoverOffset() => HoverOffset;

    public string GetHoverText()
    {
        Player? player = Player.m_localPlayer;
        if (player == null) return string.Empty;
        string text = Says(player).Text;
        return Localization.instance != null ? Localization.instance.Localize(text) : text;
    }

    /// <summary>Whether this is the last placed stake on the currently surveyed road.</summary>
    internal bool IsLastPlacedStake => IsSurveyed && IsPlaced && PlayerRoadClientPlanner.Marks.Count > 0 && Number == PlayerRoadClientPlanner.Marks.Count - 1;

    /// <summary>Whether using this stake triggers building (Free Build on any stake, or buying the slim crane &amp; supply boxes at the last stake).</summary>
    internal bool IsUsedToBuild(Player player) => IsSurveyed && (!HoeRoadSurveyor.RequiresConstructionYard(player) || IsLastPlacedStake);

    /// <summary>Whether the game's other use of it takes the whole plan away: on any stake or rope post of the surveyed road.</summary>
    internal bool RemovesAll => IsSurveyed && PlayerRoadClientPlanner.Marks.Count > 0 && !PlayerRoadClientPlanner.IsLocked;

    private StakeSays Says(Player player)
    {
        if (_ofYard)
        {
            string progress = RoadSuppliesComponent.ShownProgress(player, out bool ready);
            return new StakeSays
            {
                OfYard = true,
                Materials = PlayerRoadClientPlanner.WrapCenterMessage(progress) + StakeSays.Hint(ready ? "To build it, use the Road Crane" : "To build it, fill Road Supplies")
                    + (HoeRoadSurveyor.RemovesYard(player) ? StakeSays.Hint("Tear down Road Supplies with a Hoe or Hammer to cancel") : string.Empty),
            };
        }
        string? wait = PlayerRoadClientPlanner.WhyNotReady(out bool refused);
        bool yard = HoeRoadSurveyor.RequiresConstructionYard(player), removes = HoeRoadSurveyor.RemovesStakes(player);
        bool isLast = IsLastPlacedStake;
        int woodCost = yard ? PlayerRoadClientPlanner.SiteWoodCost(player) : 0;
        string? siteBlock = null;
        if (isLast && wait == null)
        {
            if (yard)
                siteBlock = PlayerRoadClientPlanner.WhyCannotBuySlimSite(player, transform.position, out woodCost);
            else if (!HoeRoadSurveyor.HasRequiredCraftingStationAt(transform.position, player))
                siteBlock = RoadExtensionMessages.CraftingStationRequired().Message;
        }
        StakeRemoval removal = PlayerRoadClientPlanner.RemovalAt(Number);
        // The other use takes the whole plan with bare hands, so that is not also said of a tool; nor twice where both do the same.
        bool wholePlan = removal == StakeRemoval.Plan || PlayerRoadClientPlanner.Marks.Count == 1 && IsPlaced;
        return new StakeSays
        {
            Wait = wait == null ? null : PlayerRoadClientPlanner.WrapCenterMessage(wait),
            Refused = refused,
            Materials = PlayerRoadClientPlanner.WrapCenterMessage(PlayerRoadClientPlanner.Cost is { } cost && yard ? cost.FormatSummary() : "Free"),
            NeedsYard = yard,
            IsLastStake = isLast,
            SiteBlockReason = siteBlock,
            SiteWoodCost = woodCost,
            Anyway = PlayerRoadClientPlanner.IsConfirmOwnZonesArmed,
            Removes = removes || !(RemovesAll && wholePlan) ? removal : StakeRemoval.None,
            RemovesWith = removes ? null : "Hoe or Hammer",
            AllWith = RemovesAll && !(removes && wholePlan) ? HoeRoadSurveyor.OtherUseKey() : null,
        };
    }

    public bool Interact(Humanoid user, bool hold, bool alt)
    {
        if (hold || user is not Player player || player != Player.m_localPlayer || !IsSurveyed) return false;
        if (alt && RemovesAll)
        {
            HoeRoadSurveyor.RemoveAt(player, this, all: true);
            return true;
        }
        // The player means the road as it is staked, at once and not after a moment's look: what goes on from it to where they aimed goes first.
        s_looks = (transform.position, float.NegativeInfinity);
        PlayerRoadClientPlanner.UpdateLiveTarget(null, surveyorActive: false);
        if (!IsUsedToBuild(player))
        {
            if (HoeRoadSurveyor.RequiresConstructionYard(player) && PlayerRoadClientPlanner.Marks.Count > 0)
            {
                Vector2 last = PlayerRoadClientPlanner.Marks[PlayerRoadClientPlanner.Marks.Count - 1];
                string where = RoadExtensionMessages.WherePhrase(new Vector2(player.transform.position.x, player.transform.position.z), last, out _, out _, out bool isRightHere, capAtBeam: false);
                string msg = isRightHere
                    ? "Interact with the last stake to set up Road Supplies."
                    : $"Interact with the last stake ({where}) to set up Road Supplies.";
                player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(msg));
            }
            return false;
        }
        if (PlayerRoadClientPlanner.WhyNotReady(out _) is { } wait)
        {
            player.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(wait));
        }
        else if (HoeRoadSurveyor.RequiresConstructionYard(player))
        {
            PlayerRoadClientPlanner.BuySlimSiteAtLastStake(player, out _);
        }
        else
        {
            PlayerRoadClientPlanner.BuildFromStake(player, transform.position);
        }
        return true;
    }

    public bool UseItem(Humanoid user, ItemDrop.ItemData item) => false;
}

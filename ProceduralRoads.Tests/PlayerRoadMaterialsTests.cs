using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>What a player's road is paid with: whatever becomes of the road, its Construction Yard or the players, the materials stay as many as they were.</summary>
[Collection("RoadStatics")]
public sealed class PlayerRoadMaterialsTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new ValheimWorldScope().WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true);

    public PlayerRoadMaterialsTests()
    {
        Material("Wood", 50);
        Material("Stone", 50);
        Material("Iron", 30);
        Material("Resin", 50);
    }

    public void Dispose() => _scope.Dispose();

    private static void Material(string name, int stack)
    {
        GameObject prefab = ZNetScene.instance!.AddPrefab(name);
        ItemDrop drop = prefab.AddComponent<ItemDrop>();
        drop.m_itemData.m_shared.m_name = "$item_" + name.ToLowerInvariant();
        drop.m_itemData.m_shared.m_maxStackSize = stack;
        drop.m_itemData.m_dropPrefab = prefab;
    }

    /// <summary>What lies on the ground, each stack by itself.</summary>
    private static List<(string name, int count)> OnTheGround() => ZNetScene.instance!.Live.Where(o => o.TryGetComponent(out ItemDrop _))
        .Select(o => (Utils.GetPrefabName(o), o.GetComponent<ItemDrop>()!.m_itemData.m_stack)).ToList();

    private static int Lying(string name) => OnTheGround().Where(i => i.name == name).Sum(i => i.count);

    /// <summary>A pack with room for part of what is given takes that part, and the rest is dropped: no more is given than was owed.</summary>
    [Theory]
    [InlineData(1, 30, 120, 20)]
    [InlineData(2, 30, 120, 70)]
    [InlineData(4, 30, 120, 120)]
    [InlineData(1, 50, 120, 0)]
    public void WhatDoesNotFitAPackIsDroppedAndNoMore(int slots, int held, int given, int taken)
    {
        var pack = new Inventory("pack", null, slots, 1);
        Assert.Equal(held, PlayerRoadFunding.AddTo(pack, "Wood", held));
        PlayerRoadFunding.GiveOrDrop(pack, default, "Wood", given);
        Assert.Equal(held + taken, PlayerRoadFunding.CountInInventory(pack, "Wood"));
        Assert.Equal(given - taken, Lying("Wood"));
        Assert.All(OnTheGround(), i => Assert.InRange(i.count, 1, 50));
        Assert.True(OnTheGround().Count <= (given - taken + 49) / 50);
    }

    // ---- A Construction Yard ----

    /// <summary>The network and the game's windows, for the yards: which peers there are, and what was asked of them.</summary>
    private sealed class World : RoadSupplies.IWorld
    {
        public readonly HashSet<long> Peers = new();
        public readonly List<long> Asked = new();
        public int Closed;
        public Action<ZDO> Owner = _ => { };
        public Action Closing = () => { };
        public bool IsPeer(long peer) => Peers.Contains(peer);
        public void AskFor(ZDO yard, long owner) { Asked.Add(owner); Owner(yard); }
        public void Close(ZDO yard) { Closed++; Closing(); }
    }

    private const long Another = 77L;
    private readonly World _world = new();
    private float _now = 100f;

    /// <summary>What a price of so many stacks is made of.</summary>
    private static Dictionary<string, int> Bill(int wood, int stone = 0, int iron = 0) =>
        new[] { ("Wood", wood), ("Stone", stone), ("Iron", iron) }.Where(m => m.Item2 > 0).ToDictionary(m => m.Item1, m => m.Item2);

    /// <summary>A yard placed by a player for a road of this price, its object there or, as on most dedicated servers, not.</summary>
    private ZDO Yard(Dictionary<string, int> bill, bool loaded)
    {
        RoadSupplies.World = _world;
        RoadSupplies.Reset();
        PlayerRoadLedger.Reset();
        ZDOMan.instance!.Zdos.Clear();
        ZNetScene.instance!.Live.Clear();
        GameObject prefab = ZNetScene.instance.AddPrefab(RoadSupplies.PrefabName);
        prefab.AddComponent<ZNetView>();
        prefab.AddComponent<Piece>();
        RoadSupplies.AsAChest(prefab.GetComponent<WearNTear>()!);
        prefab.AddComponent<Container>();
        var at = new Vector3(10f, 30f, 20f);
        ZDO zdo;
        if (loaded)
        {
            GameObject yard = UnityEngine.Object.Instantiate(prefab, at, Quaternion.identity);
            zdo = yard.GetComponent<ZNetView>()!.GetZDO();
            RoadSupplies.ReadsBeforeItDrops(yard.GetComponent<WearNTear>()!, yard.GetComponent<Container>()!);
            yard.GetComponent<Container>()!.WireAsTheGame();
        }
        else
        {
            zdo = ZDOMan.instance.CreateNewZDO(at, prefab.name.GetStableHashCode());
            zdo.SetOwner(ZDOMan.GetSessionID());
        }
        RoadSupplies.SetPrice(zdo, bill);
        byte[] reqBytes = new PlayerRoadCommitRequest { PlayerId = "player:1", CoarsePath = new List<Vector2> { new(0f, 0f), new(0f, 8f) } }.Serialize();
        zdo.Set(RoadSupplies.ReqBytesHash, reqBytes);
        zdo.Set(ZDOVars.s_creator, 1L);
        zdo.Set(RoadSupplies.TokenHash, PlayerRoadLedger.AddYard("player:1", 1L, at, reqBytes));
        if (Chest(zdo) is { } chest) RoadSupplies.Size(zdo, chest);
        return zdo;
    }

    private static Container? Chest(ZDO yard) => ZNetScene.instance!.FindInstance(yard)?.GetComponentInChildren<Container>();

    /// <summary>A chest's contents as whoever owns it saves them.</summary>
    private static byte[] Saved(ZDO yard, Dictionary<string, int> materials)
    {
        var chest = new Inventory("chest", null, RoadSuppliesLayout.ChestColumns, RoadSupplies.RowsOf(yard));
        foreach (var kv in materials) Assert.Equal(kv.Value, PlayerRoadFunding.AddTo(chest, kv.Key, kv.Value));
        var package = new ZPackage();
        chest.Save(package);
        return package.GetArray();
    }

    private static void Fill(ZDO yard, Dictionary<string, int> materials)
    {
        yard.Set(ZDOVars.s_items, Saved(yard, materials));
        Chest(yard)?.Load();
    }

    private static int InChest(ZDO yard, string material)
    {
        var chest = new Inventory("chest", null, RoadSuppliesLayout.ChestColumns, 1);
        if (yard.GetByteArray(ZDOVars.s_items, null) is { } items) chest.Load(new ZPackage(items));
        return PlayerRoadFunding.CountInInventory(chest, material);
    }

    private static bool Stands(ZDO yard)
    {
        foreach (ZDO gone in ZDOMan.instance!.DestroyQueue.ToList()) RoadSupplies.Gone(gone);
        ZDOMan.instance.ProcessDestroyed();
        return ZDOMan.instance.GetZDO(yard.m_uid) != null;
    }

    private static PlayerRoadCostBreakdown Cost(Dictionary<string, int> bill) => new(bill.Select(kv => new PlayerRoadMaterial(kv.Key, kv.Key, kv.Value)).ToList(), 100f, 0f, 0, 0f, 0, 0, Heightmap.Biome.Meadows);

    private readonly List<string> _said = new(), _refused = new(), _built = new();
    private readonly List<Action> _checked = new();
    private PlayerRoadCommitRequest? _asked;

    /// <summary>Asks for the yard's road, which costs what it does by the time it is verified (<see cref="Verified"/>) and may be built or not.</summary>
    private void Build(ZDO yard, Dictionary<string, int> price, bool accepted = true, bool free = false) => RoadSupplies.Build(yard, () => _now,
        (request, creator, pays, reply) => _checked.Add(() =>
        {
            Assert.Equal(1L, creator);
            _asked = request;
            if (!accepted) { reply(new PlayerRoadCommitResponse { Message = "No." }); return; }
            pays(Cost(price), notPaid => reply(new PlayerRoadCommitResponse { Accepted = notPaid == null, Message = notPaid ?? "Built." }));
        }),
        _said.Add, (why, _) => _refused.Add(why), (response, _) => _built.Add(response.Message), free);

    private void Verified()
    {
        var ready = _checked.ToList();
        _checked.Clear();
        ready.ForEach(done => done());
    }

    /// <summary>A price of far more stacks than the game's largest chest holds is brought together, the road is built from it, and what was left over lies
    /// there in whole stacks; wherever the chest is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARoadOfManyStacksIsPaidAndTheRestDrops(bool loaded)
    {
        var bill = Bill(wood: 2610, stone: 1500, iron: 100);
        ZDO yard = Yard(bill, loaded);
        Assert.Equal(12, RoadSupplies.RowsOf(yard)); // 53 + 30 + 4 stacks and 2 to spare
        Fill(yard, Bill(wood: 2650, stone: 1520, iron: 100));
        Build(yard, bill);
        Assert.Equal((2650, 1520, 100), (InChest(yard, "Wood"), InChest(yard, "Stone"), InChest(yard, "Iron")));
        Verified();
        Assert.Equal(new[] { "Built." }, _built);
        Assert.Equal("player:1", _asked!.PlayerId);
        Assert.False(Stands(yard));
        Assert.Equal((40, 20, 0), (Lying("Wood"), Lying("Stone"), Lying("Iron")));
        Assert.Null(PlayerRoadLedger.YardOfPlayer("player:1", 1L));
    }

    /// <summary>For who builds free a yard's road is built whatever its chest holds, and all of that is left over.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ForWhoBuildsFreeTheRoadIsBuiltAndAllInTheChestDrops(bool loaded)
    {
        ZDO yard = Yard(Bill(wood: 100, stone: 60), loaded);
        Fill(yard, Bill(wood: 30));
        Build(yard, Bill(wood: 100, stone: 60));
        Verified();
        Assert.Equal((1, 0), (_refused.Count, _built.Count));
        Build(yard, Bill(wood: 100, stone: 60), free: true);
        Verified();
        Assert.Equal(new[] { "Built." }, _built);
        Assert.False(Stands(yard));
        Assert.Equal((30, 0), (Lying("Wood"), Lying("Stone")));
    }

    /// <summary>What a yard was built of is consumed into its road rather than dropped beside it (undoing the road returns it via <see cref="RoadSupplies.EncodePaidForRoad"/>).</summary>
    [Fact]
    public void WhatAYardWasBuiltOfIsConsumedIntoItsRoad()
    {
        ZDO yard = Yard(Bill(stone: 60, wood: 0), loaded: false);
        Fill(yard, Bill(wood: 0, stone: 60));
        Build(yard, Bill(wood: 0, stone: 60));
        Verified();
        Assert.Equal(new[] { "Built." }, _built);
        Assert.Equal((0, 0), (Lying("Wood"), Lying("Stone")));
    }

    /// <summary>A chest has too much of what its road needs less of, and of what it does not need at all.</summary>
    [Theory]
    [InlineData(100, 0, 0)]
    [InlineData(120, 0, 20)]
    [InlineData(40, 5, 5)]
    [InlineData(130, 5, 35)]
    public void AYardHoldsNoMoreThanItsRoadNeeds(int wood, int iron, int over)
    {
        var chest = new Inventory("chest", null, RoadSuppliesLayout.ChestColumns, 2);
        foreach (var kv in Bill(wood, iron: iron)) PlayerRoadFunding.AddTo(chest, kv.Key, kv.Value);
        Assert.Equal(over, RoadSupplies.Excess(Bill(wood: 100, stone: 60), chest).Sum(e => e.over));
    }

    /// <summary>What was paid for a road is given back as it is torn up, though building costs nothing by then; for one built for nothing, nothing.</summary>
    [Fact]
    public void WhatWasPaidIsGivenBackThoughBuildingIsFreeByThen()
    {
        PlayerExtensionRecord Road(string paid) => new("ext-1", "player:1", "island:1", 0f, 0f, 0f, 60f, 60f, 0, 0, 0L, 1, false, paid);
        ZoneSystem.instance!.SetGlobalKey(GlobalKeys.NoBuildCost);
        var pack = new Inventory("pack", null, 1, 1);
        Assert.True(PlayerRoadFunding.GiveBack(Road("Wood:70"), pack, Vector3.zero));
        Assert.Equal((50, 20), (PlayerRoadFunding.CountInInventory(pack, "Wood"), Lying("Wood")));
        Assert.True(PlayerRoadFunding.GiveBack(Road("Stone:60"), null, Vector3.zero));
        Assert.Equal(60, Lying("Stone"));
        Assert.False(PlayerRoadFunding.GiveBack(Road(""), pack, Vector3.zero));
        // Nobody there to take them by then: they lie at the road's end.
        pack = new Inventory("pack", null, 4, 1);
        Assert.True(PlayerRoadFunding.GiveBack(Road("Iron:5"), pack, null));
        Assert.Equal((0, 5), (PlayerRoadFunding.CountInInventory(pack, "Iron"), Lying("Iron")));
        Assert.Contains(ZNetScene.instance!.Live, o => o.GetComponent<ItemDrop>() != null && o.transform.position is { x: 0f, z: 60f });
    }

    /// <summary>A thing left in the chest that cannot be dropped keeps nothing else from the ground, and is said.</summary>
    [Fact]
    public void OneThingThatCannotBeDroppedKeepsNoneOfTheOthers()
    {
        ItemDrop.ItemData Left(string name) => ZNetScene.instance!.GetPrefab(name)!.GetComponent<ItemDrop>()!.m_itemData.Clone();
        ItemDrop.ItemData wood = Left("Wood"), unknown = Left("Iron"), broken = Left("Iron"), stone = Left("Stone");
        (wood.m_stack, unknown.m_stack, stone.m_stack) = (7, 3, 9);
        unknown.m_dropPrefab = null;
        broken.m_dropPrefab = new GameObject("no item");
        PlayerRoadFunding.DropAll(default, new[] { unknown, wood, broken, stone });
        Assert.Equal((7, 9), (Lying("Wood"), Lying("Stone")));
    }

    /// <summary>Refused, too little in it, or dearer by the time it is verified: the chest holds what it did and no road is built. A dearer price is the yard's from then on,
    /// and its chest has room for it.</summary>
    [Theory]
    [InlineData("refused")]
    [InlineData("short")]
    [InlineData("dearer")]
    public void ARoadNotBuiltLeavesTheChestAsItWas(string how)
    {
        ZDO yard = Yard(Bill(wood: 200), loaded: false);
        Fill(yard, Bill(wood: how == "short" ? 199 : 200));
        Build(yard, how == "dearer" ? Bill(wood: 900) : Bill(wood: 200), accepted: how != "refused");
        Verified();
        Assert.Empty(_built);
        Assert.Single(_refused);
        Assert.True(Stands(yard));
        Assert.Empty(OnTheGround());
        Assert.Equal(how == "short" ? 199 : 200, InChest(yard, "Wood"));
        Assert.Equal(how == "dearer" ? 3 : 1, RoadSupplies.RowsOf(yard));
        Assert.False(RoadSupplies.IsSettling(yard.m_uid));
        RoadSupplies.SetPrice(yard, Bill(wood: 50));
        Assert.Equal(how == "dearer" ? 3 : 1, RoadSupplies.RowsOf(yard));
    }

    /// <summary>What another player just took out is not paid with, nor given back a second time; what they just put in is there: the chest is read once its owner has handed it over,
    /// not as this game last saw it.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void TheChestIsReadAsItsOwnerLeftIt(bool loaded, bool taken)
    {
        ZDO yard = Yard(Bill(wood: 100), loaded);
        Fill(yard, Bill(wood: taken ? 100 : 40));
        yard.SetOwner(Another);
        _world.Peers.Add(Another);
        // On the owner's side the chest is another already.
        byte[] now = Saved(yard, Bill(wood: taken ? 0 : 100));
        Build(yard, Bill(wood: 100));
        // Chest handover happens BEFORE verification and BEFORE holding islands.
        Assert.Equal(new[] { Another }, _world.Asked);
        Assert.Empty(_checked);
        Assert.Empty(_refused);
        yard.Set(ZDOVars.s_items, now);
        yard.SetOwner(ZDOMan.GetSessionID());
        RoadSupplies.Tick(_now += 0.1f);
        if (taken)
        {
            // Unfunded yard refuses immediately without even running verification.
            Assert.Empty(_checked);
        }
        else
        {
            Assert.Single(_checked);
            Verified();
        }
        Assert.Equal((taken ? 1 : 0, taken ? 0 : 1), (_refused.Count, _built.Count));
        Assert.Equal(taken, Stands(yard));
        Assert.Equal(0, Lying("Wood"));
    }

    /// <summary>The owner asked for the chest closes its window, saving what its player did, says how much it holds, and lets go of it; anyone else has nothing to hand over.</summary>
    [Fact]
    public void AChestIsHandedOverClosed()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: true);
        yard.Set(ZDOVars.s_items, Saved(yard, Bill(wood: 40, stone: 5)));
        RoadSupplies.HandOver(yard, server: 9L);
        Assert.Equal((1, 9L, "Wood:40"), (_world.Closed, yard.GetOwner(), yard.GetString(RoadSupplies.DepositedHash, string.Empty)));
        Assert.Equal(new[] { (9L, yard.m_uid) }, ZDOMan.instance!.ForceSent);
        RoadSupplies.HandOver(yard, server: 10L);
        Assert.Equal((1, 9L), (_world.Closed, yard.GetOwner()));
    }

    /// <summary>A chest whose user left the game with it open is free again at its next owner's, who alone says so, and not while they have it open.</summary>
    [Fact]
    public void AChestLeftOpenIsFreeAgain()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: true);
        Container chest = Chest(yard)!;
        yard.Set(ZDOVars.s_inUse, 1);
        yard.SetOwner(Another);
        RoadSupplies.EndUseLeft(yard, chest);
        Assert.Equal(1, yard.GetInt(ZDOVars.s_inUse));
        yard.SetOwner(ZDOMan.GetSessionID());
        chest.SetInUse(true);
        RoadSupplies.EndUseLeft(yard, chest);
        Assert.Equal(1, yard.GetInt(ZDOVars.s_inUse));
        chest.SetInUse(false);
        RoadSupplies.EndUseLeft(yard, chest);
        Assert.Equal(0, yard.GetInt(ZDOVars.s_inUse));
    }

    /// <summary>A stake is met by a look that crosses it as thick and high as it stands, from above too, and by none beside it, over it or away from it.</summary>
    [Theory]
    [InlineData("into it", 3.8f)]
    [InlineData("beside it", null)]
    [InlineData("over it", null)]
    [InlineData("away from it", null)]
    [InlineData("onto it from above", 5.1f)]
    public void AStakeIsMetWhereItStands(string look, float? meters)
    {
        var (from, to) = look switch
        {
            "beside it" => (new Vector3(0.3f, 1f, 0f), new Vector3(0f, 0f, 1f)),
            "over it" => (new Vector3(0f, 1f, 0f), new Vector3(0f, 0.5f, 1f)),
            "away from it" => (new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, -1f)),
            "onto it from above" => (new Vector3(0f, 6.5f, 3f), new Vector3(0f, -5f, 1f)),
            _ => (new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f)),
        };
        float? met = StakeAim.Meets(from, to * (1f / Mathf.Sqrt(to.y * to.y + to.z * to.z)), new Vector3(0f, 0f, 4f), thick: 0.2f, high: 2f);
        Assert.Equal(meters, met is float at ? Mathf.Round(at * 10f) / 10f : null);
    }

    /// <summary>What a stake or a post says as the road stands. Only one of a road that is ready and costs nothing does anything when used: it builds it. At a stake the
    /// player can take back what comes after it, the last one itself, or the whole plan.</summary>
    [Theory]
    [InlineData("a yard's", false, "Road Supplies Plan\nStone 3/40")]
    [InlineData("scouting", false, "Road Plan\n<color=#FFDD66>Scouting a path...</color>")]
    [InlineData("refused", false, "Road Plan\n<color=#FF8888>Too steep.</color>")]
    [InlineData("ready", false, "Road Plan\n40 Stone\n<color=#CCCCCC>To start building, interact with the last stake</color>")]
    [InlineData("free", true, "Road Plan\n40 Stone\n[<color=yellow><b>$KEY_Use</b></color>] Build Road")]
    public void WhatAStakeOrAPostSaysAndDoes(string road, bool builds, string says)
    {
        bool yard = road == "a yard's";
        var post = new StakeSays
        {
            OfYard = yard, Materials = yard ? "Stone 3/40" : "40 Stone",
            Wait = road == "scouting" ? "Scouting a path..." : road == "refused" ? "Too steep." : null, Refused = road == "refused", NeedsYard = road != "free",
        };
        Assert.Equal((builds, says), (post.BuildsRoad, post.Text));
        Assert.Equal(says + "\n[<color=yellow><b>$KEY_Remove</b></color>] Remove Stake", (post with { Removes = StakeRemoval.This }).Text);
        Assert.Equal(says + "\n[<color=yellow><b>$KEY_Remove</b></color>] Remove Stakes to Here\n[<color=yellow><b>$KEY_AltPlace + $KEY_Use</b></color>] Remove Whole Plan",
            (post with { Removes = StakeRemoval.After, AllWith = "AltPlace" }).Text);
        Assert.Equal(says + "\n[<color=yellow><b>$KEY_Remove</b></color>] Remove Whole Plan", (post with { Removes = StakeRemoval.Plan }).Text);
        // Without the tool that takes it, it says which one does.
        Assert.Equal(says + "\n<color=#CCCCCC>[$KEY_Remove] Remove Stake (with the Hoe)</color>", (post with { Removes = StakeRemoval.This, RemovesWith = "the Hoe" }).Text);
        // Warned of the player's own buildings, a road that can be built says so, through a yard or at once.
        Assert.Equal(road is "ready" or "free", (post with { Anyway = true }).Text.Contains("Close to your own buildings."));
    }

    /// <summary>An owner who does not answer keeps the chest, and the road is refused; one who left has it no more, and the road is built.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOwnerWhoDoesNotAnswerOrIsGone(bool gone)
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: false);
        Fill(yard, Bill(wood: 100));
        yard.SetOwner(Another);
        _world.Peers.Add(Another);
        Build(yard, Bill(wood: 100));
        // Chest handover runs BEFORE verification so an unresponsive peer never triggers verification or holds islands.
        Assert.Single(_world.Asked);
        Assert.Empty(_checked);
        RoadSupplies.Tick(_now += RoadSupplies.AskEverySeconds);
        Assert.Equal(2, _world.Asked.Count);
        if (gone) _world.Peers.Clear();
        RoadSupplies.Tick(_now += RoadSupplies.HandOverSeconds);
        if (gone) Verified();
        Assert.Equal((gone ? 0 : 1, gone ? 1 : 0), (_refused.Count, _built.Count));
        Assert.Equal(!gone, Stands(yard));
        if (!gone) Assert.Equal((Another, 100), (yard.GetOwner(), InChest(yard, "Wood")));
    }

    /// <summary>A yard torn down with a hammer drops everything in it once, as a chest does, and its record and dirt go with it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATornDownYardDropsWhatIsInIt(bool whileItsRoadIsVerified)
    {
        ZDO yard = Yard(Bill(wood: 3000), loaded: true);
        Fill(yard, Bill(wood: 3000, iron: 45));
        if (whileItsRoadIsVerified) Build(yard, Bill(wood: 3000));
        ZNetScene.instance!.FindInstance(yard)!.GetComponent<Piece>()!.Hammered();
        Assert.False(Stands(yard));
        Verified();
        Assert.Empty(_built);
        Assert.Equal((3000, 45), (Lying("Wood"), Lying("Iron")));
        Assert.Equal(62, OnTheGround().Count);
        Assert.Null(PlayerRoadLedger.YardOfPlayer("player:1", 1L));
    }

    /// <summary>What the crane says a yard still needs: only what is lacking, and how much of it.</summary>
    [Fact]
    public void AYardSaysOnlyWhatItStillNeeds() =>
        Assert.Equal("Still needs 12 Stone, 5 Wood", RoadSupplies.StillNeeds(
            new Dictionary<string, int> { ["Stone"] = 12, ["Iron"] = 4, ["Wood"] = 25 }, new Dictionary<string, int> { ["Iron"] = 9, ["Wood"] = 20 }));

    /// <summary>Nothing hurts a yard that did not before.</summary>
    [Fact]
    public void NothingDamagesAYard()
    {
        Yard(Bill(wood: 1), loaded: true);
        WearNTear wear = ZNetScene.instance!.GetPrefab(RoadSupplies.PrefabName)!.GetComponent<WearNTear>()!;
        Assert.All(typeof(HitData.DamageModifiers).GetFields(), kind => Assert.Equal(HitData.DamageModifier.Immune, kind.GetValue(wear.m_damages)));
        Assert.False(wear.m_noRoofWear || wear.m_noSupportWear || wear.m_burnable);
        Assert.True(wear.m_snowDamageImmune && wear.m_ashDamageImmune);
    }

    /// <summary>Two players who ask for the same road get one, paid once; a server that stopped in the middle left the chest full and the yard usable.</summary>
    [Fact]
    public void TwoWhoBuildAtOnceAndAServerThatStopped()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: false);
        Fill(yard, Bill(wood: 250));
        Build(yard, Bill(wood: 100));
        Assert.True(RoadSupplies.IsSettling(yard.m_uid));
        // The world as saved here, and loaded again by the server's next session: in-memory lock starts clear.
        _checked.Clear();
        RoadSupplies.Reset();
        Assert.False(RoadSupplies.IsSettling(yard.m_uid));
        Assert.Equal(250, InChest(yard, "Wood"));

        Build(yard, Bill(wood: 100));
        Build(yard, Bill(wood: 100));
        Assert.Equal(new[] { RoadSupplies.LaidAlready }, _refused);
        Assert.Single(_checked);
        Verified();
        Assert.Single(_built);
        Assert.False(Stands(yard));
        Assert.Equal(150, Lying("Wood"));
    }

    /// <summary>Who placed a yard is what the server kept, through a save too: not what its object says, which any client can write, nor what another yard's token would.</summary>
    [Fact]
    public void WhoPlacedAYardIsWhatTheServerKnows()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: false);
        Fill(yard, Bill(wood: 100));
        yard.Set(ZDOVars.s_creator, 666L);
        PlayerRoadLedger.Load(PlayerRoadLedger.Serialize());
        Build(yard, Bill(wood: 100));
        Verified();
        Assert.Equal("player:1", _asked!.PlayerId);

        yard = Yard(Bill(wood: 100), loaded: false);
        ZDO forged = ZDOMan.instance!.CreateNewZDO(new Vector3(500f, 30f, 0f), yard.GetPrefab());
        forged.Set(RoadSupplies.TokenHash, yard.GetString(RoadSupplies.TokenHash));
        _refused.Clear();
        Build(forged, Bill(wood: 100));
        Assert.Contains("does not know who placed", Assert.Single(_refused));
        PlayerRoadLedger.ForgetYard(Assert.Single(PlayerRoadLedger.Yards()).Token);
        Assert.Null(PlayerRoadLedger.YardOfPlayer("player:1", 1L));
    }

    /// <summary>A yard that went while no server saw it is forgotten once the network is there again; one that stands is not.</summary>
    [Fact]
    public void AYardGoneUnseenIsForgotten()
    {
        ZDO stands = Yard(Bill(wood: 100), loaded: false);
        string gone = PlayerRoadLedger.AddYard("player:2", 2L, new Vector3(300f, 40f, -90f));
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        try { for (int frame = 0; frame < 50 && PlayerRoadLedger.Yards().Count > 1; frame++) RoadSupplies.Tick(_now); }
        finally { RoadNetworkGenerator.Reset(); }
        Assert.Equal(stands.GetString(RoadSupplies.TokenHash), Assert.Single(PlayerRoadLedger.Yards()).Token);
    }

    /// <summary>Whatever fails on the way, from the chest's owner letting go of it to telling how it ended: one answer, the background islands go on, the frame is not
    /// lost, and where no road was built the materials are all there and the yard builds it when asked again.</summary>
    [Theory]
    [InlineData("hand-over")]
    [InlineData("contents")]
    [InlineData("price")]
    [InlineData("asked")]
    [InlineData("built")]
    [InlineData("refusal told")]
    [InlineData("built told")]
    public void EachAttemptEndsOnceWhateverFails(string at)
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: true);
        Fill(yard, Bill(wood: 130));
        byte[] items = yard.GetByteArray(ZDOVars.s_items, null)!;
        _world.Peers.Add(Another);
        _world.Owner = asked => asked.SetOwner(ZDOMan.GetSessionID());
        bool fails = true;
        int told = 0, built = 0;
        void Throw(string step) { if (fails && step == at) throw new InvalidOperationException(step); }
        void Close(string step) => _world.Closing = () => Throw(step);
        Action? paused = null;
        void Attempt()
        {
            yard.SetOwner(Another);
            Close("hand-over");
            if (fails && at == "contents") yard.Set(ZDOVars.s_items, new byte[] { 9 });
            RoadSupplies.Build(yard, () => _now, (_, _, pays, reply) =>
            {
                Throw("asked");
                paused = () => PlayerRoadAdmission.Build(default, () =>
                {
                    Throw("built");
                    built++;
                    reply(new PlayerRoadCommitResponse { Accepted = true, Message = "Built." });
                }, refused => reply(new PlayerRoadCommitResponse { Message = refused.Message }), first: goes => pays(
                    fails && at is "price" or "refusal told" && fails ? new(new List<PlayerRoadMaterial> { new("Wood", "Wood", 1), new("Wood", "Wood", 1) }, 1f, 0f, 0, 0f, 0, 0, Heightmap.Biome.Meadows) : Cost(Bill(wood: 100)),
                    notPaid => { goes(notPaid == null); if (notPaid != null) reply(new PlayerRoadCommitResponse { Message = notPaid }); }));
            }, _ => { }, (_, _) => { told++; Throw("refusal told"); }, (_, _) => { told++; Throw("built told"); });
            RoadSupplies.Tick(_now += 2f);
            paused?.Invoke();
            RoadSupplies.Tick(_now += 2f);
        }
        Attempt();
        Assert.Equal((1, false), (told, ManualRoads.Busy));
        Assert.Equal(at == "built told", built == 1);
        Assert.Equal(built == 0, Stands(yard));
        if (built == 0)
        {
            Assert.False(RoadSupplies.IsSettling(yard.m_uid));
            Assert.Empty(OnTheGround());
            if (at == "contents") yard.Set(ZDOVars.s_items, items);
            Assert.Equal(130, InChest(yard, "Wood"));
            (fails, paused) = (false, null);
            Attempt();
            Assert.Equal((2, 1), (told, built));
        }
        Assert.Equal(30, Lying("Wood"));
        Assert.False(ManualRoads.Busy);
    }

    /// <summary>Why a road is not built says what is so: a chest that cannot be read is not one with too little in it, and a yard torn down while it was asked for is gone.</summary>
    [Fact]
    public void AnUnreadChestAndAGoneYardAreToldAsWhatTheyAre()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: false);
        yard.Set(ZDOVars.s_items, new byte[] { 9 });
        Build(yard, Bill(wood: 100));
        Verified();
        yard = Yard(Bill(wood: 100), loaded: false);
        yard.SetOwner(Another);
        _world.Peers.Add(Another);
        Build(yard, Bill(wood: 100));
        ZDOMan.instance!.DestroyZDO(yard);
        Stands(yard);
        Verified();
        RoadSupplies.Tick(_now += 1f);
        Assert.Equal(2, _refused.Count);
        Assert.Contains(RoadSupplies.ChestBusy, _refused[0]);
        Assert.Contains(RoadSupplies.YardGone, _refused[1]);
    }

    private static void NetworkThere(bool there) =>
        typeof(RoadNetworkGenerator).GetField("m_roadsGenerated", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.SetValue(null, there);

    /// <summary>A yard that went while the server did not see it is forgotten once the world is loaded, however long that takes, and one that stands is not; what
    /// is forgotten is out of the save too, the last of all as well.</summary>
    [Fact]
    public void AYardThatIsGoneIsForgottenForGood()
    {
        string Saved() => System.Text.Encoding.ASCII.GetString(RoadNetworkPersistence.SavedRecord("ProceduralRoads_PlayerExtensions") ?? Array.Empty<byte>());
        void Save() => RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2 position, string label)>(), new List<RoadCrossing>(), new HashSet<Vector2s>());
        try
        {
            ZDO yard = Yard(Bill(wood: 100), loaded: false);
            RoadNetworkPersistence.EnsureMetadataInstance();
            string gone = PlayerRoadLedger.AddYard("player:2", 2L, default);
            Save();
            byte[] ledger = PlayerRoadLedger.Serialize();
            Assert.Contains(gone, Saved());

            PlayerRoadLedger.Reset();
            RoadSupplies.Reset();
            NetworkThere(false);
            RoadSupplies.Tick(_now);
            PlayerRoadLedger.Load(ledger);
            NetworkThere(true);
            RoadSupplies.Tick(_now);
            Assert.Null(PlayerRoadLedger.YardOfPlayer("player:2", 2L));
            string stands = PlayerRoadLedger.YardOfPlayer("player:1", 1L)!.Token;
            Save();
            Assert.DoesNotContain(gone, Saved());
            Assert.Contains(stands, Saved());

            PlayerRoadLedger.ForgetYard(stands);
            Save();
            Assert.Empty(Saved());
        }
        finally { NetworkThere(false); RoadNetworkPersistence.Reset(); }
    }

    /// <summary>A size another mod gave the chest is ours again, and rows with something in them stay.</summary>
    [Fact]
    public void AnotherModsChestSizeIsPutRight()
    {
        ZDO yard = Yard(Bill(wood: 600), loaded: true);
        Container chest = Chest(yard)!;
        Fill(yard, Bill(wood: 600));
        (chest.m_width, chest.m_height) = (4, 30);
        (chest.GetInventory().m_width, chest.GetInventory().m_height) = (4, 30);
        RoadSupplies.Size(yard, chest);
        Assert.Equal((8, 2), (chest.GetInventory().m_width, chest.GetInventory().m_height));
        yard.Set(RoadSupplies.RowsHash, 1);
        RoadSupplies.Size(yard, chest);
        Assert.Equal((8, 2), (chest.GetInventory().m_width, chest.GetInventory().m_height));
    }

    /// <summary>A placed Road Yard's ZDOID round-trips cleanly through <see cref="PlayerRoadCommitRequest"/> serialization.</summary>
    [Fact]
    public void CommitRequestPreservesPlacedYardZdoId()
    {
        var id = new ZDOID(424242L, 77u);
        var req = new PlayerRoadCommitRequest
        {
            PlayerId = "player:1",
            PeerId = 424242L,
            RequestId = 9,
            NetworkVersion = 3,
            Mode = PlayerRoadMode.OutwardFromRoad,
            AnchorPoint = new Vector2(10f, 20f),
            GuideMarks = new List<Vector2> { new(10f, 20f), new(30f, 40f) },
            CoarsePath = new List<Vector2> { new(10f, 20f), new(30f, 40f) },
            UseConstructionYard = true,
            YardPosition = new Vector2(18f, 24f),
            YardZdoId = id,
        };
        PlayerRoadCommitRequest decoded = PlayerRoadCommitRequest.Deserialize(req.Serialize(), "player:1", 424242L);
        Assert.Equal(id, decoded.YardZdoId);
        Assert.True(decoded.UseConstructionYard);
        Assert.Equal(new Vector2(18f, 24f), decoded.YardPosition);
    }

    /// <summary>Building the slim crane &amp; supply boxes at the last stake costs 20 Wood; laying the road consumes that 20 Wood alongside the road's bill, and Hammering/undoing recovers it cleanly.</summary>
    [Fact]
    public void BuildingFromSlimSiteIncludesBuildWoodAndStakeSaysLastStakeBuysSite()
    {
        Assert.Equal(20, RoadSupplies.WoodToBuild);

        // Stone-only road: EncodePaidForRoad includes road Stone + 20 Wood.
        string stonePaid = RoadSupplies.EncodePaidForRoad(Cost(Bill(wood: 0, stone: 22)));
        var stoneRec = new PlayerExtensionRecord("ext-1", "player:1", "island:0", 0f, 0f, 10f, 0f, 40f, 0, 0, 0L, 1, false, stonePaid);
        var pack = new Inventory("pack", null, 8, 4);
        Assert.True(PlayerRoadFunding.GiveBack(stoneRec, pack, Vector3.zero));
        Assert.Equal(22, PlayerRoadFunding.CountInInventory(pack, "Stone"));
        Assert.Equal(RoadSupplies.WoodToBuild, PlayerRoadFunding.CountInInventory(pack, "Wood"));

        // Bridge road with Wood + Stone: sums bridge Wood + 20 Wood cleanly.
        string bridgePaid = RoadSupplies.EncodePaidForRoad(Cost(Bill(wood: 98, stone: 87)));
        var bridgeRec = new PlayerExtensionRecord("ext-2", "player:1", "island:0", 0f, 0f, 10f, 0f, 70f, 1, 0, 0L, 2, false, bridgePaid);
        var pack2 = new Inventory("pack2", null, 8, 4);
        Assert.True(PlayerRoadFunding.GiveBack(bridgeRec, pack2, Vector3.zero));
        Assert.Equal(87, PlayerRoadFunding.CountInInventory(pack2, "Stone"));
        Assert.Equal(98 + RoadSupplies.WoodToBuild, PlayerRoadFunding.CountInInventory(pack2, "Wood"));

        // With NoBuildCost active, build wood is not added to PaidMaterials.
        ZoneSystem.instance!.LoadGlobalKeys(new[] { "nobuildcost" });
        try
        {
            string noCostPaid = RoadSupplies.EncodePaidForRoad(Cost(Bill(wood: 0, stone: 22)));
            Assert.Equal("Stone:22", noCostPaid);
        }
        finally { ZoneSystem.instance.LoadGlobalKeys(Array.Empty<string>()); }

        // Last stake hover prompt: shows Set Up Road Supplies (20 Wood) when ready, or block reason when missing Stonecutter/Wood.
        var lastReady = new StakeSays { Materials = "40 Stone", NeedsYard = true, IsLastStake = true, SiteWoodCost = 20 };
        Assert.True(lastReady.BuildsSite);
        Assert.Contains("Set Up Road Supplies (20 Wood)", lastReady.Text);

        var lastBlocked = lastReady with { SiteBlockReason = "Requires a nearby Stonecutter" };
        Assert.False(lastBlocked.BuildsSite);
        Assert.Contains("Requires a nearby Stonecutter", lastBlocked.Text);
    }

    /// <summary>Hammering a loaded yard (2,023 Stone + 75 Wood + 12 Iron) or building with excess converts full stacks into real vanilla material piles and drops only remainders.</summary>
    [Fact]
    public void YardTeardownAndLeftoversConvertFullStacksToVanillaPiles()
    {
        static void RegisterPile(string pileName, string itemName, int amount)
        {
            GameObject pile = ZNetScene.instance!.AddPrefab(pileName);
            pile.AddComponent<ZNetView>();
            Piece piece = pile.AddComponent<Piece>();
            piece.m_resources = new[]
            {
                new Piece.Requirement
                {
                    m_resItem = ZNetScene.instance.GetPrefab(itemName)!.GetComponent<ItemDrop>(),
                    m_amount = amount,
                    m_recover = true,
                },
            };
        }

        // 1. Hammer teardown with 2,023 Stone + 75 Wood + 12 Iron -> 40 stone_pile + 1 wood_stack + remainders (23 Stone, 25 Wood, 12 Iron).
        ZDO yard = Yard(Bill(wood: 100, stone: 2100, iron: 30), loaded: true);
        RegisterPile("stone_pile", "Stone", 50);
        RegisterPile("wood_stack", "Wood", 50);
        Fill(yard, Bill(wood: 75, stone: 2023, iron: 12));
        ZNetScene.instance!.FindInstance(yard)!.GetComponent<Piece>()!.Hammered();
        Assert.False(Stands(yard));
        int stonePiles = ZDOMan.instance!.Zdos.Count(z => z.Persistent && z.GetPrefab() == "stone_pile".GetStableHashCode());
        int woodStacks = ZDOMan.instance.Zdos.Count(z => z.Persistent && z.GetPrefab() == "wood_stack".GetStableHashCode());
        Assert.Equal((40, 1), (stonePiles, woodStacks));
        Assert.Equal((23, 25, 12), (Lying("Stone"), Lying("Wood"), Lying("Iron")));

        // 2. Road build with 165 Stone excess -> 3 stone_pile (150 Stone) + 15 loose Stone.
        ZDO yard2 = Yard(Bill(wood: 0, stone: 225), loaded: false);
        RegisterPile("stone_pile", "Stone", 50);
        Fill(yard2, Bill(wood: 0, stone: 225));
        Build(yard2, Bill(wood: 0, stone: 60));
        Verified();
        Assert.Single(_built);
        Assert.Equal(3, ZDOMan.instance.Zdos.Count(z => z.Persistent && z.GetPrefab() == "stone_pile".GetStableHashCode()));
        Assert.Equal(15, Lying("Stone"));
    }

    /// <summary>Invalidating a yard strips its route ropes and stamps the refusal reason while preserving chest materials; replanning updates route, bill, and clears invalid state.</summary>
    [Fact]
    public void YardInvalidationStripsRopesAndReplanRestoresRoute()
    {
        ZDO yard = Yard(Bill(wood: 0, stone: 100), loaded: false);
        Fill(yard, Bill(wood: 0, stone: 80));
        yard.Set(RoadSupplies.DotsHash, new byte[] { 1, 2, 3, 4 });

        int rev0 = yard.GetInt(RoadSupplies.RouteRevHash, 0);
        RoadSupplies.MarkInvalid(yard, "A ward now blocks the path.");
        Assert.Equal("A ward now blocks the path.", RoadSupplies.InvalidReason(yard));
        Assert.Empty(yard.GetByteArray(RoadSupplies.DotsHash, null) ?? Array.Empty<byte>());
        Assert.True(yard.GetInt(RoadSupplies.RouteRevHash, 0) > rev0);
        // Stored materials remain completely untouched inside the yard chest.
        Assert.Equal(80, InChest(yard, "Stone"));

        // Replanning with a cheaper route updates bill, clears invalid reason, and never shrinks chest rows.
        int rowsBefore = RoadSupplies.RowsOf(yard);
        var updatedReq = new PlayerRoadCommitRequest
        {
            PlayerId = "player:1",
            GuideMarks = new List<Vector2> { new(0f, 0f), new(20f, 0f) },
            CoarsePath = new List<Vector2> { new(0f, 0f), new(20f, 0f) },
        };
        var verified = new PlayerRoadVerificationResult
        {
            Accepted = true,
            Cost = Cost(Bill(wood: 0, stone: 40)),
            Dots = new List<PreviewDot> { new(new Vector3(0f, 30f, 0f), default) },
        };
        RoadSupplies.ApplyReplannedRoute(yard, updatedReq, verified);
        Assert.Equal(string.Empty, RoadSupplies.InvalidReason(yard));
        Assert.NotEmpty(yard.GetByteArray(RoadSupplies.DotsHash, null) ?? Array.Empty<byte>());
        Assert.Equal("Stone:40", yard.GetString(RoadSupplies.RequiredHash, string.Empty));
        Assert.True(RoadSupplies.RowsOf(yard) >= rowsBefore);
        Assert.Equal(80, InChest(yard, "Stone"));
    }

    /// <summary>Ledger serialization round-trips commits, paid materials, undo snapshots, and yard records with server-owned route bytes cleanly.</summary>
    [Fact]
    public void LedgerRoundTripsCommitsPaidMaterialsYardsAndUndoSnapshots()
    {
        PlayerRoadLedger.Reset();
        var reqBytes = new PlayerRoadCommitRequest
        {
            PlayerId = "player:1",
            GuideMarks = new List<Vector2> { new(10f, 20f), new(50f, 60f) },
            CoarsePath = new List<Vector2> { new(10f, 20f), new(50f, 60f) },
        }.Serialize();
        byte[] dotsBytes = { 7, 8, 9, 10 };
        var yardSnap = new PlayerRoadUndoSnapshot(
            new List<Vector2> { new(10f, 20f), new(50f, 60f) },
            HasYard: true,
            YardX: 15f,
            YardZ: 25f,
            YardYaw: 135f,
            YardCreatorUid: 42L,
            YardCartMaterials: "Stone:120",
            YardReqBytes: reqBytes,
            YardDotsBytes: dotsBytes);
        var freeSnap = new PlayerRoadUndoSnapshot(
            new List<Vector2> { new(100f, 110f), new(140f, 150f) },
            HasYard: false,
            0f, 0f, 0f, 42L, string.Empty, Array.Empty<byte>(), Array.Empty<byte>());

        PlayerExtensionRecord r1 = PlayerRoadLedger.RecordCommit("player:1", "island:1", new(10f, 20f), new(50f, 60f), 60f, 0, 0, 1000L, commitId: 5, paidMaterials: "Stone:120,Wood:20", undoSnapshot: yardSnap);
        PlayerExtensionRecord r2 = PlayerRoadLedger.RecordCommit("player:1", "island:1", new(100f, 110f), new(140f, 150f), 55f, 0, 0, 1010L, commitId: 6, paidMaterials: string.Empty, undoSnapshot: freeSnap);
        string yardToken = PlayerRoadLedger.AddYard("player:1", 42L, new Vector3(15f, 30f, 25f), reqBytes);
        byte[] blob = PlayerRoadLedger.Serialize();

        PlayerRoadLedger.Reset();
        PlayerRoadLedger.Load(blob);

        Assert.True(PlayerRoadLedger.TryGet(r1.ExtensionId, out PlayerExtensionRecord loaded1));
        Assert.Equal("Stone:120,Wood:20", loaded1.PaidMaterials);
        Assert.NotNull(loaded1.UndoSnapshot);
        Assert.True(loaded1.UndoSnapshot!.HasYard);
        Assert.Equal((15f, 25f, 135f, 42L, "Stone:120"), (loaded1.UndoSnapshot.YardX, loaded1.UndoSnapshot.YardZ, loaded1.UndoSnapshot.YardYaw, loaded1.UndoSnapshot.YardCreatorUid, loaded1.UndoSnapshot.YardCartMaterials));
        Assert.Equal(2, loaded1.UndoSnapshot.GuideMarks.Count);
        Assert.Equal(reqBytes, loaded1.UndoSnapshot.YardReqBytes);
        Assert.Equal(dotsBytes, loaded1.UndoSnapshot.YardDotsBytes);

        Assert.True(PlayerRoadLedger.TryGet(r2.ExtensionId, out PlayerExtensionRecord loaded2));
        Assert.Equal(string.Empty, loaded2.PaidMaterials);
        Assert.NotNull(loaded2.UndoSnapshot);
        Assert.False(loaded2.UndoSnapshot!.HasYard);
        Assert.Equal(2, loaded2.UndoSnapshot.GuideMarks.Count);

        PlayerRoadYardRecord? loadedYard = PlayerRoadLedger.YardOf(yardToken, new Vector3(15f, 30f, 25f));
        Assert.NotNull(loadedYard);
        Assert.Equal(reqBytes, loadedYard!.RouteBytes);
    }

    /// <summary>Undoing a yard-built road restores the Road Yard with exact road cart materials (no +20 Wood duplication), restores route ropes &amp; stakes, and blocks undo if another yard already stands.</summary>
    [Fact]
    public void SelfUndoRestoresRoadYardWithExactCartMaterialsAndBlocksWhenAnotherYardStands()
    {
        RoadSupplies.World = _world;
        RoadSupplies.Reset();
        PlayerRoadLedger.Reset();
        ZDOMan.instance!.Zdos.Clear();
        ZNetScene.instance!.Live.Clear();

        GameObject prefab = ZNetScene.instance.AddPrefab(RoadSupplies.PrefabName);
        prefab.AddComponent<ZNetView>();
        prefab.AddComponent<Piece>();
        RoadSupplies.AsAChest(prefab.GetComponent<WearNTear>()!);
        prefab.AddComponent<Container>();

        GameObject stonePile = ZNetScene.instance.AddPrefab("stone_pile");
        stonePile.AddComponent<ZNetView>();
        Piece pilePiece = stonePile.AddComponent<Piece>();
        pilePiece.m_resources = new[]
        {
            new Piece.Requirement
            {
                m_resItem = ZNetScene.instance.GetPrefab("Stone")!.GetComponent<ItemDrop>(),
                m_amount = 50,
                m_recover = true,
            },
        };

        var reqBytes = new PlayerRoadCommitRequest
        {
            PlayerId = "player:1",
            GuideMarks = new List<Vector2> { new(0f, 0f), new(40f, 0f) },
            CoarsePath = new List<Vector2> { new(0f, 0f), new(40f, 0f) },
        }.Serialize();
        byte[] dotsBytes = { 1, 2, 3, 4 };
        var snap = new PlayerRoadUndoSnapshot(
            new List<Vector2> { new(0f, 0f), new(40f, 0f) },
            HasYard: true,
            YardX: 12f,
            YardZ: 18f,
            YardYaw: 90f,
            YardCreatorUid: 1L,
            YardCartMaterials: "Stone:120",
            YardReqBytes: reqBytes,
            YardDotsBytes: dotsBytes);
        PlayerExtensionRecord rec = PlayerRoadLedger.RecordCommit(
            "player:1", "island:1", new(0f, 0f), new(40f, 0f), 40f, 0, 0,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), commitId: 10, paidMaterials: "Stone:120,Wood:20", undoSnapshot: snap);

        // 1. When another yard already stands, both TryRestoreYardFromUndo and PlayerRoadAdmission.UndoLast refuse cleanly.
        string existingToken = PlayerRoadLedger.AddYard("player:1", 1L, new Vector3(50f, 0f, 50f));
        Assert.False(RoadSupplies.TryRestoreYardFromUndo(rec, out ZDO? blockedZdo));
        Assert.Null(blockedZdo);
        (bool ok, string msg)? undoResult = null;
        PlayerRoadAdmission.UndoLast("player:1", _ => { }, _ => default, (ok, msg, _) => undoResult = (ok, msg));
        Assert.NotNull(undoResult);
        Assert.False(undoResult!.Value.ok);
        Assert.Equal(PlayerRoadAdmission.StandingYardBlocksUndo, undoResult.Value.msg);

        // 2. Once no yard stands, TryRestoreYardFromUndo spawns the yard with exact cart materials (120 Stone, 0 Wood in cart).
        PlayerRoadLedger.ForgetYard(existingToken);
        Assert.True(RoadSupplies.TryRestoreYardFromUndo(rec, out ZDO? restoredZdo));
        Assert.NotNull(restoredZdo);
        Assert.Equal((12f, 18f), (restoredZdo!.GetPosition().x, restoredZdo.GetPosition().z));
        Assert.Equal(120, InChest(restoredZdo, "Stone"));
        Assert.Equal(0, InChest(restoredZdo, "Wood")); // Yard piece itself embodies the 20 Wood!
        Assert.Equal("Stone:120", restoredZdo.GetString(RoadSupplies.DepositedHash, string.Empty));
        Assert.Equal(dotsBytes, restoredZdo.GetByteArray(RoadSupplies.DotsHash, null));
        Assert.Equal(reqBytes, restoredZdo.GetByteArray(RoadSupplies.ReqBytesHash, null));
        Assert.NotNull(PlayerRoadLedger.YardOfPlayer("player:1", 1L));

        // 3. Hammering the restored yard converts 100 Stone -> 2 stone_pile + 20 loose Stone.
        GameObject restoredObj = ZNetScene.instance.FindInstance(restoredZdo)!.gameObject;
        RoadSupplies.ReadsBeforeItDrops(restoredObj.GetComponent<WearNTear>()!, restoredObj.GetComponent<Container>()!);
        restoredObj.GetComponent<Container>()!.WireAsTheGame();
        restoredObj.GetComponent<Piece>()!.Hammered();
        Assert.False(Stands(restoredZdo));
        Assert.Equal(2, ZDOMan.instance.Zdos.Count(z => z.Persistent && z.GetPrefab() == "stone_pile".GetStableHashCode()));
        Assert.Equal(20, Lying("Stone"));
    }

    /// <summary>Temporary road-building stations (Workbench, Stonecutter) and vanilla material piles are excluded from own-building proximity warnings, while real buildings remain warned and foreign protection stays untouched.</summary>
    [Fact]
    public void OwnBuildingProximityIgnoresStationsAndMaterialPilesButKeepsRealBuildings()
    {
        Assert.True(PlayerRoadVerifier.IsOwnWarningIgnoredPrefab("piece_stonecutter".GetStableHashCode()));
        Assert.True(PlayerRoadVerifier.IsOwnWarningIgnoredPrefab("piece_workbench".GetStableHashCode()));
        // Every material pile in RoadSuppliesLayout.Materials (stone, wood, marble, metals, coal, treasure) is ignored.
        foreach (string pile in new[] { "stone_pile", "wood_stack", "wood_fine_stack", "wood_core_stack", "wood_yggdrasil_stack", "blackwood_stack", "blackmarble_pile", "grausten_pile", "bar_iron_stack", "bar_copper_stack", "bar_tin_stack", "bar_bronze_stack", "bar_silver_stack", "bar_blackmetal_stack", "coal_pile", "treasure_stack" })
            Assert.True(PlayerRoadVerifier.IsOwnWarningIgnoredPrefab(pile.GetStableHashCode()), pile);

        Assert.False(PlayerRoadVerifier.IsOwnWarningIgnoredPrefab("wood_wall".GetStableHashCode()));
        Assert.False(PlayerRoadVerifier.IsOwnWarningIgnoredPrefab("wood_floor".GetStableHashCode()));
        Assert.False(PlayerRoadVerifier.IsOwnWarningIgnoredPrefab("piece_chest_wood".GetStableHashCode()));
        Assert.False(PlayerRoadVerifier.IsOwnWarningIgnoredPrefab("portal_wood".GetStableHashCode()));
        Assert.False(PlayerRoadVerifier.IsOwnWarningIgnoredPrefab("bed".GetStableHashCode()));

        // RouteMarkPlaces.KeyOf tracks stake position to 1 cm so rope knots never stay 8-10 cm off a newly placed stake.
        int k1 = RouteMarkPlaces.KeyOf((new Vector3(10.00f, 5.00f, 20.00f), 0f));
        int k2 = RouteMarkPlaces.KeyOf((new Vector3(10.04f, 5.00f, 20.04f), 0f));
        Assert.NotEqual(k1, k2);

        // FindClearOffset moves a material pile off a standing player while staying clear of the crane and supply boxes.
        Vector2 cart = RoadSuppliesLayout.DefaultCartLocalOffset;
        Vector2 preferred = cart + new Vector2(2.05f, 0f);
        Vector2 relocated = RoadSuppliesLayout.FindClearOffset(preferred, cart, preferred, Array.Empty<Vector2>());
        Assert.True(Vector2.Distance(relocated, preferred) >= 1.85f);
        Assert.True(relocated.magnitude >= 1.20f);
        Assert.True(Vector2.Distance(relocated, cart) >= 1.50f);
    }

    /// <summary>When player B deposits into a yard chest and hands off to player A, applying the synced chest bytes onto A's ZDO and loading before A deposits preserves both deposits additively (42 + 43 Stone, 185 + 185 Wood).</summary>
    [Fact]
    public void SyncedChestHandoffPreservesPreviousOwnersDepositBeforeSecondPlayerAdds()
    {
        var bill = Bill(wood: 370, stone: 85);
        ZDO yard = Yard(bill, loaded: true);
        Container chest = Chest(yard)!;

        // Client A initially sees an empty chest (m_inventory empty, stale).
        Assert.Equal(0, PlayerRoadFunding.CountInInventory(chest.GetInventory(), "Stone"));
        Assert.Equal(0, PlayerRoadFunding.CountInInventory(chest.GetInventory(), "Wood"));

        // Client B deposited 42 Stone + 185 Wood and sent PR_YardChestSync(items, deposited).
        byte[] bItems = Saved(yard, Bill(wood: 185, stone: 42));
        RoadSupplies.ApplySyncedChest(yard, bItems, "Stone:42,Wood:185");
        RoadSupplies.Size(yard, chest);
        chest.Load();

        // Client A now sees B's exact deposit before adding A's 43 Stone + 185 Wood.
        Assert.Equal(42, PlayerRoadFunding.CountInInventory(chest.GetInventory(), "Stone"));
        Assert.Equal(185, PlayerRoadFunding.CountInInventory(chest.GetInventory(), "Wood"));

        Assert.Equal(43, PlayerRoadFunding.AddTo(chest.GetInventory(), "Stone", 43));
        Assert.Equal(185, PlayerRoadFunding.AddTo(chest.GetInventory(), "Wood", 185));
        chest.Save();
        RoadSupplies.KeepProgress(yard, chest.GetInventory(), bill);

        Assert.Equal(85, InChest(yard, "Stone"));
        Assert.Equal(370, InChest(yard, "Wood"));
        Assert.Equal("Wood:370,Stone:85", yard.GetString(RoadSupplies.DepositedHash, string.Empty));
    }

    /// <summary>A modded client rewriting PR_YardReq on a yard ZDO cannot alter the route built by the server: RoadSupplies.Build builds strictly from the server ledger's RouteBytes.</summary>
    [Fact]
    public void YardBuildUsesServerLedgerRouteAndIgnoresTamperedZdoReqBytes()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: false);
        Fill(yard, Bill(wood: 100));
        byte[] tampered = new PlayerRoadCommitRequest
        {
            PlayerId = "attacker:99",
            CoarsePath = new List<Vector2> { new(999f, 999f), new(1020f, 999f) },
        }.Serialize();
        yard.Set(RoadSupplies.ReqBytesHash, tampered);

        Build(yard, Bill(wood: 100));
        Verified();
        Assert.Equal(new[] { "Built." }, _built);
        Assert.NotNull(_asked);
        Assert.Equal("player:1", _asked!.PlayerId);
        Assert.Equal(new Vector2(0f, 8f), _asked.CoarsePath[1]);
    }

    /// <summary>Destroying a spoofed yard with a victim's token at a different position never erases the victim's ledger record; destroying the real yard at its recorded position forgets it.</summary>
    [Fact]
    public void YardForgetRequiresBothTokenAndPositionMatch()
    {
        ZDO victim = Yard(Bill(wood: 100), loaded: false);
        string token = victim.GetString(RoadSupplies.TokenHash);

        ZDO spoofed = ZDOMan.instance!.CreateNewZDO(new Vector3(500f, 30f, 500f), RoadSupplies.PrefabHash);
        spoofed.Set(RoadSupplies.TokenHash, token);
        Assert.Null(RoadSupplies.Gone(spoofed));
        Assert.NotNull(PlayerRoadLedger.YardOf(token, victim.GetPosition()));

        Assert.NotNull(RoadSupplies.Gone(victim));
        Assert.Null(PlayerRoadLedger.YardOf(token, victim.GetPosition()));
    }

    /// <summary>Undo restore runs through RoadSupplies.Spawn and refuses cleanly when the old spot is blocked by a foreign build/ward, another nearby yard (&lt; 6 m), or chest-row cap overflow.</summary>
    [Fact]
    public void UndoRestoreThroughUnifiedSpawnEnforcesBlockedSpotYardSpacingAndRowCap()
    {
        RoadSupplies.World = _world;
        RoadSupplies.Reset();
        PlayerRoadLedger.Reset();
        ZDOMan.instance!.Zdos.Clear();
        ZNetScene.instance!.Live.Clear();

        GameObject prefab = ZNetScene.instance.AddPrefab(RoadSupplies.PrefabName);
        prefab.AddComponent<ZNetView>();
        prefab.AddComponent<Piece>();
        RoadSupplies.AsAChest(prefab.GetComponent<WearNTear>()!);
        prefab.AddComponent<Container>();

        byte[] reqBytes = new PlayerRoadCommitRequest
        {
            PlayerId = "player:1",
            GuideMarks = new List<Vector2> { new(0f, 0f), new(40f, 0f) },
            CoarsePath = new List<Vector2> { new(0f, 0f), new(40f, 0f) },
        }.Serialize();
        PlayerExtensionRecord MakeRec(string materials) => new(
            "ext-1", "player:1", "island:1", 0f, 0f, 40f, 0f, 40f, 0, 0, 1000L, 1, false, materials,
            new PlayerRoadUndoSnapshot(new List<Vector2> { new(0f, 0f), new(40f, 0f) }, true, 20f, 20f, 0f, 1L, materials, reqBytes, Array.Empty<byte>()));

        // 1. Foreign build/ward callback blocks restore cleanly.
        Assert.False(RoadSupplies.TryRestoreYardFromUndo(MakeRec("Stone:50"), out ZDO? blocked, checkBlocked: (_, _) => "Blocked by another player's building."));
        Assert.Null(blocked);
        Assert.Empty(PlayerRoadLedger.Yards());

        // 2. Another player's yard within 6 m blocks restore cleanly.
        string nearbyToken = PlayerRoadLedger.AddYard("player:2", 2L, new Vector3(23f, 35f, 20f));
        Assert.False(RoadSupplies.TryRestoreYardFromUndo(MakeRec("Stone:50"), out ZDO? tooClose));
        Assert.Null(tooClose);
        PlayerRoadLedger.ForgetYard(nearbyToken, new Vector3(23f, 35f, 20f));

        // 3. Chest-row cap overflow blocks restore cleanly.
        int hugeStone = (RoadSuppliesLayout.MostChestRows * RoadSuppliesLayout.ChestColumns + 10) * 50;
        Assert.False(RoadSupplies.TryRestoreYardFromUndo(MakeRec($"Stone:{hugeStone}"), out ZDO? tooBig));
        Assert.Null(tooBig);

        // 4. Clean spot succeeds and registers server-owned route in ledger.
        Assert.True(RoadSupplies.TryRestoreYardFromUndo(MakeRec("Stone:50"), out ZDO? ok));
        Assert.NotNull(ok);
        PlayerRoadYardRecord? rec = PlayerRoadLedger.YardOf(ok!.GetString(RoadSupplies.TokenHash), ok.GetPosition());
        Assert.NotNull(rec);
        Assert.Equal(reqBytes, rec!.RouteBytes);
    }

    /// <summary>RoadSupplies.Build requests authoritative server-generated preview dots (BuildDots = true) rather than trusting client-writable PR_YardDots, and PlayerRoadLedger caps oversized YardDotsBytes before persisting so Save/Load can never fail.</summary>
    [Fact]
    public void YardBuildRequestsAuthoritativeDotsAndLedgerCapsOversizedUndoDots()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: false);
        Fill(yard, Bill(wood: 100));
        // Client-side tampered oversized PR_YardDots payload on the ZDO must be ignored.
        yard.Set(RoadSupplies.DotsHash, new byte[PlayerRoadLedger.MaxUndoDotsBytes + 4096]);

        Build(yard, Bill(wood: 100));
        Verified();
        Assert.Equal(new[] { "Built." }, _built);
        Assert.NotNull(_asked);
        Assert.True(_asked!.BuildDots);

        // Even if an oversized YardDotsBytes buffer reaches PlayerRoadLedger, it is capped so Serialize/Load round-trips cleanly.
        PlayerRoadLedger.Reset();
        byte[] oversizedDots = new byte[PlayerRoadLedger.MaxUndoDotsBytes + 4096];
        var badSnap = new PlayerRoadUndoSnapshot(
            new List<Vector2> { new(0f, 0f), new(30f, 0f) },
            HasYard: true,
            YardX: 30f,
            YardZ: 0f,
            YardYaw: 0f,
            YardCreatorUid: 1L,
            YardCartMaterials: "Wood:100",
            YardReqBytes: Array.Empty<byte>(),
            YardDotsBytes: oversizedDots);
        PlayerExtensionRecord rec = PlayerRoadLedger.RecordCommit(
            "player:1", "island:1", new Vector2(0f, 0f), new Vector2(30f, 0f),
            30f, 0, 0, 1_700_000_000L, commitId: 1, paidMaterials: "Wood:120", undoSnapshot: badSnap);
        Assert.NotNull(rec.UndoSnapshot);
        Assert.Empty(rec.UndoSnapshot!.YardDotsBytes);

        byte[] persisted = PlayerRoadLedger.Serialize();
        PlayerRoadLedger.Reset();
        PlayerRoadLedger.Load(persisted);
        Assert.True(PlayerRoadLedger.TryGet(rec.ExtensionId, out PlayerExtensionRecord reloaded));
        Assert.NotNull(reloaded.UndoSnapshot);
        Assert.Empty(reloaded.UndoSnapshot!.YardDotsBytes);
    }

    /// <summary>When another connected peer owns the yard chest and has it open (s_inUse != 0), RoadSupplies.Build refuses immediately with $msg_inuse without entering settling or stealing ownership.</summary>
    [Fact]
    public void YardBuildRefusesImmediatelyWhenOwnedByLivePeerAndInUse()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: false);
        Fill(yard, Bill(wood: 100));
        _world.Peers.Add(Another);
        yard.SetOwner(Another);
        yard.Set(ZDOVars.s_inUse, 1);

        bool commitCalled = false;
        string? refusedMsg = null;
        RoadExtensionRefusalCode refusedCode = RoadExtensionRefusalCode.None;
        RoadSupplies.Build(
            yard,
            () => _now,
            (_, _, _, _) => commitCalled = true,
            _ => { },
            (why, _, code) => { refusedMsg = why; refusedCode = code; },
            (_, _) => { });

        Assert.Equal("$msg_inuse", refusedMsg);
        Assert.Equal(RoadExtensionRefusalCode.ServerBusy, refusedCode);
        Assert.False(commitCalled);
        Assert.False(RoadSupplies.IsSettling(yard.m_uid));
        Assert.Empty(_world.Asked);
    }

    /// <summary>Validating a yard inside a ward foreign to its creator marks the yard invalid (clearing dots/ropes and stamping the ward reason) instead of dropping silently, while a non-creator peer blocked by the creator's own ward cannot invalidate the owner's yard.</summary>
    [Fact]
    public void YardValidateBlockedByForeignWardMarksYardInvalidAndClearsDots()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: false);
        byte[] initialDots = RouteDots.Write(new List<PreviewDot>
        {
            new(new Vector3(0f, 35f, 0f), PreviewDotKind.Standard),
            new(new Vector3(4f, 35f, 0f), PreviewDotKind.Standard),
        });
        yard.Set(RoadSupplies.DotsHash, initialDots);
        int revBefore = yard.GetInt(RoadSupplies.RouteRevHash, 0);

        // 1. No ward blocks requester -> unhandled (returns false), yard untouched.
        var notices = new List<string>();
        bool done = false;
        Assert.False(RoadSupplies.TryHandleWardBlockedValidate(
            yard, requesterCreatorUid: 1L, _now, (_, _) => false, notices.Add, onDone: () => done = true));
        Assert.Empty(notices);
        Assert.False(done);
        Assert.Equal(string.Empty, RoadSupplies.InvalidReason(yard));
        Assert.Equal(initialDots, yard.GetByteArray(RoadSupplies.DotsHash, null));

        // 2. Ward belongs to creator (1L): non-creator peer (2L) is blocked, notified, and creator's yard stays valid.
        Assert.True(RoadSupplies.TryHandleWardBlockedValidate(
            yard, requesterCreatorUid: 2L, _now, (_, uid) => uid != 1L, notices.Add, onDone: () => done = true));
        Assert.True(done);
        Assert.Single(notices);
        Assert.Equal(RoadExtensionMessages.YardBlockedByWard, notices[0]);
        Assert.Equal(string.Empty, RoadSupplies.InvalidReason(yard));
        Assert.Equal(initialDots, yard.GetByteArray(RoadSupplies.DotsHash, null));

        // 3. Foreign ward covers the yard for its own creator (1L): yard is marked invalid, dots cleared, RouteRev bumped, and peer notified.
        notices.Clear();
        done = false;
        Assert.True(RoadSupplies.TryHandleWardBlockedValidate(
            yard, requesterCreatorUid: 1L, _now, (_, _) => true, notices.Add, onDone: () => done = true));
        Assert.True(done);
        Assert.Single(notices);
        Assert.Contains(RoadExtensionMessages.YardBlockedByWard, notices[0]);
        Assert.Equal(RoadExtensionMessages.YardBlockedByWard, RoadSupplies.InvalidReason(yard));
        Assert.Empty(yard.GetByteArray(RoadSupplies.DotsHash, null)!);
        Assert.Equal(revBefore + 1, yard.GetInt(RoadSupplies.RouteRevHash, 0));
    }

    /// <summary>Repeated preview decodes for a yard with corrupt PR_YardReq warn at most once per (yardId, payload) even across chest deposits or revision changes, and retry cleanly whenever reqBytes or dotBytes change.</summary>
    [Fact]
    public void YardPreviewDecodeFailureWarnsOncePerYardAndPayload()
    {
        ZDO yard = Yard(Bill(wood: 100), loaded: true);
        ZDOID yardId = yard.m_uid;
        byte[] badReq = { 0x01, 0x02, 0x03, 0x04, 0x05 };
        byte[] badReq2 = { 0x01, 0x02, 0x03, 0x04, 0x06 };
        byte[] goodDots = RouteDots.Write(new List<PreviewDot>
        {
            new(new Vector3(0f, 35f, 0f), PreviewDotKind.Standard),
            new(new Vector3(4f, 35f, 0f), PreviewDotKind.Standard),
        });
        byte[] otherDots = RouteDots.Write(new List<PreviewDot>
        {
            new(new Vector3(0f, 35f, 0f), PreviewDotKind.Standard),
            new(new Vector3(8f, 35f, 0f), PreviewDotKind.Standard),
        });
        byte[] goodReq = new PlayerRoadCommitRequest
        {
            PlayerId = "player:1",
            GuideMarks = new List<Vector2> { new(0f, 0f), new(10f, 0f) },
            CoarsePath = new List<Vector2> { new(0f, 0f), new(10f, 0f) },
        }.Serialize();

        yard.Set(RoadSupplies.ReqBytesHash, badReq);
        yard.Set(RoadSupplies.DotsHash, goodDots);

        // First attempt: fails and returns one warning.
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, yard.GetByteArray(RoadSupplies.ReqBytesHash, null)!, yard.GetByteArray(RoadSupplies.DotsHash, null)!, out _, out _, out string? warn1));
        Assert.NotNull(warn1);
        Assert.Contains("[RoadSuppliesSite] Could not decode yard route preview:", warn1);

        // Repeated attempts with the same payload (including cloned buffers) across chest opens, deposits, closes, and ownership handovers: cached failure, zero warnings.
        yard.Set(ZDOVars.s_inUse, 1);
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, yard.GetByteArray(RoadSupplies.ReqBytesHash, null)!, yard.GetByteArray(RoadSupplies.DotsHash, null)!, out _, out _, out string? afterOpenWarn));
        Assert.Null(afterOpenWarn);

        Fill(yard, Bill(wood: 50));
        RoadSupplies.KeepProgress(yard, Chest(yard)!.GetInventory());
        Assert.Equal("Wood:50", yard.GetString(RoadSupplies.DepositedHash, string.Empty));
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, yard.GetByteArray(RoadSupplies.ReqBytesHash, null)!, yard.GetByteArray(RoadSupplies.DotsHash, null)!, out _, out _, out string? afterDepositWarn));
        Assert.Null(afterDepositWarn);

        yard.Set(ZDOVars.s_inUse, 0);
        yard.SetOwner(Another);
        Assert.Equal(Another, yard.GetOwner());
        for (int i = 0; i < 10; i++)
        {
            Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, (byte[])badReq.Clone(), (byte[])goodDots.Clone(), out _, out _, out string? repeatWarn));
            Assert.Null(repeatWarn);
        }

        // Changing reqBytes to different corrupt bytes: retries cleanly and warns once for the new payload.
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, badReq2, goodDots, out _, out _, out string? warn2));
        Assert.NotNull(warn2);
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, (byte[])badReq2.Clone(), (byte[])goodDots.Clone(), out _, out _, out string? warn2Repeat));
        Assert.Null(warn2Repeat);

        // Changing dotBytes while reqBytes stays corrupt: retries cleanly and warns once for the new (reqBytes, dotBytes) pair.
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, badReq2, otherDots, out _, out _, out string? warn3));
        Assert.NotNull(warn3);
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, badReq2, otherDots, out _, out _, out string? warn3Repeat));
        Assert.Null(warn3Repeat);

        // Changing to valid payload: succeeds, emits no warning, and clears cached failure.
        Assert.True(RoadSupplies.TryDecodeYardPreview(yardId, goodReq, goodDots, out List<PreviewDot>? dots, out List<Vector2>? stakes, out string? okWarn));
        Assert.Null(okWarn);
        Assert.NotNull(dots);
        Assert.Equal(2, dots!.Count);
        Assert.NotNull(stakes);
        Assert.Equal(2, stakes!.Count);

        // Because success cleared the cache, re-encountering corrupt bytes later warns once again.
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, badReq, goodDots, out _, out _, out string? warnAfterClear));
        Assert.NotNull(warnAfterClear);
        Assert.False(RoadSupplies.TryDecodeYardPreview(yardId, badReq, goodDots, out _, out _, out string? warnAfterClearRepeat));
        Assert.Null(warnAfterClearRepeat);
    }

    /// <summary>If chest ownership lapses while a build request waits in the verification queue, Pays reclaims unowned ZDOs synchronously, re-requests handover from a live non-in-use peer cleanly, and refuses with $msg_inuse without stale settling if a live peer opened the chest.</summary>
    [Fact]
    public void YardBuildPaysRecoversFromUnownedAndLivePeerOwnershipLapseWhileQueued()
    {
        // 1. Ownership lapses to unowned (0) while queued -> reclaimed synchronously and road builds.
        ZDO unownedYard = Yard(Bill(wood: 100), loaded: false);
        Fill(unownedYard, Bill(wood: 100));
        Build(unownedYard, Bill(wood: 100));
        unownedYard.SetOwner(0L);
        Verified();
        Assert.Equal(new[] { "Built." }, _built);
        Assert.Empty(_refused);
        Assert.False(RoadSupplies.IsSettling(unownedYard.m_uid));
        Assert.False(Stands(unownedYard));

        // 2. Ownership lapses to another live peer (s_inUse == 0) while queued -> re-requests handover and builds once handed back.
        _built.Clear();
        _world.Peers.Add(Another);
        ZDO handedYard = Yard(Bill(wood: 100), loaded: false);
        Fill(handedYard, Bill(wood: 100));
        Build(handedYard, Bill(wood: 100));
        handedYard.SetOwner(Another);
        handedYard.Set(ZDOVars.s_inUse, 0);
        Verified();
        Assert.Empty(_built);
        Assert.Empty(_refused);
        Assert.Contains(Another, _world.Asked);
        handedYard.SetOwner(ZDOMan.GetSessionID());
        RoadSupplies.Tick(_now += 0.1f);
        Assert.Equal(new[] { "Built." }, _built);
        Assert.Empty(_refused);
        Assert.False(RoadSupplies.IsSettling(handedYard.m_uid));
        Assert.False(Stands(handedYard));

        // 3. Ownership lapses to another live peer who has the chest open (s_inUse != 0) while queued -> refuses cleanly with $msg_inuse and clears settling.
        _built.Clear();
        _refused.Clear();
        ZDO inUseYard = Yard(Bill(wood: 100), loaded: false);
        Fill(inUseYard, Bill(wood: 100));
        Build(inUseYard, Bill(wood: 100));
        inUseYard.SetOwner(Another);
        inUseYard.Set(ZDOVars.s_inUse, 1);
        Verified();
        Assert.Empty(_built);
        Assert.Single(_refused);
        Assert.Contains("$msg_inuse", _refused[0]);
        Assert.False(RoadSupplies.IsSettling(inUseYard.m_uid));
        Assert.True(Stands(inUseYard));
    }
}

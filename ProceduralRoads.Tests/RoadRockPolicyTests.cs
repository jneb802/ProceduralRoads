using System.Collections.Generic;
using UnityEngine;
using Xunit;
namespace ProceduralRoads.Tests;
public class RoadRockPolicyTests
{
    /// <summary>The carve reaches as far past a rock as the widest box: the road's width (4 m, as always), wider than a deck's
    /// half width (a viaduct's and a Dvergr wood deck's, 3 m).</summary>
    [Fact]
    public void TheCarveReachesTheWidestBox() => Assert.Equal(4f, RoadRockPolicy.CarveReach);

    [Theory]
    [InlineData("rock1_mountain")]
    [InlineData("rock2_mountain")]
    [InlineData("rock3_mountain")]
    [InlineData("rock3_mountain_1")]
    [InlineData("rock2_heath")]
    [InlineData("rock4_heath")]
    [InlineData("rock4_forest")]
    [InlineData("Rock_3")]
    [InlineData("Rock_4")]
    [InlineData("Rock_4_plains")]
    [InlineData("rock4_coast")]
    [InlineData("HeathRockPillar")]
    public void NaturalBouldersClearInEveryBiome(string name)
    {
        // One list everywhere: a boulder is cleared whichever biome its centre stands
        // in, so one at a biome border is judged as its road's.
        Assert.True(RoadRockPolicy.CanClear(name,true,false,false,true,true));
        Assert.False(RoadRockPolicy.CanClear(name,false,false,false,true,true));
        Assert.False(RoadRockPolicy.CanClear(name,true,true,false,true,true));
        Assert.False(RoadRockPolicy.CanClear(name,true,false,true,true,true));
    }

    /// <summary>A large rock on the road is the rock clearing's alone: it carves it (whole when small).</summary>
    [Fact]
    public void ALargeRockOnTheRoadIsTheRockClearingsAlone()
    {
        Assert.True(RoadRockPolicy.IsClearableRock("rock1_mountain"));
        Assert.False(RoadRockPolicy.IsClearableRock("Pickable_Stone"));
    }

    /// <summary>
    /// A zone generated with the road: PlaceVegetation asks the clear areas per vegetation entry. The road's keep trees
    /// and small stones off it, but a large rock the rock clearing takes there is placed as in a world without roads (the
    /// rock clearing then carves it). A location's own clear area, which comes first, still keeps it out, as the game's own test (VegetationClearing.InGameArea).
    /// </summary>
    [Fact]
    public void AZoneGeneratedWithTheRoadKeepsItsLargeRocksForTheRockClearing()
    {
        var location = new ZoneSystem.ClearArea(new UnityEngine.Vector3(0f, 0f, 0f), 6f);
        var road = new ZoneSystem.ClearArea(new UnityEngine.Vector3(20f, 0f, 0f), 1.7f);
        var areas = new System.Collections.Generic.List<ZoneSystem.ClearArea> { location, road };
        var onRoad = new UnityEngine.Vector3(20f, 0f, 0.5f);
        var inLocation = new UnityEngine.Vector3(1f, 0f, 1f);
        Assert.True(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 1, 2), onRoad, "Beech1".GetStableHashCode()));
        Assert.True(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 1, 2), onRoad, "Pickable_Stone".GetStableHashCode()));
        foreach (string rock in RoadRockPolicy.KnownRocks)
        {
            Assert.False(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 1, 2), onRoad, rock.GetStableHashCode()), rock);
            // A location's own clear area keeps it out at generation, as the game does (and is never the road's to clear).
            Assert.True(VegetationClearing.InGameArea(new VegetationClearing.ZoneAreas(areas, 1, 2), new UnityEngine.Vector2(inLocation.x, inLocation.z)), rock);
            Assert.False(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 1, 2), inLocation, rock.GetStableHashCode()), rock);
        }
        // Before the roads add theirs, every area is the game's.
        Assert.True(VegetationClearing.InGameArea(new VegetationClearing.ZoneAreas(areas, int.MaxValue, int.MaxValue), new UnityEngine.Vector2(onRoad.x, onRoad.z)));
    }

    /// <summary>
    /// A listed rock on the road is left to the rock clearing at generation in every biome (no biome keeps
    /// one): a boulder in the Ashlands or Deep North and a Mistlands rock in the Plains are placed and
    /// carved as one in its home biome is, never kept off the road as vegetation.
    /// </summary>
    [Fact]
    public void ARockOnTheRoadIsLeftToTheRockClearingAtGenerationInEveryBiome()
    {
        var road = new ZoneSystem.ClearArea(new UnityEngine.Vector3(20f, 0f, 0f), 1.7f);
        var areas = new System.Collections.Generic.List<ZoneSystem.ClearArea> { road };
        var onRoad = new UnityEngine.Vector3(20f, 0f, 0.5f);
        Assert.False(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 0, 1), onRoad, "rock1_mountain".GetStableHashCode()));
        Assert.False(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 0, 1), onRoad, "rock4_coast".GetStableHashCode()));
        Assert.False(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 0, 1), onRoad, "rock_mistlands1".GetStableHashCode()));
        Assert.False(VegetationClearing.InsideClearArea(new VegetationClearing.ZoneAreas(areas, 0, 1), onRoad, "cliff_mistlands1".GetStableHashCode()));
    }

    /// <summary>The rule the generation and server clearings ask is the automatic pass's own: CanClear and
    /// CanClearMistlands for a rock no player or location holds, under a setting that clears.</summary>
    [Fact]
    public void ClearingTakesIsTheAutomaticPassRule()
    {
        foreach (string rock in RoadRockPolicy.KnownRocks)
            {
                bool pass = RoadRockPolicy.CanClear(rock, true, false, false, true, true) ||
                    RoadRockPolicy.CanClearMistlands(rock, RoadRockPolicy.PassClearsMistlandsRocks, RoadRockPolicy.PassClearsMistlandsCliffs,
                        true, false, false, true, true);
                Assert.Equal(pass, RoadRockPolicy.ClearingTakes(rock));
            }
    }

    /// <summary>
    /// A rock through a bridge's deck goes whole wherever it stands: a 49 m rock4_coast in the Mistlands spanning a deck is
    /// taken whole. No biome keeps a rock from the clearing, so the same rock beside a plain road there is carved. The pass (RoadRockProbe) asks these two questions per rock;
    /// its physics cannot run offline.
    /// </summary>
    [Theory]
    [InlineData("rock4_coast")]
    [InlineData("rock1_mountain")]
    [InlineData("rock_mistlands1")]
    [InlineData("cliff_mistlands1")]
    public void ARockThroughADeckGoesWholeAndBesideTheRoadIsCarvedInEveryBiome(string name)
    {
        bool mist = RoadRockPolicy.PassClearsMistlandsRocks, cliffs = RoadRockPolicy.PassClearsMistlandsCliffs;
        bool clears = RoadRockPolicy.CanClear(name, true, false, false, true, true) ||
            RoadRockPolicy.CanClearMistlands(name, mist, cliffs, true, false, false, true, true);
        Assert.True(clears, "the road's rule takes it");
        bool deck = RoadRockPolicy.DeckTakes(name, mist, cliffs, false, false, true, true);
        Assert.True(deck, "the deck takes it");
        Assert.Equal(RoadRockPolicy.Taking.Carve, RoadRockPolicy.HowTaken(clears, deck, onDeck: false, 49.4f, networked: true));
        Assert.Equal(RoadRockPolicy.Taking.RemoveWhole, RoadRockPolicy.HowTaken(clears, deck, onDeck: true, 49.4f, networked: true));
    }

    /// <summary>A listed rock the road's rule keeps (not the world's registered vegetation) still goes whole through a deck,
    /// which takes it whatever the vegetation registration, and stays beside the road.</summary>
    [Theory]
    [InlineData("rock4_coast")]
    [InlineData("rock_mistlands1")]
    [InlineData("cliff_mistlands1")]
    public void ARockTheRoadKeepsGoesWholeThroughADeck(string name)
    {
        bool mist = RoadRockPolicy.PassClearsMistlandsRocks, cliffs = RoadRockPolicy.PassClearsMistlandsCliffs;
        bool clears = RoadRockPolicy.CanClear(name, false, false, false, true, true) ||
            RoadRockPolicy.CanClearMistlands(name, mist, cliffs, false, false, false, true, true);
        Assert.False(clears, "the road's rule keeps it");
        bool deck = RoadRockPolicy.DeckTakes(name, mist, cliffs, false, false, true, true);
        Assert.True(deck, "the deck takes it");
        Assert.Equal(RoadRockPolicy.Taking.Keep, RoadRockPolicy.HowTaken(clears, deck, onDeck: false, 49.4f, networked: true));
        Assert.Equal(RoadRockPolicy.Taking.RemoveWhole, RoadRockPolicy.HowTaken(clears, deck, onDeck: true, 49.4f, networked: true));
    }

    /// <summary>A rock through a deck goes whole; beside the road it is carved, and with no network view
    /// to carve it goes whole, in any biome. A copper or silver deposit is taken exactly as a boulder is.</summary>
    [Theory]
    [InlineData("rock1_mountain")]
    [InlineData("rock4_copper")]
    [InlineData("silvervein")]
    public void EveryRockThroughADeckGoesWholeADepositToo(string name)
    {
        bool clears = RoadRockPolicy.CanClear(name, true, false, false, true, true);
        bool deck = RoadRockPolicy.DeckTakes(name, true, true, false, false, true, true);
        Assert.True(clears && deck);
        Assert.Equal(RoadRockPolicy.Taking.Carve, RoadRockPolicy.HowTaken(clears, deck, onDeck: false, 40f, networked: true));
        Assert.Equal(RoadRockPolicy.Taking.RemoveWhole, RoadRockPolicy.HowTaken(clears, deck, onDeck: true, 40f, networked: true));
        Assert.Equal(RoadRockPolicy.Taking.RemoveWhole, RoadRockPolicy.HowTaken(clears, deck, onDeck: false, 40f, networked: false));
    }

    /// <summary>
    /// A location's keep wins over every way a rock is taken, whichever box meets it first. The pass visits the road's boxes
    /// before the structures' (RockClearances.Near), so a road box whose point is in no location's footprint may judge a location
    /// rock first (one the road keeps but a deck takes, such as a 49 m rock4_coast in the Mistlands, through a staircase's
    /// deck on the location's approach). An approach box keeps it whatever the first decided (RoadRockHit.Revisited), as a rock
    /// judged first on the approach is kept from the start; the same for a rock the road clears. No biome keeps a rock from
    /// the clearing, so the road-kept case is a listed rock that is not the world's registered vegetation
    /// (<paramref name="vegetation"/> false). Unprotected, both are taken: whole through a deck, and beside it carved, the
    /// road-kept one kept.
    /// </summary>
    [Theory]
    [InlineData("rock4_coast", false, false, true)]
    [InlineData("rock4_coast", false, true, true)]
    [InlineData("rock4_coast", false, false, false)]
    [InlineData("rock4_coast", false, true, false)]
    [InlineData("rock4_coast", true, false, true)]
    [InlineData("rock4_coast", true, true, true)]
    [InlineData("rock4_coast", true, false, false)]
    [InlineData("rock4_coast", true, true, false)]
    [InlineData("rock1_mountain", true, false, true)]
    [InlineData("rock1_mountain", true, true, true)]
    [InlineData("rock1_mountain", true, false, false)]
    [InlineData("rock1_mountain", true, true, false)]
    public void ALocationsKeepWinsOverEveryTakingWhicheverBoxJudgesFirst(string name, bool vegetation, bool approachFirst, bool kept)
    {
        bool mist = RoadRockPolicy.PassClearsMistlandsRocks, cliffs = RoadRockPolicy.PassClearsMistlandsCliffs;
        bool roadClears = vegetation;
        var natural = vegetation ? new HashSet<string> { name } : new HashSet<string>();
        RoadRockHit Judge(bool approach) => RoadRockHit.Judged(name, 49.4f, new[] { name }, natural, mist, cliffs,
            locationChild: false, inLocationArea: true, keptOnApproach: approach && kept ? "large" : null,
            piece: false, hasView: true, validView: true);
        RoadRockHit first = Judge(approachFirst);
        if (!approachFirst) Assert.Equal(roadClears, first.Clears);
        Assert.True(approachFirst && kept || first.DeckTakes, "a deck takes it unless the location holds it");
        // The second box: the approach's when the road's came first, else the road's.
        RoadRockHit hit = first.Revisited(!approachFirst, name, _ => kept ? "large" : null);

        RoadRockPolicy.Taking Taken(bool onDeck) => RoadRockPolicy.HowTaken(hit.Clears, hit.DeckTakes, onDeck, hit.Size, networked: true);
        if (kept)
        {
            Assert.Equal(RoadRockPolicy.Taking.Keep, Taken(onDeck: true));
            Assert.Equal(RoadRockPolicy.Taking.Keep, Taken(onDeck: false));
            Assert.Contains("the location's own rock", hit.Verdict);
            return;
        }
        Assert.Equal(RoadRockPolicy.Taking.RemoveWhole, Taken(onDeck: true));
        Assert.Equal(roadClears ? RoadRockPolicy.Taking.Carve : RoadRockPolicy.Taking.Keep, Taken(onDeck: false));
    }

    /// <summary>A rock outside every location area is no location's: an approach box does not ask the location about it, and it is
    /// taken as the first box judged it.</summary>
    [Fact]
    public void ARockOutsideALocationAreaIsNoLocationsOnItsApproach()
    {
        RoadRockHit first = RoadRockHit.Judged("rock4_coast", 49.4f, new[] { "rock4_coast" },
            new HashSet<string> { "rock4_coast" }, RoadRockPolicy.PassClearsMistlandsRocks, RoadRockPolicy.PassClearsMistlandsCliffs,
            locationChild: false, inLocationArea: false, keptOnApproach: null, piece: false, hasView: true, validView: true);
        RoadRockHit hit = first.Revisited(true, 0, _ => throw new Xunit.Sdk.XunitException("asked the location about a rock outside its area"));
        Assert.Equal(RoadRockPolicy.Taking.RemoveWhole, RoadRockPolicy.HowTaken(hit.Clears, hit.DeckTakes, onDeck: true, hit.Size, networked: true));
    }

    /// <summary>A fractured rock's object is renamed by MineRock5.Awake ("___MineRock5 m_meshFilter"): its prefab is read from
    /// its ZDO (RoadRockCarve.Prefab), the one name the pass judges it by and the prefab whose box a location keeps it by
    /// (RoadRockProbe.KeptOnApproach). Read by the object's name, as the approach keep did until now, it has none, and a
    /// location's own fractured rock (any rock an earlier carve split) was not kept on its approach.</summary>
    [Fact]
    public void ARenamedFracturedRockIsKnownByItsSavedPrefab()
    {
        using var world = new Valheim.Testing.Doubles.ValheimWorldScope().WithZdos().WithScene();
        GameObject prefab = ZNetScene.instance!.AddPrefab("rock1_mountain");
        var renamed = new GameObject("___MineRock5 m_meshFilter");
        var view = new ZNetView(ZDOMan.instance!.CreateNewZDO(Vector3.zero, "rock1_mountain".GetStableHashCode()));
        Assert.Same(prefab, RoadRockCarve.Prefab(renamed, view));
        Assert.Equal("rock1_mountain", RoadRockCarve.PrefabName(renamed, view));
        Assert.Null(RoadRockCarve.Prefab(renamed, null));
        // An untouched rock, and one with no view, by its object's name.
        Assert.Same(prefab, RoadRockCarve.Prefab(new GameObject("rock1_mountain(Clone)"), null));
    }

    /// <summary>What still keeps a rock through a deck: a location holding it (a part of a location, a location's own rock on its
    /// approach), a player's piece, a not yet valid rock, and anything the clearing does not know as a rock.</summary>
    [Fact]
    public void ADeckKeepsALocationsAndAPlayersRock()
    {
        const string name = "rock4_coast";
        bool Deck(bool protectedLocation, bool piece, bool valid) =>
            RoadRockPolicy.DeckTakes(name, true, true, protectedLocation, piece, true, valid);
        Assert.False(Deck(protectedLocation: true, piece: false, valid: true), "a location's own rock");
        Assert.False(Deck(protectedLocation: false, piece: true, valid: true), "a player's piece");
        Assert.False(Deck(protectedLocation: false, piece: false, valid: false), "not yet valid");
        foreach (string other in new[] { "MineRock_Tin", "Beech1", "Pickable_Stone", "rock1_mountain_frac" })
            Assert.False(RoadRockPolicy.DeckTakes(other, true, true, false, false, true, true), other);
        Assert.Equal(RoadRockPolicy.Taking.Keep, RoadRockPolicy.HowTaken(false, false, onDeck: true, 49.4f, networked: true));
    }

    /// <summary>
    /// Copper and silver deposits are carved like boulders (this replaces "resource rocks stay").
    /// Each is a Destructible whose first hit swaps it for a networked fractured MineRock5, which the carve handles
    /// as it does a boulder; tin is a MineRock_Tin with no fractured version and stays.
    /// </summary>
    [Theory]
    [InlineData("rock4_copper")]
    [InlineData("silvervein")]
    [InlineData("rock3_silver")]
    public void CopperAndSilverDepositsAreCarvedLikeBoulders(string name)
    {
        Assert.True(RoadRockPolicy.IsClearableRock(name));
        Assert.Contains(name, RoadRockPolicy.KnownRocks);
        Assert.True(RoadRockPolicy.CanClear(name, true, false, false, true, true));
        Assert.False(RoadRockPolicy.CanClear(name, false, false, false, true, true));
        Assert.False(RoadRockPolicy.CanClear(name, true, true, false, true, true));
        Assert.False(RoadRockPolicy.CanClear(name, true, false, true, true, true));
        Assert.True(RoadRockPolicy.ClearingTakes(name));
        // Placed with the zone, left to the rock clearing rather than kept off the road with the vegetation.
        Assert.True(VegetationClearing.LeftToRockClearing(name.GetStableHashCode()));
        Assert.True(ServerBakePlanner.BringsRockAlive(name, playerCreated: false, new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<string>>()));
        // A fractured deposit (carved or mined) is judged as the deposit that fractures into it.
        var map = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<string>>
            { [name + "_frac"] = new() { name } };
        Assert.Equal(new[] { name }, RoadRockPolicy.PolicyNames(name + "_frac", map));
    }

    /// <summary>
    /// A copper or silver deposit in the road is carved, or removed whole, by the same size rule as a boulder: just under
    /// <see cref="RoadRockPolicy.CarveMinSize"/> it goes whole, at it and over it is carved, and with no network view to
    /// carve it goes whole whatever its size. No ore is kept back for it (it was carved whatever its size and never removed whole).
    /// </summary>
    [Theory]
    [InlineData("rock4_copper")]
    [InlineData("silvervein")]
    [InlineData("rock3_silver")]
    public void ADepositIsTakenByTheSizeRuleABoulderIs(string name)
    {
        float under = System.BitConverter.ToSingle(System.BitConverter.GetBytes(System.BitConverter.ToInt32(System.BitConverter.GetBytes(RoadRockPolicy.CarveMinSize), 0) - 1), 0);
        foreach (float size in new[] { 3f, under, RoadRockPolicy.CarveMinSize, RoadRockPolicy.CarveMinSize + 1f })
            foreach (bool networked in new[] { true, false })
            {
                RoadRockPolicy.Taking Take(string rock)
                {
                    bool clears = RoadRockPolicy.CanClear(rock, true, false, false, networked, true);
                    Assert.True(clears, rock);
                    return RoadRockPolicy.HowTaken(clears, deckTakes: true, onDeck: false, size, networked);
                }
                var boulder = Take("rock4_forest");
                Assert.Equal(boulder, Take(name));
                Assert.Equal(networked && size >= RoadRockPolicy.CarveMinSize ? RoadRockPolicy.Taking.Carve : RoadRockPolicy.Taking.RemoveWhole, boulder);
            }
    }

    [Fact]
    public void TinIsNotCarved()
    {
        Assert.False(RoadRockPolicy.IsClearableRock("MineRock_Tin"));
        Assert.DoesNotContain("MineRock_Tin", RoadRockPolicy.KnownRocks);
        Assert.False(RoadRockPolicy.ClearingTakes("MineRock_Tin"));
    }

    [Theory]
    [InlineData("MineRock_Obsidian")]
    [InlineData("MineRock_Tin")]
    [InlineData("MineRock_Copper")]
    [InlineData("rock4_copper_frac")]
    [InlineData("silvervein_frac")]
    [InlineData("rock3_silver_frac")]
    [InlineData("rock1_mountain_frac")]
    [InlineData("rock2_heath_frac")]
    [InlineData("rock4_forest_frac")]
    [InlineData("Rock_3_frac")]
    [InlineData("Rock_3_deepnorth")]
    [InlineData("RockDolmen_1")]
    [InlineData("rock_3")]
    [InlineData("wood_floor")]
    public void TinFragmentsAndUnrecognisedSceneryStay(string name) =>
        Assert.False(RoadRockPolicy.CanClear(name,true,false,false,true,true));

    [Theory]
    [InlineData("rock1_mountain")]
    [InlineData("rock2_heath")]
    [InlineData("rock4_forest")]
    [InlineData("Rock_3")]
    public void ARockNotYetLoadedIsKept(string name)
    {
        Assert.False(RoadRockPolicy.CanClear(name,true,false,false,true,false));
        Assert.True(RoadRockPolicy.CanClear(name,true,false,false,false,false));
    }

    [Theory]
    [InlineData("rock_mistlands1", true, false)]
    [InlineData("rock_mistlands2", true, false)]
    [InlineData("cliff_mistlands1", false, true)]
    [InlineData("cliff_mistlands2", false, true)]
    public void MistlandsRocksAndCliffsClearSeparatelyInEveryBiome(string name, bool rocks, bool cliffs)
    {
        Assert.True(RoadRockPolicy.CanClearMistlands(name,rocks,cliffs,true,false,false,true,true));
        Assert.True(RoadRockPolicy.CanClearMistlands(name,true,true,true,false,false,true,true));
        Assert.False(RoadRockPolicy.CanClearMistlands(name,cliffs,rocks,true,false,false,true,true));
        Assert.False(RoadRockPolicy.CanClearMistlands(name,false,false,true,false,false,true,true));
        Assert.False(RoadRockPolicy.CanClearMistlands(name,true,true,false,false,false,true,true));
        Assert.False(RoadRockPolicy.CanClearMistlands(name,true,true,true,true,false,true,true));
        Assert.False(RoadRockPolicy.CanClearMistlands(name,true,true,true,false,true,true,true));
        Assert.False(RoadRockPolicy.CanClear(name,true,false,false,true,true));
    }

    [Theory]
    [InlineData("rock1_mountain")]
    [InlineData("YggaShoot1")]
    [InlineData("Dverger")]
    [InlineData("cliff_mistlands1_creep")]
    public void TheMistlandsPathTakesNothingElse(string name) =>
        Assert.False(RoadRockPolicy.CanClearMistlands(name,true,true,true,false,false,true,true));

    [Fact]
    public void AFracturedRockIsJudgedAsTheRocksThatFractureIntoIt()
    {
        // A carved rock is its fractured copy; the next clearing pass must still
        // recognise it, or chunks left in the road are never finished (four
        // carved rocks once read "not a listed natural boulder").
        var map = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<string>>
        {
            ["rock1_mountain_frac"] = new() { "rock1_mountain" },
            ["rock4_forest_frac"] = new() { "rock4_forest", "rock_mistlands2" },
        };
        Assert.Equal(new[] { "rock1_mountain" }, RoadRockPolicy.PolicyNames("rock1_mountain_frac", map));
        Assert.Equal(new[] { "rock4_forest", "rock_mistlands2" }, RoadRockPolicy.PolicyNames("rock4_forest_frac", map));
        Assert.Equal(new[] { "rock4_copper_frac" }, RoadRockPolicy.PolicyNames("rock4_copper_frac", map));
        Assert.Equal(new[] { "rock2_mountain" }, RoadRockPolicy.PolicyNames("rock2_mountain", map));
        Assert.True(RoadRockPolicy.CanClear(RoadRockPolicy.PolicyNames("rock1_mountain_frac", map)[0], true, false, false, true, true));
    }

    [Fact]
    public void ClearanceFacesAlongTheRoad()
    {
        // The clearance box is turned to the road's heading: toward the nearest
        // other stored point, ignoring duplicates (points are stored once per
        // grid cell they touch) and anything beyond 3 m.
        var here = new RoadSpatialGrid.RoadPoint(new UnityEngine.Vector2(10f, 10f), 4f, 0f);
        var all = new System.Collections.Generic.List<RoadSpatialGrid.RoadPoint>
        {
            here,
            new(new UnityEngine.Vector2(10.1f, 10f), 4f, 0f),   // a duplicate of this point
            new(new UnityEngine.Vector2(10f, 11f), 4f, 0f),     // the next point, north
            new(new UnityEngine.Vector2(14f, 10f), 4f, 0f),     // too far
        };
        var dir = RoadRockPolicy.Heading(here, all);
        Assert.Equal(0f, dir.x, 3);
        Assert.Equal(1f, dir.y, 3);
    }

    /// <summary>A 4 m road's clearance: its solid paint, 3.4 m.</summary>
    private static readonly float Clearance4m = 4f * RoadConstants.RoadPaintOuterRatio;

    private static System.Collections.Generic.List<int> Open(float width, params int[][] strips)
    {
        var blockers = new System.Collections.Generic.List<System.Collections.Generic.IReadOnlyCollection<int>>();
        foreach (var s in strips) blockers.Add(s);
        return RoadRockPolicy.ChunksInTheWay(blockers, width, new System.Collections.Generic.HashSet<int>());
    }

    /// <summary><paramref name="count"/> strips; chunk <paramref name="chunk"/> in strips <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static int[][] Strips(int count, params (int chunk, int from, int to)[] rocks)
    {
        var strips = new int[count][];
        for (int s = 0; s < count; s++)
        {
            var here = new System.Collections.Generic.List<int>();
            foreach (var (chunk, from, to) in rocks) if (s >= from && s <= to) here.Add(chunk);
            strips[s] = here.ToArray();
        }
        return strips;
    }

    [Fact]
    public void ACarveLeavesTheSmallestWayAPlayerFitsThrough()
    {
        // The smallest possible hole in the rock the player can
        // reliably fit through. The player is 0.98 m wide; the way left is 1.5 m.
        Assert.True(RoadRockPolicy.MinOpening > RoadRockPolicy.PlayerWidth + 0.4f);
        Assert.True(RoadRockPolicy.ClearanceHeight > RoadRockPolicy.PlayerHeight);
        // A 4 m road's 3.4 m clearance in 20 strips of 0.17 m: the way is the 10
        // strips reaching within 0.75 m of the centre line, 1.7 m, as wide as
        // the open run it was, and centred.
        Assert.Equal((5, 14), RoadRockPolicy.WayStrips(20, Clearance4m));
        var rock = new int[20][];
        for (int s = 0; s < 20; s++) rock[s] = new[] { s };
        var taken = Open(Clearance4m, rock);
        Assert.Equal(new[] { 9, 10, 8, 11, 7, 12, 6, 13, 5, 14 }, taken);   // from the middle out
        // A clearance no wider than the way is opened in full.
        Assert.Equal((0, 19), RoadRockPolicy.WayStrips(20, 1.5f));
        Assert.Equal((0, 9), RoadRockPolicy.WayStrips(10, 1f));
        // The way is centred on every width a road or staircase has.
        for (float w = 1.6f; w <= 8f; w += 0.1f)
        {
            var (first, last) = RoadRockPolicy.WayStrips(20, w);
            Assert.Equal(19 - last, first);
            Assert.True((last - first + 1) * w / 20 >= RoadRockPolicy.MinOpening - 1e-3f);
        }
    }

    [Fact]
    public void ARockOnTheCentreLineLosesItsChunksThereThoughTheRoadBesideItIsOpen()
    {
        // in game: copper deposits kept chunks 0.3-2 m over the road's
        // centre line, the other half of the road open beside them. Chunk 1
        // reaches from the left edge to the centre line (strips 0-9 of 20),
        // chunk 2 from the right edge to 0.5 m short of it (strips 13-19).
        var taken = Open(Clearance4m, Strips(20, (1, 0, 9), (2, 13, 19)));
        Assert.Equal(new[] { 1, 2 }, taken);
        // Alone, with the right half of the road open, chunk 1 still goes.
        Assert.Equal(new[] { 1 }, Open(Clearance4m, Strips(20, (1, 0, 9))));
    }

    [Fact]
    public void AnEdgeIntrusionBesideTheWayStays()
    {
        // Chunk 1 covers the left 5 of 20 strips, chunk 2 the right 4: both
        // stop short of the way, nothing goes.
        Assert.Empty(Open(Clearance4m, Strips(20, (1, 0, 4), (2, 16, 19))));
        // One strip into the way is enough to go.
        Assert.Equal(new[] { 1 }, Open(Clearance4m, Strips(20, (1, 0, 5))));
    }

    [Fact]
    public void AChunkAlreadyTakenIsNotTakenAgain()
    {
        var removed = new System.Collections.Generic.HashSet<int> { 1 };
        var blockers = new System.Collections.Generic.List<System.Collections.Generic.IReadOnlyCollection<int>>();
        foreach (var s in Strips(20, (1, 8, 11), (2, 10, 10))) blockers.Add(s);
        Assert.Equal(new[] { 2 }, RoadRockPolicy.ChunksInTheWay(blockers, Clearance4m, removed));
        Assert.Equal(2, removed.Count);
    }

    [Fact]
    public void AWholeRockStandingInTheWayIsNotPutBack()
    {
        // in game: two copper deposits were swapped for their fractured
        // copies, no chunk of either was in the way, and the whole rock was put
        // back with its collider 0.3-2 m over the road's centre line.
        Assert.False(RoadRockPolicy.RestoresWholeRock(0, wholeRockInTheWay: true));
        Assert.True(RoadRockPolicy.RestoresWholeRock(0, wholeRockInTheWay: false));
        Assert.False(RoadRockPolicy.RestoresWholeRock(3, wholeRockInTheWay: false));
    }

    private static UnityEngine.Vector2 V(float x, float z) => new UnityEngine.Vector2(x, z);

    [Fact]
    public void ARockReachingOutOfItsZoneWidensTheProbe()
    {
        // Measured on a server-generated world: rock1_mountain rooted at
        // (9374.75, 1452.07), zone (146,23), collider x 9363.25-9394.85,
        // z 1440.77-1463.87, over the road centre at (9376.53, 1442.44) ..
        // (9383.27, 1458.90), which lie in zone (147,23): outside the terrain
        // its zone is generated with. It was never judged.
        var rockZone = ZoneSystem.GetZone(new UnityEngine.Vector3(9374.75f, 0f, 1452.07f));
        Assert.Equal(new Vector2s(146, 23), rockZone);
        var c3 = ZoneSystem.GetZonePos(rockZone);
        var centre = V(c3.x, c3.z);
        foreach (var p in new[] { V(9376.53f, 1442.44f), V(9383.27f, 1458.90f) })
            Assert.NotEqual(rockZone, ZoneSystem.GetZone(new UnityEngine.Vector3(p.x, 0f, p.y)));
        float reach = RoadRockPolicy.OwnObjectsReach(centre, new[] { (V(9363.25f, 1440.77f), V(9394.85f, 1463.87f)) }, 46f, 4f);
        Assert.True(reach > 60f && reach < 66f, $"reach {reach}");
        // A zone whose rocks all stand well inside keeps the corner radius.
        Assert.Equal(46f, RoadRockPolicy.OwnObjectsReach(centre, new[] { (V(9330f, 1460f), V(9350f, 1480f)) }, 46f, 4f));
        Assert.Equal(46f, RoadRockPolicy.OwnObjectsReach(centre, new (UnityEngine.Vector2, UnityEngine.Vector2)[0], 46f, 4f));
    }

    [Fact]
    public void TheRoadUnderARockBeyondTheCornerRadiusIsReached()
    {
        // The second measured rock: rooted at (9062.70, 1189.81), zone (142,19),
        // over the road at (9066.65, 1174.68) and (9058.61, 1178.70), zone
        // (142,18): 46.5 and 47.5 m from its zone's centre, beyond the 46 m the
        // pass looked. Its collider holds at least its root and reaches those
        // points (the smallest bounds that can be).
        var rockZone = ZoneSystem.GetZone(new UnityEngine.Vector3(9062.70f, 0f, 1189.81f));
        Assert.Equal(new Vector2s(142, 19), rockZone);
        var c3 = ZoneSystem.GetZonePos(rockZone);
        var centre = V(c3.x, c3.z);
        var road = new[] { V(9066.65f, 1174.68f), V(9058.61f, 1178.70f) };
        foreach (var p in road) Assert.True((p - centre).magnitude > 46f);
        float reach = RoadRockPolicy.OwnObjectsReach(centre, new[] { (V(9058.61f, 1174.68f), V(9066.65f, 1189.81f)) }, 46f, 4f);
        foreach (var p in road) Assert.True((p - centre).magnitude <= reach, $"{p.x},{p.y} beyond {reach}");
    }

    [Fact]
    public void EveryRoadPointWhoseClearanceMeetsTheBoundsIsWithinReach()
    {
        // The clearance is paint-wide (0.85 of the width) and 1.2 m long: for
        // roads up to 8 m it lies within 4 m of its point, so a point whose
        // clearance can touch the bounds is within 4 m of them.
        var rng = new System.Random(7);
        var centre = V(0f, 0f);
        for (int n = 0; n < 2000; n++)
        {
            float x0 = (float)(rng.NextDouble() * 64 - 32), z0 = (float)(rng.NextDouble() * 64 - 32);
            float x1 = x0 + (float)(rng.NextDouble() * 35), z1 = z0 + (float)(rng.NextDouble() * 35);
            float reach = RoadRockPolicy.OwnObjectsReach(centre, new[] { (V(x0, z0), V(x1, z1)) }, 46f, 4f);
            float w = (float)(1 + rng.NextDouble() * 7);
            float corner = (float)System.Math.Sqrt(System.Math.Pow(w * 0.5f * RoadConstants.RoadPaintOuterRatio, 2) + 0.36);
            Assert.True(corner <= 4f);
            // A point just touching the bounds from outside, anywhere round them.
            float px = (float)(x0 - corner + rng.NextDouble() * (x1 - x0 + 2 * corner));
            float pz = (float)(z0 - corner + rng.NextDouble() * (z1 - z0 + 2 * corner));
            Assert.True(V(px, pz).magnitude <= reach + 1e-3f, $"({px},{pz}) beyond {reach}");
        }
    }

    private sealed class FlatGround : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override void GetRiverWeight(float x, float z, out float w, out float width) { w = 0f; width = 0f; }
    }

    /// <summary>
    /// A rock rooted in a roadless zone, reaching over the road next door: a Mountain road runs 16 m inside zone (0,0),
    /// along its border with zone (1,0). The road's zone is probed first, while (1,0) is not generated yet; (1,0) is
    /// generated later with a 40 m rock1_mountain rooted 5 m inside it, across the road. Looking at (1,0) only for road in
    /// its own terrain reach or a structure 46 m round its centre would find neither and leave the rock on the road, so the
    /// live pass asks what the server's ghost and saved-rock passes ask
    /// (RoadRockPolicy.OwnRockReach, RoadRockPolicy.RoadWithin): a road within its own rocks' reach, probed that far.
    /// </summary>
    [Fact]
    public void ARoadlessZoneWhoseRockReachesTheRoadNextDoorIsLookedAtThatFar()
    {
        RoadSpatialGrid.Clear();
        var made = new List<GameObject>();
        try
        {
            var road = new List<Vector2>();
            for (float z = -40f; z <= 40f; z += 4f) road.Add(new Vector2(16f, z));
            Assert.True(RoadSpatialGrid.AddRoadPath(road, 4f, new FlatGround(), RoadRules.Plain, null, null));
            var roadZone = new Vector2s(0, 0);
            var rockZone = new Vector2s(1, 0);
            Vector3 centre = ZoneSystem.GetZonePos(rockZone);
            Assert.NotEmpty(RoadSpatialGrid.GetRoadPointsInZone(roadZone));
            // The road is outside the rock zone's terrain and more than its corner reach from its centre.
            Assert.Empty(RoadSpatialGrid.GetRoadPointsInZone(rockZone));
            Assert.Empty(RoadSpatialGrid.GetRoadPointsNearPosition(centre, RoadRockPolicy.ZoneCornerReach));

            GameObject Rock(string name, Vector3 at, Vector3 size)
            {
                var go = new GameObject(name + "(Clone)");
                go.transform.position = at;
                go.AddComponent<BoxCollider>().size = size;
                made.Add(go);
                return go;
            }
            var none = new Dictionary<string, List<string>>();
            // Only rocks standing well inside: the zone keeps the corner reach and is not looked at.
            var inside = Rock("rock1_mountain", new Vector3(64f, 40f, 0f), new Vector3(10f, 8f, 10f));
            var tree = Rock("Beech1", new Vector3(37f, 40f, 0f), new Vector3(40f, 8f, 40f));
            float small = RoadRockPolicy.OwnRockReach(centre, new[] { inside, tree }, none);
            Assert.Equal(RoadRockPolicy.ZoneCornerReach, small);
            Assert.False(RoadRockPolicy.ZoneNeedsLook(rockZone, centre, small));

            // The 40 m rock rooted 5 m inside (1,0), its body over the road in (0,0).
            var big = Rock("rock1_mountain", new Vector3(37f, 40f, 0f), new Vector3(40f, 20f, 40f));
            Assert.Equal(rockZone, ZoneSystem.GetZone(big.transform.position));
            float reach = RoadRockPolicy.OwnRockReach(centre, new[] { inside, tree, big }, none);
            Assert.True(reach > RoadRockPolicy.ZoneCornerReach, $"reach {reach}");
            Assert.True(RoadRockPolicy.ZoneNeedsLook(rockZone, centre, reach));
            // Every road point under the rock is within the probe's radius.
            var under = RoadSpatialGrid.GetRoadPointsInZone(roadZone).FindAll(p => p.p.x >= 17f - 4f && p.p.y >= -20f && p.p.y <= 20f);
            Assert.NotEmpty(under);
            foreach (var p in under)
                Assert.True(new Vector2(p.p.x - centre.x, p.p.y - centre.z).magnitude <= reach, $"({p.p.x},{p.p.y}) beyond {reach}");
            // The server's ghost pass asks the same question of the same reach.
            Assert.Equal(1, ServerBakePlanner.ProbeGhostRocks(centre, reach, settle: false, () => 1));
            Assert.Equal(0, ServerBakePlanner.ProbeGhostRocks(centre, small, settle: false, () => 1));
        }
        finally
        {
            foreach (var go in made) Object.DestroyImmediate(go);
            RoadSpatialGrid.Clear();
        }
    }

    [Fact]
    public void EveryKnownRockWidensTheProbeAndNothingElse()
    {
        foreach (string name in RoadRockPolicy.KnownRocks) Assert.True(RoadRockPolicy.IsClearableRock(name), name);
        foreach (string name in new[] { "rock1_mountain_frac", "MineRock_Tin", "Beech1", "cliff_mistlands1_creep" })
            Assert.False(RoadRockPolicy.IsClearableRock(name), name);
    }

    /// <summary>
    /// Nothing in a zone explored before the road network is ever taken, by the zone's own pass or by a neighbour's that
    /// reaches over the border: a box (a zone's centre, a rock's chunk, vegetation) any of whose body is there may not be
    /// touched. The physics pass itself (RoadRockClearing, RoadRockProbe, RoadRockCarve per chunk) asks this one question; it
    /// cannot run offline, so it is checked in game.
    /// </summary>
    [Fact]
    public void ACutoffZoneKeepsItsRocks()
    {
        using var world = new Valheim.Testing.Doubles.ValheimWorldScope().WithZoneSystem();
        NetworkCutoff.Forget();
        try
        {
            NetworkCutoff.SnapshotWorld(new[] { new Vector2s(0, 0) });
            NetworkCutoff.UseLoadedNetwork(7, null);
            static bool May(float x, float z, float half) =>
                RoadRockPolicy.MayTouch(new UnityEngine.Vector3(x - half, 28f, z - half), new UnityEngine.Vector3(x + half, 32f, z + half));
            Assert.False(May(10f, -20f, 2f), "a boulder in the explored zone");
            Assert.False(May(-31f, 31f, 0.5f), "its corner");
            Assert.True(May(70f, 0f, 2f), "a boulder next door, generated with the network");
            Assert.False(May(35f, 0f, 4f), "a chunk next door, its body over the border");
            Assert.True(May(37f, 0f, 4f), "one whose body stops short of it");
            Assert.False(RoadRockPolicy.ZoneNeedsLook(new Vector2s(0, 0), new UnityEngine.Vector3(0f, 30f, 0f), RoadRockPolicy.ZoneCornerReach), "the explored zone's own pass");
        }
        finally { NetworkCutoff.Forget(); }
    }

    /// <summary>
    /// A rock is judged by its root's zone and its body's. Rooted in a
    /// zone generated with the network, its far side reaching an explored zone, it is its root zone's new rock: the pass
    /// carves what the road needs of it (the road's boxes are never in an explored zone) and takes no chunk there, so it is
    /// never removed whole, whatever its size, a deck's either, and with no network view to carve it is kept. Rooted in the
    /// explored zone (the mirror case: a players' rock reaching over the road next door), it is kept whole. Either
    /// way the line is listed, so it is logged once.
    /// </summary>
    [Fact]
    public void ARockRootedInNewLandIsCarvedThoughItsFarSideReachesExploredLand()
    {
        using var world = new Valheim.Testing.Doubles.ValheimWorldScope().WithZoneSystem();
        NetworkCutoff.Forget();
        try
        {
            NetworkCutoff.SnapshotWorld(new[] { new Vector2s(0, 0) });
            NetworkCutoff.UseLoadedNetwork(7, null);
            static RoadRockPolicy.OldLand Of(float rootX, float half) => RoadRockPolicy.OldLandOf(new UnityEngine.Vector3(rootX, 30f, 0f),
                new UnityEngine.Vector3(rootX - half, 28f, -half), new UnityEngine.Vector3(rootX + half, 48f, half));
            Assert.Equal(RoadRockPolicy.OldLand.None, Of(70f, 17f));
            Assert.Equal(RoadRockPolicy.OldLand.FarSide, Of(45f, 17f));   // rooted 13 m into the new zone, 4 m over the border
            Assert.Equal(RoadRockPolicy.OldLand.Rooted, Of(28f, 17f));    // the mirror: rooted 4 m inside the explored zone
            Assert.Equal(RoadRockPolicy.OldLand.Rooted, Of(10f, 2f));

            var natural = new HashSet<string> { "rock1_mountain" };
            RoadRockHit judged = RoadRockHit.Judged("rock1_mountain", 35f, new[] { "rock1_mountain" }, natural, true, true,
                false, false, null, false, true, true);
            Assert.True(judged.Clears);
            RoadRockHit farSide = judged.WithFarSideInOldLand();
            Assert.True(farSide.FarSideInOldLand);
            Assert.True(farSide.Listed, "a known rock's line is logged once");
            Assert.Contains(RoadRockPolicy.FarSideNote, farSide.Verdict);
            Assert.Equal(judged.Clears, farSide.Clears);
            RoadRockPolicy.Taking Taken(RoadRockHit hit, bool onDeck, float size, bool networked) =>
                RoadRockPolicy.HowTaken(hit.Clears, hit.DeckTakes, onDeck, size, networked, hit.LocationStakes, hit.Structure, hit.FarSideInOldLand);
            Assert.Equal(RoadRockPolicy.Taking.Carve, Taken(farSide, false, 35f, true));
            Assert.Equal(RoadRockPolicy.Taking.Carve, Taken(farSide, false, 3f, true));    // small: carved, not removed whole
            Assert.Equal(RoadRockPolicy.Taking.Carve, Taken(farSide, true, 35f, true));    // through a deck: carved, not whole
            Assert.Equal(RoadRockPolicy.Taking.Keep, Taken(farSide, false, 35f, false));   // nothing to carve with: kept
            Assert.Equal(RoadRockPolicy.Taking.RemoveWhole, Taken(judged, false, 3f, true));   // the same small rock in new land alone
            Assert.Equal(RoadRockPolicy.Taking.Keep, RoadRockPolicy.HowTaken(false, false, false, 35f, true, farSideInOldLand: true));
            Assert.Equal(RoadRockPolicy.Taking.Keep, RoadRockPolicy.HowTaken(true, false, false, 2f, true, stakes: true, farSideInOldLand: true));

            RoadRockHit rooted = RoadRockHit.RootedInOldLand("rock1_mountain", clearableRock: true);
            Assert.False(rooted.Clears);
            Assert.True(rooted.Listed, "the mirror case's keep is logged once too");
            Assert.Equal(RoadRockPolicy.KeptRootedInOldLand, rooted.Verdict);
            Assert.Equal(RoadRockPolicy.Taking.Keep, Taken(rooted, true, 35f, true));
            Assert.False(RoadRockHit.RootedInOldLand("Beech1", clearableRock: false).Listed, "a tree there is kept unlogged");
        }
        finally { NetworkCutoff.Forget(); }
    }

    /// <summary>
    /// The pass's way in (RoadRockProbe.Judge asks RoadRockHit.ByOldLand of every rock a box meets first): a rock rooted in
    /// explored land is never judged and kept whole; one whose far side reaches it is judged by the rules and then never removed
    /// whole; any other is as judged. The far-side rock is judged, not kept unjudged like the rooted one.
    /// </summary>
    [Fact]
    public void ThePassJudgesARockByItsRootAndItsFarSide()
    {
        var natural = new HashSet<string> { "rock1_mountain" };
        int judged = 0;
        RoadRockHit Judge()
        {
            judged++;
            return RoadRockHit.Judged("rock1_mountain", 3f, new[] { "rock1_mountain" }, natural, true, true, false, false, null, false, true, true);
        }
        RoadRockHit rooted = RoadRockHit.ByOldLand(RoadRockPolicy.OldLand.Rooted, "rock1_mountain", () => true, Judge);
        Assert.Equal(0, judged);
        Assert.Equal(RoadRockPolicy.KeptRootedInOldLand, rooted.Verdict);
        Assert.False(rooted.Clears);
        RoadRockHit farSide = RoadRockHit.ByOldLand(RoadRockPolicy.OldLand.FarSide, "rock1_mountain", () => true, Judge);
        Assert.Equal(1, judged);
        Assert.True(farSide.Clears && farSide.FarSideInOldLand);
        Assert.Equal(RoadRockPolicy.Taking.Carve, RoadRockPolicy.HowTaken(farSide.Clears, farSide.DeckTakes, false, farSide.Size, true,
            farSideInOldLand: farSide.FarSideInOldLand));
        RoadRockHit plain = RoadRockHit.ByOldLand(RoadRockPolicy.OldLand.None, "rock1_mountain", () => true, Judge);
        Assert.Equal(2, judged);
        Assert.False(plain.FarSideInOldLand);
        Assert.Equal(RoadRockPolicy.Taking.RemoveWhole, RoadRockPolicy.HowTaken(plain.Clears, plain.DeckTakes, false, plain.Size, true));
    }

    /// <summary>A rock kept only for its network view, which is not valid now, has its zone looked at again; one the road leaves with a valid view too does not.</summary>
    [Fact]
    public void ARockWithoutAValidViewHasItsZoneLookedAtAgain()
    {
        const string rock = "rock1_mountain", stakes = "dvergrprops_wood_stakewall";
        static RoadRockHit Judge(string name, bool valid, bool natural = true, bool child = false, bool piece = false, bool structure = false, bool view = true) =>
            RoadRockHit.Judged(name, 5f, new[] { name }, natural ? new[] { name } : System.Array.Empty<string>(), true, true, child, false, null, piece, view, valid, structure);
        Assert.True(Judge(rock, valid: true).Clears);
        foreach (RoadRockHit hit in new[] { Judge(rock, valid: false), Judge(rock, valid: false, structure: true), Judge(rock, valid: false).WithFarSideInOldLand() })
        {
            Assert.False(hit.Clears || hit.DeckTakes);
            Assert.True(hit.AwaitsItsView(onDeck: false));
        }
        // One only a deck takes is awaited where a deck meets it, and taken there with its view.
        RoadRockHit foreign = Judge(rock, valid: false, natural: false);
        Assert.Equal((false, RoadRockPolicy.Taking.Keep, true), foreign.Decided(onDeck: true, networked: true));
        Assert.Equal((false, RoadRockPolicy.Taking.Keep, false), foreign.Decided(onDeck: false, networked: true));
        Assert.Equal((true, RoadRockPolicy.Taking.RemoveWhole, false), Judge(rock, valid: true, natural: false).Decided(onDeck: true, networked: true));
        Assert.All(new[] { Judge(rock, valid: true), Judge(rock, valid: false, view: false), Judge(rock, valid: false, child: true), Judge(rock, valid: false, piece: true), Judge("Beech1", valid: false) },
            hit => Assert.False(hit.AwaitsItsView(onDeck: true)));
        Assert.True(Judge(stakes, valid: false).AwaitsItsView(onDeck: false));
    }

    /// <summary>What a road does with a rock does not turn on who owns it; whether this peer takes it now does: one it does not own is left as it
    /// is, one it owns or that is only this game's scenery is taken, and one that stays is nobody's to take.</summary>
    [Fact]
    public void WhoOwnsARockIsAskedByTheActOfClearingAlone()
    {
        foreach (RoadRockPolicy.Taking taking in new[] { RoadRockPolicy.Taking.Carve, RoadRockPolicy.Taking.RemoveWhole })
        {
            Assert.True(RoadRockPolicy.LeftToItsOwner(taking, networked: true, owner: false));
            Assert.False(RoadRockPolicy.LeftToItsOwner(taking, networked: true, owner: true));
            Assert.False(RoadRockPolicy.LeftToItsOwner(taking, networked: false, owner: false));
        }
        Assert.False(RoadRockPolicy.LeftToItsOwner(RoadRockPolicy.Taking.Keep, networked: true, owner: false));
        string probe = OwnerLiteralTests.Code(System.IO.File.ReadAllText(System.IO.Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src", "Roads", "RoadRockProbe.cs")));
        int look = probe.IndexOf("class Looking", System.StringComparison.Ordinal), judge = probe.IndexOf("RoadRockHit JudgeOne(", System.StringComparison.Ordinal);
        Assert.True(look > 0 && judge > 0);
        Assert.DoesNotContain("Owner", probe.Substring(look, probe.IndexOf("return met;", probe.IndexOf("foreach", look, System.StringComparison.Ordinal), System.StringComparison.Ordinal) - look));
        Assert.DoesNotContain("Owner", probe.Substring(judge, probe.IndexOf("return hit;", judge, System.StringComparison.Ordinal) - judge));
    }

    /// <summary>
    /// What the carve does with a rock it has no chunks to carve (RoadRockProbe.CarveOne asks RoadRockPolicy.KeptWhenNotCarvable):
    /// a viaduct pier's rock and one reaching explored land are kept; any other goes whole.
    /// </summary>
    [Fact]
    public void ARockReachingExploredLandWithNothingToCarveIsKept()
    {
        Assert.NotNull(RoadRockPolicy.KeptWhenNotCarvable(structure: true, farSideInOldLand: false));
        Assert.NotNull(RoadRockPolicy.KeptWhenNotCarvable(structure: false, farSideInOldLand: true));
        Assert.Null(RoadRockPolicy.KeptWhenNotCarvable(structure: false, farSideInOldLand: false));
    }

    /// <summary>
    /// The chunks the carve takes of a rock whose far side reaches an explored zone (RoadRockCarve.Carve asks
    /// RoadRockPolicy.TakeChunks, with its chunks' bounds against NetworkCutoff and the real cut-off rule): a chunk in the road
    /// that reaches the explored zone stays; what the rest cuts off goes with it; and where a chunk the carve would cut off is in
    /// the explored zone, nothing is taken (reject, never protect: no chunk left hanging over old land). Zone (0, 0) is explored:
    /// x up to 32.
    /// </summary>
    [Fact]
    public void TheCarveTakesNoChunkInExploredLandAndRefusesToLeaveOneHangingThere()
    {
        using var world = new Valheim.Testing.Doubles.ValheimWorldScope().WithZoneSystem();
        NetworkCutoff.Forget();
        try
        {
            NetworkCutoff.SnapshotWorld(new[] { new Vector2s(0, 0) });
            NetworkCutoff.UseLoadedNetwork(7, null);
            RoadRockPolicy.ChunkTaking Take(float[][] boxes, params int[] chosen)
            {
                bool Old(int i) => !RoadRockPolicy.MayTouch(new UnityEngine.Vector3(boxes[i][0], boxes[i][2], boxes[i][4]),
                    new UnityEngine.Vector3(boxes[i][1], boxes[i][3], boxes[i][5]));
                var standing = new List<int>();
                for (int i = 0; i < boxes.Length; i++) standing.Add(i);
                return RoadRockPolicy.TakeChunks(chosen, Old, taken => CutOff(boxes, standing.ToArray(), new List<int>(taken).ToArray()));
            }

            // 0 in the road on the ground (new land), 1 sat on 0 alone (new land), 2 straddling the border in the road.
            float[][] clear = { Box(34f, 36f, 0f, 1f), Box(34f, 36f, 1.05f, 2f), Box(31f, 33.5f, 0f, 1f) };
            var a = Take(clear, 0, 2);
            Assert.False(a.Refused);
            Assert.Equal(new[] { 0, 1 }, a.Taken.ToArray());
            Assert.Equal(1, a.InTheRoad);
            Assert.Equal(1, a.LeftInOldLand);

            // The chunk sat on 0 now overhangs the explored zone: cut off by the carve, so nothing is taken.
            float[][] overhang = { Box(34f, 36f, 0f, 1f), Box(30f, 36f, 1.05f, 2f) };
            var b = Take(overhang, 0);
            Assert.True(b.Refused);
            Assert.Empty(b.Taken);

            // The same overhang also resting on a chunk on the ground in the explored zone: held, so the carve goes on.
            float[][] held = { Box(34f, 36f, 0f, 1f), Box(30f, 36f, 1.05f, 2f), Box(28f, 31f, 0f, 1.06f) };
            var c = Take(held, 0);
            Assert.False(c.Refused);
            Assert.Equal(new[] { 0 }, c.Taken.ToArray());
        }
        finally { NetworkCutoff.Forget(); }
    }

    /// <summary>
    /// A fractured rock as boxes on flat ground at height 0, each box its own real shape:
    /// x, y (up) and z from-to. A box stands on the ground with its bottom within
    /// GroundTouch of 0; two touch when no gap between them on any axis is over FragmentTouch.
    /// </summary>
    private static int[] CutOff(float[][] boxes, int[] standing, int[] taken)
    {
        bool Touch(int a, int b)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                float gap = System.Math.Max(boxes[a][2 * axis], boxes[b][2 * axis]) - System.Math.Min(boxes[a][2 * axis + 1], boxes[b][2 * axis + 1]);
                if (gap > RoadRockPolicy.FragmentTouch) return false;
            }
            return true;
        }
        var cut = RoadRockPolicy.CutOff(standing, new System.Collections.Generic.HashSet<int>(taken), i => boxes[i][2] <= RoadRockPolicy.GroundTouch, Touch);
        cut.Sort();
        return cut.ToArray();
    }

    private static float[] Box(float x0, float x1, float y0, float y1) => new[] { x0, x1, y0, y1, 0f, 1f };

    /// <summary>
    /// A fractured rock carved from below: the road takes its bottom chunks (0 and 3).
    /// </summary>
    private static readonly float[][] Carved =
    {
        Box(0f, 2f, 0f, 1f),      // 0: in the road, on the ground
        Box(0f, 2f, 1.05f, 2f),   // 1: sat on 0 alone
        Box(0f, 2f, 2f, 3f),      // 2: on 1
        Box(3f, 5f, 0f, 1.5f),    // 3: in the road
        Box(3f, 5f, 1.5f, 2.5f),  // 4: over 3, hanging from 5 above it
        Box(3f, 5f, 2.55f, 3.5f), // 5: leaning on 6 from the side
        Box(5.05f, 6f, 0f, 3.5f), // 6: a pillar on the ground beside the road
        Box(8f, 9f, 0.2f, 1f),    // 7: on the ground on its own
        Box(12f, 13f, 5f, 6f),    // 8: never on the ground: perched on a rock not in this list
        Box(2.05f, 2.5f, 0f, 2f), // 9: another rock's chunk, beside 1
    };
    private static readonly int[] CarvedRock = { 0, 1, 2, 3, 4, 5, 6, 7, 8 };
    private static readonly int[] Road = { 0, 3 };

    [Fact]
    public void AChunkLeftTouchingNothingGoesAndTheChainOnItWithIt()
    {
        // 1 touched only 0; 2 touches 1, which goes too, so 2 has nothing left either.
        Assert.Equal(new[] { 1, 2 }, CutOff(Carved, CarvedRock, Road));
        Assert.Empty(CutOff(Carved, CarvedRock, new int[0]));
    }

    [Fact]
    public void AChunkHangingFromOneAboveItIsKept()
    {
        // 4 lost 3 under it but hangs from 5, which leans on the pillar 6: both stay.
        var cut = CutOff(Carved, CarvedRock, Road);
        Assert.DoesNotContain(4, cut);
        Assert.DoesNotContain(5, cut);
        // Take the pillar as well and nothing holds them any more.
        Assert.Equal(new[] { 1, 2, 4, 5 }, CutOff(Carved, CarvedRock, new[] { 0, 3, 6 }));
    }

    [Fact]
    public void AChunkTouchingAStayingOneAtTheSideIsKept()
    {
        // The same rock with 9 as its own: 1 touches it at the side, and 2 rests on 1.
        Assert.Empty(CutOff(Carved, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, Road));
    }

    [Fact]
    public void NothingOutsideTheCarvedRockIsTouched()
    {
        // 9 belongs to another rock: it holds nothing of this one up, and is never named.
        var cut = CutOff(Carved, CarvedRock, Road);
        Assert.Contains(1, cut);
        Assert.DoesNotContain(9, cut);
        // Chunks still joined to the ground, and one the world perched on another rock, stay.
        foreach (int kept in new[] { 6, 7, 8 }) Assert.DoesNotContain(kept, cut);
        // The chunks taken are the carve's, not cut off.
        foreach (int taken in Road) Assert.DoesNotContain(taken, cut);
    }

    /// <summary>A fragment as its eight corners: a quadrilateral in x (east) and y (up), its bottom edge x0..x1 at y0
    /// and its top edge x2..x3 at y1, the same from z0 to z1.</summary>
    private static UnityEngine.Vector3[] Slab(float x0, float x1, float y0, float x2, float x3, float y1, float z0, float z1) => new[]
    {
        new UnityEngine.Vector3(x0, y0, z0), new UnityEngine.Vector3(x1, y0, z0), new UnityEngine.Vector3(x0, y0, z1), new UnityEngine.Vector3(x1, y0, z1),
        new UnityEngine.Vector3(x2, y1, z0), new UnityEngine.Vector3(x3, y1, z0), new UnityEngine.Vector3(x2, y1, z1), new UnityEngine.Vector3(x3, y1, z1),
    };

    [Fact]
    public void FragmentsTouchWhereTheyShareACorner()
    {
        var corners = new System.Collections.Generic.Dictionary<int, UnityEngine.Vector3[]>
        {
            [0] = Slab(0f, 2f, 0f, 0f, 2f, 1f, 0f, 1f),
            [1] = Slab(0f, 2f, 1f + RoadRockPolicy.FragmentTouch * 0.5f, 0f, 2f, 2f, 0f, 1f),   // sat on 0
            [2] = Slab(0f, 2f, 2f + RoadRockPolicy.FragmentTouch * 2f, 0f, 2f, 3f, 0f, 1f),     // a gap over 1
        };
        var touching = RoadRockPolicy.TouchingFragments(corners);
        Assert.Equal(new[] { 1 }, touching[0]);
        Assert.Equal(new[] { 0 }, touching[1]);
        Assert.False(touching.ContainsKey(2));
    }

    /// <summary>
    /// In game: a fractured Mistlands cliff at (1806.7, 94.1, -6619.4), carved where a staircase's
    /// foot (1808, -6616) meets its road on ground at 92.7, kept slanted fragments hanging over the road with nothing
    /// under them. Here: the fragment in the way (0) is taken, a slanted fragment (2) rested on it alone, and a slanted
    /// fragment beside the way (1) stands on the ground 0.36 m from 2. Their boxes meet both ways, so a touch read from
    /// bounds held 2 up; read from their corners, nothing does, and 2 is cut off with the road's fragment.
    /// </summary>
    [Fact]
    public void AFragmentWhoseBoxOnlyReachesAStandingOneIsCutOff()
    {
        const float ground = 92.7f, z0 = -6620f, z1 = -6618f;
        var corners = new System.Collections.Generic.Dictionary<int, UnityEngine.Vector3[]>
        {
            [0] = Slab(1807f, 1809f, ground, 1807f, 1809f, 95.7f, z0, z1),         // in the way, on the ground
            [1] = Slab(1803f, 1805f, ground - 0.2f, 1805.5f, 1807.5f, 97.5f, z0, z1), // beside the way, leaning over it
            [2] = Slab(1807f, 1809f, 95.7f, 1809.5f, 1811.5f, 100.7f, z0, z1),     // on 0, leaning the same way
        };
        float Lowest(int i) { float y = float.MaxValue; foreach (var v in corners[i]) y = System.Math.Min(y, v.y); return y; }
        // A corner of fragment i inside the box of fragment boxOf, grown by FragmentTouch.
        bool CornerIn(int i, int boxOf)
        {
            float[] lo = { float.MaxValue, float.MaxValue, float.MaxValue }, hi = { float.MinValue, float.MinValue, float.MinValue };
            foreach (var v in corners[boxOf])
            {
                float[] c = { v.x, v.y, v.z };
                for (int a = 0; a < 3; a++) { lo[a] = System.Math.Min(lo[a], c[a]); hi[a] = System.Math.Max(hi[a], c[a]); }
            }
            foreach (var v in corners[i])
            {
                float[] c = { v.x, v.y, v.z };
                bool inside = true;
                for (int a = 0; a < 3; a++)
                    inside &= c[a] >= lo[a] - RoadRockPolicy.FragmentTouch && c[a] <= hi[a] + RoadRockPolicy.FragmentTouch;
                if (inside) return true;
            }
            return false;
        }
        // The escape: each of 1 and 2 reaches into the other's box.
        Assert.True(CornerIn(2, 1), "a corner of 2 in the box of 1");
        Assert.True(CornerIn(1, 2), "a corner of 1 in the box of 2");

        var touching = RoadRockPolicy.TouchingFragments(corners);
        bool Touch(int a, int b) => touching.TryGetValue(a, out var t) && t.Contains(b);
        Assert.True(Touch(0, 2), "2 rests on 0");
        Assert.False(Touch(1, 2), "1 and 2 are a gap apart");
        var cut = RoadRockPolicy.CutOff(new[] { 0, 1, 2 }, new System.Collections.Generic.HashSet<int> { 0 },
            i => Lowest(i) <= ground + RoadRockPolicy.GroundTouch, Touch);
        Assert.Equal(new[] { 2 }, cut);
    }

    /// <summary>
    /// In game: a mountain boulder and a Mistlands cliff, each on a zone corner, carved before the zone next door loaded,
    /// kept chunks hanging with nothing under them ("+ 0 cut off"). A fragment's ground is read off the loaded terrain only
    /// where that zone's terrain is ready; anywhere else it is the finished ground. A column over a zone not loaded (no
    /// terrain read), or loaded but not yet cut (the ungraded ground right under the fragment), is judged on the finished
    /// ground the road cut leaves, and what the carve leaves joined to nothing goes; an arch still standing on the ground at
    /// both ends stays.
    /// </summary>
    [Fact]
    public void AFragmentOverAZoneNotReadyIsJudgedOnTheFinishedGround()
    {
        const float cut = 3f;   // how far the road's cut leaves the finished ground under the ungraded ground
        // Per fragment: its underside, and over which zone (ready or not) it stands.
        float[] underside = { 0f, 1f, 2f, 0f, 1.5f, 0f };
        bool[] readyZone = { true, true, false, true, true, false };
        bool[] answers = { true, true, false, true, true, true };   // a zone not loaded has no terrain to read
        const float terrain = 0f;  // the loaded ground, uncut where its zone is not ready
        float Finished(int i) => readyZone[i] ? terrain : terrain - cut;
        bool OnGround(int i) =>
            RoadRockPolicy.FragmentGround(readyZone[i], answers[i], terrain, Finished(i), out float g) && RoadRockPolicy.StandsOn(underside[i], g);
        // 0 in the way on the ground; 1 sits on 0 and leans on 2; 2 over a zone not loaded, joined to nothing else.
        // 3 and 5 hold up 4, an arch: 5 over a zone loaded but not yet cut, reaching a metre into the ground the cut leaves.
        underside[5] = terrain - cut - 1f;
        bool Touch(int a, int b) => (System.Math.Min(a, b), System.Math.Max(a, b)) is (0, 1) or (1, 2) or (3, 4) or (4, 5);
        var cutOff = RoadRockPolicy.CutOff(new[] { 0, 1, 2, 3, 4, 5 }, new System.Collections.Generic.HashSet<int> { 0 }, OnGround, Touch);
        cutOff.Sort();
        Assert.Equal(new[] { 1, 2 }, cutOff);

        // The ground each is judged on.
        Assert.True(RoadRockPolicy.FragmentGround(true, true, terrain, terrain - cut, out float g0) && g0 == terrain, "a ready zone: its terrain");
        Assert.True(RoadRockPolicy.FragmentGround(false, true, terrain, terrain - cut, out float g1) && g1 == terrain - cut, "a zone not cut yet: the finished ground");
        Assert.True(RoadRockPolicy.FragmentGround(false, false, 0f, terrain - cut, out float g2) && g2 == terrain - cut, "a zone not loaded: the finished ground");
        Assert.True(RoadRockPolicy.FragmentGround(true, false, 0f, terrain - cut, out float g3) && g3 == terrain - cut, "no terrain answers: the finished ground");
        Assert.False(RoadRockPolicy.FragmentGround(false, false, 0f, float.NaN, out _), "nothing answers: not judged");
        // Standing on the ground: within GroundTouch over it, or under it.
        Assert.True(RoadRockPolicy.StandsOn(terrain + RoadRockPolicy.GroundTouch, terrain));
        Assert.False(RoadRockPolicy.StandsOn(terrain + RoadRockPolicy.GroundTouch + 0.01f, terrain));
        Assert.True(RoadRockPolicy.StandsOn(terrain - cut, terrain));
        // Read the naive way (the uncut ground over a zone not ready, and no read where none answers, which holds it up),
        // fragment 2 stands and holds 1: nothing is cut off.
        bool Before(int i) => !answers[i] || RoadRockPolicy.StandsOn(underside[i], terrain);
        Assert.Empty(RoadRockPolicy.CutOff(new[] { 0, 1, 2, 3, 4, 5 }, new System.Collections.Generic.HashSet<int> { 0 }, Before, Touch));
    }

    /// <summary>How many carves one frame applies when each costs <paramref name="carveMs"/>, from the pass's queue.</summary>
    private static List<int> CarvesPerFrame(int queued, double carveMs, double budgetMs)
    {
        var frames = new List<int>();
        while (queued > 0)
        {
            int done = 0;
            double elapsed = 0;
            while (queued > 0 && RoadRockPolicy.CarvesMoreThisFrame(done, elapsed, budgetMs)) { elapsed += carveMs; done++; queued--; }
            frames.Add(done);
        }
        return frames;
    }

    /// <summary>
    /// Measured in world: a carve costs ~18 ms of the main thread, and a pass carving its rocks in its own frame held
    /// it for 57 to 131 ms. Spread over the frames after the pass under the bake's 8 ms frame budget, every frame
    /// carves one rock (a carve cannot be split), and cheap carves (a rock left whole) share a frame.
    /// </summary>
    [Fact]
    public void CarvesSpreadOneExpensiveRockPerFrame()
    {
        Assert.Equal(new List<int> { 1, 1, 1, 1, 1, 1, 1 }, CarvesPerFrame(7, 18.0, 8.0));
        Assert.Equal(new List<int> { 4, 4, 2 }, CarvesPerFrame(10, 2.0, 8.0));
        // The first carve of a frame always goes, so a queue never stalls behind one over the budget.
        Assert.True(RoadRockPolicy.CarvesMoreThisFrame(0, 50.0, 8.0));
        Assert.False(RoadRockPolicy.CarvesMoreThisFrame(1, 8.0, 8.0));
    }

    /// <summary>
    /// The game moves a StaticPhysics object only inside the active area round the player. Measured in an explored world:
    /// zones held 26 to 54 such objects outside it, and the pass waited for them every two seconds for hours. An object
    /// the game does not simulate never holds a zone; one it simulates still does, and so does one with no move left.
    /// </summary>
    [Fact]
    public void AnObjectTheGameDoesNotSimulateNeverHoldsAZone()
    {
        Assert.False(RoadRockPolicy.HoldsZone(movesOnNextCheck: true, simulatedNow: false));
        Assert.True(RoadRockPolicy.HoldsZone(movesOnNextCheck: true, simulatedNow: true));
        Assert.False(RoadRockPolicy.HoldsZone(movesOnNextCheck: false, simulatedNow: true));
        Assert.False(RoadRockPolicy.HoldsZone(movesOnNextCheck: false, simulatedNow: false));

        int holding = 0, unsimulated = 0;
        for (int i = 0; i < 26; i++)
        {
            if (RoadRockPolicy.HoldsZone(true, false)) holding++;
            else unsimulated++;
        }
        Assert.Equal(0, holding);
        Assert.Equal(RoadRockPolicy.ZoneVerdict.WaitForPlayerZone, RoadRockPolicy.JudgeZone(0, false, holding, unsimulated));
    }

    /// <summary>A simulated mover still holds the zone on the timer, whatever else waits outside the area; so do road
    /// points without ground and a rock owned elsewhere. With nothing left the zone is done.</summary>
    [Fact]
    public void ASimulatedMoverStillHoldsAZoneOnTheTimer()
    {
        Assert.Equal(RoadRockPolicy.ZoneVerdict.RetryOnTimer, RoadRockPolicy.JudgeZone(0, false, 1, 25));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.RetryOnTimer, RoadRockPolicy.JudgeZone(0, false, 3, 0));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.RetryOnTimer, RoadRockPolicy.JudgeZone(2, false, 0, 26));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.RetryOnTimer, RoadRockPolicy.JudgeZone(0, true, 0, 26));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.Done, RoadRockPolicy.JudgeZone(0, false, 0, 0));
    }

    /// <summary>
    /// A rock nobody owns (ZDO owner 0: the game owns a ZDO only inside a player's active area) is not one another peer owns:
    /// a zone kept only for it waits for the player's zone to change, as one with only unsimulated movers does, and is looked
    /// at once while the player stands still, not every retry period (on the timer every 2 s for as long as the player stands
    /// away from it). A rock another peer owns still holds the
    /// zone on the timer, and so does anything else that does.
    /// </summary>
    [Fact]
    public void ARockNobodyOwnsWaitsForThePlayersZoneNotTheTimer()
    {
        Assert.True(RoadRockPolicy.Unowned(0L));
        Assert.False(RoadRockPolicy.Unowned(123456789L));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.WaitForPlayerZone, RoadRockPolicy.JudgeZone(0, false, 0, 0, unowned: 1));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.RetryOnTimer, RoadRockPolicy.JudgeZone(0, true, 0, 0, unowned: 1));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.RetryOnTimer, RoadRockPolicy.JudgeZone(0, false, 1, 0, unowned: 1));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.RetryOnTimer, RoadRockPolicy.JudgeZone(1, false, 0, 0, unowned: 1));

        // Where the player stands the game soon gives it an owner: looked at again on the timer, in the zone they stay in.
        Assert.True(RoadRockPolicy.OwnedOnlyOnceNearer(0L, active: false));
        Assert.False(RoadRockPolicy.OwnedOnlyOnceNearer(0L, active: true) || RoadRockPolicy.OwnedOnlyOnceNearer(123456789L, active: false));

        var standing = new Vector2s(-47, -28);
        int looks = 0;
        bool waiting = false;
        Vector2s waitedFrom = default;
        for (int step = 0; step < 100; step++)
        {
            if (waiting && RoadRockPolicy.ReleasesWaiting(waitedFrom, 1, standing, 1)) waiting = false;
            if (waiting) continue;
            looks++;
            Assert.Equal(RoadRockPolicy.ZoneVerdict.WaitForPlayerZone, RoadRockPolicy.JudgeZone(0, false, 0, 0, unowned: 1));
            waiting = true; waitedFrom = standing;
        }
        Assert.Equal(1, looks);
    }

    /// <summary>
    /// A zone whose only movers are outside the active area, with the player standing still for many retry periods: it
    /// is looked at once and not again on the timer. When the player crosses into another zone it is looked at once
    /// more; once its objects are inside the area and the game has moved them, it is done. A network change releases
    /// it too.
    /// </summary>
    [Fact]
    public void AZoneWithOnlyUnsimulatedMoversWaitsForThePlayersZoneNotTheTimer()
    {
        var standing = new Vector2s(-2, 1);
        int looks = 0;
        bool waiting = false, done = false;
        Vector2s waitedFrom = default;
        int waitedVersion = 0;
        // One retry period per step: the player stands still for 100 of them.
        for (int step = 0; step < 100 && !done; step++)
        {
            if (waiting && RoadRockPolicy.ReleasesWaiting(waitedFrom, waitedVersion, standing, 1)) waiting = false;
            if (waiting) continue;
            looks++;
            var verdict = RoadRockPolicy.JudgeZone(0, false, holding: 0, unsimulated: 26);
            Assert.Equal(RoadRockPolicy.ZoneVerdict.WaitForPlayerZone, verdict);
            waiting = true; waitedFrom = standing; waitedVersion = 1;
        }
        Assert.Equal(1, looks);
        Assert.False(done);

        // The player walks one zone over: looked at again, now simulated and moved, so done.
        var moved = new Vector2s(-1, 1);
        Assert.True(RoadRockPolicy.ReleasesWaiting(waitedFrom, waitedVersion, moved, 1));
        Assert.Equal(RoadRockPolicy.ZoneVerdict.Done, RoadRockPolicy.JudgeZone(0, false, 0, 0));

        // A network change releases a waiting zone; the same zone and network keep it waiting.
        Assert.True(RoadRockPolicy.ReleasesWaiting(standing, 1, standing, 2));
        Assert.False(RoadRockPolicy.ReleasesWaiting(standing, 1, new Vector2s(-2, 1), 1));
    }

    /// <summary>The live rock pass probes, of the zones that need a look and are ready, the one nearest the player first (a
    /// fast explorer's own zone does not wait behind others in the game's list order); a nearer zone not ready yet is passed
    /// over, and each zone is asked at most once.</summary>
    [Fact]
    public void TheRockPassProbesTheReadyZoneNearestThePlayerFirst()
    {
        // Zone centres in the game's list order; the player stands at (0, 0).
        var centres = new[] { (x: 640f, z: 0f), (x: -320f, z: 320f), (x: 64f, z: -64f), (x: 0f, z: 128f), (x: 5000f, z: 5000f) };
        var distances = new List<float>();
        foreach (var c in centres) distances.Add(RoadRockPolicy.FlatDistanceSquared(c.x - 0f, c.z - 0f));
        var order = new List<int>();
        var asked = new List<int>();
        var probed = new List<int>();
        // A probe that leaves carves ends the tick at the first zone probed.
        int Run(List<float> d, System.Func<int, bool> ready) =>
            RoadRockPolicy.ProbeNearestFirst(d, order, i => { asked.Add(i); return ready(i); }, i => { probed.Add(i); return true; }, () => 0, 8.0);

        Assert.Equal(1, Run(distances, _ => true));
        Assert.Equal(new[] { 2 }, probed);
        Assert.Equal(new[] { 2 }, asked);

        // The nearest is not ready (terrain unwritten): the next nearest is probed, nearest-first order asked.
        asked.Clear(); probed.Clear();
        Assert.Equal(1, Run(distances, i => i != 2));
        Assert.Equal(new[] { 3 }, probed);
        Assert.Equal(new[] { 2, 3 }, asked);

        // Nothing ready: none probed.
        probed.Clear();
        Assert.Equal(0, Run(distances, _ => false));
        Assert.Empty(probed);

        // Equal distances keep the game's list order.
        Assert.Equal(1, Run(new List<float> { 4f, 4f }, _ => true));
        Assert.Equal(new[] { 0 }, probed);
    }

    /// <summary>A probe that leaves no carves lets the next nearest ready zone be probed in the same tick while the bake's frame
    /// budget lasts (at least one probe); a zone with carves ends the chain, and a zone not ready is passed over.</summary>
    [Fact]
    public void AProbeThatLeavesNoCarvesLetsTheNextNearestZoneBeProbedInTheSameTick()
    {
        var distances = new List<float> { 30f, 10f, 20f, 40f };
        var order = new List<int>();
        var probed = new List<int>();

        // Three ready zones with nothing to carve are all probed in one tick, nearest first, within budget.
        int n = RoadRockPolicy.ProbeNearestFirst(distances, order, i => i != 3, i => { probed.Add(i); return false; }, () => 1.0, 8.0);
        Assert.Equal(3, n);
        Assert.Equal(new[] { 1, 2, 0 }, probed);

        // The second zone has carves: the chain stops there.
        probed.Clear();
        n = RoadRockPolicy.ProbeNearestFirst(distances, order, _ => true, i => { probed.Add(i); return i == 2; }, () => 1.0, 8.0);
        Assert.Equal(2, n);
        Assert.Equal(new[] { 1, 2 }, probed);

        // Over the budget after the first probe: no more this tick; one is always probed, even when the budget is spent.
        probed.Clear();
        n = RoadRockPolicy.ProbeNearestFirst(distances, order, _ => true, i => { probed.Add(i); return false; }, () => 9.0, 8.0);
        Assert.Equal(1, n);
        Assert.Equal(new[] { 1 }, probed);
        Assert.Equal(1, RoadRockPolicy.ProbeNearestFirst(distances, order, _ => true, _ => false, () => 99.0, 0.0));

        // The budget runs out part way: the clock is read after each probe.
        probed.Clear();
        double clock = 0;
        n = RoadRockPolicy.ProbeNearestFirst(distances, order, _ => true, i => { probed.Add(i); clock += 5; return false; }, () => clock, 8.0);
        Assert.Equal(new[] { 1, 2 }, probed);
        Assert.Equal(2, n);
    }

    /// <summary>The server bake's zone queue runs nearest the connected players first (the nearest of the peers' reference
    /// positions and the host's player), and from the world centre when nobody is connected; equal distances keep their order.</summary>
    [Fact]
    public void TheBakeQueueRunsNearestTheConnectedPlayersFirst()
    {
        // Zone centres (x, z) in the order the plan lists them.
        var zones = new List<(float x, float z)> { (0f, 0f), (640f, 0f), (-640f, 640f), (6400f, 6400f), (6336f, 6400f) };

        var players = new List<(float x, float z)> { (6400f, 6400f), (-640f, 600f) };
        var queue = new List<(float x, float z)>(zones);
        RoadRockPolicy.SortNearestFirst(queue, z => RoadRockPolicy.NearestReferenceDistanceSquared(players, z.x, z.z));
        Assert.Equal(new[] { (6400f, 6400f), (-640f, 640f), (6336f, 6400f), (0f, 0f), (640f, 0f) }, queue.ToArray());

        // Nobody connected: outward from the world centre.
        queue = new List<(float x, float z)>(zones);
        RoadRockPolicy.SortNearestFirst(queue, z => RoadRockPolicy.NearestReferenceDistanceSquared(new List<(float x, float z)>(), z.x, z.z));
        Assert.Equal(new[] { (0f, 0f), (640f, 0f), (-640f, 640f), (6336f, 6400f), (6400f, 6400f) }, queue.ToArray());
    }

    /// <summary>
    /// A rock removed whole takes the vegetation standing on it and leaves the vegetation on the ground beside it: a viaduct's deck
    /// 19 m over the ground removed a cliff_mistlands2 whole at (5866.6, 51.8, -6049.6), and a YggaShoot near (5866, -6051) stood on
    /// it. Read straight down from the top of each one's body, past its own colliders, the first solid is what it stands on
    /// (RoadRockPolicy.RestsOn): the shoot on the cliff meets the cliff, one on the ground beside it the terrain, one under the
    /// cliff's overhang the terrain under it (the cliff above its top is never under it).
    /// </summary>
    [Fact]
    public void ARockRemovedWholeTakesTheVegetationStandingOnItAndLeavesThatOnTheGroundBesideIt()
    {
        const string Shoot = "shoot", Cliff = "cliff_mistlands2", Terrain = "terrain", OtherRock = "cliff_mistlands1";
        // Nearest first, from the top of each shoot's body down at its position.
        var onTheCliff = new[] { Shoot, Shoot, Cliff, Terrain };
        var beside = new[] { Shoot, Terrain };
        var underTheOverhang = new[] { Shoot, Terrain };
        var onAnotherRock = new[] { Shoot, OtherRock, Cliff, Terrain };
        bool Own(string hit) => hit == Shoot;
        bool OfTheCliff(string hit) => hit == Cliff;

        Assert.True(RoadRockPolicy.RestsOn(onTheCliff, Own, OfTheCliff));
        Assert.False(RoadRockPolicy.RestsOn(beside, Own, OfTheCliff));
        Assert.False(RoadRockPolicy.RestsOn(underTheOverhang, Own, OfTheCliff));
        Assert.False(RoadRockPolicy.RestsOn(onAnotherRock, Own, OfTheCliff));
        Assert.False(RoadRockPolicy.RestsOn(new[] { Shoot }, Own, OfTheCliff));

        // The world's vegetation goes with its rock; a rock on it is the rock clearing's, a location's part, a piece, a zone left
        // as it is and another peer's object stay.
        var vegetation = new HashSet<string> { "YggaShoot1", "cliff_mistlands1" };
        Assert.Null(RoadRockPolicy.KeptOffItsRock("YggaShoot1", vegetation, false, false, true, true));
        Assert.NotNull(RoadRockPolicy.KeptOffItsRock("cliff_mistlands1", vegetation, false, false, true, true));
        Assert.NotNull(RoadRockPolicy.KeptOffItsRock("piece_chest", vegetation, false, false, true, true));
        Assert.NotNull(RoadRockPolicy.KeptOffItsRock("YggaShoot1", vegetation, true, false, true, true));
        Assert.NotNull(RoadRockPolicy.KeptOffItsRock("YggaShoot1", vegetation, false, true, true, true));
        Assert.NotNull(RoadRockPolicy.KeptOffItsRock("YggaShoot1", vegetation, false, false, false, true));
        Assert.NotNull(RoadRockPolicy.KeptOffItsRock("YggaShoot1", vegetation, false, false, true, false));
    }
}

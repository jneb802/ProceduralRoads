using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Which zones automatic writers leave alone (NetworkCutoff): every zone generated before the network reached the
/// world, across sessions, downgrades and regenerations.
/// </summary>
public sealed class NetworkCutoffTests : IDisposable
{
    private readonly ValheimWorldScope _world = new ValheimWorldScope().WithZoneSystem();
    private static readonly Vector2s A = new(0, 0), B = new(1, 0), C = new(2, 0), D = new(3, 0);

    public NetworkCutoffTests() => NetworkCutoff.Forget();
    public void Dispose() { NetworkCutoff.Forget(); _world.Dispose(); }

    [Fact]
    public void ANewNetworkOnAnExploredWorldLeavesTheExploredZonesAlone()
    {
        NetworkCutoff.SnapshotWorld(new[] { A, B });
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        Assert.True(NetworkCutoff.Excludes(A));
        Assert.True(NetworkCutoff.Excludes(B));
        Assert.False(NetworkCutoff.Excludes(C));
    }

    [Fact]
    public void AFreshWorldExcludesNothing()
    {
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        Assert.Equal(0, NetworkCutoff.ExcludedCount);
    }

    [Fact]
    public void ASaveWithoutARecordExcludesEveryGeneratedZone()
    {
        NetworkCutoff.SnapshotWorld(new[] { A, B });
        NetworkCutoff.UseLoadedNetwork(42, null);
        Assert.True(NetworkCutoff.Excludes(A));
        Assert.True(NetworkCutoff.Excludes(B));
    }

    [Fact]
    public void ZonesGeneratedWithTheNetworkStayItsAndZonesADowngradeGeneratedDoNot()
    {
        // Session 1 (this build): A was explored before, C generated with the network.
        NetworkCutoff.SnapshotWorld(new[] { A });
        NetworkCutoff.UseLoadedNetwork(42, null);
        byte[] record = NetworkCutoff.Record(42, new[] { A, C })!;
        // Session 2 (1.4.4, downgraded): generates D without any road. Session 3 (this build again):
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(new[] { A, C, D });
        NetworkCutoff.UseLoadedNetwork(42, record);
        Assert.True(NetworkCutoff.Excludes(A));
        Assert.False(NetworkCutoff.Excludes(C));
        Assert.True(NetworkCutoff.Excludes(D), "a zone generated while the network was not in place stays excluded");
    }

    [Fact]
    public void ARecordForAnotherNetworkCountsForNothing()
    {
        NetworkCutoff.SnapshotWorld(new[] { A, C });
        NetworkCutoff.UseLoadedNetwork(42, null);
        byte[] record = NetworkCutoff.Record(41, new[] { C })!;
        NetworkCutoff.UseLoadedNetwork(42, record);
        Assert.True(NetworkCutoff.Excludes(C));
    }

    [Fact]
    public void AnotherWorldNeverInheritsTheCutoff()
    {
        NetworkCutoff.SnapshotWorld(new[] { A });
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        using var other = new ValheimWorldScope().WithZoneSystem();
        Assert.False(NetworkCutoff.Excludes(A));
    }

    /// <summary>
    /// road_generate or road_regen_islands in a running session: the new network carries the previous
    /// network's own zones forward (the zones generated this session before the first network, which were that network's,
    /// and those generated with it), so the terrain, paint and clearing owed there finish; the zones players built in or
    /// dug among them (<see cref="NetworkCutoff.Next.CarryForward"/>'s keep) and the zones explored before any network stay
    /// left alone. The new network does not leave every zone of this session alone, so a Rock_3 the live pass has not cleared
    /// yet does not stay on the road for good, nor do the road's paint and levelling fade out beside those zones.
    /// </summary>
    [Fact]
    public void ANetworkReplacedInTheSessionCarriesThePreviousNetworksZonesButThosePlayersBuiltIn()
    {
        NetworkCutoff.SnapshotWorld(new[] { A });
        ZoneSystem.instance!.Generated.Add(A);
        ZoneSystem.instance.Generated.Add(B);   // generated this session, before the first network
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        Assert.False(NetworkCutoff.Excludes(B), "the first network reaches this session's zones");
        ZoneSystem.instance.Generated.Add(C);   // generated with the first network
        ZoneSystem.instance.Generated.Add(D);   // generated with the first network; a player builds there
        Assert.Equal(new HashSet<Vector2s> { B, C, D }, NetworkCutoff.Owned);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(new[] { D, A })); NetworkCutoff.UseNewNetwork();   // a command replaces it; A is not the network's
        Assert.True(NetworkCutoff.Excludes(A), "explored before any network");
        Assert.False(NetworkCutoff.Excludes(B), "the previous network's");
        Assert.False(NetworkCutoff.Excludes(C), "the previous network's");
        Assert.True(NetworkCutoff.Excludes(D), "a player built there");
        Assert.Equal(new HashSet<Vector2s> { B, C }, NetworkCutoff.Owned);
    }

    /// <summary>A replacing network leaves alone the zones generated before its generation began that it does not carry, not
    /// the zones its own generation placed first (LocationsFirstLoad: the locations it will visit, placed before their roads while
    /// the world holds still): no player has been there, and they are where its roads go onto those locations' landings.</summary>
    [Fact]
    public void AReplacingNetworkWritesTheZonesItsOwnGenerationPlaced()
    {
        NetworkCutoff.SnapshotWorld(new[] { A });
        ZoneSystem.instance!.Generated.Add(A);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        ZoneSystem.instance.Generated.Add(B);   // generated with the first network, players about
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(new[] { B }));   // a command replaces it; they built in B
        ZoneSystem.instance.Generated.Add(C);   // placed first by that command's generation
        NetworkCutoff.UseNewNetwork();
        Assert.True(NetworkCutoff.Excludes(A));
        Assert.True(NetworkCutoff.Excludes(B));
        Assert.False(NetworkCutoff.Excludes(C), "a zone the generation placed itself was left as it is");
    }

    /// <summary>
    /// Three networks in a row, none over the explored land: each carries the last one's zones, so a zone generated under the
    /// second still owes the third its clearing (ServerBakePlanner.AssessClearing: owed, not protected), its rocks may be
    /// touched (the live pass's RoadRockPolicy.MayTouch asks NetworkCutoff.ExcludesAny) and a road beside it is laid in full
    /// (no seam fade). A zone players built in stays protected through every one of them.
    /// </summary>
    [Fact]
    public void SequentialRegenerationsKeepTheClearingOwedAndTheRoadUnfaded()
    {
        NetworkCutoff.SnapshotWorld(new[] { A });
        ZoneSystem.instance!.Generated.Add(A);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();   // network 1 (the load)
        ZoneSystem.instance.Generated.Add(B);   // players build here under network 1
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(new[] { B })); NetworkCutoff.UseNewNetwork();   // network 2: road_regen_islands
        ZoneSystem.instance.Generated.Add(C);   // generated under network 2: its rocks not cleared yet
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(Array.Empty<Vector2s>())); NetworkCutoff.UseNewNetwork();   // network 3: another road_regen_islands

        Assert.True(NetworkCutoff.Excludes(A));
        Assert.True(NetworkCutoff.Excludes(B), "a zone players built in stays protected, kept back by network 2 and not owned since");
        Assert.False(NetworkCutoff.Excludes(C));
        Assert.Equal(ServerBakePlanner.Clearing.Owed, ServerBakePlanner.AssessClearing(stopped: false, generated: true,
            cleared: false, excluded: NetworkCutoff.Excludes(C), work: () => true, playerNear: () => false));
        Vector3 c = ZoneSystem.GetZonePos(C);
        Assert.False(NetworkCutoff.ExcludesAny(new Vector2(c.x - 4f, c.z - 4f), new Vector2(c.x + 4f, c.z + 4f)));
        // 2 m into D from C's border, the side away from B: laid in full; 2 m into C from B's border, faded.
        Vector3 d = ZoneSystem.GetZonePos(D);
        Assert.Equal(1f, NetworkCutoff.SeamWeight(new Vector2(d.x - RoadConstants.HalfZoneSize + 2f, d.z)));
        Assert.True(NetworkCutoff.SeamWeight(new Vector2(c.x - RoadConstants.HalfZoneSize + 2f, c.z)) < 0.2f);
    }

    /// <summary>
    /// Workers read the zones left alone while a road opens some or an undo leaves them alone again: they read them whole, as they were.
    /// </summary>
    [Fact]
    public void TheZonesLeftAloneAreReplacedWhole()
    {
        NetworkCutoff.SnapshotWorld(new[] { A, B });
        NetworkCutoff.UseLoadedNetwork(42, null);
        HashSet<Vector2s> Now() => (HashSet<Vector2s>)typeof(NetworkCutoff).GetField("s_excluded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        HashSet<Vector2s> both = Now();
        NetworkCutoff.Admit(new[] { B });
        HashSet<Vector2s> one = Now();
        NetworkCutoff.Readmit(new[] { B });
        Assert.Equal((2, 1, 2), (both.Count, one.Count, Now().Count));
    }

    /// <summary>
    /// The carried zones are the previous network's record, through a save and a reload: a zone generated with it in place
    /// and a zone a manual road admitted are carried; a zone explored before it and one a downgrade generated without it are
    /// not. The new network's record then holds the carried zones, so the next session reads them as its own.
    /// </summary>
    [Fact]
    public void TheCarriedZonesAreThePreviousNetworksRecordThroughASaveAndAReload()
    {
        // Session 1: A explored before the network, C generated with it, B admitted by a manual road.
        NetworkCutoff.SnapshotWorld(new[] { A, B });
        NetworkCutoff.UseLoadedNetwork(42, null);
        Assert.Equal(new[] { B }, NetworkCutoff.Admit(new[] { B }));
        byte[] record = NetworkCutoff.Record(42, new[] { A, B, C })!;
        // Session 2 (a downgrade) generates D without any road. Session 3: the network loads, then a command replaces it.
        NetworkCutoff.Forget();
        ZoneSystem.instance!.Generated.UnionWith(new[] { A, B, C, D });
        NetworkCutoff.SnapshotWorld(new[] { A, B, C, D });
        NetworkCutoff.UseLoadedNetwork(42, record);
        Assert.Equal(new HashSet<Vector2s> { B, C }, NetworkCutoff.Owned);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(Array.Empty<Vector2s>())); NetworkCutoff.UseNewNetwork();
        Assert.True(NetworkCutoff.Excludes(A));
        Assert.False(NetworkCutoff.Excludes(B), "admitted by a manual road: the previous network's");
        Assert.False(NetworkCutoff.Excludes(C));
        Assert.True(NetworkCutoff.Excludes(D), "generated while no network was in place");

        byte[] next = NetworkCutoff.Record(43, ZoneSystem.instance.Generated)!;
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(new[] { A, B, C, D });
        NetworkCutoff.UseLoadedNetwork(43, next);
        Assert.True(NetworkCutoff.Excludes(A));
        Assert.False(NetworkCutoff.Excludes(B));
        Assert.False(NetworkCutoff.Excludes(C));
        Assert.True(NetworkCutoff.Excludes(D));
    }

    /// <summary>A new network over the explored land takes its own keep: only the zones it is told to keep are left
    /// alone, the previous network's included; and the next network carries only its own zones.</summary>
    [Fact]
    public void ANetworkOverTheExploredLandKeepsOnlyItsKeepAfterAPreviousNetwork()
    {
        NetworkCutoff.SnapshotWorld(new[] { A });
        ZoneSystem.instance!.Generated.Add(A);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        ZoneSystem.instance.Generated.UnionWith(new[] { B, C });
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.IncludeExplored(new[] { C })); NetworkCutoff.UseNewNetwork();
        Assert.False(NetworkCutoff.Excludes(A));
        Assert.False(NetworkCutoff.Excludes(B));
        Assert.True(NetworkCutoff.Excludes(C));

        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(new[] { B })); NetworkCutoff.UseNewNetwork();
        Assert.True(NetworkCutoff.Excludes(B));
        Assert.True(NetworkCutoff.Excludes(C), "kept by the last network, so not its own: left alone");
        Assert.False(NetworkCutoff.Excludes(A));
    }

    /// <summary>A world's first network has no previous one to carry: a carry-forward changes nothing, and it leaves the
    /// explored land alone.</summary>
    [Fact]
    public void AFirstNetworkCarriesNothing()
    {
        NetworkCutoff.SnapshotWorld(new[] { A, B });
        Assert.Empty(NetworkCutoff.Owned);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(new[] { A })); NetworkCutoff.UseNewNetwork();
        Assert.True(NetworkCutoff.Excludes(A));
        Assert.True(NetworkCutoff.Excludes(B));
    }

    /// <summary>Staged generation: an island built after the first network plans round what that network leaves
    /// alone and the zones players explored while it waited, without beginning a new network (same world, same excluded set,
    /// same record); the zones explored on it are left alone once it is built, and the queue's end plans round nothing.</summary>
    [Fact]
    public void AStagedIslandPlansRoundTheExcludedAndItsExploredZonesAndLeavesThemAloneOnceBuilt()
    {
        NetworkCutoff.SnapshotWorld(new[] { A });
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        ZoneSystem.instance!.Generated.UnionWith(new[] { A, B, C });
        Assert.False(NetworkCutoff.AvoidsAny);

        NetworkCutoff.PlanStaged(new[] { B });
        Assert.True(NetworkCutoff.Avoids(A));
        Assert.True(NetworkCutoff.Avoids(B));
        Assert.False(NetworkCutoff.Avoids(C));
        Assert.False(NetworkCutoff.Excludes(B));
        Assert.True(NetworkCutoff.TryRead(NetworkCutoff.Record(5, ZoneSystem.instance.Generated), out _, out HashSet<Vector2s> before));
        Assert.Equal(new[] { B, C }, before.OrderBy(z => z.x));

        NetworkCutoff.ExcludeStaged(new[] { B });
        Assert.True(NetworkCutoff.Excludes(B));
        Assert.True(NetworkCutoff.TryRead(NetworkCutoff.Record(5, ZoneSystem.instance.Generated), out _, out HashSet<Vector2s> after));
        Assert.Equal(new[] { C }, after);

        NetworkCutoff.EndStaged();
        Assert.False(NetworkCutoff.AvoidsAny);
        Assert.True(NetworkCutoff.Excludes(A));
    }

    /// <summary>An operator's run that publishes nothing puts back the cutoff it kept (<see cref="NetworkCutoff.Keep"/>,
    /// <see cref="NetworkCutoff.PutBack"/>): the next run carries the previous network's zones as if none had begun.</summary>
    [Fact]
    public void PutBackRestoresWhatTheNextNetworkCarries()
    {
        NetworkCutoff.SnapshotWorld(new[] { A });
        ZoneSystem.instance!.Generated.Add(A);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        ZoneSystem.instance.Generated.UnionWith(new[] { B, C });
        NetworkCutoff.State kept = NetworkCutoff.Keep();
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(new[] { C }));   // the run fails before it publishes
        NetworkCutoff.PutBack(kept);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.CarryForward(new[] { C })); NetworkCutoff.UseNewNetwork();
        Assert.False(NetworkCutoff.Excludes(B));
        Assert.True(NetworkCutoff.Excludes(C));
    }

    [Fact]
    public void ALateTeardownOfAnotherWorldKeepsThisOnesCutoffAndNoRecordIsWrittenForAStrangeWorld()
    {
        NetworkCutoff.SnapshotWorld(new[] { A });
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing); NetworkCutoff.UseNewNetwork();
        NetworkCutoff.Forget(new object());
        Assert.True(NetworkCutoff.Excludes(A));
        using var other = new ValheimWorldScope().WithZoneSystem();
        Assert.Null(NetworkCutoff.Record(1, new[] { A, B }));
    }

    /// <summary>
    /// One protected set for automatic work, captured as the network begins (BeginNewNetwork): in a fresh world none; in
    /// an explored world built only in new land, every zone explored before; over the explored land, the zones players
    /// built in. Planning goes round exactly what the writers leave alone, across a zone and into one alike (no zone a
    /// road ends in is exempt). A zone the network's own preparation generates, and one explored after it is published,
    /// stay the network's, through a save and a reload. Every network goes round its set, and no road ends in a protected
    /// zone.
    /// </summary>
    [Theory]
    [InlineData("fresh")]
    [InlineData("avoid explored")]
    [InlineData("avoid player modified")]
    public void AutomaticPlanningProtectsTheZonesWritersProtect(string mode)
    {
        var prior = new Vector2s(0, 0);
        var exploredUnmodified = new Vector2s(0, 2);
        var prepared = new Vector2s(2, 0);
        var exploredLater = new Vector2s(3, 0);
        bool fresh = mode == "fresh";
        bool modified = mode == "avoid player modified";
        byte[]? record;
        Vector2s[] generatedAtSave;
        const int version = 71;

        using (new ValheimWorldScope().WithZoneSystem())
        {
            var zones = ZoneSystem.instance!.m_generatedZones;
            if (!fresh)
            {
                zones.Add(prior);
                zones.Add(exploredUnmodified);
            }
            NetworkCutoff.SnapshotWorld(zones);
            NetworkCutoff.BeginNewNetwork(modified ? NetworkCutoff.Next.IncludeExplored(new[] { prior }) : NetworkCutoff.Next.Nothing);
            var from = new Vector2(-48f, 0f);
            var to = new Vector2(48f, 0f);
            var protectedEnd = new Vector2(0f, 0f);
            bool excluded = NetworkCutoff.Excludes(prior);
            Assert.Equal(!fresh, excluded);
            Assert.Equal(excluded, NetworkCutoff.Avoids(prior));
            Assert.Equal(excluded, NetworkCutoff.AvoidsSegment(from, to, from, to));
            Assert.Equal(excluded, NetworkCutoff.AvoidsSegment(from, protectedEnd, from, protectedEnd));

            // A zone the network's preparation generates after the capture; a zone explored after publication.
            zones.Add(prepared);
            NetworkCutoff.UseNewNetwork();
            zones.Add(exploredLater);
            generatedAtSave = zones.ToArray();
            record = NetworkCutoff.Record(version, zones);
            Assert.NotNull(record);
            AssertProtected(prior, exploredUnmodified, prepared, exploredLater, fresh, modified);
        }

        NetworkCutoff.Forget();
        using var reload = new ValheimWorldScope().WithZoneSystem();
        ZoneSystem.instance!.m_generatedZones.UnionWith(generatedAtSave);
        NetworkCutoff.SnapshotWorld(ZoneSystem.instance.m_generatedZones);
        NetworkCutoff.UseLoadedNetwork(version, record);
        AssertProtected(prior, exploredUnmodified, prepared, exploredLater, fresh, modified);
    }

    private static void AssertProtected(Vector2s prior, Vector2s unmodified, Vector2s prepared, Vector2s later, bool fresh, bool modified)
    {
        Assert.Equal(!fresh, NetworkCutoff.Excludes(prior));
        Assert.Equal(!fresh && !modified, NetworkCutoff.Excludes(unmodified));
        Assert.False(NetworkCutoff.Excludes(prepared));
        Assert.False(NetworkCutoff.Excludes(later));
    }
}

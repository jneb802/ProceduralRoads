using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests
{
    /// <summary>
    /// The link to FarLands (FarLandsBridge) against a FarLands that records what it is asked: when the roads are registered, reported
    /// and removed, what a tile being built reads meanwhile, and what any fault of it does.
    /// </summary>
    public sealed class FarLandsBridgeTests : IDisposable
    {
        private readonly ValheimWorldScope _scope = new ValheimWorldScope()
            .WithWorld(new BridgeTests.WideRiverWorld()).WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true);
        private readonly FakeFarLands _farLands = new();
        private readonly List<string> _log = new();

        private sealed class FakeFarLands
        {
            internal readonly List<string> Asked = new();
            internal readonly List<(int x, int z)> Changed = new();
            internal Func<float, float, float, float>? Delta;
            internal Func<float, float, float, uint, uint>? Paint;
            internal Func<float, float, float, float, float, uint>? Print;
            internal Func<float, float, bool>? Cleared;
            internal readonly Dictionary<(int x, int z), int[]?> PushedPieces = new();
            internal int PiecesCleared;
            internal int PiecesRemoved;
            /// <summary>The call that throws, and what is done as FarLands takes the roads out.</summary>
            internal string? Throws;
            internal Action? OnRemove;
            private void Ask(string what) { Asked.Add(what); if (Throws == what) throw new InvalidOperationException("FarLands broke"); }
            internal FarLandsBridge.Calls Calls => new(
                (_, delta, paint, print, cleared) => { Delta = delta; Paint = paint; Print = print; Cleared = cleared; Ask("Add"); return this; },
                handle => { Assert.Same(this, handle); OnRemove?.Invoke(); Ask("Remove"); },
                (x, z) => { Changed.Add((x, z)); if (Throws == "ZoneChanged") Ask("ZoneChanged"); },
                (_, _) => { if (Throws == "PlayerEdited") Ask("PlayerEdited"); return false; },
                () => { if (Throws == "Centre") Ask("Centre"); return null; },
                new FarLandsBridge.PiecesCalls(
                    _ => "pieces-handle",
                    (_, zx, zz, prefabs, _, _, _) => PushedPieces[(zx, zz)] = prefabs,
                    _ => { PiecesCleared++; PushedPieces.Clear(); },
                    _ => { PiecesRemoved++; PushedPieces.Clear(); }));
            /// <summary>Whether a tile being built now draws the road at the origin, its print and its paint alike.</summary>
            internal bool Draws
            {
                get
                {
                    bool paint = Paint!(0f, 0f, 2f, 0u) != 0u, print = Print!(-8f, -8f, 8f, 8f, 2f) != 0u;
                    Assert.Equal(paint, print);
                    return paint;
                }
            }
        }

        public FarLandsBridgeTests()
        {
            RoadNetworkGenerator.Reset();
            RoadNetworkSync.Reset();
            NetworkCutoff.Forget();
            NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
            NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
            NetworkCutoff.UseNewNetwork();
            BepInEx.Logging.ManualLogSource.Captured = _log;
            FarLandsBridge.Connect(_farLands.Calls);
        }

        public void Dispose()
        {
            _farLands.Throws = null;
            FarLandsBridge.Disconnect();
            BepInEx.Logging.ManualLogSource.Captured = null;
            RoadNetworkSync.Reset();
            RoadNetworkGenerator.Reset();
            NetworkCutoff.Forget();
            RoadLocationProtection.Reset();
            PlacedLocations.Reset();
            _scope.Dispose();
        }

        /// <summary>A road through the origin's zone and another <paramref name="at"/> metres north, loaded and told of.</summary>
        private static void Network(float at = 640f)
        {
            Lay(0f); Lay(at);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();
            RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2, string)> { (new Vector2(-16f, 0f), "Road") }, new List<RoadCrossing>(), new HashSet<Vector2s>());
            RoadSpatialGrid.Clear();
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            RoadNetworkSync.Publish();
        }

        private static void Lay(float z) => RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(-16f, z), new(0f, z), new(16f, z) },
            new List<float> { 40f, 40f, 40f }, RoadConstants.RoadWidth);

        private static void Grow(float z)
        {
            Lay(z);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkSync.Publish();
        }

        /// <summary>A frame, the worker's snapshot done, and the frame that shows it.</summary>
        private static void Frame()
        {
            FarLandsBridge.Tick();
            if (FarLandsBridge.Reading is not System.Threading.Tasks.Task reading) return;
            ((IAsyncResult)reading).AsyncWaitHandle.WaitOne();
            FarLandsBridge.Tick();
        }

        private int Warnings => _log.Count(l => l.Contains("[FARLANDS] Roads are not drawn"));

        [Fact]
        public void ANetworkIsRegisteredOnceAndItsChangedZonesReported()
        {
            Frame();
            Assert.Empty(_farLands.Asked);
            Network();
            Assert.Empty(_farLands.Asked);
            Frame();
            Assert.Equal(new[] { "Add" }, _farLands.Asked);
            Assert.True(_farLands.Draws);
            Assert.Empty(_farLands.Changed);

            Grow(1280f);
            Frame();
            Frame();
            Assert.Equal(new[] { "Add" }, _farLands.Asked);
            Assert.Equal(new[] { (0, 20) }, _farLands.Changed);
        }

        /// <summary>One island published: the zones it leaves alone and the new network are told in one frame, and read in one go.</summary>
        [Fact]
        public void ZonesLeftAloneAndANewNetworkInOneFrameAreReadOnce()
        {
            Network();
            Frame();
            Grow(1280f);
            NetworkCutoff.ExcludeStaged(new[] { new Vector2s(0, 10), new Vector2s(0, 30) });
            Assert.Empty(_farLands.Changed);
            Frame();
            Assert.Equal(new[] { (0, 10), (0, 20) }, _farLands.Changed);
            Assert.Equal(0u, _farLands.Paint!(0f, 640f, 2f, 0u));

            // Zones left alone without a new network are told too.
            NetworkCutoff.ExcludeStaged(new[] { new Vector2s(0, 20) });
            Frame();
            Assert.Equal((0, 20), _farLands.Changed.Last());
            Assert.Equal(3, _farLands.Changed.Count);
        }

        /// <summary>The world unloads: the roads are taken out once, and a tile being built meanwhile and after still reads them whole,
        /// so none is stored with its road cut off. The next world's network is registered anew.</summary>
        [Fact]
        public void AWorldUnloadingRemovesTheRoadsAndATileBeingBuiltStillReadsThemWhole()
        {
            Network();
            Frame();
            bool whole = false;
            _farLands.OnRemove = () => whole = _farLands.Draws;
            RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
            Assert.True(whole);
            Assert.True(_farLands.Draws);
            Frame();
            Assert.Equal(new[] { "Add", "Remove" }, _farLands.Asked);
            Assert.Empty(_farLands.Changed);

            Network();
            Frame();
            Assert.Equal(new[] { "Add", "Remove", "Add" }, _farLands.Asked);
        }

        /// <summary>The network gone (a generation starts, or the world is on its way out): taken out, not blanked under tiles
        /// being built.</summary>
        [Fact]
        public void ANetworkGoneIsRemoved()
        {
            Network();
            Frame();
            RoadNetworkSync.Gone();
            Frame();
            Assert.Equal(new[] { "Add", "Remove" }, _farLands.Asked);
            Assert.True(_farLands.Draws);
        }

        /// <summary>Any fault: one warning, then nothing is asked of FarLands again, not in the next world either. What can be taken out
        /// is; where it cannot, nothing is drawn. No fault reaches who told of the change.</summary>
        [Theory]
        [InlineData("Add", false)]
        [InlineData("ZoneChanged", true)]
        [InlineData("Centre", true)]
        [InlineData("Remove", false)]
        public void TheFirstFaultSwitchesItOffForTheSession(string call, bool takenOut)
        {
            _farLands.Throws = call;
            Network();
            Frame();
            Grow(1280f);
            Frame();
            RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
            Assert.False(FarLandsBridge.On);
            Assert.Equal(1, Warnings);
            Assert.Equal(call is not "Add", _farLands.Asked.Contains("Remove"));
            Assert.Equal(takenOut, _farLands.Draws);

            int asked = _farLands.Asked.Count, changed = _farLands.Changed.Count;
            Network();
            NetworkCutoff.ExcludeStaged(new[] { new Vector2s(0, 0) });
            Frame();
            RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
            Assert.Equal((asked, changed, 1), (_farLands.Asked.Count, _farLands.Changed.Count, Warnings));
        }

        /// <summary>A fault in a paint FarLands asks for goes on to FarLands, which drops the tile and takes the roads out; the next
        /// frame switches it off with the one warning.</summary>
        [Fact]
        public void AFaultInAPaintReachesFarLandsAndSwitchesItOff()
        {
            Network();
            Frame();
            _farLands.Throws = "PlayerEdited";
            Assert.Throws<InvalidOperationException>(() => _farLands.Paint!(0f, 0f, 2f, 7u));
            Assert.True(FarLandsBridge.On);
            Frame();
            Assert.False(FarLandsBridge.On);
            Assert.Equal(1, Warnings);
            Assert.Contains("Remove", _farLands.Asked);
        }

        /// <summary>Out of memory, of the worker making the snapshot, is a fault as any other: nothing escapes the frame, one warning,
        /// switched off.</summary>
        [Fact]
        public void OutOfMemoryOnTheWorkerSwitchesItOff()
        {
            Vector2 location = new(0f, 0f), piece = new(-8f, 0f);
            bool full = false;
            Func<float, float, float> ground = (_, _) => full ? throw new OutOfMemoryException() : 40f;
            Network();
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(location, 15f) });
            PlacedLocations.Ready(FarLandsSurfaceTests.LocationWithAPiece(location, piece, ground));
            RoadSpatialGrid.RoadPoint[] stored = RoadSpatialGrid.CellPoints(new Vector2i(0, 0))!;
            stored[0] = new RoadSpatialGrid.RoadPoint(stored[0].p, stored[0].w, stored[0].h, intoLocation: true, location: location);
            full = true;
            Frame();
            Assert.False(FarLandsBridge.On);
            Assert.Equal(1, Warnings);
            Assert.Empty(_farLands.Asked);
        }

        /// <summary>The world unloads while a worker makes a snapshot of it: it is never shown, not in the next world either.</summary>
        [Fact]
        public void ASnapshotOfAWorldThatUnloadedIsNeverShown()
        {
            Network();
            FarLandsBridge.Tick();
            Assert.NotNull(FarLandsBridge.Reading);
            RoadLifecycleManager.OnZoneSystemDestroy(ZoneSystem.instance!);
            Assert.Null(FarLandsBridge.Reading);
            Frame();
            Assert.Empty(_farLands.Asked);
        }

        /// <summary>The changes of a big network go out a frame's worth at a time, each zone once.</summary>
        [Fact]
        public void ManyChangedZonesAreReportedOverFrames()
        {
            Network();
            Frame();
            for (int i = 0; i < FarLandsSurface.MaxZoneUpdatesPerFrame + 20; i++) Lay(-64f * (i + 2));
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkSync.Publish();
            Frame();
            Assert.Equal(FarLandsSurface.MaxZoneUpdatesPerFrame, _farLands.Changed.Count);
            Frame();
            Assert.Equal(FarLandsSurface.MaxZoneUpdatesPerFrame + 20, _farLands.Changed.Distinct().Count());
            Assert.Equal(_farLands.Changed.Count, _farLands.Changed.Distinct().Count());
        }

        /// <summary>The binding to FarLands' published names, against classes of the same shape in this assembly.</summary>
        [Fact]
        public void TheCallsAreBoundByTheirPublishedNames()
        {
            FarLandsBridge.Calls calls = FarLandsBridge.Bind(typeof(FarLandsBridgeTests).Assembly, out string refused)!;
            Assert.Equal("", refused);
            object handle = calls.Add("mod", null, (_, _, _, m) => m, (_, _, _, _, _) => 1u, null);
            Assert.Equal("mod", handle);
            calls.ZoneChanged(3, -4);
            Assert.Equal((3, -4), global::FarLands.FarLandsLand.Changed);
            Assert.True(calls.PlayerEdited(5, 6));
            Assert.False(calls.PlayerEdited(6, 6));
            calls.Remove(handle);
            Assert.Same(handle, global::FarLands.FarLandsLand.Removed);
            global::FarLands.FarLandsReach.Active = false;
            Assert.Null(calls.Centre());
            global::FarLands.FarLandsReach.Active = true;
            Assert.Equal(new Vector2(100f, -200f), calls.Centre());
            Assert.NotNull(calls.Pieces);
            object ph = calls.Pieces!.Add("mod");
            Assert.Equal("pieces:mod", ph);
            calls.Pieces.SetZone(ph, 7, -8, new[] { 123 }, new[] { Vector3.zero }, new[] { Quaternion.identity }, null);
            Assert.Equal((7, -8), global::FarLands.FarLandsPieces.LastZone);
            calls.Pieces.Clear(ph);
            Assert.Same(ph, global::FarLands.FarLandsPieces.ClearedHandle);
            calls.Pieces.Remove(ph);
            Assert.Same(ph, global::FarLands.FarLandsPieces.RemovedHandle);
        }

        [Fact]
        public void FarLandsPiecesOfAnotherVersionIsSkippedWithoutBreakingFarLandsLand()
        {
            global::FarLands.FarLandsPieces.ApiVersion = 2;
            try
            {
                FarLandsBridge.Calls? calls = FarLandsBridge.Bind(typeof(FarLandsBridgeTests).Assembly, out string refused);
                Assert.NotNull(calls);
                Assert.Equal("", refused);
                Assert.Null(calls!.Pieces);
            }
            finally { global::FarLands.FarLandsPieces.ApiVersion = 1; }
        }

        [Fact]
        public void RegistrationWiresDeltaAndClearedCallbacks()
        {
            Network();
            Frame();
            Assert.NotNull(_farLands.Delta);
            Assert.NotNull(_farLands.Cleared);
            Assert.True(_farLands.Cleared!(0f, 0f));
            Assert.False(_farLands.Cleared!(500f, 500f));
            Assert.NotEqual(0u, _farLands.Print!(-8f, -8f, 8f, 8f, 0f));
        }

        [Fact]
        public void AnAssemblyWithoutTheApiOrOfAnotherVersionIsRefused()
        {
            Assert.Null(FarLandsBridge.Bind(typeof(object).Assembly, out string refused));
            Assert.Contains("FarLandsLand", refused);
            global::FarLands.FarLandsLand.ApiVersion = 2;
            try { Assert.Null(FarLandsBridge.Bind(typeof(FarLandsBridgeTests).Assembly, out refused)); }
            finally { global::FarLands.FarLandsLand.ApiVersion = 1; }
            Assert.Contains("version is 2", refused);
        }
    }
}

/// <summary>FarLands' two published classes as its API text describes them.</summary>
namespace FarLands
{
    public static class FarLandsLand
    {
        public static int ApiVersion = 1;
        internal static (int, int) Changed;
        internal static object? Removed;
        public static object Add(string owner, Func<float, float, float, float>? delta, Func<float, float, float, uint, uint>? paint,
            Func<float, float, float, float, float, uint> print, Func<float, float, bool>? cleared) => owner;
        public static void Remove(object handle) => Removed = handle;
        public static void ZoneChanged(int zoneX, int zoneZ) => Changed = (zoneX, zoneZ);
        public static bool PlayerEdited(int zoneX, int zoneZ) => zoneX < zoneZ;
    }

    public static class FarLandsReach
    {
        public static bool Active { get; set; }
        public static float CenterX => 100f;
        public static float CenterZ => -200f;
    }

    public static class FarLandsPieces
    {
        public static int ApiVersion = 1;
        internal static (int, int) LastZone;
        internal static object? ClearedHandle;
        internal static object? RemovedHandle;
        public static object Add(string owner) => "pieces:" + owner;
        public static void SetZone(object handle, int zoneX, int zoneZ, int[]? prefabs, Vector3[]? positions, Quaternion[]? rotations, float[]? scales) =>
            LastZone = (zoneX, zoneZ);
        public static void Clear(object handle) => ClearedHandle = handle;
        public static void Remove(object handle) => RemovedHandle = handle;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using static ProceduralRoads.CheckpointCodec;

namespace ProceduralRoads;

public static partial class RoadNetworkGenerator
{
    /// <summary>Called on an island's thread after each step of its routing that wrote a road or searched for one in vain, after each
    /// pair priced on that thread (<see cref="IslandRoute.Pricing"/>) and once all are, the step's bookkeeping done, with the island's routing as it stands (<see cref="IslandRoute"/>): the one point an island's
    /// routing may be checkpointed at. Null: nobody asks. Set on the island's thread by whoever keeps its checkpoints.</summary>
    internal static Action<IslandRoute>? RouteCheckpoint { get => t_routeCheckpoint; set => t_routeCheckpoint = value; }
    [ThreadStatic] private static Action<IslandRoute>? t_routeCheckpoint;

    /// <summary>The row of the island built on this thread (<see cref="IslandActivity"/>) filled with what the checkpoint
    /// <paramref name="route"/> was read from holds, its share of the stores read back already (IslandImage.Restore): the destinations
    /// done and reached, the length of its roads, its bridges and its staircases.</summary>
    private static void ShowBuiltOn(IslandRoute route, RoadRules rules)
    {
        if (IslandActivity is not RoadIslandActivity.Token row) return;
        int tag = CrossIslandReads.Me, bridges;
        lock (m_recordGate) bridges = m_roadCrossings.Count(c => c.Island == tag && IsABridgeOfItsOwn(c));
        row.BuildsOn(route.Settled(), ServedDestinations(route.Locations, rules), RoadSpatialGrid.StagedLength(tag), bridges,
            StairStructures.Runs.Count(run => run.Island == tag));
    }

    /// <summary>Whether crossing <paramref name="c"/> counts as a bridge its road built: one snapped to a site an earlier road built is
    /// that bridge, not a new one.</summary>
    private static bool IsABridgeOfItsOwn(RoadCrossing c) => c.Kind == CrossingKind.Bridge && !c.Shared && !c.Invalid;

    /// <summary>
    /// One island's routing between two of its steps (<see cref="RouteIsland"/>): what it goes on from, none of it read again
    /// from the network. The phase (<see cref="Phase"/>); the island's own lists (its destinations as they grew with replacements,
    /// the planner's locations, the hints, every pair's price and every price asked, the joins that failed on the network as it
    /// stands, the ends refused for their rests); the round in hand (<see cref="Round"/>: its planner, <see cref="RoadConnectionPlanner.Connection"/>,
    /// and its second attempts' cursor); the replacement rounds (<see cref="Replacing"/>); the stitch (<see cref="Stitching"/>: what
    /// it read of the network when it began, its pair cursor and its unions); the last resort's cursor. Written and read whole
    /// (<see cref="Encode"/>, <see cref="Decode"/>): exact float bits, sets and maps in one sorted order, so one state writes one
    /// byte string.
    /// </summary>
    internal sealed class IslandRoute
    {
        internal enum Phase : byte { Plan, Replacements, Stitch, LastResort, Done }

        internal Phase At;
        internal List<(string name, Vector3 position, float radius)> Locations = new();
        internal List<RoadConnectionPlanner.Location> PlannerLocations = new();
        internal List<int> Planned = new();
        internal int Target, UnreachedFirst;
        internal List<Vector2> Hints = new();
        internal System.Collections.Concurrent.ConcurrentDictionary<(Vector3, Vector3), float> Prices = new();
        internal System.Collections.Concurrent.ConcurrentDictionary<(Vector3, Vector3), float?> Asked = new();
        internal HashSet<(string name, Vector3 position, float radius, bool height)> FailedJoins = new();
        internal HashSet<(float, float)> RestsRefused = new();
        internal Round? Planning;
        internal Replacing Replacements = new();
        internal Stitching? Stitch;
        internal int LastResortAt;

        /// <summary>Whether its round's pairs are still being priced: what it goes on from is the prices asked so far.</summary>
        internal bool Pricing => Planning is { Connected: false, Connection: null };

        /// <summary>Whether its last checkpoint was made while <see cref="Pricing"/>: the next one takes its place (CheckpointWriter), so
        /// a round's pricing is one checkpoint.</summary>
        internal bool KeptPricing;

        /// <summary>Which of its destinations are done, by index, as the planner settled them (<see cref="RoadIslandActivity.Token.Settled"/>):
        /// all once its own round is connected, and one given no place among <see cref="Planned"/> from the start.</summary>
        internal bool[] Settled()
        {
            var settled = new bool[Locations.Count];
            for (int i = 0; i < settled.Length; i++) settled[i] = true;
            if (At == Phase.Plan && Planning is { Connected: false } round)
                for (int p = 0; p < Planned.Count; p++)
                    settled[Planned[p]] = round.Connection?.Remaining.Contains(p + 1) == false;
            return settled;
        }

        /// <summary>The live failed joins (<see cref="RoadNetworkGenerator.FailedJoins"/>): read at <see cref="Encode"/>.</summary>
        internal FailedJoins? Joins;

        /// <summary>The codec's version: a state written by another is not read (<see cref="Decode"/>).</summary>
        internal const int CodecVersion = 1;

        internal byte[] Encode()
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(CodecVersion);
                w.Write((byte)At);
                WriteDestinations(w, Locations);
                WriteLocations(w, PlannerLocations);
                WriteInts(w, Planned);
                w.Write(Target); w.Write(UnreachedFirst);
                w.Write(Hints.Count); foreach (var h in Hints) WriteVector2(w, h);
                // The pairs asked first: other threads price on meanwhile, each its price before it is asked, so every pair asked here
                // has its price here.
                var asked = Asked.ToArray(); Array.Sort(asked, (a, b) => ComparePair(a.Key, b.Key));
                var prices = Prices.ToArray(); Array.Sort(prices, (a, b) => ComparePair(a.Key, b.Key));
                w.Write(prices.Length); foreach (var p in prices) { WriteVector3(w, p.Key.Item1); WriteVector3(w, p.Key.Item2); w.Write(p.Value); }
                w.Write(asked.Length);
                foreach (var p in asked)
                {
                    WriteVector3(w, p.Key.Item1); WriteVector3(w, p.Key.Item2);
                    w.Write(p.Value.HasValue); if (p.Value is float v) w.Write(v);
                }
                var failed = (Joins?.Remembered ?? FailedJoins).ToList();
                failed.Sort((a, b) =>
                {
                    int c = string.CompareOrdinal(a.name, b.name); if (c != 0) return c;
                    c = CompareVector3(a.position, b.position); if (c != 0) return c;
                    c = Bits(a.radius).CompareTo(Bits(b.radius)); if (c != 0) return c;
                    return a.height.CompareTo(b.height);
                });
                w.Write(failed.Count);
                foreach (var f in failed) { w.Write(f.name); WriteVector3(w, f.position); w.Write(f.radius); w.Write(f.height); }
                WriteKeys(w, RestsRefused);
                w.Write(Planning != null); Planning?.Write(w);
                Replacements.Write(w);
                w.Write(Stitch != null); Stitch?.Write(w);
                w.Write(LastResortAt);
            }
            return stream.ToArray();
        }

        internal static IslandRoute Decode(byte[] bytes)
        {
            using var r = new BinaryReader(new MemoryStream(bytes, writable: false), System.Text.Encoding.UTF8);
            int version = r.ReadInt32();
            if (version != CodecVersion) throw new InvalidDataException($"island route written by codec {version}, this reads {CodecVersion}");
            var route = new IslandRoute { At = (Phase)r.ReadByte() };
            if (route.At > Phase.Done) throw new InvalidDataException($"island route phase {(int)route.At} unknown");
            route.Locations = ReadDestinations(r);
            route.PlannerLocations = ReadLocations(r);
            route.Planned = ReadInts(r);
            route.Target = r.ReadInt32(); route.UnreachedFirst = r.ReadInt32();
            int n = Count(r, 8); for (int i = 0; i < n; i++) route.Hints.Add(ReadVector2(r));
            n = Count(r, 28); for (int i = 0; i < n; i++) route.Prices[(ReadVector3(r), ReadVector3(r))] = r.ReadSingle();
            n = Count(r, 25);
            for (int i = 0; i < n; i++)
            {
                var key = (ReadVector3(r), ReadVector3(r));
                route.Asked[key] = r.ReadBoolean() ? r.ReadSingle() : null;
            }
            n = Count(r, 18);
            for (int i = 0; i < n; i++) route.FailedJoins.Add((r.ReadString(), ReadVector3(r), r.ReadSingle(), r.ReadBoolean()));
            route.RestsRefused = ReadKeys(r);
            if (r.ReadBoolean()) route.Planning = Round.Read(r);
            route.Replacements = Replacing.Read(r);
            if (r.ReadBoolean()) route.Stitch = Stitching.Read(r);
            route.LastResortAt = r.ReadInt32();
            End(r, "island route");
            route.KeptPricing = route.Pricing;
            return route;
        }

        /// <summary>The round of the planner in hand: the island's own (<see cref="Replacement"/> false) or a replacement round's
        /// locations, from which index its second attempts start (<see cref="From"/>), its planner once priced (<see cref="Connection"/>,
        /// null before and once done), and the next second attempt (<see cref="K"/>).</summary>
        internal sealed class Round
        {
            internal readonly List<RoadConnectionPlanner.Location> Locations;
            internal readonly int From;
            internal readonly bool Replacement;
            internal bool Connected;
            internal RoadConnectionPlanner.Connection? Connection;
            internal int K;

            internal Round(List<RoadConnectionPlanner.Location> locations, int from, bool replacement)
            { Locations = locations; From = from; Replacement = replacement; K = Math.Max(1, from); }

            internal void Write(BinaryWriter w)
            {
                WriteLocations(w, Locations); w.Write(From); w.Write(Replacement); w.Write(Connected); w.Write(K);
                w.Write(Connection != null);
                if (Connection is RoadConnectionPlanner.Connection c)
                {
                    var costs = c.Costs.ToList(); costs.Sort((a, b) => a.Key.CompareTo(b.Key));
                    w.Write(costs.Count); foreach (var e in costs) { w.Write(e.Key.Item1); w.Write(e.Key.Item2); w.Write(e.Value); }
                    var unoffered = c.Unoffered.ToList(); unoffered.Sort();
                    w.Write(unoffered.Count); foreach (var e in unoffered) { w.Write(e.Item1); w.Write(e.Item2); }
                    WriteInts(w, c.Tree.ToList()); WriteInts(w, c.Remaining.ToList());
                }
            }

            internal static Round Read(BinaryReader r)
            {
                var round = new Round(ReadLocations(r), r.ReadInt32(), r.ReadBoolean()) { Connected = r.ReadBoolean(), K = r.ReadInt32() };
                if (r.ReadBoolean())
                {
                    var costs = new Dictionary<(int, int), float>();
                    int n = Count(r, 12); for (int i = 0; i < n; i++) costs.Add((r.ReadInt32(), r.ReadInt32()), r.ReadSingle());
                    var unoffered = new HashSet<(int, int)>();
                    n = Count(r, 8); for (int i = 0; i < n; i++) unoffered.Add((r.ReadInt32(), r.ReadInt32()));
                    round.Connection = new RoadConnectionPlanner.Connection(costs, unoffered,
                        new SortedSet<int>(ReadInts(r)), new SortedSet<int>(ReadInts(r)));
                }
                return round;
            }
        }
    }

    /// <summary>The replacement rounds between two of their steps (<see cref="ReplaceUnreachedRounds"/>): the round's number, the
    /// locations chosen or tried, how many are still owed, the tried/reached counts per round, and the round in hand (its first
    /// index in the destinations, its picks and the destinations kept when it was drawn; <see cref="First"/> -1: none).</summary>
    internal sealed class Replacing
    {
        internal int Number = 1;
        internal HashSet<(float, float)>? Chosen;
        internal int Need;
        internal int[] Tried = new int[ReplacementRounds], Reached = new int[ReplacementRounds];
        internal int First = -1;
        internal List<(string name, Vector3 position, float radius)>? Picks, Kept;

        internal void Write(BinaryWriter w)
        {
            w.Write(Number); w.Write(Need); w.Write(First);
            w.Write(Chosen != null); if (Chosen != null) WriteKeys(w, Chosen);
            WriteInts(w, Tried); WriteInts(w, Reached);
            w.Write(Picks != null);
            if (Picks != null) { WriteDestinations(w, Picks); WriteDestinations(w, Kept!); }
        }

        internal static Replacing Read(BinaryReader r)
        {
            var s = new Replacing { Number = r.ReadInt32(), Need = r.ReadInt32(), First = r.ReadInt32() };
            if (r.ReadBoolean()) s.Chosen = ReadKeys(r);
            s.Tried = ReadInts(r).ToArray(); s.Reached = ReadInts(r).ToArray();
            if (s.Tried.Length != ReplacementRounds || s.Reached.Length != ReplacementRounds)
                throw new InvalidDataException($"replacement rounds {s.Tried.Length}/{s.Reached.Length}, this has {ReplacementRounds}");
            if (r.ReadBoolean()) { s.Picks = ReadDestinations(r); s.Kept = ReadDestinations(r); }
            return s;
        }
    }

    /// <summary>The stitch between two of its pairs (<see cref="StitchComponents"/>): what it read of the network as it began (the
    /// points, links and structure spans, the locations' yards: its components and samples are those), the next pair, the pairs
    /// tried and stitched, and the components joined so far (<see cref="Parent"/>, <see cref="Size"/>). <see cref="Points"/>
    /// null: not begun.</summary>
    internal sealed class Stitching
    {
        internal List<RoadTopology.SourcePoint>? Points;
        internal List<RoadTopology.SourceLink> Links = new();
        internal List<(Vector2 a, Vector2 b)> Spans = new();
        /// <summary>The locations' yards as given (centre, radius): <see cref="RoadNetworkGenerator.Yard"/> makes each, its
        /// arrival level read afresh, so a resumed stitch reads the same yards.</summary>
        internal List<(Vector2 centre, float radius)> Yards = new();
        internal int Pair, PairsTried, Stitched;
        internal int[]? Parent, Size;

        internal void Write(BinaryWriter w)
        {
            w.Write(Points != null);
            if (Points == null) return;
            w.Write(Points.Count);
            foreach (var p in Points) { WriteVector2(w, p.Position); w.Write(p.Height); w.Write(p.Width); w.Write(p.Walked); }
            w.Write(Links.Count);
            foreach (var l in Links) { WriteVector2(w, l.A); WriteVector2(w, l.B); w.Write(l.AHeight); w.Write(l.BHeight); }
            w.Write(Spans.Count);
            foreach (var (a, b) in Spans) { WriteVector2(w, a); WriteVector2(w, b); }
            w.Write(Yards.Count);
            foreach (var (centre, radius) in Yards) { WriteVector2(w, centre); w.Write(radius); }
            w.Write(Pair); w.Write(PairsTried); w.Write(Stitched);
            w.Write(Parent != null);
            if (Parent != null) { WriteInts(w, Parent); WriteInts(w, Size!); }
        }

        internal static Stitching Read(BinaryReader r)
        {
            var s = new Stitching();
            if (!r.ReadBoolean()) return s;
            int n = Count(r, 17);
            s.Points = new List<RoadTopology.SourcePoint>(n);
            for (int i = 0; i < n; i++) s.Points.Add(new RoadTopology.SourcePoint(ReadVector2(r), r.ReadSingle(), r.ReadSingle(), r.ReadBoolean()));
            n = Count(r, 24);
            for (int i = 0; i < n; i++) s.Links.Add(new RoadTopology.SourceLink(ReadVector2(r), ReadVector2(r), r.ReadSingle(), r.ReadSingle()));
            n = Count(r, 16);
            for (int i = 0; i < n; i++) s.Spans.Add((ReadVector2(r), ReadVector2(r)));
            n = Count(r, 12);
            for (int i = 0; i < n; i++) s.Yards.Add((ReadVector2(r), r.ReadSingle()));
            s.Pair = r.ReadInt32(); s.PairsTried = r.ReadInt32(); s.Stitched = r.ReadInt32();
            if (r.ReadBoolean())
            {
                s.Parent = ReadInts(r).ToArray(); s.Size = ReadInts(r).ToArray();
                if (s.Parent.Length != s.Size.Length) throw new InvalidDataException("stitch unions of two lengths");
            }
            return s;
        }
    }
}

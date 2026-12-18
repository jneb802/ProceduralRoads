using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ProceduralRoads;

/// <summary>
/// A hidden island's share of every store (CrossIslandReads.Hide: what it wrote while it builds, by its tag), written and read
/// whole for its checkpoint beside its routing (RoadNetworkGenerator.IslandRoute): the one list of what an island's checkpoint
/// keeps of the stores, each store writing and reading its own share. What it keeps is
/// what the island's forgetting by its tag takes (RoadNetworkGenerator.ForgetStagedIsland) and its show folds in
/// (RoadNetworkGenerator.PublishStagedIsland): the grid's points, laid roads and staged length (RoadSpatialGrid.WriteIsland), its
/// start points, arrival identities, stand-offs, entrance staircase budget and tally (RoadNetworkGenerator.WriteIslandRecords), its landings
/// (PlacedLocations.WriteIsland), its crossings whole (RoadNetworkGenerator.WriteIslandCrossings), its pitches in the order it spent them (RoadPitches.WriteIsland),
/// its walk-on corridors (WalkOn.WriteIsland), its ways in and feet (LocationWaysIn.WriteIsland), its staircases with the
/// plans and kits they were laid from and the cells its roads climbed (StairStructures.WriteIsland), its junction fills as committed
/// (RoadJunctionFillet.WriteIsland: what a later trim lets go of). What is made again from
/// those, or asked of the world again, is not kept (what later roads keep clear of its crossings, and its staircases' walk
/// floors and the cells they stand on, made again as they are read back; the doors of a location, RoadDoors; the search
/// memos). Written between two of the island's steps (RoadNetworkGenerator.RouteCheckpoint) on its thread; read back on
/// its thread too (RoadNetworkGenerator.GenerationWork.BuildIsland, after a load) into stores holding none of the island, before
/// its routing resumes, where its own writes are made while other islands build. One store is not kept
/// (<see cref="LaidLayoutsNotKept"/>): the layout each key gives once a road was laid from it, laid out again after a resume.
/// </summary>
internal static class IslandImage
{
    /// <summary>The codec's version: an image written by another is not read (<see cref="Restore"/>).</summary>
    internal const int CodecVersion = 7;

    /// <summary>The shape of the records the image writes field by field (CheckpointCodec.Shape): an image of another shape is
    /// not read (<see cref="Restore"/>). Worked out once, as the type is first used: island threads and the checkpoint writer
    /// read it at once, and a lazily filled long? could be read torn.</summary>
    internal static readonly long RecordShape = CheckpointCodec.Shape(typeof(RoadCrossing), typeof(RoadPitches.Pitch), typeof(WalkOn.Corridor),
        typeof(LocationWaysIn.Way), typeof(StairRun), typeof(StairPlan));

    /// <summary>Hidden island <paramref name="tag"/>'s share of every store, as it stands between two of its steps.</summary>
    internal static byte[] Capture(int tag)
    {
        if (!CrossIslandReads.IsHidden(tag)) throw new InvalidOperationException($"island {tag} is not hidden: only an island built out of sight has an image");
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(CodecVersion);
            w.Write(tag);
            w.Write(RecordShape);
            RoadSpatialGrid.WriteIsland(w, tag);
            RoadNetworkGenerator.WriteIslandRecords(w, tag);
            PlacedLocations.WriteIsland(w, tag);
            RoadNetworkGenerator.WriteIslandCrossings(w, tag);
            RoadPitches.WriteIsland(w, tag);
            WalkOn.WriteIsland(w, tag);
            LocationWaysIn.WriteIsland(w, tag);
            StairStructures.WriteIsland(w, tag);
            RoadJunctionFillet.WriteIsland(w, tag);
        }
        return stream.ToArray();
    }

    /// <summary>
    /// Hidden island <paramref name="tag"/>'s image (<see cref="Capture"/>) read back into the stores, which hold none of it
    /// (each store refuses otherwise). An image of another codec or island, cut short or with bytes past its end, is refused; a
    /// refusal part way leaves part of it, which the island's forgetting by its tag takes (RoadNetworkGenerator.ForgetStagedIsland).
    /// On the island's thread, before its routing resumes (GenerationWork.BuildIsland).
    /// </summary>
    internal static void Restore(int tag, byte[] bytes, RoadRules rules)
    {
        using var r = new BinaryReader(new MemoryStream(bytes, writable: false), System.Text.Encoding.UTF8);
        int version = r.ReadInt32();
        if (version != CodecVersion) throw new InvalidDataException($"island image written by codec {version}, this reads {CodecVersion}");
        int of = r.ReadInt32();
        if (of != tag) throw new InvalidDataException($"island image of island {of}, not {tag}");
        if (r.ReadInt64() != RecordShape) throw new InvalidDataException("island image of records with other fields");
        RoadSpatialGrid.ReadIsland(r, tag);
        RoadNetworkGenerator.ReadIslandRecords(r, tag);
        PlacedLocations.ReadIsland(r, tag);
        RoadNetworkGenerator.ReadIslandCrossings(r, tag, rules);
        RoadPitches.ReadIsland(r, tag);
        WalkOn.ReadIsland(r, tag);
        LocationWaysIn.ReadIsland(r, tag);
        StairStructures.ReadIsland(r, tag, rules);
        RoadJunctionFillet.ReadIsland(r, tag);
        CheckpointCodec.End(r, "island image");
    }

    /// <summary>
    /// The one store the image does not keep: how many of the keys a later road's staircase layout is asked by
    /// give hidden island <paramref name="tag"/>'s laid, road-edited plan (RoadStairRuns.LaidUnderNotKept). After a restore such
    /// a key is laid out again, so a resumed island may differ from one built without a stop only where a later road of it asks
    /// one of these keys. Every other share of the island is kept; zero means the image is the whole island.
    /// </summary>
    internal static int LaidLayoutsNotKept(int tag) =>
        CrossIslandReads.On(tag, () => RoadStairRuns.LaidUnderNotKept(StairStructures.Runs.Where(run => run.Island == tag)));
}

using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>What a structure piece is for. Saved as its number with a staircase's
/// pieces (StairStructures), and RoadRockClearing reads every value from StairStep
/// on as a staircase: add new kinds at the END only, never reorder or insert.</summary>
public enum StructurePieceKind
{
    Post,    // vertical pole segment: a column stacked down to the ground, or a railing post
    Beam,    // a beam: a deck's stringer or handrail, a stair's rail, a brace
    Deck,    // walkable plank plate resting on its bay's stringers
    Stair,   // a step piece from the road up onto the deck
    Debris,  // a collapsed pole settled on the riverbed, outside the fairway
    StairStep,    // a stone stair of a staircase (StairLayout)
    StairFloor,   // a landing of a staircase
    StairFiller,  // a block in the wedge of a staircase's turn
    StairSupport, // a pillar under a staircase piece, down into the ground
    ViaductPier,     // a Dvergr viaduct's pier: footing, shafts, bands, corbels, iron screens (DvergrViaduct)
    ViaductDeck,     // a Dvergr viaduct's iron floor or the black marble course on it
    ViaductParapet,  // an arch along a Dvergr viaduct's edge, a head beside it over a pier, or its end stairs' parapet and what it stands on
    Flair,           // a decoration on a structure, as vanilla's locations dress theirs: a mist light, a vine (no support, no clearance)
    ViaductRock,     // a Mistlands rock under a Dvergr viaduct's pier, its footings standing on it (DvergrViaduct.PierRock)
}

/// <summary>One placed piece of a structure the network builds (a bridge today), a
/// persistent ZDO of a vanilla prefab once spawned. See StructurePlans.</summary>
public sealed class StructurePiece
{
    public StructurePieceKind Kind;
    public string Prefab = "";
    public Vector3 Position;
    public float YawDegrees;
    public float PitchDegrees;
    /// <summary>Whether a player walks on this laid staircase piece: a step, a floor or a turn's filler (a block level with the
    /// floors), the one answer (docs/OWNERS.md, Jobs), as <see cref="StairPiece.Walked"/> for a planned piece: the end reader's
    /// walk graph (StairEnds.Read) and the walk's producer (StairStructures.AddWalks). A support, a rail or a vine is not.</summary>
    internal bool Walked => Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller;
    /// <summary>A piece of a railing or a parapet along a walk's or a deck's edge, set by the one that
    /// lays it (StairRailing's posts, rails and parapet pieces, a railed bridge's posts and handrails, a stone bridge's railing
    /// courses, a viaduct's arches, heads and bank parapet), and a ruin's fallen piece on the ground under a bridge
    /// (BridgeLayout.EmitFallen), which lies apart from it: what may clip a Location its road does not go to or a zone the
    /// network keeps (NetworkGround.StructureRefusal, StructurePlans.HeldZones), recorded where it does. Never the black
    /// marble a parapet stands on, a support, a step block or a walking piece. Generation only: not saved.</summary>
    internal bool Railing;
    /// <summary>Transient copy of <see cref="StairPiece.Sunk"/> for a sunk foot stair buried under the walk on purpose
    /// (not walked; skipped when building a staircase's own walking boxes in <see cref="StairSupport"/>).</summary>
    internal bool Sunk;
    public float RollDegrees;
    /// <summary>WearNTear health fraction (drives the vanilla damage visuals).</summary>
    public float HealthFraction = 1f;
    /// <summary>The scale it is placed at (its ZDO's, ZNetView.m_syncInitialScale): 1 for every piece but a viaduct pier's
    /// rock (<see cref="StructurePieceKind.ViaductRock"/>), the one prefab saved with its scale (<see cref="Scaled"/>).</summary>
    public float Scale = 1f;
    /// <summary>Whether a piece of <paramref name="prefab"/> is saved with its <see cref="Scale"/>: a viaduct pier's rock
    /// (<see cref="BuriedPieces.PierRockPrefab"/>) alone, so every other piece's record is as it was, to the byte.</summary>
    public static bool Scaled(string prefab) => prefab == BuriedPieces.PierRockPrefab;
    /// <summary>Every zone the piece's own structure puts pieces in (one set per structure, shared by its pieces;
    /// debris on the riverbed does not count). Null: the piece never holds a structure back.
    /// See StructurePlans.BuildablePlanFor.</summary>
    public HashSet<Vector2s>? StructureZones;
    /// <summary>The piece's own structure as the plan laid it, a bridge or a staircase (one per structure, shared by its
    /// pieces), which its first build saves (StructureSites.KeepFirstBuilt). Plans only: not saved.</summary>
    public PlannedSite? Site;
    /// <summary>The crossing whose bridge the piece is part of, null for any other structure: its kit is chosen when its
    /// first piece is built (BridgeStructures.ChooseKit). Plans only: not saved.</summary>
    public RoadCrossing? Crossing;
    /// <summary>The staircase this planned piece belongs to. Plans only: its stored walk clears only when some piece of
    /// this run may be laid (StructurePlans.BuildableStaircases), including when the piece under a walking box is buried.</summary>
    public StairRun? Staircase;
    /// <summary>The kit the crossing's pieces were solved in (BridgeStructures.Solve), saved on the crossing when its first
    /// piece is built, so a bridge is built in the kit its plan has. Null for any other structure. Plans only: not saved.</summary>
    public BridgeStructures.Kit? Kit;
    /// <summary>A staircase's piece held out from a face, or what holds it (StairPiece.Cantilevered): its pillars are
    /// clipped into the face, not a column carried down to the ground. Generation only: not saved.</summary>
    public bool Cantilevered;

    internal StructurePiece Clone() => (StructurePiece)MemberwiseClone();
}

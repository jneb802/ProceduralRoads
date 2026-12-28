using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Switchbacks (one owner): the 180 off a square (90 + 90, composed turns), a flight of
/// FirstFlightStairs from the foot before the first, never at a staircase's end, and dearer on steep ground than on a bench
/// (the tree-well rule).
/// </summary>
public static partial class StairLayout
{
    private const float SwitchbackWeight = 1f;

    /// <summary>Whether a switchback is laid after the last stair: the staircase would end turned back.</summary>
    private static bool EndsTurnedBack(Node node)
    {
        // Composed turns: nor in a 90's second square, the 180's pad.
        if (QuarterRows(node, out _) > 0) return true;
        for (Node? n = node; n != null && n.Parent != null; n = n.Parent)
        {
            if (n.Switchback != 0) return true;
            if (n.Kind == StairPieceKind.Stair) return false;
        }
        return false;
    }

    /// <summary>
    /// Stairs a staircase climbs from its foot before its first switchback (at the foot of Hildir_cave 1664,768: no
    /// switchbacks at the start of a stair run for at least 5 steps up). Bends on the way
    /// are allowed; a switchback is the turn back on a floor beside the lane.
    /// </summary>
    public const int FirstFlightStairs = 5;

    /// <summary>
    /// Stairs a flight climbs between two switchbacks. One let a narrow
    /// corridor fill a face with mini switchbacks (a stretch of mini switchbacks looks unintended);
    /// switchbacks come in spurts, with flights between. Held by the composed search at the 180's leaving stair
    /// (<see cref="TooSoonAfterASwitchback"/>).
    /// </summary>
    public const int MinFlightBetweenSwitchbacks = 3;

    /// <summary>Whether a 180 leaving <paramref name="node"/> (its second square) would come fewer than
    /// <see cref="MinFlightBetweenSwitchbacks"/> stairs after the last switchback or 180: two with too short a flight between
    /// them shuffle the staircase sideways. Counted as the 2 m rule counted (the last 180's leaving stair is one); before the
    /// first, the foot's own rule holds (<see cref="FirstFlightStairs"/>, StairLayout.Feet), not this.</summary>
    private static bool TooSoonAfterASwitchback(Node node)
    {
        int stairs = 0;
        for (Node? n = node; n != null && n.Parent != null; n = n.Parent)
        {
            if (n.Switchback != 0) return stairs < MinFlightBetweenSwitchbacks;
            if (n.Kind == StairPieceKind.Stair) stairs++;
            if (n.Back180) return stairs < MinFlightBetweenSwitchbacks;
        }
        return false;
    }

    /// <summary>
    /// Like a back country skier aiming a turn at a tree well but cutting across a steep powder slope between,
    /// a switchback, the staircase's turn, is
    /// priced by how steep the ground is round its pad. Up to <see cref="BenchGrade"/> (a bench,
    /// ledge or shoulder) it costs what it always did; steeper, <see cref="SwitchbackSteepWeight"/>
    /// more for each unit of grade over it, up to <see cref="SteepCap"/>. The flight's own small
    /// bends (22.5 and 45 degrees) are not: priced too, every bend on Hildir's cave's 2:1 face
    /// cost more and the road's staircase allowance stalled short of the shelf.
    /// </summary>
    public const float BenchGrade = 1f, SteepCap = 3f, SwitchbackSteepWeight = 4f;

    /// <summary>How far round a turn the ground is read: a switchback's pad reaches 2 m either side of
    /// its middle, and a metre more is the room round it.</summary>
    public const float TurnRoom = 3f;

    /// <summary>The ground's grade round <paramref name="p"/>: the steepest of the four ways out to
    /// <see cref="TurnRoom"/>, so a drop just past a turn counts as a slope under it does.</summary>
    internal static float Steepness(Vector2 p, Func<float, float, float> ground)
    {
        float h = ground(p.x, p.y), steepest = 0f;
        steepest = Mathf.Max(steepest, FloatBits.Abs(ground(p.x + TurnRoom, p.y) - h));
        steepest = Mathf.Max(steepest, FloatBits.Abs(ground(p.x - TurnRoom, p.y) - h));
        steepest = Mathf.Max(steepest, FloatBits.Abs(ground(p.x, p.y + TurnRoom) - h));
        steepest = Mathf.Max(steepest, FloatBits.Abs(ground(p.x, p.y - TurnRoom) - h));
        return steepest / TurnRoom;
    }

    private static float Excess(float steep) => Mathf.Clamp(steep - BenchGrade, 0f, SteepCap - BenchGrade);

    /// <summary>
    /// The half row a parapet kit's 180 lays between its two squares: the kit's small piece
    /// (<see cref="StairKit.HalfFloor"/>, black marble's blackmarble_2x1x1), so its legs stand a metre apart, a 5 m landing, and the
    /// upper flight's 1 m inner parapet stands whole beside the lower flight's full lane (side by side, the railing's
    /// <c>StairRailing.ParapetInWalk</c> would leave it out, or a deck's end crowd the lower lane). Offered as one move off
    /// the square (<see cref="Expand"/>), its half row read by the row it starts (Candidate, as a turn's wedge); the legs side by
    /// side (every kit's two moves) stay offered, priced <see cref="SideBySidePrice"/> more, so they are laid only where the
    /// spaced form does not fit, the inner parapet dropped there. Null for every other kit: the wood-railed kits' 180 lays its
    /// legs side by side.
    /// </summary>
    internal static FillerKind? SpacedSwitchbacks(StairKit kit) => kit.Railing == StairKit.RailingKind.Parapet ? kit.HalfFloor : null;

    /// <summary>What a parapet kit's 180 laid with its legs side by side costs more than its spaced form's own price (the
    /// spaced form first): the inner parapet it drops, priced as the half row's metre walked and a switchback again,
    /// so where both lay the spaced form (its half row's metre walked, <see cref="SpacedSwitchbacks"/>) is the cheaper.</summary>
    private static float SideBySidePrice(FillerKind small) => small.Depth + SwitchbackWeight;

    /// <summary>Whether the second square <paramref name="node"/> ends (the 180's flight about to leave its side) was laid a
    /// half row past its first square (<see cref="Node.Spaced"/>, on its first row).</summary>
    private static bool SpacedSquare(Node node)
    {
        for (Node? n = node; n != null && n.Parent != null && n.Kind == StairPieceKind.Landing && n.Switchback == 0; n = n.Parent)
            if (n.OffSide != 0) return n.Spaced;
        return false;
    }

    /// <summary>The half row of a spaced 180 (<see cref="SpacedSwitchbacks"/>) round its second square's start (that row's
    /// pivot): <paramref name="lanes"/> of <paramref name="small"/> side by side, each its lane wide and its depth along
    /// <paramref name="heading"/>, front edges on the pivot's line (moved there by <see cref="StairFiller.At"/>, as a wedge's
    /// fillers are).</summary>
    private static FillerPiece[] SpacerAround(FillerKind small, float heading, int lanes)
    {
        var around = new FillerPiece[lanes];
        Vector2 right = Right(heading), back = -Forward(heading) * small.Depth;
        for (int lane = 0; lane < lanes; lane++)
            around[lane] = new FillerPiece(small.Prefab, back + right * ((lane - (lanes - 1) / 2f) * PieceRun), heading, small.Across, small.Depth);
        return around;
    }

    /// <summary>The half row of a spaced 180 (<see cref="Node.Spaced"/>) as <see cref="EmitStep"/> lays it: its pieces level with
    /// the squares' floors, real floors (railed and held as any floor, their footprint read by <see cref="StairKit.FlatOf"/>), as
    /// a small-piece join's column is.</summary>
    private static void AddSpacer(StairPlan plan, StairKit kit, Node step, float height, int lanes, Func<float, float, float> ground, bool mark, bool cut, bool clear)
    {
        if (kit.HalfFloor is not FillerKind small) return;
        foreach (FillerPiece piece in SpacerAround(small, step.SpacerHeading, lanes))
        {
            FillerPiece at = StairFiller.At(piece, step.Pivot);
            AddPiece(plan, kit, StairPieceKind.Landing, at.Prefab, at.Back, at.Heading, height, at.Across, at.Depth, ground, mark: mark, cut: cut, clear: clear);
        }
        plan.Landings += lanes;
        plan.WalkedLength += small.Depth;
    }

    /// <summary>Added to a switchback whose pad lies on ground this steep.</summary>
    public static float SwitchbackSteepPrice(float steep) => SwitchbackSteepWeight * Excess(steep);
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Dev only: a staircase of any width composed move by move (a flight, floors, a turn), for the staircase gallery
/// (<see cref="StairGallery"/>). Each move is a row of the layout's own nodes, and the plan is emitted as a search's is
/// (<see cref="Emit"/>: <see cref="AddRow"/> for every row, <see cref="AddWedge"/> and <see cref="StairFiller"/> for every
/// wedge, <see cref="TurnOff"/> for where a turned piece starts), never a list of pieces placed by hand. Nothing here is
/// called by a search or by generation.
/// <para>The moves, by the turn spec of the 2 m kit, at any width (a row is the staircase's width across and a piece's run
/// along):</para>
/// <list type="bullet">
/// <item><see cref="Stairs"/>: a flight, its first stair turned off the row before (pivoting on the inside corner, the wedge
/// on the outside filled: the small turns stair to stair, 22.5, 45 and 67.5);</item>
/// <item><see cref="Floors"/>: level rows, straight on;</item>
/// <item><see cref="Square"/>: a 90 degree turn on one square floor, the flight leaving from its side; <see cref="Quarter"/> the
/// same onto a second square, so a 180 is 90 + 90
/// (a turn over 90 is the 90 followed by a small turn off its leaving flight: no move of its own);</item>
/// <item><see cref="Switchback"/>: 180, two landings side by side across both flights (the switchback's own node).</item>
/// </list>
/// </summary>
public static partial class StairLayout
{
    internal sealed class Composed
    {
        private Node m_node;
        private readonly float m_width;
        private readonly Vector2 m_foot;

        internal Composed(Vector2 foot, float footHeight, float heading, float width)
        {
            if (width < PieceRun) throw new ArgumentOutOfRangeException(nameof(width), "A staircase is a piece's run wide at least.");
            m_width = width;
            m_foot = foot;
            m_node = new Node { Edge = foot, Start = foot, Heading = Wrap(heading), Height = footHeight };
        }

        internal Vector2 Edge => m_node.Edge;
        internal Vector2 Foot => m_foot;

        /// <summary>The rows a square floor is deep: the staircase's width.</summary>
        private int SquareRows => Lanes(m_width);

        private Composed Add(StairPieceKind kind, Vector2 start, float heading, int turn, Vector2 pivot, bool overlaps = false)
        {
            m_node = new Node
            {
                Parent = m_node, Kind = kind, Start = start, Edge = start + Forward(heading) * PieceRun, Heading = Wrap(heading),
                Height = m_node.Height + (kind == StairPieceKind.Stair ? PieceRise : 0f), TurnSteps = turn, Overlaps = overlaps,
                Pivot = pivot, WedgeFrom = m_node.Heading, WedgeOffFloor = m_node.Kind == StairPieceKind.Landing,
                Centre = start + Forward(heading) * (PieceRun / 2f), Depth = m_node.Depth + 1,
            };
            return this;
        }

        /// <summary>A row turned <paramref name="turn"/> heading steps (right positive) off the row before, as a search turns
        /// it (<see cref="TurnOff"/>): a floor after a floor on the outside corner, overlapping; anything else on the inside
        /// one, its wedge filled at emission.</summary>
        private Composed Row(StairPieceKind kind, int turn)
        {
            bool first = m_node.Parent == null;
            float heading = Wrap(m_node.Heading + turn * HeadingStep);
            bool floorOnFloor = !first && kind == StairPieceKind.Landing && m_node.Kind == StairPieceKind.Landing && m_node.Switchback == 0;
            (Vector2 start, Vector2 pivot) = first || turn == 0 ? (m_node.Edge, m_node.Edge)
                : TurnOff(m_node.Edge, m_node.Heading, heading, turn, m_width / 2f, floorOnFloor);
            return Add(kind, start, heading, first ? 0 : turn, pivot, floorOnFloor && turn != 0);
        }

        /// <summary><paramref name="count"/> stairs, the first turned <paramref name="turn"/> steps off the row before.</summary>
        internal Composed Stairs(int count, int turn = 0)
        {
            for (int i = 0; i < count; i++) Row(StairPieceKind.Stair, i == 0 ? turn : 0);
            return this;
        }

        /// <summary><paramref name="rows"/> level rows straight on.</summary>
        internal Composed Floors(int rows)
        {
            for (int i = 0; i < rows; i++) Row(StairPieceKind.Landing, 0);
            return this;
        }

        /// <summary>A 90 degree turn on one square floor (its width deep), toward <paramref name="hand"/> (+1 right), and
        /// <paramref name="stairs"/> stairs leaving from its side: the leaving flight's back edge is the square's side, so it
        /// starts a step over the floor, with no wedge (the 2 m kit's 90: one 2x2 floor, the flights from adjacent sides).</summary>
        internal Composed Square(int hand, int stairs, int turn = 0) => Floors(SquareRows).Leave(hand, StairPieceKind.Stair, stairs, turn);

        /// <summary>A 90 onto a second square: the square, and a square of floors leaving it from its side (the 90's move with
        /// floors in place of its stairs). An <see cref="Off"/> after it is 180: two squares side by side across both flights.</summary>
        internal Composed Quarter(int hand) => Floors(SquareRows).Leave(hand, StairPieceKind.Landing, SquareRows);

        /// <summary><paramref name="stairs"/> stairs leaving the square just laid (a <see cref="Quarter"/>'s second) from its side
        /// toward <paramref name="hand"/>: the 90's turn alone, turned <paramref name="turn"/> more as <see cref="Square"/>'s.</summary>
        internal Composed Off(int hand, int stairs, int turn = 0) => Leave(hand, StairPieceKind.Stair, stairs, turn);

        /// <summary><paramref name="count"/> rows of <paramref name="kind"/> leaving the square just laid from its side toward
        /// <paramref name="hand"/>: their back edge the side, or with <paramref name="turn"/> (heading steps, the hand's way) the
        /// first turned that much more off the side as a stair turns off a stair (<see cref="TurnOff"/>: pivoting on the side's
        /// inside corner, the wedge it opens filled, off a floor, <see cref="StairFiller"/>): the square, the wedge, the stair
        /// turned by 90 and the rest, no row leaving the side straight first.</summary>
        private Composed Leave(int hand, StairPieceKind kind, int count, int turn = 0)
        {
            hand = Math.Sign(hand);
            // The search's own move (OffSide, one owner): the row's start and pivot; its wedge is emitted with it (Emit, off a
            // square's side), in walk order after the square and before the stair.
            (Vector2 start, Vector2 pivot, float side, float heading) = OffSide(m_node.Edge, m_node.Heading, hand, turn, m_width);
            Add(kind, start, heading, turn, pivot);
            m_node.OffSide = hand;
            (m_node.WedgeFrom, m_node.WedgeOffFloor) = (side, true);
            for (int i = 1; i < count; i++) Row(kind, 0);
            return this;
        }

        /// <summary>180 toward <paramref name="side"/> (+1 right): two landings side by side across both flights, the next
        /// flight (<paramref name="stairs"/> stairs) leaving beside the one arriving, the two touching: one row deep, as the search
        /// lays a switchback (StairLayout's switchback node; the 90 + 90 of two squares side by side is <see cref="Quarter"/> then
        /// <see cref="Off"/>).</summary>
        internal Composed Switchback(int side, int stairs)
        {
            side = Math.Sign(side);
            Node parent = m_node;
            Vector2 right = Right(parent.Heading), forward = Forward(parent.Heading);
            m_node = new Node
            {
                Parent = parent, Kind = StairPieceKind.Landing, Start = parent.Edge, Edge = parent.Edge + right * (side * m_width),
                Heading = Wrap(parent.Heading + 180f), Height = parent.Height, Switchback = side, PadHeading = parent.Heading,
                Centre = parent.Edge + forward * (PieceRun / 2f) + right * (side * m_width / 2f), Depth = parent.Depth + 1,
            };
            return Stairs(stairs);
        }

        /// <summary>The plan, emitted as a search emits one (<see cref="Emit"/>).</summary>
        internal StairPlan Lay(StairKit kit, Func<float, float, float> ground)
        {
            var plan = new StairPlan { Kit = kit.Name, Reached = true };
            Emit(plan, m_node, ground, m_width, kit);
            return plan;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Dev only: a gallery of 4 m wide black marble staircases (two 2x2 stairs abreast, the Dvergr viaduct deck's walking width,
/// <see cref="BridgeLayout.EndStairsWidth"/>), laid in game by road_stairgallery (StairGalleryCommands) for a hand to correct,
/// each composed by the layout's moves (<see cref="StairLayout.Composed"/>) and dressed by its kit as generation dresses a
/// network's staircases (<see cref="StairStructures.DressAmong"/>: <see cref="StairSupport"/>, <see cref="StairRailing"/>),
/// never a piece list. The turns are the 2 m kit's turn spec at twice the width, all turning right (left mirrors them): the
/// small turns stair to stair, 90 on one square floor, over 90 a second square turned by the remainder, 180 two squares
/// side by side; chains of small turns beside the one turn they add up to; walls and cornices under straight flights; a
/// viaduct deck's end walked straight off onto a flight. Nothing here is laid by generation or saved with a network. Pure
/// logic, but for the viaduct's solve, which reads the world (<see cref="DvergrViaduct.Solve(RoadCrossing, WorldGenerator, int)"/>).
/// </summary>
public static class StairGallery
{
    /// <summary>The staircases' width: two stairs abreast, the viaduct deck's (<see cref="BridgeLayout.EndStairsWidth"/>).</summary>
    public const float Width = BridgeLayout.EndStairsWidth;

    /// <summary>Stairs climbed before each turn and after it.</summary>
    public const int Before = 2, After = 2;

    /// <summary>Stairs of the straight flights, and of the flight off the viaduct deck's end (the deck that high over the
    /// gallery's ground).</summary>
    public const int StraightStairs = 4, ViaductStairs = 6;

    /// <summary>Between examples' boxes in a row.</summary>
    public const float Between = 6f;

    /// <summary>How far past its walking pieces an example's box reaches (its railing, its cornices stepping out).</summary>
    public const float Margin = 4f;

    /// <summary>One example: its row, its name, the turn it shows (degrees right), the kit it is dressed in and its moves from
    /// the foot (heading north, +z).</summary>
    internal sealed class Example
    {
        public string Row = "", Name = "";
        public float Turn;
        public StairKit Kit = StairKit.BlackMarble;
        public Func<StairLayout.Composed, StairLayout.Composed> Moves = c => c;
        /// <summary>The flight off a viaduct deck's end: laid by <see cref="ViaductStub"/>, not composed from a foot.</summary>
        public bool OffAViaduct;
        /// <summary>What its kit lacks to lay it (stone has no cornices): its site kept, nothing laid there, this said
        /// instead. Null where its kit lays it.</summary>
        public string? Missing;
        public override string ToString() => $"{Row}/{Name}";
    }

    private static string Deg(float v) => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A turn of <paramref name="steps"/> heading steps right, by the spec: stair to stair up to 67.5, one square at 90,
    /// over it the square, its wedge and the stair turned the whole way off its side (the 90's move turned on), at 180 90 + 90,
    /// over it the second square, its wedge and the stair turned on.</summary>
    internal static StairLayout.Composed Turn(StairLayout.Composed c, int steps) => steps switch
    {
        <= 3 => c.Stairs(After, steps),
        4 => c.Square(1, After),
        // Over 90: the 90's square, then its stair off the side turned the rest of the way at once, the wedge between them.
        < 8 => c.Square(1, After, steps - 4),
        // 180: 90 + 90, the square, a second beside it, the flight leaving it back beside the one arriving.
        8 => c.Quarter(1).Off(1, After),
        _ => throw new ArgumentOutOfRangeException(nameof(steps)),
    };

    private static Example TurnExample(string row, int steps, StairKit kit) => new()
    {
        Row = row, Name = $"turn-{Deg(steps * StairLayout.HeadingStep)}",
        Turn = steps * StairLayout.HeadingStep, Kit = kit,
        Moves = c => Turn(c.Stairs(Before), steps),
    };

    /// <summary>A chain of small turns (each in heading steps), one stair each, then the rest of the flight.</summary>
    private static Example Chain(string row, StairKit kit, params int[] steps) => new()
    {
        Row = row, Name = "chain-" + string.Join("+", steps.Select(s => Deg(s * StairLayout.HeadingStep))),
        Turn = steps.Sum() * StairLayout.HeadingStep, Kit = kit,
        Moves = c =>
        {
            c.Stairs(Before);
            foreach (int s in steps) c.Stairs(1, s);
            return c.Stairs(After - 1);
        },
    };

    /// <summary>The kit a gallery's turns and chains are dressed in: <paramref name="kit"/> (a staircase kit generation lays,
    /// <see cref="StairKit.Named"/>), with <paramref name="walls"/> black marble walled as stone is
    /// (<see cref="StairKit.BlackMarbleWalls"/>); stone is walled already.</summary>
    internal static StairKit TurnsKit(StairKit kit, bool walls) => walls && kit == StairKit.BlackMarble ? StairKit.BlackMarbleWalls : kit;

    /// <summary>The kit generation lays a gallery's examples in: stone for a stone gallery, black marble for the rest (its walled
    /// kit is the gallery's own).</summary>
    internal static StairKit KitOf(StairKit turnsKit) => turnsKit == StairKit.Stone ? StairKit.Stone : StairKit.BlackMarble;

    /// <summary>What stone lacks to lay the straight flight on cornices.</summary>
    internal const string StoneHasNoCornices = "stone has no cornices (its cantilever is the corbel arch, chosen only over the wall's height against a face)";

    /// <summary>Every example, row by row. <paramref name="turnsKit"/>: the kit the turns and chains are dressed in (black
    /// marble's cornices, as generation lays them, or <see cref="StairKit.BlackMarbleWalls"/>; or stone, a stone gallery,
    /// every example in stone: walled as generation walls it, its cornice flight's site kept but not laid
    /// (<see cref="Example.Missing"/>), its viaduct end a stone bridge's).</summary>
    internal static List<Example> Examples(StairKit? turnsKit = null)
    {
        StairKit kit = turnsKit ?? StairKit.BlackMarble;
        StairKit plain = KitOf(kit);
        bool stone = plain == StairKit.Stone;
        var all = new List<Example>
        {
            new() { Row = "straight", Name = "walls", Kit = stone ? StairKit.Stone : StairKit.BlackMarbleWalls, Moves = c => c.Stairs(StraightStairs).Floors(2) },
            new() { Row = "straight", Name = "cornices", Kit = plain, Moves = c => c.Stairs(StraightStairs).Floors(2), Missing = stone ? StoneHasNoCornices : null },
            new() { Row = "straight", Name = "viaduct-end", Kit = plain, OffAViaduct = true },
        };
        for (int steps = 1; steps <= 8; steps++) all.Add(TurnExample("turns", steps, kit));
        all.Add(new Example
        {
            Row = "turns", Name = "turn-180-row", Turn = 180f, Kit = kit, Moves = c => c.Stairs(Before).Switchback(1, After),
        });
        // Each chain beside the one turn it adds up to.
        all.Add(TurnExample("chains", 2, kit));
        all.Add(Chain("chains", kit, 1, 1));
        all.Add(TurnExample("chains", 3, kit));
        all.Add(Chain("chains", kit, 1, 2));
        all.Add(Chain("chains", kit, 2, 1));
        all.Add(TurnExample("chains", 4, kit));
        all.Add(Chain("chains", kit, 2, 2));
        all.Add(Chain("chains", kit, 1, 1, 1, 1));
        return all;
    }

    /// <summary>An example composed from its foot <paramref name="foot"/> at <paramref name="height"/>, heading north.</summary>
    internal static StairLayout.Composed Compose(Example e, Vector2 foot, float height, float width = Width) =>
        e.Moves(new StairLayout.Composed(foot, height, 0f, width));

    /// <summary>An example as a staircase of its kit, its foot at <paramref name="foot"/> and <paramref name="height"/>.</summary>
    internal static StairRun Run(Example e, Vector2 foot, float height, Func<float, float, float> ground, float width = Width)
    {
        StairLayout.Composed c = Compose(e, foot, height, width);
        StairPlan plan = c.Lay(e.Kit, ground);
        StairRun run = StairRun.FromPlan(c.Foot, c.Edge, width, plan, e.Kit);
        return run;
    }

    /// <summary>A walking piece's walking surface: a stair's at its top, a floor's or filler's its top.</summary>
    internal static float Surface(StructurePiece p, StairKit kit) =>
        p.Kind == StructurePieceKind.StairStep ? p.Position.y + StairLayout.PieceRise : p.Position.y + kit.FloorTop;

    /// <summary>The highest walking surface of a staircase.</summary>
    internal static float Top(StairRun run) =>
        run.Pieces.Where(p => p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller)
            .Max(p => Surface(p, StairStructures.KitOf(run)));

    /// <summary>An example's walking pieces' box round its foot (at the origin, height 0), <see cref="Margin"/> round.</summary>
    internal static (Vector2 min, Vector2 max) Box(Example e, float width = Width)
    {
        if (e.OffAViaduct) return (new Vector2(-Width / 2f - Margin, -ViaductStub.Length - 3f - Margin), new Vector2(Width / 2f + Margin, ViaductStairs * StairLayout.PieceRun + Margin));
        StairRun run = Run(e, new Vector2(0f, 0f), 0f, (x, z) => 0f, width);
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        foreach (StructurePiece p in run.Pieces)
        {
            min = new Vector2(Mathf.Min(min.x, p.Position.x), Mathf.Min(min.y, p.Position.z));
            max = new Vector2(Mathf.Max(max.x, p.Position.x), Mathf.Max(max.y, p.Position.z));
        }
        return (min - new Vector2(Margin, Margin), max + new Vector2(Margin, Margin));
    }

    /// <summary>An example where the gallery lays it: its foot and its box (world x, z).</summary>
    internal readonly struct Site
    {
        public readonly Example Example;
        /// <summary>Its number in the whole gallery (1 on, <see cref="Examples"/>'s order), whatever is laid with it.</summary>
        public readonly int Number;
        public readonly Vector2 Foot, Min, Max;
        public Site(Example example, int number, Vector2 foot, Vector2 min, Vector2 max)
        { Example = example; Number = number; Foot = foot; Min = min; Max = max; }
    }

    /// <summary>The examples a selection names (only=12,19,20 or names, as "turn-180-row" or "turns/turn-180-row"), by their
    /// numbers in the whole gallery, in its order; an error for a word that names none.</summary>
    internal static List<int> Select(string selection, StairKit? turnsKit = null)
    {
        List<Example> all = Examples(turnsKit);
        var chosen = new SortedSet<int>();
        foreach (string word in selection.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string w = word.Trim();
            if (int.TryParse(w, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n))
            {
                if (n < 1 || n > all.Count) throw new ArgumentException($"no example {n} (1..{all.Count})");
                chosen.Add(n);
                continue;
            }
            int found = all.FindIndex(e => e.ToString() == w || e.Name == w);
            if (found < 0) throw new ArgumentException($"no example named {w}");
            chosen.Add(found + 1);
        }
        return chosen.ToList();
    }

    /// <summary>Where every example stands, fixed from <paramref name="start"/>: a row each (straight, turns, chains), the
    /// rows running east, each north of the one before by <see cref="Between"/> past the deepest box, the examples in a row
    /// <see cref="Between"/> apart, the first row's boxes starting at <paramref name="start"/>'s z and every row's at its x.
    /// With <paramref name="only"/> (numbers, <see cref="Select"/>), just those, packed in one row east from it the same way.</summary>
    internal static List<Site> Layout(Vector2 start, StairKit? turnsKit = null, IReadOnlyCollection<int>? only = null, float width = Width)
    {
        var sites = new List<Site>();
        float rowZ = start.y;
        var numbered = Examples(turnsKit).Select((e, i) => (e, n: i + 1)).Where(t => only == null || only.Contains(t.n));
        foreach (var row in numbered.GroupBy(t => only == null ? t.e.Row : ""))
        {
            var boxes = row.Select(t => (t.e, t.n, box: Box(t.e, width))).ToList();
            rowZ -= boxes.Min(b => b.box.min.y);
            float x = start.x;
            bool first = true;
            foreach (var (e, n, (min, max)) in boxes)
            {
                if (!first) x -= min.x;
                first = false;
                var foot = new Vector2(x, rowZ);
                sites.Add(new Site(e, n, foot, foot + min, foot + max));
                x += max.x + Between;
            }
            rowZ += boxes.Max(b => b.box.max.y) + Between;
        }
        return sites;
    }

    /// <summary>The first whole-metre vertex under a box whose finished ground is not known, or null.</summary>
    internal static Vector2? UnknownUnder(Vector2 min, Vector2 max, Func<int, int, float> finished)
    {
        for (int vx = Mathf.FloorToInt(min.x); vx <= Mathf.CeilToInt(max.x); vx++)
            for (int vz = Mathf.FloorToInt(min.y); vz <= Mathf.CeilToInt(max.y); vz++)
                if (float.IsNaN(finished(vx, vz))) return new Vector2(vx, vz);
        return null;
    }

    /// <summary>How far round the gallery's boxes its pad is levelled (its edge then blended into the ground round it by the
    /// road terrain writer's batter).</summary>
    public const float PadMargin = 4f;

    /// <summary>The pad under every site: their boxes, <see cref="PadMargin"/> round.</summary>
    internal static (Vector2 min, Vector2 max) Pad(IReadOnlyList<Site> sites)
    {
        var min = new Vector2(sites.Min(s => s.Min.x) - PadMargin, sites.Min(s => s.Min.y) - PadMargin);
        var max = new Vector2(sites.Max(s => s.Max.x) + PadMargin, sites.Max(s => s.Max.y) + PadMargin);
        return (min, max);
    }

    /// <summary>From <paramref name="from"/> to <paramref name="to"/> every <paramref name="step"/>, <paramref name="to"/> last.</summary>
    private static List<float> Steps(float from, float to, float step)
    {
        var at = new List<float>();
        for (float v = from; v < to - 0.01f; v += step) at.Add(v);
        at.Add(to);
        return at;
    }

    /// <summary>Lines of the pad's road points: <see cref="PadLineWidth"/> wide, <see cref="PadLineSpacing"/> apart north to
    /// south, a point every <see cref="PadPointSpacing"/> west to east, at <paramref name="height"/>: road unpainted
    /// (RoadSpatialGrid.RoadPoint.unpainted), so the road terrain writer levels the pad to it as it levels a road, its vegetation
    /// and rocks cleared as a road's, and nothing is painted.</summary>
    internal static List<RoadSpatialGrid.PlannedPath> PadLines((Vector2 min, Vector2 max) pad, float height)
    {
        var lines = new List<RoadSpatialGrid.PlannedPath>();
        foreach (float z in Steps(pad.min.y, pad.max.y, PadLineSpacing))
        {
            var points = new List<Vector2>();
            foreach (float x in Steps(pad.min.x, pad.max.x, PadPointSpacing)) points.Add(new Vector2(x, z));
            if (points.Count < 2) continue;
            lines.Add(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => height), points.ConvertAll(_ => default(RoadPointDebugInfo)),
                PadLineWidth, pad.max.x - pad.min.x, false) { Unpainted = points.ConvertAll(_ => true) });
        }
        return lines;
    }

    /// <summary>The pad's lines (dev only): 6 m wide every 4 m, a point every 2 m.</summary>
    public const float PadLineWidth = 6f, PadLineSpacing = 4f, PadPointSpacing = 2f;

    /// <summary>How far round every example's box its vegetation and rocks are cleared (dev only):
    /// the pad (<see cref="PadMargin"/>) and a band past it.</summary>
    public const float ClearMargin = 12f;

    /// <summary>The cleared area: the pad grown to <see cref="ClearMargin"/> round every box.</summary>
    internal static (Vector2 min, Vector2 max) Cleared((Vector2 min, Vector2 max) pad)
    {
        var grow = new Vector2(ClearMargin - PadMargin, ClearMargin - PadMargin);
        return (pad.min - grow, pad.max + grow);
    }

    /// <summary>The band past the pad out to <see cref="Cleared"/>: lines of unpainted road points as the pad's
    /// (<see cref="PadLines"/>), but each at the ground's own height there (<paramref name="ground"/>, the ground before
    /// roads), so the road clearing clears its vegetation and rocks as it clears a road's while the terrain writer leaves its
    /// ground as it stands but for smoothing within a line's width; no point inside the pad, which its own lines hold.</summary>
    internal static List<RoadSpatialGrid.PlannedPath> ClearLines((Vector2 min, Vector2 max) pad, Func<float, float, float> ground)
    {
        var (min, max) = Cleared(pad);
        bool InPad(Vector2 p) => p.x > pad.min.x - 0.01f && p.x < pad.max.x + 0.01f && p.y > pad.min.y - 0.01f && p.y < pad.max.y + 0.01f;
        var lines = new List<RoadSpatialGrid.PlannedPath>();
        foreach (float z in Steps(min.y, max.y, PadLineSpacing))
        {
            var run = new List<Vector2>();
            void Flush()
            {
                if (run.Count >= 2)
                    lines.Add(new RoadSpatialGrid.PlannedPath(new List<Vector2>(run), run.ConvertAll(p => ground(p.x, p.y)),
                        run.ConvertAll(_ => default(RoadPointDebugInfo)), PadLineWidth, Vector2.Distance(run[0], run[run.Count - 1]), false)
                    { Unpainted = run.ConvertAll(_ => true) });
                run.Clear();
            }
            foreach (float x in Steps(min.x, max.x, PadPointSpacing))
            {
                var p = new Vector2(x, z);
                if (InPad(p)) Flush(); else run.Add(p);
            }
            Flush();
        }
        return lines;
    }

    /// <summary>The example dressed by its kit as generation dresses a staircase (<see cref="StairStructures.DressAmong"/>),
    /// unweathered: its walking pieces, what holds them up and its railing; empty where its kit refuses it, said in
    /// <paramref name="shortfall"/>.</summary>
    internal static List<StructurePiece> Dress(StairRun run, Func<float, float, float> natural, Func<int, int, float> finished,
        StairSupport.Shortfall shortfall, Func<float, float, Heightmap.Biome>? biomeAt) =>
        StairStructures.DressAmong(run, new[] { run }, _ => natural, finished, shortfall, false, biomeAt);

    /// <summary>
    /// A deck stub for the flight off its end, in the gallery's kit as generation lays a deck of it: black marble's a Dvergr
    /// viaduct, stone's a stone bridge (no network lays a stone viaduct: generation's stone deck is the stone bridge's,
    /// <see cref="BridgeLayout.SolveStone"/>), <see cref="Length"/> along the gallery's row (north), its ends recorded at the
    /// deck's height, met level (a short end's steps are no kit's but the deck flight's, StructureEnds.ShortFlight), solved by its owner (<see cref="DvergrViaduct.Solve(RoadCrossing,
    /// WorldGenerator, int)"/>, <see cref="BridgeLayout.SolveStoneCompleteAt"/>) over the ground as it stands; the 4 m flight
    /// goes down from the far end's edge straight on, no landing, in the staircase kit and its wooden railing.
    /// </summary>
    internal static class ViaductStub
    {
        /// <summary>Two bays of the viaduct's spacing: a pier between the banks (stone: 16 of its 2 m bays, five 4 m arches).</summary>
        public const float Length = 2f * DvergrViaduct.PierSpacing;

        private static bool Stone(StairKit? kit) => kit == StairKit.Stone;

        /// <summary>The crossing, its far end's edge at <paramref name="farEdge"/>, its deck at <paramref name="deck"/>, in
        /// <paramref name="kit"/>'s deck (black marble: the viaduct).</summary>
        internal static RoadCrossing Crossing(Vector2 farEdge, float deck, float length = Length, StairKit? kit = null)
        {
            Vector2 near = farEdge - new Vector2(0f, length);
            RoadCrossing c = RoadCrossing.Between(near, farEdge, deck - ViaductStairs * StairLayout.PieceRise, (near + farEdge) * 0.5f, 0f, CrossingKind.Bridge);
            c.Kit = Stone(kit) ? BridgeStructures.Kit.Stone : BridgeStructures.Kit.DvergrViaduct;
            c.ValleyJump = !Stone(kit);
            c.FromEnd = new StructureEnds.End(near, c.Direction, deck, 0);
            c.ToEnd = new StructureEnds.End(farEdge, -c.Direction, deck, 0);
            return c;
        }

        /// <summary>The stub solved by its owner, whole (unweathered, as <see cref="DvergrViaduct.SolveComplete"/> and
        /// <see cref="BridgeLayout.SolveStoneComplete"/>): every piece the game's support rule holds, or none (refused, said in
        /// <paramref name="report"/>). The stone bridge read by the rule as its kit's check reads it
        /// (<see cref="ViaductSupport.Of(WorldGenerator, IReadOnlyList{StructurePiece})"/>).</summary>
        internal static List<StructurePiece> Solve(RoadCrossing crossing, WorldGenerator world, out DvergrViaduct.HoldReport report, RoadRules rules)
        {
            if (crossing.Kit != BridgeStructures.Kit.Stone)
                return DvergrViaduct.Solve(crossing, world, world.GetSeed(), ruin: false, out report, rules, say: false);
            report = new DvergrViaduct.HoldReport();
            List<StructurePiece> pieces = BridgeLayout.SolveStoneCompleteAt(crossing, world, world.GetSeed(), crossing.ToEnd!.Value.Height, rules);
            foreach (ViaductSupport.Held h in ViaductSupport.Of(world, pieces, rules))
                if (h.Falls) { report.Unheld.Add(h.Piece); report.Falling.Add(h.Piece); }
            return report.Unheld.Count > 0 ? new List<StructurePiece>() : pieces;
        }

        /// <summary>The stub whose deck as laid stops on its far end as recorded (the deck's module grid hung on its piers may
        /// carry it a metre past an end set off the grid, and its end stairs start from the end as recorded): its length tried
        /// at <see cref="Length"/>, then up to 3 m longer and 2 m shorter, the first that lands on the grid; its pieces solved, none where
        /// none does or its owner refuses it.</summary>
        internal static (RoadCrossing crossing, List<StructurePiece> pieces, DvergrViaduct.HoldReport report) Aligned(Vector2 farEdge, float deck, WorldGenerator world,
            RoadRules rules, StairKit? kit = null)
        {
            RoadCrossing? lastCrossing = null;
            var lastReport = new DvergrViaduct.HoldReport();
            foreach (float length in new[] { Length, Length + 1f, Length + 2f, Length + 3f, Length - 1f, Length - 2f })
            {
                RoadCrossing c = Crossing(farEdge, deck, length, kit);
                List<StructurePiece> pieces = Solve(c, world, out DvergrViaduct.HoldReport report, rules);
                (lastCrossing, lastReport) = (c, report);
                if (pieces.Count > 0 && FloatBits.Abs(FarEdge(c, pieces) - c.Along(farEdge)) < 0.01f) return (c, pieces, report);
            }
            return (lastCrossing!, new List<StructurePiece>(), lastReport);
        }

        /// <summary>Where the deck as laid stops at its far end: past its farthest walked piece's middle by half a module (the
        /// viaduct's iron floor, the stone bridge's floor, both 2 m along).</summary>
        internal static float FarEdge(RoadCrossing crossing, IEnumerable<StructurePiece> deck) =>
            deck.Where(p => (p.Kind == StructurePieceKind.ViaductDeck && p.Prefab == DvergrViaduct.Floor)
                    || (p.Kind == StructurePieceKind.Deck && p.Prefab == BridgeLayout.StoneFloorPrefab))
                .Select(p => crossing.Along(new Vector2(p.Position.x, p.Position.z))).DefaultIfEmpty(float.NaN).Max() + DvergrViaduct.Module * 0.5f;

        /// <summary>The flight down off the far end (its edge, <see cref="StructureEnds.End.Edge"/>, at the deck's height) in
        /// <paramref name="kit"/> (black marble by default): <see cref="ViaductStairs"/>, climbing south onto the deck, its top
        /// tread's far edge on the deck's edge.</summary>
        internal static StairRun Flight(StructureEnds.End end, Func<float, float, float> ground, StairKit? kit = null)
        {
            StairKit k = kit ?? StairKit.BlackMarble;
            int stairs = ViaductStairs;
            Vector2 foot = end.Edge - end.Up * (stairs * StairLayout.PieceRun);
            var c = new StairLayout.Composed(foot, end.Height - stairs * StairLayout.PieceRise, StairLayout.Bearing(foot, end.Edge), Width).Stairs(stairs);
            return StairRun.FromPlan(c.Foot, c.Edge, Width, c.Lay(k, ground), k);
        }
    }
}

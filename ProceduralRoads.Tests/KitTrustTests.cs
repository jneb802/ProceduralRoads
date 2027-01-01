using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// The inside (wall-side) edge-to-ground distance within which a staircase's kit holds every
/// piece (StairSupport.TrustedInside), found by the full support model on a synthetic sweep (the on-demand tool TheSweepReportsWhereTodaysRulesRefuse).
/// The sweep: both kits; a straight flight, flights through turns either way (their wedges), a landing and a square turn
/// (black marble's corner), landings; the wall side on either hand; planes from 0.1 to 10 m/m (cliffs) rising to the wall
/// side and with the climb along the flight; and a sheer face behind the inside edge; each laid with its first piece's inside
/// edge 0 to 14 m over the ground. A piece fails where Choose refuses it or the kit's first build (StairKit.Dress: Lay and the
/// game's support rule at DvergrViaduct.HoldMargin) says anything short at it (unheld, a short wall, a support left out, a
/// walking piece falling or under the margin).
/// </summary>
public class KitTrustTests
{
    private readonly ITestOutputHelper _out;
    public KitTrustTests(ITestOutputHelper output) => _out = output;

    internal readonly record struct Piece(string Kit, string Terrain, float Slope, int Side, string Shape, float Inside, bool Holds, string Why);

    private static readonly float[] Slopes = { 0.1f, 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f, 5f, 10f };

    /// <summary>The flights: headings (and kinds) from a foot climbing north, the wall on <paramref name="side"/>.</summary>
    private static IEnumerable<(string name, float[] headings, StairPieceKind[]? kinds)> Shapes(int side)
    {
        const StairPieceKind S = StairPieceKind.Stair, L = StairPieceKind.Landing;
        yield return ("straight", new[] { 0f, 0f, 0f, 0f }, null);
        foreach (float t in new[] { 22.5f, 45f, 67.5f })
            foreach (int toward in new[] { 1, -1 })
            {
                float h = StairLayout.Wrap(toward * side * t);
                yield return ($"turn{(toward > 0 ? "In" : "Out")}{t:F1}", new[] { 0f, 0f, 0f, h, h, h }, null);
            }
        foreach (int toward in new[] { 1, -1 })
        {
            float h = StairLayout.Wrap(toward * side * 90f);
            yield return ($"corner{(toward > 0 ? "In" : "Out")}", new[] { 0f, 0f, 0f, h, h, h }, new[] { S, S, L, L, S, S });
        }
        yield return ("landings", new[] { 0f, 0f, 0f, 0f }, new[] { S, L, L, S });
    }

    /// <summary>The ground: a plane rising <paramref name="slope"/> to the wall side and half a metre a metre along the flight (its
    /// climb), or a sheer face 100 m high a metre past the inside edge of the straight flight over that plane.</summary>
    private static Func<float, float, float> Ground(string terrain, float slope, int side)
    {
        Vector2 wall = StairLayout.Right(0f) * side, along = StairLayout.Forward(0f);
        float Plane(float x, float z) => slope * Vector2.Dot(new Vector2(x, z), wall) + 0.5f * Vector2.Dot(new Vector2(x, z), along);
        return terrain switch
        {
            "face" => (x, z) => Plane(x, z) + (Vector2.Dot(new Vector2(x, z), wall) > 2f ? 100f : 0f),
            // A ledge: the plane, falling away again 2 m past the inside edge (a narrow terrace or a crest): reported, not trusted.
            "ledge" => (x, z) => Vector2.Dot(new Vector2(x, z), wall) > 3f ? Plane(x, z) - 4f * slope * (Vector2.Dot(new Vector2(x, z), wall) - 3f) - 6f : Plane(x, z),
            _ => Plane,
        };
    }

    /// <summary>The sweep: every walking piece laid, its inside distance and its verdict by the full model.</summary>
    internal static List<Piece> Sweep(IEnumerable<string> terrains, float step = 0.5f, float most = 14f)
    {
        var pieces = new List<Piece>();
        foreach (StairKit kit in new[] { StairKit.Stone, StairKit.BlackMarble })
            foreach (string terrain in terrains)
                foreach (float slope in Slopes)
                    foreach (int side in new[] { 1, -1 })
                        foreach (var (name, headings, kinds) in Shapes(side))
                        {
                            Func<float, float, float> g0 = Ground(terrain, slope, side);
                            StairPlan first = StairLayout.LayFlight(new Vector2(0f, 0f), 0f, headings, kit, g0, kinds);
                            StairRun run0 = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(first.End.x, first.End.z), StairWidth.TwoStairsMetres, first, kit);
                            float gap0 = StairSupport.InsideGap(StairSupport.WalkOf(run0.Pieces.First(p => StairSupport.WalkOf(p, kit) != null), kit)!.Value, g0);
                            for (float d = 0f; d <= most + 1e-3f; d += step)
                            {
                                float shift = d - gap0;
                                Func<float, float, float> ground = (x, z) => g0(x, z) - shift;
                                StairPlan plan = StairLayout.LayFlight(new Vector2(0f, 0f), 0f, headings, kit, ground, kinds);
                                StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(plan.End.x, plan.End.z), StairWidth.TwoStairsMetres, plan, kit);
                                var shortfall = new StairSupport.Shortfall();
                                kit.Dress(run, ground, (x, z) => ground(x, z), false, shortfall);
                                var walks = run.Pieces.Select(p => (p, w: StairSupport.WalkOf(p, kit))).Where(t => t.w != null).Select(t => (t.p, w: t.w!.Value)).ToList();
                                var blamed = new Dictionary<int, string>();
                                // Each said at its own piece: unheld at its underside's middle, falling or weak at its position, a
                                // support left out or a short wall at the piece over it (within its footprint). What the first
                                // build adds itself (a sideways step's block) is no piece of the layout and blamed on none.
                                void Blame(IEnumerable<Vector3> at, string why, int how)
                                {
                                    foreach (Vector3 v in at)
                                        for (int i = 0; i < walks.Count; i++)
                                        {
                                            StairSupport.Walk w = walks[i].w;
                                            Vector2 mid = w.At(w.Depth / 2f, 0f);
                                            bool his = how switch
                                            {
                                                0 => Vector2.Distance(new Vector2(v.x, v.z), mid) < 1e-3f && Mathf.Abs(v.y - w.Underside) < 1e-3f,
                                                1 => Vector3.Distance(v, walks[i].p.Position) < 1e-3f,
                                                _ => Vector2.Distance(new Vector2(v.x, v.z), mid) < 1.5f && v.y < w.Underside,
                                            };
                                            if (his) blamed[i] = why;
                                        }
                                }
                                Blame(shortfall.ShortWalls, "shortwall", 2); Blame(shortfall.Fell, "fell", 2);
                                Blame(shortfall.Falling, "falling", 1); Blame(shortfall.Weak, "weak", 1);
                                for (int i = 0; i < walks.Count; i++)
                                {
                                    StairSupport.Walk w = walks[i].w;
                                    bool refused = StairSupport.Choose(kit, w, ground).Refused;
                                    string why = refused ? "refused" : blamed.TryGetValue(i, out string? b) ? b : "";
                                    pieces.Add(new Piece(kit.Name, terrain, slope, side, name, StairSupport.InsideGap(w, ground), why.Length == 0, why));
                                }
                            }
                        }
        return pieces;
    }

    /// <summary>The largest inside distance at which every piece of the kit held: just under the least of any piece that failed.</summary>
    internal static float Proven(IEnumerable<Piece> pieces, string kit) =>
        pieces.Where(p => p.Kit == kit && !p.Holds).Select(p => p.Inside).DefaultIfEmpty(float.PositiveInfinity).Min();

    /// <summary>Both kits are trusted at every height (StairSupport.TrustedInside is unbounded); the full check
    /// on the finished layout is the safety.</summary>
    [Fact]
    public void BothKitsAreTrustedAtEveryHeight() => Assert.True(float.IsPositiveInfinity(StairSupport.TrustedInside()));

    /// <summary>The calibration tool, not a gate test (the report sweeps stay out of the suite, run on demand):
    /// with KITTRUST_SWEEP set (to anything) it runs the sweep on the plane, the face and the ledge and reports where today's
    /// rules refuse, so a later derivation of stone's wall and arch limits from the support model shows here. Without it the
    /// test does nothing. Run: <c>KITTRUST_SWEEP=1 dotnet test ProceduralRoads.Tests -c Release -f net10.0 --filter
    /// FullyQualifiedName~KitTrustTests.TheSweepReportsWhereTodaysRulesRefuse --logger "console;verbosity=detailed"</c>.</summary>
    [Fact]
    public void TheSweepReportsWhereTodaysRulesRefuse()
    {
        if (Environment.GetEnvironmentVariable("KITTRUST_SWEEP") is not { Length: > 0 }) return;
        List<Piece> pieces = Sweep(new[] { "plane", "face" });
        foreach (StairKit kit in new[] { StairKit.Stone, StairKit.BlackMarble })
        {
            float proven = Proven(pieces, kit.Name);
            var fails = pieces.Where(p => p.Kit == kit.Name && !p.Holds).OrderBy(p => p.Inside).Take(5).ToList();
            _out.WriteLine(FormattableString.Invariant($"{kit.Name}: every piece held up to {proven:F2} m inside; {pieces.Count(p => p.Kit == kit.Name)} pieces, {pieces.Count(p => p.Kit == kit.Name && !p.Holds)} failed; first: ")
                + string.Join("; ", fails.Select(f => FormattableString.Invariant($"{f.Terrain} {f.Slope:F2} side {f.Side} {f.Shape} {f.Inside:F2} {f.Why}"))));
        }
        // The ledge, where the ground falls away again past the inside edge: reported, never trusted.
        List<Piece> ledge = Sweep(new[] { "ledge" });
        foreach (string kit in new[] { "stone", "blackmarble" })
            _out.WriteLine(FormattableString.Invariant($"ledge {kit}: every piece held up to {Proven(ledge, kit):F2} m; {ledge.Count(p => p.Kit == kit && !p.Holds)} of {ledge.Count(p => p.Kit == kit)} failed; first: ")
                + string.Join("; ", ledge.Where(p => p.Kit == kit && !p.Holds).OrderBy(p => p.Inside).Take(4).Select(f => FormattableString.Invariant($"{f.Slope:F2} side {f.Side} {f.Shape} {f.Inside:F2} {f.Why}"))));
    }

    /// <summary>Trusted, the search's choice for a piece the full model holds is the full choice but for its courses (which only
    /// the first build reads): the same style, side and price, so a trusted search lays the same staircase.</summary>
    [Fact]
    public void ATrustedChoiceIsTheFullChoiceButForItsCourses()
    {
        foreach (StairKit kit in new[] { StairKit.Stone, StairKit.BlackMarble })
            foreach (float slope in Slopes)
                foreach (int side in new[] { 1, -1 })
                {
                    Func<float, float, float> g0 = Ground("plane", slope, side);
                    for (float d = -1f; d <= 12f; d += 0.25f)
                    {
                        var w = new StairSupport.Walk(new Vector2(0f, 0f), 0f, 2f, 2f, d + slope, true, 0f);
                        StairSupport.Choice full = StairSupport.Choose(kit, w, g0), trusted = StairSupport.Choose(kit, w, g0, true);
                        if (full.Refused) continue;
                        Assert.Equal(full.Style, trusted.Style);
                        Assert.Equal(full.Side, trusted.Side);
                        Assert.Equal(full.Price, trusted.Price);
                        Assert.False(trusted.Refused);
                        Assert.True(StairSupport.Holds(kit, w, g0, true));
                    }
                }
    }

    /// <summary>The trusted search asks stone's Holds (a wedge's filler, a switchback's floor) what the full check asks
    /// (StairSupport.StoneCourses, StairSupport.StoneHolds), so a stone piece over its wall's height whose arch or corbel does not
    /// reach the slope is refused in the search, not after it.</summary>
    [Fact]
    public void TheTrustedSearchHoldsStoneAsTheFullCheckDoes()
    {
        int cases = 0;
        foreach (string terrain in new[] { "plane", "face", "ledge" })
            foreach (float slope in Slopes)
                foreach (int side in new[] { 1, -1 })
                {
                    Func<float, float, float> g0 = Ground(terrain, slope, side);
                    for (float d = -1f; d <= 12f; d += 0.25f)
                        foreach (bool stair in new[] { true, false })
                        {
                            var w = new StairSupport.Walk(new Vector2(0f, 0f), 0f, stair ? 2f : 1f, stair ? 2f : 1f, d + slope, stair, stair ? 0f : 0.5f);
                            bool full = !StairSupport.Choose(StairKit.Stone, w, g0).Refused;
                            Assert.Equal(full, StairSupport.Holds(StairKit.Stone, w, g0, true));
                            cases++;
                        }
                }
        Assert.True(cases > 0);
    }
}

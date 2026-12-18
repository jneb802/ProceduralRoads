using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The tables a debug gallery's pieces are captured in and the diff of a hand's corrections (road_stairgallery,
/// StairGalleryCommands): each piece as it stands (<see cref="Placed"/>, a row of its table: <see cref="Row"/>,
/// <see cref="Parse"/>), and what a hand changed against what its kit laid (<see cref="Diff"/>); and the signed turn between two
/// headings (<see cref="Delta"/>).
/// Debug only: nothing here is laid by generation or
/// saved with a network. Pure logic.
/// </summary>
public static class RailingCatalogue
{
    /// <summary>The signed turn from <paramref name="from"/> to <paramref name="to"/>, -180..180 degrees.</summary>
    internal static float Delta(float from, float to)
    {
        float d = (to - from) % 360f;
        if (d > 180f) d -= 360f;
        else if (d < -180f) d += 360f;
        return d;
    }

    /// <summary>A piece as it stands: its prefab, where, its turn (degrees), and whether its kit laid it (not a hand).</summary>
    internal readonly struct Placed
    {
        public readonly string Prefab;
        public readonly Vector3 At;
        public readonly float Yaw, Pitch, Roll;
        public readonly bool Laid;

        public Placed(string prefab, Vector3 at, float yaw, float pitch, float roll, bool laid)
        {
            Prefab = prefab; At = at; Yaw = StairLayout.Wrap(yaw); Pitch = Signed(pitch); Roll = Signed(roll); Laid = laid;
        }

        public static Placed Of(StructurePiece p) => new(p.Prefab, p.Position, p.YawDegrees, p.PitchDegrees, p.RollDegrees, true);

        private static float Signed(float a) => FloatBits.Abs(Delta(0f, a)) < 0.01f ? 0f : Delta(0f, a);
    }

    /// <summary>The header of a piece table (<see cref="Row"/>).</summary>
    internal const string Header = "prefab\tx\ty\tz\tyaw\tpitch\troll\tlaid\tlocal_x\tlocal_y\tlocal_z";

    /// <summary>A piece as a row of its table, with where it stands in its frame (from the point its table is read from, at its walking
    /// surface, <paramref name="join"/>).</summary>
    internal static string Row(Placed p, Vector3 join) => string.Join("\t", p.Prefab, F(p.At.x), F(p.At.y), F(p.At.z), F(p.Yaw), F(p.Pitch),
        F(p.Roll), p.Laid ? "kit" : "hand", F(p.At.x - join.x), F(p.At.y - join.y), F(p.At.z - join.z));

    /// <summary>A row of a piece table back (<see cref="Row"/>); null for the header or a line it cannot read.</summary>
    internal static Placed? Parse(string line)
    {
        string[] f = line.Split('\t');
        if (f.Length < 8 || f[0] == "prefab") return null;
        static float R(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        try { return new Placed(f[0], new Vector3(R(f[1]), R(f[2]), R(f[3])), R(f[4]), R(f[5]), R(f[6]), f[7] == "kit"); }
        catch (FormatException) { return null; }
    }

    private static string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>How far a piece may stand from where it was laid and still be the one laid (a hand's build snaps to the
    /// pieces it is built on, a hand's move is never smaller).</summary>
    public const float Kept = 0.05f;

    /// <summary>How far a piece removed and one of the same prefab added are taken for one moved.</summary>
    public const float MovedReach = 1.5f;

    /// <summary>The turn a piece's prefab looks the same after (its footprint's symmetry): a post a quarter turn, a level rail
    /// or a crossed rail and a floor a half and a quarter, anything else a whole turn (a sloped rail, a stair).</summary>
    internal static float Period(string prefab) => prefab switch
    {
        BridgeLayout.RailPostPrefab or "wood_pole2" => 90f,
        StairRailing.LevelRailPrefab or StairRailing.ShortRailPrefab or StairRailing.CrossedRailPrefab => 180f,
        _ when prefab.EndsWith("_floor", StringComparison.Ordinal) => 90f,
        _ => 360f,
    };

    private static float Turned(float a, float b, float period)
    {
        float d = (a - b) % period;
        if (d < 0f) d += period;
        return Mathf.Min(d, period - d);
    }

    private static bool Same(Placed a, Placed b) =>
        a.Prefab == b.Prefab && Vector3.Distance(a.At, b.At) <= Kept && Turned(a.Yaw, b.Yaw, Period(a.Prefab)) < 1f
        && FloatBits.Abs(Delta(a.Pitch, b.Pitch)) < 1f && FloatBits.Abs(Delta(a.Roll, b.Roll)) < 1f;

    /// <summary>What a hand changed: each piece its kit laid that stands as laid (kept), each gone (removed), each
    /// added, and a removed and an added piece of one prefab within <see cref="MovedReach"/> of each other paired as moved
    /// (nearest first). Lines of the diff, coordinates in the world and in the table's frame (from <paramref name="join"/>).</summary>
    internal static List<string> Diff(IReadOnlyList<Placed> laid, IReadOnlyList<Placed> now, Vector3 join,
        out (int kept, int moved, int removed, int added) counts)
    {
        var gone = new List<Placed>();
        var left = new List<Placed>(now);
        int kept = 0;
        foreach (Placed p in laid)
        {
            int i = left.FindIndex(q => Same(p, q));
            if (i >= 0) { left.RemoveAt(i); kept++; }
            else gone.Add(p);
        }
        var pairs = new List<(Placed from, Placed to)>();
        foreach (var (g, a) in gone.SelectMany(g => left.Where(a => a.Prefab == g.Prefab && Vector3.Distance(g.At, a.At) <= MovedReach)
                     .Select(a => (g, a))).OrderBy(t => Vector3.Distance(t.g.At, t.a.At)).ToList())
        {
            if (!gone.Contains(g) || !left.Contains(a)) continue;
            gone.Remove(g); left.Remove(a);
            pairs.Add((g, a));
        }
        string Where(Placed p) => FormattableString.Invariant(
            $"{p.Prefab} at ({p.At.x:F3}, {p.At.y:F3}, {p.At.z:F3}) yaw {p.Yaw:F1}{(p.Pitch != 0f || p.Roll != 0f ? $" pitch {p.Pitch:F1} roll {p.Roll:F1}" : "")}, local ({p.At.x - join.x:F3}, {p.At.y - join.y:F3}, {p.At.z - join.z:F3})");
        var lines = new List<string>();
        foreach (Placed p in gone) lines.Add("removed\t" + Where(p));
        foreach (Placed p in left) lines.Add("added\t" + Where(p));
        foreach (var (from, to) in pairs)
            lines.Add("moved\t" + Where(from) + " -> " + FormattableString.Invariant(
                $"({to.At.x:F3}, {to.At.y:F3}, {to.At.z:F3}) yaw {to.Yaw:F1}, by ({to.At.x - from.At.x:F3}, {to.At.y - from.At.y:F3}, {to.At.z - from.At.z:F3}) and {Delta(from.Yaw, to.Yaw):F1} degrees"));
        counts = (kept, pairs.Count, gone.Count, left.Count);
        return lines;
    }
}

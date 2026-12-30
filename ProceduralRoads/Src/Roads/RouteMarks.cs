using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The rope on pegs along a surveyed route. Its objects are kept, and set anew only as the route changes.
/// </summary>
internal static class RouteMarks
{
    private const float PegSpacing = 6f;
    /// <summary>On a staircase, between the posts at its corners.</summary>
    private const float PegsOnStairs = 4f;
    /// <summary>How high on a peg the rope is tied, metres, and how thick the peg is (SpawnCraneBeam's scale).</summary>
    internal const float PegHeight = 1.3f;
    private const float PegThickness = 0.36f;

    private sealed class Pool
    {
        internal GameObject? Template;
        internal readonly List<GameObject> Marks = new();
        internal int Used;
        /// <summary>How thick its post is from its middle, corners and all.</summary>
        internal float Radius;
    }

    private static readonly List<RouteLine.Post> s_posts = new();
    private static readonly Pool s_pegs = new(), s_props = new();
    private static GameObject? s_root;
    /// <summary>What <see cref="Show"/> was asked for last, and what the rope that stands was laid by; null for none.</summary>
    private static int? s_asked, s_laid;
    private static readonly RouteMarksRed s_refused = new();
    /// <summary>The ribbons at the road's start and its end, dyed with moss and with madder.</summary>
    private static readonly RouteRibbon s_green = new(new Color(0.50f, 0.64f, 0.22f), 0f), s_red = new(new Color(0.84f, 0.29f, 0.20f), 2.6f);
    private static readonly KindRibbons s_kinds = new();
    /// <summary>Road or earthwork shorter than from one peg to the next has no ribbons of its own.</summary>
    private const float ShortestKind = PegSpacing;

    /// <summary>Whether a rope stands along the route shown.</summary>
    internal static bool Stands => s_root != null && s_root.activeSelf;

    /// <summary>Shows the rope along <paramref name="dots"/> under <paramref name="parent"/>, up to where they are refused (<see cref="RouteMarksRed"/>), or none for none. The rope is tied to the
    /// survey's <paramref name="stakes"/>, where each is shown and how it is turned: from the one at the road's <paramref name="start"/> to the one at its
    /// <paramref name="end"/>, -1 for none (<see cref="RouteMarkPlaces.Tied"/>), which carry the ribbons (<see cref="RouteMarkPlaces.Ribbons"/>). <paramref name="clearances"/> and <paramref name="zones"/>: the road's
    /// (<see cref="RouteGround.LookForRocks"/>).</summary>
    internal static void Show(Transform parent, IReadOnlyList<PreviewDot> dots, IReadOnlyList<(Vector3 at, float yaw)> stakes, int start, int end,
        IReadOnlyList<RockClearance> clearances, HashSet<Vector2s>? zones)
    {
        if (dots.Count < 2) { Stop(); return; }
        int good = RouteMarksRed.Good(dots);
        if (good > 0) RouteGround.LookForRocks(clearances, zones);
        bool keeps = s_refused.Keeps(good < dots.Count, Time.time);
        if (s_root == null)
        {
            Drop();
            s_root = new GameObject("RouteMarks");
            s_root.transform.SetParent(parent, false);
            s_root.SetActive(false);
        }
        int asked = unchecked((((RouteOf(dots) * 31 + RouteGround.Version) * 31 + start) * 31 + end) * 2 + (keeps ? 1 : 0));
        for (int s = 0; s < stakes.Count; s++) asked = unchecked(asked * 31 + RouteMarkPlaces.KeyOf(stakes[s]));
        if (asked != s_asked)
        {
            Lay(dots, good, keeps, stakes, start, end);
            s_asked = asked;
        }
        if (!s_root.activeSelf) return;
        var (wind, waved) = RouteRibbon.Wind();
        s_green.Stir(wind, waved);
        s_red.Stir(wind, waved);
        s_kinds.Stir(wind, waved);
    }

    /// <summary>Has the player look at and use the rope's posts near them (<see cref="RopePosts"/>).</summary>
    internal static void ShowPosts(IReadOnlyList<PreviewDot> dots, Vector3 player, bool speaks, bool ofYard)
    {
        if (Stands) RopePosts.Show(s_root!.transform, dots, player, speaks, ofYard, s_pegs.Radius);
    }

    /// <summary>Lays the rope for a route or stakes that are not those of the frame before: only where what it is laid by is another.</summary>
    private static void Lay(IReadOnlyList<PreviewDot> dots, int good, bool keeps, IReadOnlyList<(Vector3 at, float yaw)> stakes, int start, int end)
    {
        if (good < dots.Count) (stakes, start, end) = RouteMarksRed.WithoutEnd(stakes, start, end);
        IReadOnlyList<PreviewDot> marked = good == dots.Count ? dots : dots.Take(good).ToList();
        List<int> places = PlacesOf(marked);
        bool roped = good > 0 && !keeps;
        if (roped)
        {
            List<Vector3> at = stakes.Select(s => s.at).ToList();
            List<(int dot, int stake)> tied = RouteMarkPlaces.Tied(marked, places, at, start, end, PegSpacing);
            int laid = unchecked((RouteOf(marked) * 31 + RouteGround.Version) * 31 + RouteMarkPlaces.KeyOf(tied, stakes, start, end));
            if (laid != s_laid || !s_root!.activeSelf)
            {
                s_pegs.Used = s_props.Used = s_lengthsUsed = 0;
                PlaceRope(marked, tied, stakes, at, start, end);
                HideRest(s_pegs);
                HideRest(s_props);
                for (int i = s_lengthsUsed; i < s_lengths.Count; i++) s_lengths[i].Shown.enabled = false;
                s_laid = laid;
                s_root!.SetActive(true);
            }
        }
        else if (!keeps) Hide();
    }

    private static void Hide()
    {
        if (Stands) s_root!.SetActive(false);
    }

    /// <summary>No route is shown: nothing of the last one is kept but the objects.</summary>
    internal static void Stop()
    {
        if (s_asked == null) return;
        Hide();
        (s_asked, s_laid) = (null, null);
        s_refused.Forget();
        RouteGround.Forget();
    }

    /// <summary>Nothing of the rope is kept, and none of the materials the stakes have of it (<see cref="Still"/>): those are gone by now.</summary>
    internal static void Clear()
    {
        Drop();
        foreach (Material still in s_still.Values) UnityEngine.Object.Destroy(still);
        s_still.Clear();
    }

    private static void Drop()
    {
        if (s_root != null) UnityEngine.Object.Destroy(s_root);
        s_root = null;
        (s_asked, s_laid) = (null, null);
        s_pegs.Template = null;
        s_pegs.Marks.Clear();
        s_props.Template = null;
        s_props.Marks.Clear();
        s_green.Clear();
        s_red.Clear();
        s_kinds.Clear();
        RouteGround.Forget();
        RopePosts.Forget();
        foreach (Length length in s_lengths) UnityEngine.Object.Destroy(length.Shape);
        s_lengths.Clear();
        s_knots.Clear();
        if (s_ropeMaterial != null) UnityEngine.Object.Destroy(s_ropeMaterial);
        s_ropeMaterial = null;
    }

#if DEBUG
    /// <summary>What the rope shown costs to draw, and what it would on a route of 350 m.</summary>
    internal static string Count(IReadOnlyList<PreviewDot> dots)
    {
        if (!Stands) return "No rope shown." + Rocks();
        Renderer[] drawn = s_root!.GetComponentsInChildren<Renderer>(includeInactive: false).Where(r => r.enabled).ToArray();
        int objects = s_pegs.Used + s_props.Used + s_lengthsUsed, draws = drawn.Sum(r => r.sharedMaterials.Length);
        int shadows = drawn.Count(r => r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off);
        int materials = drawn.SelectMany(r => r.sharedMaterials).Distinct().Count();
        float metres = Math.Max(1f, RouteMarkPlaces.Length(dots)), by = 350f / metres;
        return FormattableString.Invariant(
            $"Rope: {metres:F0} m, {objects} objects, {draws} draws before batching, {shadows} casting shadows, {materials} materials; at 350 m {objects * by:F0} objects, {draws * by:F0} draws.") + Rocks();
    }

    /// <summary>The rocks in the route's way (<see cref="RouteGround.Rocks"/>).</summary>
    private static string Rocks() => RouteGround.Rocks.Count == 0 ? " No rocks in its way." : $" Rocks in its way: {string.Join("; ", RouteGround.Rocks)}.";
#endif

    private static int RouteOf(IReadOnlyList<PreviewDot> dots, int from = 0)
    {
        int hash = dots.Count;
        for (int i = from; i < dots.Count; i++) hash = unchecked(hash * 31 + dots[i].Position.GetHashCode() * 7 + (int)dots[i].Kind + (int)dots[i].Stand * 8 + (dots[i].Apart ? 64 : 0));
        return hash;
    }

    private static List<int> PlacesOf(IReadOnlyList<PreviewDot> dots) => RouteMarkPlaces.Every(dots, PegSpacing, PegsOnStairs);

    /// <summary>More of a post under it, down <paramref name="foot"/> metres to the ground and into it: whole lengths of the same wood, one on the other.</summary>
    private static void Lengthen(Transform post, float foot)
    {
        if (foot < 0.1f) return;
        if (s_props.Template == null)
        {
            s_props.Template = new GameObject("Prop") { layer = Layer };
            s_props.Template.transform.SetParent(s_root!.transform, false);
            Beam(s_props.Template.transform, -PropLength, 0f, 1f);
            Bare(s_props.Template);
            s_props.Template.SetActive(false);
        }
        // Each starts within the one over it, a little thinner, so that no two faces lie in one plane.
        for (float down = 0f, thinner = 0.98f; down < foot + 0.2f && s_props.Used < MostProps; down += PropLength - PropOverlap, thinner = thinner > 0.97f ? 0.96f : 0.98f)
        {
            Transform prop = Take(s_props).transform;
            prop.position = post.position + Vector3.down * down;
            prop.rotation = post.rotation;
            prop.localScale = new Vector3(PegThickness * thinner, 1f, PegThickness * thinner);
        }
    }

    private const float PropLength = 2f, PropOverlap = 0.3f;
    /// <summary>More lengths than any road's posts have under them: a yard's dots, which any client can write, may ask for no end of them.</summary>
    private const int MostProps = 2000;

    private static Quaternion Turned(int i) => Quaternion.Euler(0f, i * 137.5f, 0f);

    /// <summary>The rope from post to post, a peg or a survey stake, wound about each at one height (<see cref="RouteLine"/>).</summary>
    private static void PlaceRope(IReadOnlyList<PreviewDot> dots, List<(int dot, int stake)> places, IReadOnlyList<(Vector3 at, float yaw)> turned, List<Vector3> stakes, int start, int end)
    {
        if (s_pegs.Template == null) s_pegs.Template = MakePeg(out s_pegs.Radius);
        float mast = s_pegs.Radius * (RoadSuppliesComponent.SurveyorMastThickness / PegThickness);
        s_posts.Clear();
        RopePosts.Clear();
        var (green, red) = RouteMarkPlaces.Ribbons(places, start, end);
        s_green.Tie(s_root!.transform, green < 0 ? null : turned[green], mast);
        s_red.Tie(s_root!.transform, red < 0 ? null : turned[red], mast);
        List<RouteMarkPosts.Standing> standing = RouteMarkPosts.OfRope(dots, places, stakes, PegHeight, RouteGround.At, RouteGround.InRock);
        int lengthFrom = 0;
        for (int k = 0; k < standing.Count; k++)
        {
            RouteMarkPosts.Standing stands = standing[k];
            int i = Mathf.RoundToInt(stands.Dot);
            bool first = k == 0 || stands.Apart, last = k + 1 == standing.Count || standing[k + 1].Apart;
            float yaw = Turned(i).eulerAngles.y;
            if (stands.Stake < 0)
            {
                Transform at = Take(s_pegs).transform;
                at.position = stands.At;
                at.rotation = Turned(i);
                Lengthen(at, stands.Foot);
                RopePosts.Add(stands.At, i);
            }
            float Meets(int other, bool leaves) => RopeWrap.HeightAt(standing[other].At.x - stands.At.x, standing[other].At.z - stands.At.z, yaw, RouteLine.RopeRadius, leaves);
            var post = new RouteLine.Post(stands.At + Vector3.up * PegHeight, stands.Stake >= 0 ? mast : s_pegs.Radius, stands.Dot, stands.Apart, first ? 0f : Meets(k - 1, false), last ? 0f : Meets(k + 1, true));
            s_posts.Add(post);
            // A length of the rope: the knots of some posts one after another, and the rope up to each.
            if (last || k + 1 - lengthFrom == PostsToALength) { PlaceLength(standing, lengthFrom, k); lengthFrom = k + 1; }
        }
        s_kinds.Tie(s_root!.transform, dots, s_posts, ShortestKind, SpanSegments);
    }

    /// <summary>So many posts have their rope in one shape: few enough that what is behind the player is not drawn.</summary>
    private const int PostsToALength = 8;

    private sealed record Length(MeshRenderer Shown, Mesh Shape) { internal int Of; }

    private static readonly List<Length> s_lengths = new();
    private static int s_lengthsUsed;
    /// <summary>The knot about a post, by how thick that is and how many turns go about it.</summary>
    private static readonly Dictionary<(float post, int turns), RopeTube> s_knots = new();

    /// <summary>The rope about the posts <paramref name="first"/> to <paramref name="last"/> of the line, and to each from the one before it.</summary>
    private static void PlaceLength(List<RouteMarkPosts.Standing> standing, int first, int last)
    {
        Vector3 origin = s_posts[first].At;
        int of = first == 0 || s_posts[first].Apart ? 0 : s_posts[first - 1].GetHashCode();
        for (int k = first; k <= last; k++) of = unchecked(of * 31 + s_posts[k].GetHashCode());
        if (s_lengthsUsed == s_lengths.Count)
        {
            MeshRenderer made = RoadSuppliesComponent.AddRopeMesh(s_root!.transform, "RopeLength", new RopeTube(), RopeMaterial(), Layer);
            s_lengths.Add(new Length(made, made.GetComponent<MeshFilter>().sharedMesh));
        }
        Length length = s_lengths[s_lengthsUsed++];
        length.Shown.enabled = true;
        if (length.Of == of) return;
        length.Of = of;
        RopeTube.Picture picture = RoadSuppliesComponent.RopePicture;
        var rope = new RopeTube();
        for (int k = first; k <= last; k++)
        {
            RouteLine.Post post = s_posts[k];
            var about = (post.Radius, turns: standing[k].Stake >= 0 ? RopeWrap.OnStake : RopeWrap.OnPost);
            if (!s_knots.TryGetValue(about, out RopeTube? knot))
            {
                s_knots[about] = knot = new RopeTube();
                knot.Add(RopeWrap.Line(post.Radius, RouteLine.RopeRadius, about.turns), RouteLine.RopeRadius, RopeSides, picture, snow: true);
            }
            rope.Add(knot, post.At - origin, Turned(Mathf.RoundToInt(standing[k].Dot)).eulerAngles.y);
            if (k > 0 && !post.Apart && RouteLine.Span(s_posts[k - 1], post) is var (from, to))
                rope.Add(RouteLine.Hanging(from - origin, to - origin, SpanSegments), RouteLine.RopeRadius, RopeSides, picture, snow: true);
        }
        length.Shown.transform.position = origin;
        RoadSuppliesComponent.SetRopeMesh(length.Shape, rope);
    }

    /// <summary>The pool's next marker.</summary>
    private static GameObject Take(Pool pool)
    {
        if (pool.Used == pool.Marks.Count) pool.Marks.Add(UnityEngine.Object.Instantiate(pool.Template!, s_root!.transform, worldPositionStays: false));
        GameObject mark = pool.Marks[pool.Used++];
        if (!mark.activeSelf) mark.SetActive(true);
        return mark;
    }

    private static void HideRest(Pool pool)
    {
        for (int i = pool.Used; i < pool.Marks.Count; i++)
            if (pool.Marks[i].activeSelf) pool.Marks[i].SetActive(false);
    }

    // ---- What the rope and its pegs are made of ----

    private static int Layer => LayerMask.NameToLayer("Ignore Raycast");

    /// <summary>A peg, its foot at the origin, put away: the others are copies of it.</summary>
    private static GameObject MakePeg(out float radius)
    {
        var made = new GameObject("RopePeg") { layer = Layer };
        made.transform.SetParent(s_root!.transform, false);
        // Its top stands clear of the turns.
        radius = Beam(made.transform, -0.25f, PegHeight + RopeWrap.Reach(RouteLine.RopeRadius, RopeWrap.OnPost) + 0.14f, PegThickness);
        Bare(made);
        made.SetActive(false);
        return made;
    }

    /// <summary>A post at the origin; returns how thick it is from its middle.</summary>
    private static float Beam(Transform on, float from, float to, float thickness)
    {
        RoadSuppliesComponent.SpawnCraneBeam(on, "Post", Vector3.up * from, Vector3.up * to, thickness, Layer);
        return RoadSuppliesComponent.BeamRadius(on, "Post");
    }

    private const int RopeSides = 8, SpanSegments = 8;

    /// <summary>Nothing of a marker is hit, and each is drawn with one shape, whatever the distance.</summary>
    private static void Bare(GameObject made)
    {
        foreach (LODGroup group in made.GetComponentsInChildren<LODGroup>(includeInactive: true))
        {
            LOD[] levels = group.GetLODs();
            var near = new HashSet<Renderer>();
            if (levels.Length > 0)
                foreach (Renderer r in levels[0].renderers)
                    if (r != null) near.Add(r);
            for (int l = 1; l < levels.Length; l++)
                foreach (Renderer r in levels[l].renderers)
                    if (r != null && !near.Contains(r)) UnityEngine.Object.DestroyImmediate(r);
            UnityEngine.Object.DestroyImmediate(group);
        }
        foreach (Collider c in made.GetComponentsInChildren<Collider>(includeInactive: true)) UnityEngine.Object.DestroyImmediate(c);
        Still(made);
    }

    private const string Ripple = "_RippleDistance";
    private static readonly Dictionary<Material, Material> s_still = new();

    /// <summary>Has what is drawn of <paramref name="made"/> stand where its shape is. The game's shader for pieces moves each aside by up to five centimetres, another way at each
    /// place, which no rope about a post follows.</summary>
    internal static void Still(GameObject made)
    {
        foreach (Renderer r in made.GetComponentsInChildren<Renderer>(includeInactive: true))
        {
            Material[] all = r.sharedMaterials;
            bool any = false;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null || !all[i].HasProperty(Ripple) || all[i].GetFloat(Ripple) == 0f) continue;
                if (!s_still.TryGetValue(all[i], out Material? still))
                {
                    s_still[all[i]] = still = new Material(all[i]);
                    still.SetFloat(Ripple, 0f);
                }
                (all[i], any) = (still, true);
            }
            if (any) r.sharedMaterials = all;
        }
    }

    private static Material? s_ropeMaterial;

    /// <summary>The yard's rope, its picture and its colour, on which the game lays its snow; that rope itself where the game has no such wood.</summary>
    private static Material? RopeMaterial()
    {
        if (s_ropeMaterial != null) return s_ropeMaterial;
        Material? rope = RoadSuppliesComponent.GetOrCreateRopeMaterial(), wood = Wood();
        if (rope == null) return null;
        return s_ropeMaterial = wood == null || rope.mainTexture == null ? new Material(rope)
            : SnowedRope(rope, wood);
    }

    /// <summary>The picture, grain and colour of <paramref name="rope"/> on the material of <paramref name="wood"/>.</summary>
    private static Material SnowedRope(Material rope, Material wood)
    {
        var made = new Material(wood)
        {
            mainTexture = rope.mainTexture, mainTextureScale = Vector2.one, mainTextureOffset = Vector2.zero,
            color = rope.HasProperty("_Color") ? rope.color : Color.white, enableInstancing = true,
        };
        made.SetTexture("_BumpMap", rope.HasProperty("_BumpMap") ? rope.GetTexture("_BumpMap") : null);
        made.SetFloat("_BumpScale", rope.HasProperty("_BumpScale") ? rope.GetFloat("_BumpScale") : 1f);
        made.SetTexture("_EmissionMap", null);
        made.SetColor("_EmissionColor", Color.black);
        foreach (string none in new[] { "_ValueNoise", "_ValueNoiseVertex", Ripple, "_TriplanarMap" }) made.SetFloat(none, 0f);
        made.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
        return made;
    }

    /// <summary>The material of the pegs, where it is the game's for pieces.</summary>
    private static Material? Wood()
    {
        if (s_pegs.Template != null)
            foreach (Renderer r in s_pegs.Template.GetComponentsInChildren<Renderer>(includeInactive: true))
                if (r.sharedMaterial != null && r.sharedMaterial.shader.name == "Custom/Piece") return r.sharedMaterial;
        return null;
    }
}

using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>The small ribbons on a surveyed route's rope where it starts, changes kind and ends (<see cref="RouteMarkPlaces.Changes"/>), and on the way between (<see cref="RouteMarkPlaces.Between"/>), each in the dye of its side
/// (<see cref="RouteKinds"/>): all of them one shape and one material, of the cloth the stakes' ribbons are of (<see cref="RouteRibbon.Cloth"/>), their tails in the same wind.</summary>
internal sealed class KindRibbons
{
    /// <summary>How far from the coil about a post a ribbon's middle is, along the rope, metres.</summary>
    private const float FromCoil = 0.22f;
    /// <summary>The same at the rope's own ends, clear of the ribbon the stake there has, or as far as a short rope has room for.</summary>
    private const float FromEnd = 0.6f;
    /// <summary>No road has more of them, and those farther than this from the player's eye, metres, hold still.</summary>
    private const int Most = 200;
    private const float Seen = 40f;

    private readonly RibbonCloth m_one = RibbonCloth.OnRope(RouteLine.RopeRadius);
    private readonly List<Vector3> m_points = new();
    private readonly List<Vector2> m_uv = new();
    private readonly List<int> m_faces = new();
    private readonly List<RibbonCloth.Tied> m_tied = new();
    private GameObject? m_shown;
    private Mesh? m_shape;
    private Material? m_cloth;
    private Texture2D? m_picture;

    /// <summary>Ties them on the rope through <paramref name="posts"/> along <paramref name="dots"/>, <paramref name="pieces"/> of it from post to post; none kept of those before.</summary>
    internal void Tie(Transform parent, IReadOnlyList<PreviewDot> dots, IReadOnlyList<RouteLine.Post> posts, float shortest, int pieces)
    {
        m_points.Clear();
        m_uv.Clear();
        m_faces.Clear();
        m_tied.Clear();
        Vector3 origin = posts.Count > 0 ? posts[0].At : default;
        List<RouteMarkPlaces.Change> changes = RouteMarkPlaces.Changes(dots, posts, shortest);
        foreach (RouteMarkPlaces.Change change in changes)
        {
            int k = change.Post;
            float off = change.Before == null || change.After == null ? FromEnd : FromCoil;
            if (change.Before is PreviewDotKind before && k > 0 && !posts[k].Apart) Add(RouteLine.Beside(posts[k - 1], posts[k], atSecond: true, off, FromCoil, pieces), posts[k], before);
            if (change.After is PreviewDotKind after && k + 1 < posts.Count && !posts[k + 1].Apart) Add(RouteLine.Beside(posts[k], posts[k + 1], atSecond: false, off, FromCoil, pieces), posts[k], after);
        }
        foreach (var (k, share, kind) in RouteMarkPlaces.Between(changes, posts, 2f * shortest)) Add(RouteLine.Along(posts[k - 1], posts[k], share, pieces), posts[k], kind);
        if (m_faces.Count == 0 || (m_shown == null && !Make(parent)))
        {
            if (m_shown != null) m_shown.SetActive(false);
            return;
        }
        m_shape!.Clear();
        m_shape.SetVertices(m_points);
        m_shape.SetUVs(0, m_uv);
        m_shape.SetTriangles(m_faces, 0);
        m_shape.RecalculateNormals();
        m_shape.RecalculateBounds();
        // Whatever the wind does with the tails.
        Bounds bounds = m_shape.bounds;
        bounds.Expand(2f * RibbonCloth.TailLength);
        m_shape.bounds = bounds;
        m_shown!.transform.position = origin;
        m_shown.SetActive(true);

        void Add((Vector3 at, Vector3 way)? place, RouteLine.Post post, PreviewDotKind kind)
        {
            if (place is not var (at, way) || m_tied.Count == Most) return;
            var tied = new RibbonCloth.Tied(at - origin, way, post.At - origin, RopeWrap.Round(post.Radius, RouteLine.RopeRadius) + RouteLine.RopeRadius, m_points.Count);
            m_one.AddTo(m_points, m_uv, m_faces, tied, (int)kind, RouteKinds.Built.Count);
            m_tied.Add(tied);
        }
    }

    /// <summary>Their tails in this frame's <see cref="RouteRibbon.Wind"/>.</summary>
    internal void Stir(Vector3 wind, float waved)
    {
        if (m_shown == null || !m_shown.activeSelf || GameCamera.instance == null) return;
        Vector3 eye = GameCamera.instance.transform.position - m_shown.transform.position;
        bool any = false;
        for (int i = 0; i < m_tied.Count; i++)
        {
            if (Vector3.Distance(m_tied[i].At, eye) > Seen) continue;
            m_one.Stir(m_points, m_tied[i], wind, waved + i * 1.7f);
            any = true;
        }
        if (!any) return;
        m_shape!.SetVertices(m_points);
        m_shape.RecalculateNormals();
    }

    internal void Clear()
    {
        if (m_shape != null) Object.Destroy(m_shape);
        if (m_cloth != null) Object.Destroy(m_cloth);
        if (m_picture != null) Object.Destroy(m_picture);
        (m_shown, m_shape, m_cloth, m_picture) = (null, null, null, null);
    }

    private bool Make(Transform parent)
    {
        var dyes = new Color[RouteKinds.Built.Count];
        foreach (var (kind, _) in RouteKinds.Built) dyes[(int)kind] = RouteKinds.DyeOf(kind);
        m_picture = RouteRibbon.Weave(dyes);
        if (RouteRibbon.Cloth(Color.white, m_picture) is not Material cloth)
        {
            Clear();
            return false;
        }
        m_cloth = cloth;
        m_shape = new Mesh { name = "KindRibbons" };
        m_shape.MarkDynamic();
        m_shown = RouteRibbon.Hang(parent, "KindRibbons", m_shape, cloth);
        return true;
    }
}

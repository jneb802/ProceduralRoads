using UnityEngine;

namespace ProceduralRoads;

/// <summary>A ribbon tied about the mast of the survey stake that marks an end of the road (<see cref="RouteMarkPlaces.Ribbons"/>), of the game's banners' cloth in a
/// dye of its own, its tails in the game's wind (<see cref="RibbonCloth"/>).</summary>
internal sealed class RouteRibbon
{
    /// <summary>How high on the mast it is tied, metres: over the rope's knot, under the ropes to the ground and the crossbar.</summary>
    internal const float Height = 1.95f;
    private const int PictureSize = 32;

    private static Texture2D? s_weave;
    private static float s_waved;

    private readonly Color m_dye;
    private readonly float m_own;
    private GameObject? m_shown;
    private Mesh? m_shape;
    private Material? m_cloth;
    private RibbonCloth? m_ribbon;

    internal RouteRibbon(Color dye, float own) => (m_dye, m_own) = (dye, own);

    /// <summary>Ties it about the mast, <paramref name="post"/> thick from its middle, of the <paramref name="stake"/> that stands so and is so turned; about none, it is put away.</summary>
    internal void Tie(Transform parent, (Vector3 at, float yaw)? stake, float post)
    {
        if (stake is not var (at, yaw) || (m_shown == null && !Make(parent, post)))
        {
            if (m_shown != null) m_shown.SetActive(false);
            return;
        }
        m_shown!.transform.SetPositionAndRotation(at + Vector3.up * Height, Quaternion.Euler(0f, yaw, 0f));
        m_shown.SetActive(true);
    }

    /// <summary>The game's wind this frame, as long as it is strong, and how far through their waves it has every ribbon's tails.</summary>
    internal static (Vector3 wind, float waved) Wind()
    {
        Vector3 wind = EnvMan.instance != null ? EnvMan.instance.GetWindDir() * EnvMan.instance.GetWindIntensity() : default;
        s_waved = Mathf.Repeat(s_waved + Time.deltaTime * RibbonCloth.Pace(Mathf.Clamp01(wind.magnitude)), 2f * Mathf.PI);
        return (wind, s_waved);
    }

    /// <summary>Its tails in this frame's <see cref="Wind"/>.</summary>
    internal void Stir(Vector3 wind, float waved)
    {
        if (m_shown == null || !m_shown.activeSelf || m_ribbon == null || m_shape == null) return;
        m_ribbon.Stir(Quaternion.Inverse(m_shown.transform.rotation) * wind, waved + m_own);
        m_shape.SetVertices(m_ribbon.Points);
        m_shape.RecalculateNormals();
    }

    internal void Clear()
    {
        if (m_shape != null) Object.Destroy(m_shape);
        if (m_cloth != null) Object.Destroy(m_cloth);
        if (s_weave != null) Object.Destroy(s_weave);
        (m_shown, m_shape, m_cloth, m_ribbon, s_weave) = (null, null, null, null, null);
    }

    private bool Make(Transform parent, float post)
    {
        if (s_weave == null) s_weave = Weave(Color.white);
        if (Cloth(m_dye, s_weave) is not Material cloth) return false;
        m_ribbon = new RibbonCloth(post, RouteMarks.PegHeight - Height);
        m_shape = new Mesh { name = "Ribbon" };
        m_shape.MarkDynamic();
        m_shape.SetVertices(m_ribbon.Points);
        m_shape.SetUVs(0, m_ribbon.Uv);
        m_shape.SetTriangles(m_ribbon.Faces, 0);
        // Whatever the wind does with the tails.
        m_shape.bounds = new Bounds(default, Vector3.one * (2f * (post + 0.2f + RibbonCloth.TailLength)));
        m_shown = Hang(parent, "RouteRibbon", m_shape, m_cloth = cloth);
        return true;
    }

    /// <summary>The object that shows <paramref name="shape"/> in <paramref name="cloth"/>.</summary>
    internal static GameObject Hang(Transform parent, string name, Mesh shape, Material cloth)
    {
        var shown = new GameObject(name) { layer = LayerMask.NameToLayer("Ignore Raycast") };
        shown.transform.SetParent(parent, false);
        shown.AddComponent<MeshFilter>().sharedMesh = shape;
        shown.AddComponent<MeshRenderer>().sharedMaterial = cloth;
        return shown;
    }

    /// <summary>The cloth of the game's banners in this <paramref name="dye"/>, with <paramref name="picture"/> on it. It moves by its shape alone: the banner's own ripple would shake the knot as well.</summary>
    internal static Material? Cloth(Color dye, Texture2D picture)
    {
        GameObject? banner = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("piece_banner01") : null;
        if (banner == null) return null;
        foreach (Renderer r in banner.GetComponentsInChildren<Renderer>(includeInactive: true))
        {
            if (r.sharedMaterial == null || r.sharedMaterial.shader.name != "Custom/Vegetation") continue;
            var made = new Material(r.sharedMaterial) { mainTexture = picture, color = dye };
            made.SetTexture("_BumpMap", null);
            foreach (string none in new[] { "_RippleDistance", "_SwayDistance", "_PushDistance" }) made.SetFloat(none, 0f);
            return made;
        }
        return null;
    }

    /// <summary>A plain weave, a band of it in each of the <paramref name="dyes"/>, one over the other.</summary>
    internal static Texture2D Weave(params Color[] dyes)
    {
        var weave = new Texture2D(PictureSize, PictureSize * dyes.Length, TextureFormat.RGBA32, mipChain: true) { name = "RibbonWeave", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point };
        for (int y = 0; y < weave.height; y++)
            for (int x = 0; x < PictureSize; x++)
            {
                float light = RibbonCloth.Weave(x, y % PictureSize, PictureSize);
                Color dye = dyes[y / PictureSize];
                weave.SetPixel(x, y, new Color(dye.r * light, dye.g * light, dye.b * light, 1f));
            }
        weave.Apply(updateMipmaps: true, makeNoLongerReadable: true);
        return weave;
    }
}

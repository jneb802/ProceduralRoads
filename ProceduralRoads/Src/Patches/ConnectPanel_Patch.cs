using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ProceduralRoads;

/// <summary>
/// Docks a compact native-styled Procedural Roads generation status strip, with what this player's road searches do (<see cref="ScoutingStats"/>), beneath Valheim's F2 panel
/// (<see cref="ConnectPanel.m_connectRoot"/>), refreshed at 2 Hz only while F2 is open (zero cost while closed).
/// </summary>
[HarmonyPatch(typeof(ConnectPanel))]
internal static class ConnectPanel_Patch
{
    private const float RefreshIntervalSeconds = 0.5f;

    private static ConnectPanel? s_owner;
    private static GameObject? s_root;
    private static TMP_Text? s_text;
    private static float s_nextRefresh;
    private static bool s_wasVisible;

    internal static void Clear()
    {
        if (s_root != null) UnityEngine.Object.Destroy(s_root);
        s_owner = null;
        s_root = null;
        s_text = null;
        s_nextRefresh = 0f;
        s_wasVisible = false;
    }

    [HarmonyPostfix]
    [HarmonyPatch(nameof(ConnectPanel.Update))]
    private static void Update_Postfix(ConnectPanel __instance)
    {
        if (__instance == null || __instance.m_connectRoot == null) return;
        bool visible = __instance.m_connectRoot.gameObject.activeSelf;
        if (!visible)
        {
            s_wasVisible = false;
            return;
        }

        if (s_root == null || !ReferenceEquals(s_owner, __instance))
            BuildStrip(__instance);
        if (s_text == null) return;

        float now = Time.unscaledTime;
        if (s_wasVisible && now < s_nextRefresh) return;
        s_wasVisible = true;
        s_nextRefresh = now + RefreshIntervalSeconds;

        RoadGenerationStatusSnapshot snap = RoadGenerationStatusSync.GetForF2Panel();
        string formatted = RoadGenerationStatus.FormatF2Panel(snap);
        // What this player's own road searches do and did.
        string scouting = ScoutingStats.Text(PlayerRoadSearchReport.Now(), RoadParallel.PlayerThreads);
        if (scouting.Length > 0) formatted += "\n" + scouting;
        if (!string.Equals(s_text.text, formatted, System.StringComparison.Ordinal))
            s_text.text = formatted;
    }

    private static void BuildStrip(ConnectPanel panel)
    {
        Clear();
        s_owner = panel;

        Transform parent = panel.m_connectRoot;
        TMP_Text? template = panel.m_worldField ?? panel.m_statusField ?? panel.m_fps;

        var root = new GameObject(
            "ProceduralRoads_F2Status",
            typeof(RectTransform),
            typeof(Image),
            typeof(VerticalLayoutGroup),
            typeof(ContentSizeFitter));
        root.transform.SetParent(parent, worldPositionStays: false);

        var rect = (RectTransform)root.transform;
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -6f);
        rect.sizeDelta = new Vector2(0f, 0f);

        Image backing = root.GetComponent<Image>();
        Image? parentBg = parent.GetComponent<Image>() ?? parent.GetComponentInChildren<Image>(includeInactive: true);
        if (parentBg != null && parentBg.sprite != null)
        {
            backing.sprite = parentBg.sprite;
            backing.type = parentBg.type;
            backing.color = new Color(parentBg.color.r, parentBg.color.g, parentBg.color.b, Mathf.Max(0.86f, parentBg.color.a));
        }
        else
        {
            backing.color = new Color(0.04f, 0.04f, 0.06f, 0.86f);
        }
        backing.raycastTarget = false;

        VerticalLayoutGroup layout = root.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(14, 14, 8, 8);
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        ContentSizeFitter fitter = root.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var textObj = new GameObject("StatusText", typeof(RectTransform), typeof(TextMeshProUGUI));
        textObj.transform.SetParent(root.transform, worldPositionStays: false);

        TextMeshProUGUI text = textObj.GetComponent<TextMeshProUGUI>();
        if (template != null)
        {
            text.font = template.font;
            text.fontSharedMaterial = template.fontSharedMaterial;
        }
        text.fontSize = 15f;
        text.color = new Color(0.92f, 0.92f, 0.92f, 1f);
        text.alignment = TextAlignmentOptions.TopLeft;
        text.richText = true;
        text.textWrappingMode = TextWrappingModes.Normal;
        text.raycastTarget = false;

        s_root = root;
        s_text = text;
    }
}

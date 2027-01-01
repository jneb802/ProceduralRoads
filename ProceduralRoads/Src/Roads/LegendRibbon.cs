using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore;

namespace ProceduralRoads;

/// <summary>The little ribbon of the survey panel's legend (<see cref="RouteKinds.Legend"/>), a picture that stands in the text in the text's own colour. The game's fonts have no such sign.</summary>
internal static class LegendRibbon
{
    /// <summary>What stands for the ribbon where its picture cannot be had: a sign the game's fonts have.</summary>
    private const string Plain = "\u25CF";
    /// <summary>The picture is so many points of a text's size high, and reaches so far under the line.</summary>
    private const float PointSize = 54f, Under = 11f;

    private static TMP_SpriteAsset? s_asset;
    private static bool s_tried;

    /// <summary>The ribbon in a text on <paramref name="label"/>.</summary>
    internal static string On(TMP_Text label)
    {
        if (s_asset == null && !s_tried) (s_asset, s_tried) = (Make(), true);
        if (s_asset == null) return Plain;
        if (label.spriteAsset != s_asset) label.spriteAsset = s_asset;
        return "<sprite index=0 tint=1>";
    }

    internal static void Clear()
    {
        s_tried = false;
        if (s_asset == null) return;
        Object.Destroy(s_asset.spriteSheet);
        Object.Destroy(s_asset.material);
        Object.Destroy(s_asset);
        s_asset = null;
    }

    private static TMP_SpriteAsset? Make()
    {
        Shader? shader = TMP_Settings.defaultSpriteAsset != null && TMP_Settings.defaultSpriteAsset.material != null
            ? TMP_Settings.defaultSpriteAsset.material.shader : Shader.Find("TextMeshPro/Sprite");
        if (shader == null || HoeRoadSurveyor.LoadPicture("legend_ribbon", mipChain: true) is not Texture2D picture) return null;
        var made = ScriptableObject.CreateInstance<TMP_SpriteAsset>();
        made.name = "RoadsLegendRibbon";
        made.spriteSheet = picture;
        made.spriteInfoList = new List<TMP_Sprite>();
        made.faceInfo = new FaceInfo { pointSize = PointSize, scale = 1f, ascentLine = picture.height - Under, descentLine = -Under };
        var ribbon = new TMP_SpriteGlyph(0, new GlyphMetrics(picture.width, picture.height, 0f, picture.height - Under, picture.width),
            new GlyphRect(0, 0, picture.width, picture.height), 1f, 0);
        made.spriteGlyphTable.Add(ribbon);
        made.spriteCharacterTable.Add(new TMP_SpriteCharacter(0xFFFE, made, ribbon) { name = "ribbon" });
        // Before it has its material: an asset that has one is taken for one of an older kind, and emptied.
        made.UpdateLookupTables();
        made.material = new Material(shader) { name = made.name, mainTexture = picture };
        return made;
    }
}

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>The colour and the name of each kind of a surveyed route (<see cref="PreviewDotKind"/>), for the ribbons on the rope and the panel's legend. Pure.</summary>
internal static class RouteKinds
{
    /// <summary>The kinds a road is built in, as the legend has them.</summary>
    internal static readonly IReadOnlyList<(PreviewDotKind kind, string name)> Built = new[]
    {
        (PreviewDotKind.Standard, "Road"), (PreviewDotKind.HeavyEarthwork, "Earth"), (PreviewDotKind.Bridge, "Bridge"), (PreviewDotKind.Stair, "Stair"),
    };

    internal static Color ColorOf(PreviewDotKind kind) => kind switch
    {
        PreviewDotKind.HeavyEarthwork => new Color(1.0f, 0.72f, 0.14f, 0.95f),
        PreviewDotKind.Bridge => new Color(0.15f, 0.88f, 1.0f, 0.95f),
        PreviewDotKind.Stair => new Color(0.76f, 0.36f, 1.0f, 0.95f),
        PreviewDotKind.Refused => new Color(1.0f, 0.18f, 0.18f, 1.0f),
        _ => new Color(0.25f, 0.95f, 0.48f, 0.95f),
    };

    /// <summary>The colour of a kind as cloth has it that hung out in all weathers: faded, and gone brown. For the ribbons on the rope and in the legend.</summary>
    internal static Color DyeOf(PreviewDotKind kind) => Color.Lerp(ColorOf(kind), new Color(0.6f, 0.52f, 0.42f, 1f), 0.42f);

    private static (string mark, string text) s_legend = ("", "");

    /// <summary>What the panel has to say which colour is which kind, <paramref name="mark"/> in each one's dye before its name: all on one line.</summary>
    internal static string Legend(string mark)
    {
        if (s_legend.mark != mark)
            s_legend = (mark, $"<nobr><size=88%>{string.Join("  ", Built.Select(k => $"<color={Tag(DyeOf(k.kind))}>{mark}</color> {k.name}"))}</size></nobr>");
        return s_legend.text;
    }

    /// <summary>A colour as a text's tags have it.</summary>
    private static string Tag(Color c)
    {
        static string Part(float share) => Mathf.RoundToInt(share * 255f).ToString("X2");
        return "#" + Part(c.r) + Part(c.g) + Part(c.b);
    }
}

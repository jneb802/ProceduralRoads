using System.Collections.Generic;
using System;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

public static partial class ManualRoadCommands
{
    /// <summary>The point a command is given as its first two words, "&lt;x&gt; &lt;z&gt;", read as every typed coordinate is
    /// (<see cref="ManualRoadDraft.ParsePoint"/>: invariant culture, finite, inside the world), or null where it is given
    /// fewer words (the command then acts where the player stands). False, with the reason printed after
    /// <paramref name="usage"/>, where the two words are no such point.</summary>
    internal static bool TryTypedPoint(Terminal.ConsoleEventArgs args, string usage, out Vector2? point)
    {
        point = null;
        if (args.Length < 3) return true;
        try { point = ManualRoadDraft.ParsePoint(args[1], args[2]); return true; }
        catch (ArgumentException e) { args.Context.AddString($"{usage}: {e.Message}"); return false; }
    }
}

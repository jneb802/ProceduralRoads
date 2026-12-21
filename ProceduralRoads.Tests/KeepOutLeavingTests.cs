using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A set made of another's bodies but a few (StairKeepOut.Without, what StairKeepOut.Leaving keeps for a structure end) holds the
/// other's boxes and index and only what it leaves out, yet meets every walking box where a copy of the rest would, with the same
/// body, the same boxes in order and the same bounds (what a layout's reuse reads, StairKeepOut.ReadBox.Reaches), and so does a
/// set made the same way from such a set.
/// </summary>
public sealed class KeepOutLeavingTests
{
    private static StairKeepOut.Box RandomBox(System.Random rng)
    {
        float a = (float)(rng.NextDouble() * Math.PI * 2);
        float low = (float)(rng.NextDouble() * 10 - 5);
        var kinds = new[] { StructurePieceKind.ViaductPier, StructurePieceKind.Deck, StructurePieceKind.Post };
        return new StairKeepOut.Box(new Vector2((float)(rng.NextDouble() * 80 - 40), (float)(rng.NextDouble() * 80 - 40)),
            new Vector2(Mathf.Cos(a), Mathf.Sin(a)), (float)(0.2 + rng.NextDouble() * 6), (float)(0.2 + rng.NextDouble() * 3),
            low, low + (float)(0.5 + rng.NextDouble() * 8), kinds[rng.Next(kinds.Length)]);
    }

    private static void MeetsAsTheCopy(StairKeepOut copy, StairKeepOut view, System.Random rng)
    {
        Assert.Equal(copy.Boxes.ToArray(), view.Boxes.ToArray());
        for (int n = 0; n < 4000; n++)
        {
            var walk = new StairClearance(new Vector3((float)(rng.NextDouble() * 100 - 50), (float)(rng.NextDouble() * 14 - 7), (float)(rng.NextDouble() * 100 - 50)),
                new Vector3((float)(0.3 + rng.NextDouble() * 2), (float)(0.2 + rng.NextDouble()), (float)(0.3 + rng.NextDouble() * 2)),
                (float)(rng.NextDouble() * 360), 0f);
            Vector2? want = copy.MetAt(walk, out StructurePieceKind wantKind, out StairKeepOut.Source wantFrom);
            Vector2? got = view.MetAt(walk, out StructurePieceKind gotKind, out StairKeepOut.Source gotFrom);
            Assert.Equal(want, got);
            if (want != null) { Assert.Equal(wantKind, gotKind); Assert.Equal(wantFrom, gotFrom); }
            float x = (float)(rng.NextDouble() * 120 - 60), z = (float)(rng.NextDouble() * 120 - 60), r = (float)(rng.NextDouble() * 6);
            var read = new StairKeepOut.ReadBox { X0 = x - r, X1 = x + r, Z0 = z - r, Z1 = z + r };
            Assert.Equal(read.Reaches(copy), read.Reaches(view));
        }
    }

    [Fact]
    public void ASetOfAnothersBodiesButAFewMeetsAsACopyOfTheRest()
    {
        var rng = new System.Random(20261207);
        for (int round = 0; round < 12; round++)
        {
            var boxes = Enumerable.Range(0, 20 + rng.Next(200)).Select(_ => RandomBox(rng)).ToList();
            var model = new StairKeepOut(boxes);
            var dropped = Enumerable.Range(0, boxes.Count).Where(_ => rng.Next(round % 3 == 0 ? 2 : 8) == 0).ToList();
            StairKeepOut? view = StairKeepOut.Without(model, dropped);
            var kept = boxes.Where((_, i) => !dropped.Contains(i)).ToList();
            if (kept.Count == 0) { Assert.Null(view); continue; }
            Assert.NotNull(view);
            MeetsAsTheCopy(new StairKeepOut(kept), view!, rng);
            // Again from the set itself: what it leaves out stays out, numbered as the model's boxes.
            var more = Enumerable.Range(0, boxes.Count).Where(i => dropped.Contains(i) || rng.Next(6) == 0).ToList();
            StairKeepOut? again = StairKeepOut.Without(view!, more);
            var keptAgain = boxes.Where((_, i) => !more.Contains(i)).ToList();
            if (keptAgain.Count == 0) { Assert.Null(again); continue; }
            MeetsAsTheCopy(new StairKeepOut(keptAgain), again!, rng);
        }
    }

    [Fact]
    public void ASetLeavingOutEveryBoxIsNone()
    {
        var rng = new System.Random(3);
        var boxes = Enumerable.Range(0, 30).Select(_ => RandomBox(rng)).ToList();
        Assert.Null(StairKeepOut.Without(new StairKeepOut(boxes), Enumerable.Range(0, 30).ToList()));
    }
}

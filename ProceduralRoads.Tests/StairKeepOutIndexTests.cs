using System;
using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// StairKeepOut's cell index (packed: sorted cell keys, each cell's boxes in the boxes' order) is an index only: a walking box
/// meets a body among many boxes exactly where it meets one of them read alone (and one of those it meets), wherever
/// the boxes lie (both signs of x and z, boxes spanning many cells, turned and overlapping).
/// </summary>
public sealed class StairKeepOutIndexTests
{
    [Fact]
    public void ManyBoxes_MeetABody_WhereOneReadAloneMeets()
    {
        var rng = new System.Random(20261207);
        float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        var boxes = new List<StairKeepOut.Box>();
        for (int i = 0; i < 60; i++)
        {
            float yaw = R(0f, 360f) * Mathf.Deg2Rad;
            float low = R(-5f, 20f);
            boxes.Add(new StairKeepOut.Box(new Vector2(R(-60f, 60f), R(-60f, 60f)), new Vector2(Mathf.Cos(yaw), Mathf.Sin(yaw)),
                R(0.5f, i % 7 == 0 ? 40f : 6f), R(0.5f, 4f), low, low + R(1f, 15f), i % 2 == 0 ? StructurePieceKind.ViaductPier : StructurePieceKind.ViaductDeck));
        }
        var set = new StairKeepOut(boxes);
        var alone = boxes.ConvertAll(b => new StairKeepOut(new[] { b }));
        int met = 0, walks = 0;
        for (int n = 0; n < 4000; n++)
        {
            float heading = R(0f, 360f);
            var walk = new StairClearance(new Vector3(R(-75f, 75f), R(-5f, 30f), R(-75f, 75f)), new Vector3(R(0.5f, 2f), R(0.2f, 1f), R(0.5f, 2f)), heading, 0f);
            var meeting = new List<(Vector2 at, StructurePieceKind kind)>();
            for (int i = 0; i < boxes.Count; i++)
                if (alone[i].MetAt(walk, out StructurePieceKind k) is Vector2 at) meeting.Add((at, k));
            Vector2? got = set.MetAt(walk, out StructurePieceKind kind);
            Assert.True(got == null ? meeting.Count == 0 : meeting.Contains((got.Value, kind)), $"walk {n}: {got} {kind}, {meeting.Count} box(es) meet it alone");
            walks++;
            if (got != null) met++;
        }
        Assert.True(met > 100 && met < walks - 100, $"{met} of {walks} walks met a body: the case is not set");
    }

    [Fact]
    public void NoBoxes_MeetNothing()
    {
        var walk = new StairClearance(new Vector3(0f, 0f, 0f), new Vector3(1f, 1f, 1f), 0f, 0f);
        Assert.Null(StairKeepOut.None.MetAt(walk, out _));
    }

    [Fact]
    public void LazyIndex_PreservesOrderAcross16And17ThresholdAndDroppedViews()
    {
        // Overlapping boxes at the same cell verify first-box-order parity across direct scan (16) and lazy indexed scan (17+),
        // as well as dropped views sharing the owner's lazy index.
        var boxes = new List<StairKeepOut.Box>();
        for (int i = 0; i < 20; i++)
            boxes.Add(new StairKeepOut.Box(new Vector2(i * 0.1f, 0f), new Vector2(1f, 0f), 2f, 2f, 0f, 10f,
                i % 2 == 0 ? StructurePieceKind.ViaductPier : StructurePieceKind.ViaductDeck));
        var set16 = new StairKeepOut(boxes.GetRange(0, 16));
        var set20 = new StairKeepOut(boxes);
        var dropped = StairKeepOut.Without(set20, new[] { 0, 1 })!;
        var walk = new StairClearance(new Vector3(0.5f, 5f, 0f), new Vector3(1f, 1f, 1f), 0f, 4f);

        Assert.Equal(boxes[0].Centre, set16.MetAt(walk, out StructurePieceKind k16));
        Assert.Equal(boxes[0].Kind, k16);
        Assert.Equal(boxes[0].Centre, set20.MetAt(walk, out StructurePieceKind k20));
        Assert.Equal(boxes[0].Kind, k20);
        Assert.Equal(boxes[2].Centre, dropped.MetAt(walk, out StructurePieceKind kd));
        Assert.Equal(boxes[2].Kind, kd);
    }
}

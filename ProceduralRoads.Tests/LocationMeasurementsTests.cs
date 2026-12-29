using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ProceduralRoads.Tests;

public sealed class LocationMeasurementsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
    private string Plugins => Path.Combine(root, "plugins");
    private string Config => Path.Combine(root, "config");
    private string Snapshot => Directory.GetFiles(root, "*.bin").Single();

    public LocationMeasurementsTests()
    {
        Directory.CreateDirectory(Plugins);
        Directory.CreateDirectory(Config);
    }

    public void Dispose() => Directory.Delete(root, true);

    private LocationMeasurements Open(long world = 1, string asset = "v1") =>
        new(root, world, new[] { "game", asset }, Plugins, Config);

    private static void Save(LocationMeasurements cache, float radius = 13f) =>
        cache.Save(new[] { "Hall" }, new Dictionary<string, float> { ["Hall"] = radius },
            new Dictionary<string, IReadOnlyList<LevelOp>> { ["Hall"] = new[] { new LevelOp(-1, 2, 3, 4, true, 5, 6, 7) } });

    [Fact]
    public void MissingThenCompleteThenReplaced()
    {
        Assert.Null(Open().Read());
        Save(Open());
        var hall = Open().Read()!["Hall"];
        Assert.Equal(13f, hall.Radius);
        Assert.Equal(new LevelOp(-1, 2, 3, 4, true, 5, 6, 7), Assert.Single(hall.Ops));
        Save(Open(), 21);
        Assert.Equal(21f, Open().Read()!["Hall"].Radius);
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public void CorruptTruncatedAndOldFilesMiss()
    {
        Save(Open());
        byte[] data = File.ReadAllBytes(Snapshot);
        data[data.Length - 1] ^= 1;
        File.WriteAllBytes(Snapshot, data);
        Assert.Null(Open().Read());
        File.WriteAllBytes(Snapshot, data.Take(12).ToArray());
        Assert.Null(Open().Read());
        File.WriteAllText(Snapshot, new string('0', 256));
        Assert.Null(Open().Read());
    }

    [Fact]
    public void NewLocationModOrSettingsInvalidate()
    {
        Save(Open());
        Assert.Null(Open(asset: "v2").Read());
        Assert.Null(new LocationMeasurements(root, 1, new[] { "game", "v1", "mod" }, Plugins, Config).Read());
        File.WriteAllText(Path.Combine(Plugins, "extra.dll"), "new");
        Assert.Null(Open().Read());
        Save(Open());
        File.WriteAllText(Path.Combine(Config, "locations.yml"), "changed");
        Assert.Null(Open().Read());
    }

    [Fact]
    public void IgnoreGeneratedCommentsButKeepValues()
    {
        string file = Path.Combine(Config, "roads.cfg");
        File.WriteAllText(file, "# Default value: random1\nID = saved#1");
        Save(Open());
        File.WriteAllText(file, "# Default value: random2\nID = saved#1");
        Assert.NotNull(Open().Read());
        File.WriteAllText(file, "# Default value: random2\nID = saved#2");
        Assert.Null(Open().Read());
    }

    [Fact]
    public void SameNameSizeAndTimeButDifferentBundleMisses()
    {
        string file = Path.Combine(Plugins, "hall");
        File.WriteAllText(file, "old");
        DateTime stamp = File.GetLastWriteTimeUtc(file);
        Save(Open());
        File.WriteAllText(file, "new");
        File.SetLastWriteTimeUtc(file, stamp);
        Assert.Null(Open().Read());
    }

    [Fact]
    public void TwoWorldsKeepIndependentMeasurements()
    {
        Save(Open(1));
        Assert.Null(Open(2).Read());
        Save(Open(2), 20);
        Assert.Equal(13f, Open(1).Read()!["Hall"].Radius);
        Assert.Equal(20f, Open(2).Read()!["Hall"].Radius);
    }
}

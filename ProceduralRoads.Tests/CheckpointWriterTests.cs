using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Pins a staged run's checkpoints on the disk: the store keeps each island's newest checkpoint and the
/// one before it, so a stop before or after a file is put in place, or a file changed since, reads a whole one; the writer
/// stalls on a disk that refuses (the island waits, the queue starts none) until a save tries again, and a drain ends the wait;
/// one commit permit over every island; islands written in either order leave the same files.
/// </summary>
public class CheckpointWriterTests : IDisposable
{
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "roads-ckpt-" + Guid.NewGuid().ToString("N"));
    private static readonly CheckpointStore.Stamp Run = new(7, 11, 13, CheckpointStore.ThisBuild);
    private const long Attempt = 1;

    public void Dispose()
    {
        CheckpointStore.StepForTests = null;
        CheckpointStore.ListingForTests = null;
        CheckpointWriter.SaidForTests = null;
        CheckpointWriter.Close();
        CrossIslandReads.EndStaging();
        RoadNetworkGenerator.Reset();
        try { Directory.Delete(m_root, recursive: true); } catch (IOException) { }
    }

    private static CheckpointStore.Kept Kept(int tag, int number) =>
        new(tag, number, new byte[] { (byte)tag, (byte)number, 1 }, Enumerable.Range(0, 40 + number).Select(i => (byte)(i * tag)).ToArray());

    private static void Same(CheckpointStore.Kept expected, CheckpointStore.Kept? read)
    {
        Assert.NotNull(read);
        Assert.Equal(expected.Tag, read!.Tag);
        Assert.Equal(expected.Number, read.Number);
        Assert.Equal(expected.Route, read.Route);
        Assert.Equal(expected.Image, read.Image);
    }

    [Fact]
    public void AStopBeforeTheReplaceReadsTheCheckpointBeforeItAndOneAfterReadsTheNewOne()
    {
        var store = new CheckpointStore(m_root, Run);
        Assert.Null(store.Read(3, out var none));
        Assert.Empty(none);
        Assert.True(store.Write(Kept(3, 1), Attempt));
        Assert.True(store.Write(Kept(3, 2), Attempt));
        Same(Kept(3, 2), store.Read(3, out _));

        // Killed with the new file on the disk, not yet in place: the one before it is read, the file being written never.
        CheckpointStore.StepForTests = (step, kept) => { if (step == "flushed") throw new IOException("killed"); };
        Assert.Throws<IOException>(() => store.Write(Kept(3, 3), Attempt));
        Assert.True(File.Exists(Path.Combine(m_root, "island-3.ckpt.tmp")));
        Same(Kept(3, 2), store.Read(3, out var refused));
        Assert.Empty(refused);

        // Killed once it is in place, before anything acknowledged it: the new one is read.
        CheckpointStore.StepForTests = (step, kept) => { if (step == "replaced") throw new IOException("killed"); };
        Assert.Throws<IOException>(() => store.Write(Kept(3, 3), Attempt));
        CheckpointStore.StepForTests = null;
        Same(Kept(3, 3), store.Read(3, out refused));
        Assert.Empty(refused);

        // The newest changed on the disk: refused, said, and the previous read.
        string newest = Path.Combine(m_root, "island-3.ckpt");
        byte[] bytes = File.ReadAllBytes(newest);
        bytes[bytes.Length / 2] ^= 0x10;
        File.WriteAllBytes(newest, bytes);
        Same(Kept(3, 2), store.Read(3, out refused));
        Assert.Single(refused);

        // Another run's store (another world or settings) reads none of them, and says why: not "no checkpoint".
        Assert.Null(new CheckpointStore(m_root, Run with { RulesHash = 14 }).Read(3, out refused));
        Assert.Equal(3, refused.Count);
        // Another island's are not this one's.
        Assert.Null(store.Read(4, out refused));
        Assert.Empty(refused);
        // Cut short, or with bytes past its end: refused, the previous read.
        byte[] previous = File.ReadAllBytes(Path.Combine(m_root, "island-3.ckpt.prev"));
        foreach (byte[] torn in new[] { previous.Take(30).ToArray(), previous.Concat(new byte[] { 0 }).ToArray() })
        {
            File.WriteAllBytes(newest, torn);
            Same(Kept(3, 2), store.Read(3, out refused));
            Assert.Single(refused);
        }
    }

    /// <summary>A round's pricing is one checkpoint: written again as it goes and once more when all is priced, and in a new session built
    /// on from it, each time in the newest's place, the ones before it as they are.</summary>
    [Fact]
    public void ARoundsPricingIsOneCheckpointWrittenAgainAsItGoes()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(3);
        var store = new CheckpointStore(m_root, Run);
        CheckpointWriter.Open(store, loaded: null);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        static RoadNetworkGenerator.IslandRoute.Round Round(bool connected) =>
            new(new List<RoadConnectionPlanner.Location> { new("a", default, 1f) }, 1, replacement: false) { Connected = connected };
        RoadNetworkGenerator.IslandRoute route = new() { Planning = Round(connected: false) };
        var numbers = new List<int>();
        CheckpointStore.StepForTests = (step, kept) => { if (step == "replaced") lock (numbers) numbers.Add(kept.Number); };
        void Write(RoadNetworkGenerator.IslandRoute of, int after, int count)
        {
            using (CheckpointWriter.Island(3, Attempt, CancellationToken.None, after))
                for (int i = 0; i < count; i++) { of.Target++; RoadNetworkGenerator.RouteCheckpoint!(of); }
        }
        Write(route, 0, 3);
        Assert.False(File.Exists(Path.Combine(m_root, "island-3.ckpt.prev")));
        CheckpointStore.Kept kept = store.Read(3, out _)!;
        // Built on from: priced further, then all priced, then two steps.
        RoadNetworkGenerator.IslandRoute resumed = RoadNetworkGenerator.IslandRoute.Decode(kept.Route);
        Assert.Equal(3, resumed.Target);
        using (CheckpointWriter.Island(3, Attempt, CancellationToken.None, kept.Number))
        {
            RoadNetworkGenerator.RouteCheckpoint!(resumed);
            resumed.Planning = Round(connected: true);
            for (int i = 0; i < 3; i++) { resumed.Target++; RoadNetworkGenerator.RouteCheckpoint!(resumed); }
        }
        Assert.Equal(new[] { 1, 1, 1, 1, 1, 2, 3 }, numbers);
        Assert.Equal(4, RoadNetworkGenerator.IslandRoute.Decode(store.Read(3, out _, null, _ => false, out _, out _)!.Route).Target - 2);
        Assert.Equal(3, Directory.GetFiles(m_root, "island-3.*").Length);
    }

    /// <summary>The newest checkpoint cannot be read, or is gone: the island builds on from the one before it, that one its newest from then on, and
    /// the ones it writes after are kept each under its own number, none that reads whole deleted before its turn.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnIslandBuiltOnPastADamagedCheckpointKeepsEachUnderItsOwnNumber(bool gone)
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(3);
        var store = new CheckpointStore(m_root, Run);
        CheckpointWriter.Open(store, loaded: null);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        var route = new RoadNetworkGenerator.IslandRoute
        {
            Planning = new(new List<RoadConnectionPlanner.Location> { new("a", default, 1f) }, 1, replacement: false) { Connected = true },
        };
        void Write(long attempt, int after, int count)
        {
            using (CheckpointWriter.Island(3, attempt, CancellationToken.None, after))
                for (int i = 0; i < count; i++) RoadNetworkGenerator.RouteCheckpoint!(route);
        }
        Write(1, 0, 5);
        CheckpointWriter.KeepForResume(3, 1);
        var said = new List<string>();
        CheckpointWriter.SaidForTests = said.Add;
        string newest = Path.Combine(m_root, "island-3.ckpt");
        if (gone) File.Delete(newest);
        else File.WriteAllBytes(newest, File.ReadAllBytes(newest).Take(30).ToArray());

        CheckpointStore.Kept from = CheckpointWriter.BuildsOn(3)!;
        Assert.Equal(4, from.Number);
        Assert.Contains(gone ? "checkpoint (4): the newest is not on the disk" : "checkpoint (4): the newest cannot be read", Assert.Single(said));
        Same(from, store.Read(3, out var refused));
        Assert.Empty(refused);
        Write(2, from.Number, 2);
        // Each file read alone, as an island's newest.
        var held = new Dictionary<string, int>();
        foreach (string file in Directory.GetFiles(m_root, "island-3.*"))
        {
            string alone = Path.Combine(m_root, "alone", Path.GetFileName(file));
            Directory.CreateDirectory(alone);
            File.Copy(file, Path.Combine(alone, "island-3.ckpt"));
            held[Path.GetFileName(file)] = new CheckpointStore(alone, Run).Read(3, out _)?.Number ?? 0;
        }
        Assert.Equal(6, held["island-3.ckpt"]);
        Assert.Equal(5, held["island-3.ckpt.prev"]);
        Assert.Equal(4, held["island-3.ckpt.4"]);
        foreach (var file in held.Where(f => int.TryParse(f.Key.Substring("island-3.ckpt.".Length > f.Key.Length ? f.Key.Length : "island-3.ckpt.".Length), out _)))
            Assert.Equal(file.Key, "island-3.ckpt." + file.Value);
    }

    /// <summary>With the newest gone and the one before it damaged, what is said names each as it is.</summary>
    [Fact]
    public void AMissingNewestIsNotBlamedForAnOlderOnesDamage()
    {
        var store = new CheckpointStore(m_root, Run);
        CheckpointWriter.Open(store, loaded: null);
        ThreeCheckpoints();
        CheckpointWriter.KeepForResume(3, 1);
        File.Delete(Path.Combine(m_root, "island-3.ckpt"));
        File.WriteAllBytes(Path.Combine(m_root, "island-3.ckpt.prev"), new byte[] { 1, 2, 3 });
        var said = new List<string>();
        CheckpointWriter.SaidForTests = said.Add;
        Assert.Equal(1, CheckpointWriter.BuildsOn(3)!.Number);
        string line = Assert.Single(said);
        Assert.Contains("the newest is not on the disk", line);
        Assert.Contains("island-3.ckpt.prev: ", line);
    }

    /// <summary>The older checkpoints are listed only where the newest and the one before it do not answer: a listing the disk refuses
    /// costs an island neither of those, and is said as a refusal where they are damaged.</summary>
    [Fact]
    public void AListingTheDiskRefusesCostsNoCheckpointThatNeedsNone()
    {
        var store = new CheckpointStore(m_root, Run);
        for (int n = 1; n <= 3; n++) Assert.True(store.Write(Kept(3, n), Attempt));
        CheckpointStore.ListingForTests = () => throw new IOException("listing refused");
        Same(Kept(3, 3), store.Read(3, out var refused));
        Assert.Empty(refused);
        File.WriteAllBytes(Path.Combine(m_root, "island-3.ckpt"), new byte[] { 1, 2, 3 });
        Same(Kept(3, 2), store.Read(3, out refused));
        Assert.Single(refused);
        File.WriteAllBytes(Path.Combine(m_root, "island-3.ckpt.prev"), new byte[] { 1, 2, 3 });
        Assert.Null(store.Read(3, out refused));
        Assert.Equal(3, refused.Count);
        Assert.Contains("listing refused", refused[2]);
        CheckpointStore.ListingForTests = null;
        Same(Kept(3, 1), store.Read(3, out refused));
    }

    /// <summary>Where the disk refuses to list the older checkpoints, a checkpoint is still written once and an island still goes
    /// back to the one it kept: no other is filed in its place.</summary>
    [Fact]
    public void AListingTheDiskRefusesLosesNoCheckpointWrittenOrGoneBackTo()
    {
        var store = new CheckpointStore(m_root, Run);
        for (int n = 1; n <= 4; n++) Assert.True(store.Write(Kept(3, n), Attempt));
        CheckpointStore.ListingForTests = () => throw new IOException("listing refused");
        Assert.True(store.Write(Kept(3, 5), Attempt));
        File.WriteAllBytes(Path.Combine(m_root, "island-3.ckpt"), new byte[] { 1, 2, 3 });
        Same(Kept(3, 4), store.Read(3, out _));
        store.GoBack(3, 4);
        Assert.True(store.Write(Kept(3, 5), Attempt));
        CheckpointStore.ListingForTests = null;
        foreach (int kept in new[] { 5, 4, 3 })
        {
            Same(Kept(3, kept), store.Read(3, out _));
            File.Delete(Path.Combine(m_root, kept == 5 ? "island-3.ckpt" : "island-3.ckpt.prev"));
        }
    }

    /// <summary>A later checkpoint the disk would not delete as an island went back goes with the next one written.</summary>
    [Fact]
    public void ALaterCheckpointLeftAsAnIslandWentBackGoesWithTheNextWritten()
    {
        var store = new CheckpointStore(m_root, Run);
        for (int n = 1; n <= 6; n++) Assert.True(store.Write(Kept(3, n), Attempt));
        string left = Path.Combine(m_root, "island-3.ckpt.4");
        Assert.True(File.Exists(left));
        CheckpointStore.ListingForTests = () => throw new IOException("listing refused");
        store.GoBack(3, 2);
        CheckpointStore.ListingForTests = null;
        Assert.True(File.Exists(left));
        Same(Kept(3, 2), store.Read(3, out _));
        Assert.True(store.Write(Kept(3, 3), Attempt));
        Assert.False(File.Exists(left));
        Same(Kept(3, 3), store.Read(3, out _));
    }

    /// <summary>An island with only an older checkpoint left on the disk is built on from it; where the disk refuses to list them, it
    /// may have one, and nothing is thrown.</summary>
    [Fact]
    public void AnIslandWithOnlyAnOlderCheckpointIsBuiltOnFromIt()
    {
        var store = new CheckpointStore(m_root, Run);
        CheckpointWriter.Open(store, loaded: null);
        Assert.False(store.HasCheckpoint(3));
        ThreeCheckpoints();
        File.Delete(Path.Combine(m_root, "island-3.ckpt"));
        File.Delete(Path.Combine(m_root, "island-3.ckpt.prev"));
        Assert.True(store.HasCheckpoint(3));
        CheckpointStore.ListingForTests = () => throw new IOException("listing refused");
        Assert.True(store.HasCheckpoint(3));
        CheckpointStore.ListingForTests = null;
        CheckpointWriter.KeepForResume(3, 1);
        Assert.Equal(1, CheckpointWriter.BuildsOn(3)!.Number);
    }

    /// <summary>With the newest damaged and the one before it through land explored since, what is said names both.</summary>
    [Fact]
    public void ADamagedNewestIsSaidWhereAnIslandGoesBackForLandExplored()
    {
        var store = new CheckpointStore(m_root, Run);
        CheckpointWriter.Open(store, loaded: null);
        var explored = new Vector2s(5, 5);
        ThreeCheckpoints(number => number == 1 ? Array.Empty<Vector2s>() : new[] { explored });
        CheckpointWriter.KeepForResume(3, 1);
        File.WriteAllBytes(Path.Combine(m_root, "island-3.ckpt"), new byte[] { 1, 2, 3 });
        var said = new List<string>();
        CheckpointWriter.SaidForTests = said.Add;
        using (NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { explored }, 0f)) Assert.Equal(1, CheckpointWriter.BuildsOn(3)!.Number);
        string line = Assert.Single(said);
        Assert.Contains("ran through land explored since", line);
        Assert.Contains("island-3.ckpt: ", line);
    }

    /// <summary>Island 3's first attempt with three checkpoints on the disk, each with its zones (<paramref name="zones"/>, by number).</summary>
    private static void ThreeCheckpoints(Func<int, IReadOnlyList<Vector2s>>? zones = null)
    {
        Assert.Null(CheckpointWriter.BuildsOn(3));
        CrossIslandReads.Hide(3);
        var route = new RoadNetworkGenerator.IslandRoute
        {
            Planning = new(new List<RoadConnectionPlanner.Location> { new("a", default, 1f) }, 1, replacement: false) { Connected = true },
        };
        int number = 0;
        using (CheckpointWriter.Island(3, 1, CancellationToken.None, 0, zones == null ? null : () => zones(number)))
            for (number = 1; number <= 3; number++) RoadNetworkGenerator.RouteCheckpoint!(route);
    }

    /// <summary>The older checkpoints an island keeps are sparser the older, its first always among them, so it goes back
    /// (CheckpointWriter.BuildsOn) to the last one before its first road through a zone explored since, never more than twice as far
    /// back from its newest as it must, or to its first; the later ones go, and its next checkpoints are written on from there.</summary>
    [Fact]
    public void AnIslandGoesBackToItsLastCheckpointWithoutARoadThroughLandExplored()
    {
        const int Last = 40;
        Vector2s Of(int number) => new(number, 0);
        CheckpointStore.Kept Through(int number, params Vector2s[] zones) => Kept(3, number) with { Zones = zones };
        CheckpointStore Written(string dir)
        {
            var store = new CheckpointStore(Path.Combine(m_root, dir), Run);
            for (int n = 1; n <= Last; n++) Assert.True(store.Write(Through(n, Enumerable.Range(2, n - 1).Select(Of).ToArray()), Attempt));
            return store;
        }
        CheckpointStore all = Written("all");
        Assert.InRange(Directory.GetFiles(all.Directory).Length, 3, 14);
        for (int first = 2; first <= Last; first++)
        {
            CheckpointStore.Kept kept = all.Read(3, out _, null, z => z == Of(first), out int passed, out _)!;
            Assert.True(kept.Number < first && passed > 0, $"road {first} explored: {kept.Number}");
            Assert.True(kept.Number == 1 || Last - kept.Number <= 2 * (Last - first + 1) + 1, $"road {first} explored: back at {kept.Number}");
        }

        foreach (int first in new[] { 2, 21, 39, 40 })
        {
            CheckpointStore store = Written("road" + first);
            int back = store.Read(3, out _, null, z => z == Of(first), out _, out _)!.Number;
            store.GoBack(3, back);
            Assert.Equal(back, store.Read(3, out _)!.Number);
            for (int n = back + 1; n <= back + 6; n++) Assert.True(store.Write(Through(n), Attempt));
            Assert.Equal(back + 6, store.Read(3, out var refused)!.Number);
            Assert.Empty(refused);
            store.Forget(3, Attempt);
            Assert.Empty(Directory.GetFiles(store.Directory));
        }
    }

    [Fact]
    public void IslandsWrittenInEitherOrderLeaveTheSameFiles()
    {
        Dictionary<string, byte[]> Written(string dir, params (int tag, int number)[] order)
        {
            var store = new CheckpointStore(Path.Combine(m_root, dir), Run);
            foreach (var (tag, number) in order) Assert.True(store.Write(Kept(tag, number), Attempt));
            return Directory.GetFiles(Path.Combine(m_root, dir)).ToDictionary(f => Path.GetFileName(f)!, File.ReadAllBytes);
        }
        var one = Written("a", (1, 1), (2, 1), (1, 2), (2, 2));
        var two = Written("b", (2, 1), (2, 2), (1, 1), (1, 2));
        Assert.Equal(one.Keys.OrderBy(k => k), two.Keys.OrderBy(k => k));
        foreach (var file in one) Assert.Equal(file.Value, two[file.Key]);
    }

    /// <summary>Island <paramref name="tag"/> hidden with nothing written, and its checkpoint asked on its own thread as its
    /// routing asks it (RoadNetworkGenerator.RouteCheckpoint), with <paramref name="stop"/>; <paramref name="storing"/> first runs
    /// on that thread (a road beginning to be stored, CheckpointWriter.BeforeStoring), then <paramref name="stored"/>.</summary>
    private static Beside Checkpointing(int tag, CancellationToken stop, long attempt = Attempt, Action? storing = null, Action? stored = null, ManualResetEventSlim? go = null, Action? gone = null) =>
        new(() =>
        {
            using (CheckpointWriter.Island(tag, attempt, stop))
            {
                storing?.Invoke();
                stored?.Invoke();
                go?.Wait(stop);
                RoadNetworkGenerator.RouteCheckpoint!(new RoadNetworkGenerator.IslandRoute());
                gone?.Invoke();
            }
        });

    [Fact]
    public async Task ADiskThatRefusesStallsTheIslandUntilASaveTriesAgainAndADrainEndsTheWait()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(5);
        var store = new CheckpointStore(m_root, Run);
        CheckpointWriter.Open(store, loaded: null);
        bool full = true;
        var order = new System.Collections.Concurrent.ConcurrentQueue<string>();
        CheckpointStore.StepForTests = (step, kept) =>
        {
            if (full && step == "flushed") { order.Enqueue("refused"); throw new IOException("no space left on the disk"); }
            if (step == "replaced") order.Enqueue("on the disk");
        };

        Task island = Checkpointing(5, CancellationToken.None, gone: () => order.Enqueue("went on")).Work;
        Hang.Until(() => CheckpointWriter.Stalled != null, "the writer did not stall");
        Assert.Contains("no space", CheckpointWriter.Stalled);
        Assert.False(island.IsCompleted, "the island went on past a checkpoint the disk refused");
        // A save tries again while the disk still refuses: still stalled.
        CheckpointWriter.Retry();
        Hang.Until(() => order.Count(o => o == "refused") == 2, "the writer did not try again");
        full = false;
        Hang.Until(() => island.IsCompleted, "the island did not go on once the disk took its checkpoint", CheckpointWriter.Retry);
        await island;
        Assert.Equal(new[] { "refused", "refused", "on the disk", "went on" }, order);
        Assert.Null(CheckpointWriter.Stalled);
        Assert.Equal(1, store.Read(5, out _)!.Number);

        // Stalled again, the island's drain (its stop) ends its wait at once; the writer closes without writing it.
        full = true;
        using var stop = new CancellationTokenSource();
        Task drained = Checkpointing(5, stop.Token).Work;
        Hang.Until(() => CheckpointWriter.Stalled != null, "the writer did not stall");
        stop.Cancel();
        await Hang.Ended(drained, "the drain did not end the island's wait");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => drained);
        CheckpointWriter.Close();
        Assert.Equal(1, store.Read(5, out _)!.Number);
    }

    [Fact]
    public async Task ARoadStoredOnOneIslandHoldsEveryOtherIslandsStoringUntilItsCheckpointIsOnTheDisk()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(1);
        CrossIslandReads.Hide(2);
        CheckpointWriter.Open(new CheckpointStore(m_root, Run), loaded: null);
        using var go = new ManualResetEventSlim(false);
        using var firstStored = new ManualResetEventSlim(false);
        var order = new System.Collections.Concurrent.ConcurrentQueue<string>();
        CheckpointStore.StepForTests = (step, kept) => { if (step == "replaced") order.Enqueue($"island {kept.Tag} on the disk"); };
        Beside first = Checkpointing(1, CancellationToken.None, storing: CheckpointWriter.BeforeStoring, stored: () => { order.Enqueue("island 1 stored"); firstStored.Set(); }, go: go);
        Hang.For(firstStored, "the first island stored nothing");
        Beside second = Checkpointing(2, CancellationToken.None, storing: CheckpointWriter.BeforeStoring, stored: () => order.Enqueue("island 2 stored"));
        // The second island's road waits for the permit while the first's is not in a checkpoint.
        second.WaitsOrEnds("the second island neither waited nor ended");
        go.Set();
        await Hang.Ends(first.Work, "the first island did not go on");
        await Hang.Ends(second.Work, "the permit was not let go once the first island's checkpoint was on the disk");
        Assert.Equal(new[] { "island 1 stored", "island 1 on the disk", "island 2 stored", "island 2 on the disk" }, order);
    }

    /// <summary>Every background attempt (StagedIslands.Start) is built with checkpoints while a store is open, on its own thread,
    /// and without where none is.</summary>
    [Fact]
    public async Task ABackgroundIslandIsBuiltWithCheckpointsWhileAStoreIsOpen()
    {
        int workers = RoadParallel.Configured;
        async Task<bool> Asked(int tag)
        {
            bool asked = false;
            var attempt = StagedIslands.Start(tag, _ => false, _ => false, _ => asked = RoadNetworkGenerator.RouteCheckpoint != null);
            await Hang.Ends(attempt.Work, "the island did not end");
            StagedIslands.Shown(attempt);
            return asked;
        }
        try
        {
            Assert.False(await Asked(8));
            CheckpointWriter.Open(new CheckpointStore(m_root, Run), loaded: null);
            Assert.True(await Asked(9));
        }
        finally { StagedIslands.Drain(); CrossIslandReads.EndStaging(); RoadParallel.EndBudget(); RoadParallel.Configured = workers; }
    }

    [Fact]
    public void WithNoStoreOpenAnIslandIsBuiltWithoutCheckpoints()
    {
        Assert.Null(CheckpointWriter.Store);
        using (CheckpointWriter.Island(3, Attempt, CancellationToken.None))
        {
            Assert.Null(RoadNetworkGenerator.RouteCheckpoint);
            CheckpointWriter.BeforeStoring();
        }
        // No world loaded and no root: no store for a run.
        Assert.Null(CheckpointStore.ForRun(RoadRules.Plain));
    }

    private Dictionary<string, byte[]> Files(string directory) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory).ToDictionary(f => Path.GetFileName(f)!, File.ReadAllBytes) : new Dictionary<string, byte[]>();

    [Fact]
    public void AWriteOfAnAttemptLetGoOfIsRefusedItsFilesGoneAndTheIslandsNextAttemptWrites()
    {
        var store = new CheckpointStore(m_root, Run);
        Assert.True(store.Write(Kept(3, 1), attempt: 1));
        Assert.True(store.Write(Kept(3, 2), attempt: 1));
        // Let go of (its drain) with its next checkpoint on the disk, not yet in place: refused, nothing of the attempt left.
        CheckpointStore.StepForTests = (step, kept) => { if (step == "flushed") store.Forget(3, upTo: 1); };
        Assert.False(store.Write(Kept(3, 3), attempt: 1));
        CheckpointStore.StepForTests = null;
        Assert.Empty(Files(m_root));
        Assert.Null(store.Read(3, out var refused));
        Assert.Empty(refused);
        // One of its handed over before the drain is refused before it touches the disk.
        CheckpointStore.StepForTests = (step, kept) => throw new InvalidOperationException("a write let go of reached the disk");
        Assert.False(store.Write(Kept(3, 4), attempt: 1));
        CheckpointStore.StepForTests = null;
        Assert.Empty(Files(m_root));
        // The island's next attempt writes; another island is not let go of with it; forgetting an island with no files is nothing.
        Assert.True(store.Write(Kept(3, 1), attempt: 2));
        Assert.True(store.Write(Kept(4, 1), attempt: 1));
        store.Forget(5, upTo: 9);
        Same(Kept(3, 1), store.Read(3, out _));
        Same(Kept(4, 1), store.Read(4, out _));
    }

    [Fact]
    public async Task AnIslandLetGoOfWhileItsCheckpointIsWrittenLeavesNothingAndAnotherIslandWritesAsItWouldAlone()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(1);
        CrossIslandReads.Hide(2);
        string alone = Path.Combine(m_root, "alone"), both = Path.Combine(m_root, "both");
        CheckpointWriter.Open(new CheckpointStore(alone, Run), loaded: null);
        await Checkpointing(2, CancellationToken.None, attempt: 2).Work;
        CheckpointWriter.Close();

        // Island 1's attempt let go of as its checkpoint is flushed, island 2's handed over meanwhile and written after it.
        CheckpointWriter.Open(new CheckpointStore(both, Run), loaded: null);
        using var stop = new CancellationTokenSource();
        Task? second = null;
        CheckpointStore.StepForTests = (step, kept) =>
        {
            if (kept.Tag != 1 || step != "flushed") return;
            second = Checkpointing(2, CancellationToken.None, attempt: 2).Work;
            Hang.Until(() => CheckpointWriter.Queued == 2, "island 2's checkpoint was not handed over");
            stop.Cancel();
            CheckpointWriter.Forget(1, upTo: 1);
        };
        Task first = Checkpointing(1, stop.Token, attempt: 1).Work;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Hang.Until(() => second != null, "island 1's checkpoint was not written");
        await Hang.Ends(second!, "island 2 did not go on");
        CheckpointWriter.Close();
        var expected = Files(alone);
        var written = Files(both);
        Assert.Equal(expected.Keys.OrderBy(k => k), written.Keys.OrderBy(k => k));
        foreach (var file in expected) Assert.Equal(file.Value, written[file.Key]);
    }

    [Fact]
    public async Task AnIslandLetGoOfWhileTheDiskRefusesLeavesNoFileAndNoLongerStallsTheWriter()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(5);
        var store = new CheckpointStore(m_root, Run);
        CheckpointWriter.Open(store, loaded: null);
        bool full = true;
        CheckpointStore.StepForTests = (step, kept) => { if (full && step == "flushed") throw new IOException("no space left on the disk"); };
        using var stop = new CancellationTokenSource();
        Task island = Checkpointing(5, stop.Token).Work;
        Hang.Until(() => CheckpointWriter.Stalled != null, "the writer did not stall");
        stop.Cancel();
        CheckpointWriter.Forget(5, upTo: Attempt);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => island);
        // What the drain let go of is dropped: the writer is not stalled on it, though the disk still refuses.
        Hang.Until(() => CheckpointWriter.Stalled == null, "the writer stayed stalled on a checkpoint let go of");
        full = false;
        CheckpointWriter.Retry();
        CheckpointWriter.Close();
        Assert.Empty(Files(m_root));
    }

    /// <summary>Every way a background attempt is let go of because what it built no longer holds (StagedIslands.Drain: a zone
    /// explored in its reach, its failure, its publish failing) leaves no checkpoint of it; one published
    /// keeps its own (a save covers it), and so does one stopped as the session goes (StagedIslands.Stop, End: built on from
    /// it after the load).</summary>
    [Fact]
    public async Task ABackgroundIslandDrainedLeavesNoCheckpointAndOnePublishedOrStoppedForTheGameGoingKeepsItsOwn()
    {
        int workers = RoadParallel.Configured;
        try
        {
            RoadNetworkGenerator.Reset();
            CheckpointWriter.Open(new CheckpointStore(m_root, Run), loaded: null);
            StagedIslands.Attempt Started(int tag, bool waits) => StagedIslands.Start(tag, _ => false, _ => false, stop =>
            {
                RoadNetworkGenerator.RouteCheckpoint!(new RoadNetworkGenerator.IslandRoute());
                if (waits) { stop.WaitHandle.WaitOne(); stop.ThrowIfCancellationRequested(); }
            });
            bool Written(int tag) => File.Exists(Path.Combine(m_root, $"island-{tag}.ckpt"));

            var drained = Started(1, waits: true);
            Hang.Until(() => Written(1), "island 1's checkpoint was not written");
            StagedIslands.Drain(drained);
            Assert.False(Written(1));
            Assert.Empty(Files(m_root));

            var published = Started(2, waits: false);
            await Hang.Ends(published.Work, "island 2 did not end");
            StagedIslands.Shown(published);
            Assert.True(Written(2));

            var going = Started(3, waits: true);
            Hang.Until(() => Written(3), "island 3's checkpoint was not written");
            StagedIslands.Stop();
            Assert.True(Written(3));
        }
        finally { StagedIslands.End(); CrossIslandReads.EndStaging(); RoadParallel.EndBudget(); RoadParallel.Configured = workers; }
    }

    /// <summary>A checkpoint being written as the game goes is written whole, and is what the island is built on from.</summary>
    [Fact]
    public void ACheckpointBeingWrittenAsTheGameGoesIsKept()
    {
        int workers = RoadParallel.Configured;
        using var writing = new ManualResetEventSlim();
        using var goes = new ManualResetEventSlim();
        try
        {
            RoadNetworkGenerator.Reset();
            CheckpointWriter.Open(new CheckpointStore(m_root, Run), loaded: null);
            CheckpointStore.StepForTests = (step, _) => { if (step == "flushed") { writing.Set(); goes.Wait(); } };
            StagedIslands.Start(3, _ => false, _ => false, _ => RoadNetworkGenerator.RouteCheckpoint!(new RoadNetworkGenerator.IslandRoute()));
            Hang.For(writing, "the checkpoint was not written");
            StagedIslands.Stop();
            goes.Set();
            Hang.Until(() => CheckpointWriter.Queued == 0, "the writer did not end");
            Assert.True(File.Exists(Path.Combine(m_root, "island-3.ckpt")));
        }
        finally { goes.Set(); StagedIslands.End(); CrossIslandReads.EndStaging(); RoadParallel.EndBudget(); RoadParallel.Configured = workers; }
    }

    /// <summary>A disk that refuses as the game goes keeps no island from being stopped and joined.</summary>
    [Fact]
    public void ADiskThatRefusesAsTheGameGoesLeavesNoIslandRunning()
    {
        int workers = RoadParallel.Configured;
        try
        {
            RoadNetworkGenerator.Reset();
            CheckpointWriter.Open(new CheckpointStore(m_root, Run), loaded: null);
            Directory.CreateDirectory(m_root);
            StagedIslands.Attempt Started(int tag) => StagedIslands.Start(tag, _ => false, _ => false, stop => { stop.WaitHandle.WaitOne(); stop.ThrowIfCancellationRequested(); });
            StagedIslands.Attempt first = Started(1), second = Started(2);
            CheckpointStore.ListingForTests = () => throw new IOException("the disk is gone");
            StagedIslands.Stop();
            Assert.True(first.Drained && second.Drained);
            Assert.Empty(StagedIslands.Building);
        }
        finally { CheckpointStore.ListingForTests = null; StagedIslands.End(); CrossIslandReads.EndStaging(); RoadParallel.EndBudget(); RoadParallel.Configured = workers; }
    }

    /// <summary>An attempt's checkpoints that cannot be deleted as it is let go of: its island's forgetting failed (as any other
    /// failed forgetting, StagedIslands.Forget): it stays hidden and counts failed, its files out of every read.</summary>
    [Fact]
    public void AnAttemptWhoseCheckpointCannotBeDeletedAsItIsLetGoOfStaysHidden()
    {
        int workers = RoadParallel.Configured;
        try
        {
            RoadNetworkGenerator.Reset();
            CheckpointWriter.Open(new CheckpointStore(m_root, Run), loaded: null);
            // Its newest checkpoint's name taken by a folder: deleting it is refused.
            Directory.CreateDirectory(Path.Combine(m_root, "island-6.ckpt"));
            using var building = new ManualResetEventSlim();
            var attempt = StagedIslands.Start(6, _ => false, _ => false, stop => { building.Set(); stop.WaitHandle.WaitOne(); stop.ThrowIfCancellationRequested(); });
            Hang.For(building, "the island did not start");
            StagedIslands.Drain(attempt);
            Assert.True(CrossIslandReads.IsHidden(6), "an island whose checkpoint was not deleted was let go of");
        }
        finally { StagedIslands.End(); CrossIslandReads.EndStaging(); RoadParallel.EndBudget(); RoadParallel.Configured = workers; }
    }

    /// <summary>
    /// An island's checkpoints are built on after a load only from the exact save they continue from (its id, the
    /// store's anchors written as each save is prepared, CheckpointWriter.Saved). A save mid-road continues from the island's
    /// build; reopening that save twice builds on it both times; a save that failed leaves the one before it to load, still
    /// anchored; a newest checkpoint or anchors changed on the disk fall back to the one before; land explored in the island's
    /// reach since the save, other settings, a save that kept the island waiting with no build of it (published, or
    /// not started), and a first load with no save at all (a kill before the first save) build it from its start and delete
    /// what no save continues from.
    /// </summary>
    [Fact]
    public void ACheckpointIsBuiltOnOnlyFromTheSaveItContinuesFrom()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(3);
        var store = new CheckpointStore(m_root, Run);
        Guid s1 = Guid.NewGuid(), s2 = Guid.NewGuid(), failed = Guid.NewGuid(), s3 = Guid.NewGuid();
        void Checkpoints(int count, int after = 0, Func<IReadOnlyList<Vector2s>>? zones = null)
        {
            using (CheckpointWriter.Island(3, Attempt, CancellationToken.None, after, zones))
                for (int i = 0; i < count; i++) RoadNetworkGenerator.RouteCheckpoint!(new RoadNetworkGenerator.IslandRoute());
        }
        Func<int, bool> keeps3 = tag => tag == 3;

        // A first load: no save to continue from. Island 3 begins its build; the save prepared before it started keeps no build.
        CheckpointWriter.Open(store, loaded: null);
        CheckpointWriter.Saved(s1, keeps3);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        Checkpoints(2);
        // Saved mid-road: it continues from the island's build.
        CheckpointWriter.Saved(s2, keeps3);
        Checkpoints(1, after: 2);
        CheckpointWriter.Close();

        // Reopened twice from that save: built on from its newest checkpoint both times (the first session saved nothing).
        for (int reopen = 0; reopen < 2; reopen++)
        {
            CheckpointWriter.Open(store, s2);
            Assert.Equal(3, CheckpointWriter.BuildsOn(3)?.Number);
            CheckpointWriter.Close();
        }
        // Reopened from the save before it, when the island had no build: built from its start, its files deleted.
        CheckpointWriter.Open(new CheckpointStore(m_root, Run), s1);
        Assert.Empty(Files(m_root).Keys.Where(f => f.StartsWith("island-", StringComparison.Ordinal)));
        CheckpointWriter.Close();

        // A build saved, then a save that failed (never loaded): the save before it is loaded and still built on. A newest
        // checkpoint changed on the disk: the one before it.
        CheckpointWriter.Open(store, s2);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        Checkpoints(2);
        CheckpointWriter.Saved(s3, keeps3);
        Checkpoints(1, after: 2);
        CheckpointWriter.Saved(failed, keeps3);
        CheckpointWriter.Close();
        string newest = Path.Combine(m_root, "island-3.ckpt");
        byte[] bytes = File.ReadAllBytes(newest);
        bytes[bytes.Length / 2] ^= 0x10;
        File.WriteAllBytes(newest, bytes);
        CheckpointWriter.Open(store, s3);
        Assert.Equal(2, CheckpointWriter.BuildsOn(3)?.Number);
        CheckpointWriter.Close();

        // Anchors changed on the disk: the ones before them (written at the save before), which name the same build.
        string anchors = Path.Combine(m_root, "anchors");
        bytes = File.ReadAllBytes(anchors);
        bytes[bytes.Length / 2] ^= 0x10;
        File.WriteAllBytes(anchors, bytes);
        CheckpointWriter.Open(store, s3);
        Assert.Equal(2, CheckpointWriter.BuildsOn(3)?.Number);
        CheckpointWriter.Close();

        // Another run's settings read no anchors (said): nothing is built on, and every file is deleted.
        CheckpointWriter.Open(new CheckpointStore(m_root, Run with { RulesHash = 14 }), s3);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        Assert.Empty(Files(m_root).Keys.Where(f => f.StartsWith("island-", StringComparison.Ordinal)));
        CheckpointWriter.Close();

        // Every road of it through land explored since the save: built from its start, its files deleted, a new build begun.
        CheckpointWriter.Open(store, loaded: null);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        var there = new Vector2s(4, -2);
        Checkpoints(1, zones: () => new[] { there });
        Guid s4 = Guid.NewGuid();
        CheckpointWriter.Saved(s4, keeps3);
        CheckpointWriter.Close();
        CheckpointWriter.Open(store, s4);
        using (NetworkCutoff.AvoidWhilePlanning(new HashSet<Vector2s> { there }, 0f)) Assert.Null(CheckpointWriter.BuildsOn(3));
        Assert.Empty(Files(m_root).Keys.Where(f => f.StartsWith("island-", StringComparison.Ordinal)));
        CheckpointWriter.Close();

        // A kill before the first save: the world loads with no save id; nothing written before it is built on.
        CheckpointWriter.Open(store, loaded: null);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        Checkpoints(1);
        CheckpointWriter.Close();
        CheckpointWriter.Open(store, loaded: null);
        Assert.Empty(Files(m_root).Keys.Where(f => f.StartsWith("island-", StringComparison.Ordinal)));
        Assert.Null(CheckpointWriter.BuildsOn(3));
    }

    /// <summary>
    /// An island's entrance staircase budget (RoadNetworkGenerator's memo of staircases onto a landing not laid out again, and the
    /// landing's EntryStairsPerLocation starts spent) is its own: kept in its checkpoint, so a resumed island refuses the fifth
    /// start onto a landing whose four starts failed before the save as an island built without a stop does (a resume may lay layouts out
    /// again, never reset a budget); forgotten with the island when its attempt is let go of, so its next attempt from
    /// its start spends a fresh budget as a build of it alone does; and unseen off its worker until its show.
    /// </summary>
    [Fact]
    public void AnIslandsEntranceStaircaseBudgetIsKeptInItsCheckpointAndGoesWithItsAttempt()
    {
        const int tag = 4;
        (((float, float), int), int, int, int, bool) Start(int x) => (((100f, 200f), 0), x, 100, 12, false);
        void Spend()
        {
            CrossIslandReads.On(tag, () =>
            {
                for (int x = 0; x < 4; x++) RoadNetworkGenerator.EntryStairsNotLaidForTests(Start(x), $"refused from start {x}");
                return 0;
            });
        }
        (string?, int) Memo(int x, bool onWorker = true) =>
            onWorker ? CrossIslandReads.On(tag, () => RoadNetworkGenerator.EntryStairsMemoForTests(Start(x))) : RoadNetworkGenerator.EntryStairsMemoForTests(Start(x));

        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(tag);
        Spend();
        Assert.Equal(("refused from start 0", 4), Memo(0));
        Assert.Equal((null, 0), Memo(0, onWorker: false));
        byte[] image = CrossIslandReads.On(tag, () => IslandImage.Capture(tag));

        // Its attempt let go of: the budget goes with it.
        RoadNetworkGenerator.ForgetStagedIsland(tag, _ => false);
        Assert.Equal((null, 0), Memo(0));

        // A reload (every store reset), then the island built on from its checkpoint: the budget as it was.
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(tag);
        CrossIslandReads.On(tag, () => { IslandImage.Restore(tag, image, RoadRules.OfNetwork); return 0; });
        Assert.Equal(("refused from start 3", 4), Memo(3));
        Assert.Equal((null, 0), Memo(0, onWorker: false));
    }

    /// <summary>A checkpoint is bound to the build of the mod that wrote it (CheckpointStore.Stamp.Build, the module's id): another
    /// build, whose routing or road search may differ though its codecs, records' fields and settings are the same, reads neither
    /// its checkpoints nor its anchors and says why, so the island is built from its start rather than an old build's prefix
    /// extended by a new one. A run's store is stamped with this build.</summary>
    [Fact]
    public void AnotherBuildOfTheModReadsNoCheckpointOrAnchors()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(3);
        var store = new CheckpointStore(m_root, Run);
        Guid save = Guid.NewGuid();
        CheckpointWriter.Open(store, loaded: null);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        using (CheckpointWriter.Island(3, Attempt, CancellationToken.None))
            RoadNetworkGenerator.RouteCheckpoint!(new RoadNetworkGenerator.IslandRoute());
        CheckpointWriter.Saved(save, tag => tag == 3);
        CheckpointWriter.Close();
        Assert.Equal(1, store.Read(3, out _)?.Number);

        var other = new CheckpointStore(m_root, Run with { Build = Guid.NewGuid() });
        Assert.Null(other.Read(3, out var refused));
        Assert.Contains(refused, r => r.Contains("another build"));
        Assert.Empty(other.ReadAnchors(out refused, out _));
        Assert.Contains(refused, r => r.Contains("another build"));
        CheckpointWriter.Open(other, save);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        Assert.Empty(Files(m_root).Keys.Where(f => f.StartsWith("island-", StringComparison.Ordinal)));
        CheckpointWriter.Close();

        Assert.NotEqual(Guid.Empty, CheckpointStore.ThisBuild);
        // The game's and Jotunn's builds are part of it: another game build with this mod's code is another build.
        Guid mod = typeof(CheckpointStore).Assembly.ManifestModule.ModuleVersionId, jotunn = CheckpointStore.LoadedModule("Jotunn");
        Assert.Equal(CheckpointStore.ThisBuild, CheckpointStore.Of(mod, typeof(ZNet).Assembly.ManifestModule.ModuleVersionId, jotunn));
        Assert.NotEqual(CheckpointStore.ThisBuild, CheckpointStore.Of(mod, Guid.NewGuid(), jotunn));
        string? root = CheckpointStore.Root;
        try
        {
            CheckpointStore.Root = m_root;
            Assert.Equal(CheckpointStore.ThisBuild, CheckpointStore.ForRun(RoadRules.Plain)!.Run.Build);
        }
        finally { CheckpointStore.Root = root; }
    }

    /// <summary>A store whose directory cannot be listed as it opens (its rights refused, the disk gone) only leaves the files no
    /// save continues from undeleted, said: the store opens all the same and the anchored island is built on, so the session's
    /// queue resumes (StagedIslands.Resume goes on to its run's preparation). Before, the listing's fault escaped Open with the
    /// writer already installed: the queue never resumed and no later store could open.</summary>
    [Fact]
    public void AStoreWhoseDirectoryCannotBeListedAsItOpensOpensAllTheSame()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(3);
        var store = new CheckpointStore(m_root, Run);
        Guid save = Guid.NewGuid();
        CheckpointWriter.Open(store, loaded: null);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        using (CheckpointWriter.Island(3, Attempt, CancellationToken.None))
            RoadNetworkGenerator.RouteCheckpoint!(new RoadNetworkGenerator.IslandRoute());
        CheckpointWriter.Saved(save, tag => tag == 3);
        CheckpointWriter.Close();
        Assert.True(store.Write(Kept(4, 1), Attempt));

        CheckpointStore.ListingForTests = () => throw new UnauthorizedAccessException("listing refused");
        try { CheckpointWriter.Open(store, save); }
        finally { CheckpointStore.ListingForTests = null; }
        Assert.Same(store, CheckpointWriter.Store);
        Assert.Equal(1, CheckpointWriter.BuildsOn(3)?.Number);
        // Island 4's file, which no save continues from, is left for a later load to delete.
        Assert.True(File.Exists(Path.Combine(m_root, "island-4.ckpt")));
        CheckpointWriter.Close();
        CheckpointWriter.Open(store, save);
        Assert.False(File.Exists(Path.Combine(m_root, "island-4.ckpt")));
    }

    /// <summary>
    /// The anchors keep only what a load can build on: a build let go of (its attempt drained, its files deleted, a new build of
    /// the island begun) is dropped from every save that named it, and a save left naming nothing is dropped, so the file each
    /// save rewrites holds each save of the session once with only the builds still on the disk, never the whole history of
    /// builds gone. A fallback is said as the one taken: anchors that do not read where the ones before them do name the loaded
    /// save build on them (not "built from their start"), and a newest checkpoint that does not read where the one before does is
    /// built on from that one, said.
    /// </summary>
    [Fact]
    public void TheAnchorsKeepOnlyBuildsStillOnTheDiskAndAFallbackIsSaidAsTaken()
    {
        RoadNetworkGenerator.Reset();
        CrossIslandReads.Hide(3);
        var store = new CheckpointStore(m_root, Run);
        Func<int, bool> keeps3 = tag => tag == 3;
        long attempt = Attempt;
        void Checkpoints(int count, int after = 0)
        {
            using (CheckpointWriter.Island(3, attempt, CancellationToken.None, after))
                for (int i = 0; i < count; i++) RoadNetworkGenerator.RouteCheckpoint!(new RoadNetworkGenerator.IslandRoute());
        }
        Guid s1 = Guid.NewGuid(), s2 = Guid.NewGuid(), s3 = Guid.NewGuid();
        CheckpointWriter.Open(store, loaded: null);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        Checkpoints(1);
        CheckpointWriter.Saved(s1, keeps3);
        // Its attempt let go of: its files deleted, a new build begun and saved.
        CheckpointWriter.Forget(3, attempt++);
        Assert.Null(CheckpointWriter.BuildsOn(3));
        Checkpoints(2);
        CheckpointWriter.Saved(s2, keeps3);
        Checkpoints(1, after: 2);
        CheckpointWriter.Saved(s3, keeps3);
        CheckpointWriter.Close();
        Assert.Equal(new[] { s2, s3 }, store.ReadAnchors(out var refused, out _).Select(a => a.Save));
        Assert.Empty(refused);

        var said = new List<string>();
        CheckpointWriter.SaidForTests = said.Add;

        try
        {
            // The newest anchors changed on the disk: the ones before (written at s2) name s2, which is built on.
            string anchors = Path.Combine(m_root, "anchors");
            byte[] bytes = File.ReadAllBytes(anchors);
            bytes[bytes.Length / 2] ^= 0x10;
            File.WriteAllBytes(anchors, bytes);
            // And the island's newest checkpoint: the one before it is built on.
            string newest = Path.Combine(m_root, "island-3.ckpt");
            bytes = File.ReadAllBytes(newest);
            bytes[bytes.Length / 2] ^= 0x10;
            File.WriteAllBytes(newest, bytes);
            CheckpointWriter.Open(store, s2);
            Assert.Equal(2, CheckpointWriter.BuildsOn(3)?.Number);
        }
        finally { CheckpointWriter.SaidForTests = null; }
        Assert.Contains(said, s => s.Contains("the previous anchors are read") && s.Contains("continues from them"));
        Assert.DoesNotContain(said, s => s.Contains("built from their start"));
        Assert.Contains(said, s => s.Contains("Staged island 3 builds on its previous checkpoint (2): the newest cannot be read"));
    }

    /// <summary>A checkpoint whose read back faults in any way, not only by the codecs' own refusals (bytes cut or of another
    /// codec, stores already holding the island), ends its attempt as a refusal (CheckpointWriter.Refused, a stop: drained,
    /// what it read back forgotten, the island built from its start by its next attempt), never as a failure that leaves the
    /// island failed for good with part of its image read back.</summary>
    [Fact]
    public void ACheckpointWhoseReadBackFaultsAnyWayIsRefusedAsAStop()
    {
        byte[] route = new RoadNetworkGenerator.IslandRoute().Encode();
        var kept = new CheckpointStore.Kept(3, 2, route, Image: null!);
        var refused = Assert.Throws<CheckpointWriter.Refused>(() => RoadNetworkGenerator.GenerationWork.BuildsOn(3, kept, RoadRules.OfNetwork));
        Assert.IsType<ArgumentNullException>(refused.InnerException);
        Assert.IsAssignableFrom<OperationCanceledException>(refused);
    }
}

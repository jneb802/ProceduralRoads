using System;
using System.Collections.Generic;
using System.IO;

namespace ProceduralRoads;

/// <summary>
/// The one home of a staged run's island checkpoints on disk: a directory holding, for
/// each island by its tag, the newest checkpoint written durably, the one before it and a few older ones, sparser the older
/// (<see cref="Write"/>), to go back to where land its later roads run through is explored (<see cref="GoBack"/>). A checkpoint (<see cref="Kept"/>) is an
/// island's routing (RoadNetworkGenerator.IslandRoute) and its share of the stores (<see cref="IslandImage"/>) at one of its
/// steps, numbered from its first, with the zones its roads run through (<see cref="Kept.Zones"/>). Each file says what reads it: the store's format, both codecs' versions, the records' shape,
/// the run it belongs to (<see cref="Stamp"/>: the world, its seed, the run's saved settings, the mod's build), its island, its build
/// (<see cref="Kept.Chain"/>) and number, the two parts' lengths and a checksum of everything before it. Written whole to a file of
/// its own, flushed to the disk, then put in place of the newest in one replace that keeps the newest as the previous
/// (<see cref="Write"/>); so a stop at any moment leaves the newest or the one before it whole, and a file cut short or changed is
/// refused and the one before it read (<see cref="Read"/>). Files of one island each, nothing in it from another island or from the
/// order islands finish in: islands written in either order leave the same files. Beside them, written the same way, the anchors
/// (<see cref="WriteAnchors"/>): for each save of the run, the builds it continues from, so checkpoints are built on
/// after a load only from the exact save they continue from (CheckpointWriter.Open, BuildsOn). Inside the world's own save
/// folder, which the game deletes whole when a chunked world (Valheim 1.0's save format) is deleted from Manage saves, so they
/// go with it. The mod deletes the folder itself once no island is left to build on it: at the save after the queue finishes
/// (StagedIslands.BeforeSave), or at a load with no queue to resume (<see cref="DeleteOfLoadedWorld"/>).
/// </summary>
internal sealed partial class CheckpointStore
{
    /// <summary>The store's own format: a file of another is not read. 4: a checkpoint says which zones its roads run through (<see cref="Kept.Zones"/>).</summary>
    internal const int Format = 4;

    /// <summary>"PRCK": the first bytes of every checkpoint file.</summary>
    private const int Magic = 0x4B435250;

    /// <summary>"PRAN": the first bytes of the anchors file (<see cref="WriteAnchors"/>).</summary>
    private const int AnchorsMagic = 0x4E415250;

    /// <summary>The run a checkpoint belongs to: the world (its uid and seed), the run's saved settings
    /// (StagedQueueRecord.RulesHash) and the build of the mod that wrote it (<paramref name="Build"/>, <see cref="ThisBuild"/>). A
    /// checkpoint of another run is not read: a build whose routing or road search differs would build on another build's
    /// prefix as neither builds an island whole, though the codecs, the records' fields and the settings are the same.</summary>
    internal readonly record struct Stamp(long WorldUid, int Seed, long RulesHash, Guid Build);

    /// <summary>This build of the mod: its compiled module's id, which the compiler derives from the code and what it was built
    /// against (a deterministic build), so any change to the generation's code is another build; with the module ids of the
    /// game's assembly and Jotunn's as loaded (<see cref="Of"/>), as a game or Jotunn patch that keeps its assembly version
    /// changes what this code builds. The one build identity a checkpoint is bound to (<see cref="Stamp.Build"/>: a
    /// checkpoint continues only the exact work it was made by): no version number to remember to bump.</summary>
    internal static readonly Guid ThisBuild = Of(typeof(CheckpointStore).Assembly.ManifestModule.ModuleVersionId,
        typeof(ZNet).Assembly.ManifestModule.ModuleVersionId, LoadedModule("Jotunn"));

    /// <summary>The module id of the loaded assembly named <paramref name="name"/>; empty where none is loaded (the tests).</summary>
    internal static Guid LoadedModule(string name)
    {
        foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            if (a.GetName().Name == name) return a.ManifestModule.ModuleVersionId;
        return Guid.Empty;
    }

    /// <summary>One build identity from the module ids it is built from (<see cref="ThisBuild"/>), in order.</summary>
    internal static Guid Of(params Guid[] modules)
    {
        byte[] all = new byte[16 * modules.Length];
        for (int i = 0; i < modules.Length; i++) modules[i].ToByteArray().CopyTo(all, 16 * i);
        using var md5 = System.Security.Cryptography.MD5.Create();
        return new Guid(md5.ComputeHash(all));
    }

    /// <summary>One island's checkpoint: its tag, its number among the island's checkpoints (from 1), its routing and its image,
    /// and the build it belongs to (<paramref name="Chain"/>: one id for an island built from its start, kept by every attempt
    /// that builds on from its checkpoints; CheckpointWriter). A save names the builds it continues from by it
    /// (<see cref="Anchor"/>). <paramref name="Zones"/>: every zone its roads and structures so far write
    /// (StagedIslands.Stores), in order.</summary>
    internal sealed record Kept(int Tag, int Number, byte[] Route, byte[] Image, Guid Chain = default, IReadOnlyList<Vector2s>? Zones = null);

    /// <summary>What a save (its id, RoadNetworkPersistence.SaveSaveId) continues from: by island tag, the build
    /// (<see cref="Kept.Chain"/>) whose checkpoints are that island's work since that save, for every island the save keeps
    /// waiting with work on the disk.</summary>
    internal sealed record Anchor(Guid Save, IReadOnlyDictionary<int, Guid> Chains);

    internal readonly string Directory;
    internal readonly Stamp Run;

    internal CheckpointStore(string directory, Stamp run)
    {
        Directory = directory;
        Run = run;
    }

    /// <summary>The directory a run's checkpoints go to in place of the world's (a test's), or null.</summary>
    internal static string? Root { get; set; }

    /// <summary>
    /// The store of a staged run with <paramref name="rules"/>: on the server, beside the loaded world's own files on this machine
    /// (the game's local worlds folder, "&lt;world&gt;.roads-checkpoints", never the cloud's: they are this server's), stamped with
    /// the world and the run's settings; in <see cref="Root"/> where it is set. Null with neither (no world loaded, a client).
    /// </summary>
    internal static CheckpointStore? ForRun(RoadRules rules)
    {
        string? directory = null;
        long uid = 0;
        int seed = 0;
        OfLoadedWorld(ref directory, ref uid, ref seed);
        directory = Root ?? directory;
        return directory == null ? null : new CheckpointStore(directory, new Stamp(uid, seed, StagedQueueRecord.RulesHash(rules), ThisBuild));
    }

    /// <summary>The loaded world's checkpoint directory and identity on the server (CheckpointStore.World.cs, the game's build only).</summary>
    static partial void OfLoadedWorld(ref string? directory, ref long uid, ref int seed);

    private string Newest(int tag) => Path.Combine(Directory, $"island-{tag}.ckpt");
    private string Previous(int tag) => Newest(tag) + ".prev";
    private string Writing(int tag) => Newest(tag) + ".tmp";
    private string Older(int tag, int number) => Newest(tag) + "." + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Island <paramref name="tag"/>'s checkpoints older than the previous, by number, the newest first.</summary>
    private List<int> OlderNumbers(int tag)
    {
        var numbers = new List<int>();
        if (!System.IO.Directory.Exists(Directory)) return numbers;
#if ROADS_TESTS
        ListingForTests?.Invoke();
#endif
        string before = Path.GetFileName(Newest(tag)) + ".";
        foreach (string path in System.IO.Directory.GetFiles(Directory, before + "*"))
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith(before, StringComparison.Ordinal) && int.TryParse(name.Substring(before.Length), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int number)) numbers.Add(number);
        }
        numbers.Sort((a, b) => b.CompareTo(a));
        return numbers;
    }

    /// <summary>Whether checkpoint <paramref name="number"/> is still kept once <paramref name="newest"/> is written: the first
    /// always (its pairs priced, no road yet), any other for twice as many checkpoints as the largest power of two its number
    /// holds. So a few files an island, and one to go back to never much more than twice as far back as asked. None later than the
    /// newest: the island went back past it (<see cref="GoBack"/>).</summary>
    internal static bool StillKept(int number, int newest) =>
        number == 1 || (number <= newest && newest - number <= 2 * (number & -number));

#if ROADS_TESTS
    /// <summary>Called as <see cref="Write"/> goes: "flushed" (the new file whole on the disk, not yet in place) and "replaced"
    /// (in place): a test stops the write there as a kill would.</summary>
    internal static Action<string, Kept>? StepForTests;
#endif

    /// <summary>Taken only round what decides whether an attempt's file may be put in place, and round putting it in place or
    /// deleting the island's files (<see cref="Write"/>, <see cref="Forget"/>): never round writing a file's bytes, so a drain on
    /// the game's thread waits at most for one replace, never for a slow or stalled disk.</summary>
    private readonly object m_lock = new();

    /// <summary>Per island by its tag, the first attempt (StagedIslands.Attempt.Generation) whose checkpoints are still taken:
    /// every attempt before it was let go of (<see cref="Forget"/>).</summary>
    private readonly Dictionary<int, long> m_taken = new();

    /// <summary>The island whose file is being written now, outside the lock (0: none): its forgetting leaves that file to the write.</summary>
    private int m_writing;

    private bool LetGo(int tag, long attempt) => m_taken.TryGetValue(tag, out long first) && attempt < first;

    /// <summary>
    /// <paramref name="kept"/>, of island attempt <paramref name="attempt"/>, written durably as its island's newest checkpoint, the
    /// newest before it kept as the previous and the previous before it by its number while <see cref="StillKept"/> says so: written whole to a file of its own and flushed to the disk, then put in place in one
    /// replace on the same volume (a first one moved in). With <paramref name="again"/> it takes the place of the newest, of the same
    /// number (a round's pricing further on), the ones before it as they are. False, and nothing of it left, when the attempt was let go of
    /// (<see cref="Forget"/>) before its file was put in place: asked before anything is written and again at the replace, so a
    /// write late for its attempt never lands. Throws what the disk throws (full, gone, refused); the newest and previous stay as
    /// they were until the replace.
    /// </summary>
    internal bool Write(Kept kept, long attempt, bool again = false)
    {
        string writing = Writing(kept.Tag), newest = Newest(kept.Tag);
        lock (m_lock)
        {
            if (LetGo(kept.Tag, attempt)) return false;
            m_writing = kept.Tag;
        }
        try
        {
            Flushed(writing, Encode(kept));
#if ROADS_TESTS
            StepForTests?.Invoke("flushed", kept);
#endif
            lock (m_lock)
            {
                m_writing = 0;
                if (LetGo(kept.Tag, attempt))
                {
                    File.Delete(writing);
                    return false;
                }
                string previous = Previous(kept.Tag);
                if (again && File.Exists(newest)) File.Replace(writing, newest, null, ignoreMetadataErrors: true);
                else
                {
                    if (kept.Number > 2 && File.Exists(previous))
                    {
                        string older = Older(kept.Tag, kept.Number - 2);
                        File.Delete(older);
                        File.Move(previous, older);
                    }
                    InPlace(writing, newest, previous);
                    DeleteOlder(kept.Tag, number => !StillKept(number, kept.Number));
                }
            }
#if ROADS_TESTS
            StepForTests?.Invoke("replaced", kept);
#endif
            return true;
        }
        finally
        {
            lock (m_lock)
            {
                // The disk refused part way: the file of an attempt let go of meanwhile goes with it (one being written is never read).
                if (m_writing == kept.Tag)
                {
                    m_writing = 0;
                    if (LetGo(kept.Tag, attempt) && File.Exists(writing)) File.Delete(writing);
                }
            }
        }
    }

    /// <summary>
    /// Island <paramref name="tag"/>'s attempts up to <paramref name="upTo"/> let go of (StagedIslands.LetGoOf, before what the
    /// attempt built out of sight is forgotten): none of their checkpoints is put in place from now on (<see cref="Write"/>), and
    /// the island's files are deleted, a file being written now left to its write, which deletes it. Throws what the disk throws
    /// as a file is deleted: the island's forgetting fails with it.
    /// </summary>
    internal void Forget(int tag, long upTo)
    {
        lock (m_lock)
        {
            if (!LetGo(tag, upTo)) m_taken[tag] = upTo + 1;
            if (!System.IO.Directory.Exists(Directory)) return;
            File.Delete(Newest(tag));
            File.Delete(Previous(tag));
            foreach (int number in OlderNumbers(tag)) File.Delete(Older(tag, number));
            if (m_writing != tag) File.Delete(Writing(tag));
        }
    }

    /// <summary>Island <paramref name="tag"/>'s attempts up to <paramref name="upTo"/> stopped from putting any further
    /// checkpoint in place (<see cref="Write"/>), while keeping the checkpoints already written on the disk so the island's next
    /// attempt can build on from them (StagedIslands pausing an island for a manual road, or sending it back).</summary>
    internal void StopTaking(int tag, long upTo)
    {
        lock (m_lock)
            if (!LetGo(tag, upTo)) m_taken[tag] = upTo + 1;
    }

    /// <summary>
    /// Island <paramref name="tag"/>'s checkpoint <paramref name="number"/>, one read at <see cref="Read"/>, made its newest, and
    /// every later one deleted: its next build goes on from it. Deleted newest first and put in place before the older ones are
    /// deleted, so a stop part way leaves it readable. Throws what the disk throws, but not for the older ones
    /// (<see cref="DeleteOlder"/>). No attempt at the island writes meanwhile.
    /// </summary>
    internal void GoBack(int tag, int number)
    {
        lock (m_lock)
        {
            string at = Older(tag, number);
            File.Delete(Newest(tag));
            if (File.Exists(at)) File.Delete(Previous(tag));
            else at = Previous(tag);
            File.Move(at, Newest(tag));
            DeleteOlder(tag, later => later > number);
        }
    }

    /// <summary>Deletes those of island <paramref name="tag"/>'s older checkpoints that <paramref name="goes"/> says. Only room is made
    /// by it: one the disk refuses to delete, or all where it refuses to list them, stay until the next checkpoint is written.</summary>
    private void DeleteOlder(int tag, Predicate<int> goes)
    {
        List<int> numbers;
        try { numbers = OlderNumbers(tag); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (int number in numbers)
            if (goes(number))
                try { File.Delete(Older(tag, number)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Whether island <paramref name="tag"/> has a checkpoint file already put in place on the disk, or may have: the older
    /// ones are listed only where neither the newest nor the one before it is there, and a listing the disk refuses says nothing of
    /// them (<see cref="Read"/> then says why). Never throws what the disk throws.</summary>
    internal bool HasCheckpoint(int tag)
    {
        lock (m_lock)
        {
            if (File.Exists(Newest(tag)) || File.Exists(Previous(tag))) return true;
            try { return OlderNumbers(tag).Count > 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }
    }

    /// <summary>Why <see cref="Read"/> refuses a checkpoint that reads whole but is of another build of the island than the one
    /// named.</summary>
    private const string NotContinued = "of a build the loaded save does not continue from";

    /// <summary>
    /// Island <paramref name="tag"/>'s newest checkpoint that reads whole (the newest, else the one before it, and so on; a file being
    /// written is never read), of build <paramref name="chain"/> where one is named (one of another build is refused: work a save does not
    /// continue from), and with no road in a zone <paramref name="closed"/> says, where asked, or null when none does.
    /// <paramref name="passed"/>: how many read whole and were passed over for such a road. Each file there that does not read is in <paramref name="refused"/> with why, and
    /// so is a listing of the older ones the disk refuses, asked only once the newest and the one before it do not answer: null
    /// with refusals is not "no checkpoint", it is checkpoints that cannot be trusted. An older one is the fallback only for such a road and for a file
    /// that does not read whole here (cut short, changed, of another format, run, build, island or build of the island): a newest
    /// that reads whole but whose routing or image the island then refuses (CheckpointWriter.Refused) is not retried from the
    /// previous, the island is built from its start. <paramref name="notNewest"/>: null where what is
    /// answered is the file in the newest's place, else what that place was found to be.
    /// </summary>
    internal Kept? Read(int tag, out List<string> refused, Guid? chain = null) => Read(tag, out refused, chain, null, out _, out _);

    internal Kept? Read(int tag, out List<string> refused, Guid? chain, Func<Vector2s, bool>? closed, out int passed, out string? notNewest)
    {
        refused = new List<string>();
        passed = 0;
        notNewest = "is not on the disk";
        var paths = new List<string> { Newest(tag), Previous(tag) };
        for (int i = 0; ; i++)
        {
            if (i == 2)
                try { foreach (int number in OlderNumbers(tag)) paths.Add(Older(tag, number)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { refused.Add($"the older ones: {e.Message}"); }
            if (i == paths.Count) return null;
            string path = paths[i];
            if (!File.Exists(path)) continue;
            try
            {
                Kept kept = Decode(File.ReadAllBytes(path), tag);
                if (chain is Guid of && kept.Chain != of) throw new InvalidDataException(NotContinued);
                if (closed != null && kept.Zones != null && System.Linq.Enumerable.Any(kept.Zones, closed))
                {
                    if (path == paths[0]) notNewest = "has a road through land explored since";
                    passed++;
                    continue;
                }
                if (path == paths[0]) notNewest = null;
                return kept;
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException or IOException or UnauthorizedAccessException)
            {
                if (path == paths[0]) notNewest = e.Message == NotContinued ? "is " + NotContinued : "cannot be read";
                refused.Add($"{Path.GetFileName(path)}: {e.Message}");
            }
        }
    }

    /// <summary>The islands (tags) with any checkpoint file in the store, one being written among them, in tag order.</summary>
    internal IReadOnlyList<int> Islands()
    {
        var tags = new SortedSet<int>();
        if (!System.IO.Directory.Exists(Directory)) return new List<int>();
#if ROADS_TESTS
        ListingForTests?.Invoke();
#endif
        foreach (string path in System.IO.Directory.GetFiles(Directory, "island-*.ckpt*"))
        {
            string name = Path.GetFileName(path);
            int dot = name.IndexOf('.');
            if (dot > 7 && int.TryParse(name.Substring(7, dot - 7), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int tag)) tags.Add(tag);
        }
        return new List<int>(tags);
    }

#if ROADS_TESTS
    /// <summary>Run as the directory is listed (<see cref="Islands"/>, an island's older ones): a test refuses the listing there, as the disk or its rights would.</summary>
    internal static Action? ListingForTests;
#endif

    private string AnchorsPath => Path.Combine(Directory, "anchors");

    /// <summary>
    /// What each save of the run continues from (<see cref="Anchor"/>, in the order the saves were prepared), written durably as
    /// the store's anchors (CheckpointWriter.Saved, as a save is prepared): written whole to a file of its own, flushed, then put
    /// in place in one replace that keeps the anchors before it as the previous, as an island's checkpoint is. Throws what the
    /// disk throws; the anchors before stay as they were until the replace.
    /// </summary>
    internal void WriteAnchors(IReadOnlyList<Anchor> anchors)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(AnchorsMagic);
            w.Write(Format);
            WriteStamp(w);
            w.Write(anchors.Count);
            foreach (Anchor anchor in anchors)
            {
                w.Write(anchor.Save.ToByteArray());
                w.Write(anchor.Chains.Count);
                foreach (var chain in System.Linq.Enumerable.OrderBy(anchor.Chains, c => c.Key))
                {
                    w.Write(chain.Key);
                    w.Write(chain.Value.ToByteArray());
                }
            }
        }
        // Its bytes written and flushed outside the lock (m_lock is never held round writing bytes: an island's replace waits for
        // no flush here); only the anchors' writer (CheckpointWriter.Saved, main thread) writes this file, so its own file needs
        // no lock, and the replace is taken under it as every replace here is.
        string writing = AnchorsPath + ".tmp";
        Flushed(writing, Sealed(stream.ToArray()));
        lock (m_lock) InPlace(writing, AnchorsPath, AnchorsPath + ".prev");
    }

    /// <summary>The store's anchors (<see cref="WriteAnchors"/>) that read whole (the newest, else the previous), or none; each
    /// file that does not read is in <paramref name="refused"/> with why; <paramref name="previous"/> where the previous was read
    /// (the newest did not read whole), so the fallback taken is said (CheckpointWriter.Open).</summary>
    internal List<Anchor> ReadAnchors(out List<string> refused, out bool previous)
    {
        refused = new List<string>();
        previous = false;
        foreach (string path in new[] { AnchorsPath, AnchorsPath + ".prev" })
        {
            previous = path != AnchorsPath;
            if (!File.Exists(path)) continue;
            try
            {
                using var r = Opened(File.ReadAllBytes(path));
                if (r.ReadInt32() != AnchorsMagic) throw new InvalidDataException("not the anchors");
                Expect(r.ReadInt32(), Format, "the store's format");
                ReadStamp(r);
                var anchors = new List<Anchor>();
                for (int n = CheckpointCodec.Count(r, 20), i = 0; i < n; i++)
                {
                    var save = ReadGuid(r);
                    var chains = new Dictionary<int, Guid>();
                    for (int m = CheckpointCodec.Count(r, 20), k = 0; k < m; k++)
                    {
                        int tag = r.ReadInt32();
                        if (chains.ContainsKey(tag)) throw new InvalidDataException("an island named twice by one save");
                        chains[tag] = ReadGuid(r);
                    }
                    anchors.Add(new Anchor(save, chains));
                }
                CheckpointCodec.End(r, "anchors");
                return anchors;
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException or IOException or UnauthorizedAccessException)
            {
                refused.Add($"{Path.GetFileName(path)}: {e.Message}");
            }
        }
        previous = false;
        return new List<Anchor>();
    }

    /// <summary>The checkpoint directory of the world loaded on the server (in <see cref="Root"/> where it is set) deleted whole,
    /// with every island's checkpoints and the anchors (StagedIslands.Resume: a load with no staged queue left, or one saved for
    /// another network, has nothing to build on). Nothing where there is none. Throws what the disk throws.</summary>
    internal static void DeleteOfLoadedWorld()
    {
        string? directory = null;
        long uid = 0;
        int seed = 0;
        OfLoadedWorld(ref directory, ref uid, ref seed);
        directory = Root ?? directory;
        if (directory != null && System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, recursive: true);
    }

    /// <summary><paramref name="bytes"/> written whole to <paramref name="path"/> (the store's directory made where missing) and
    /// flushed to the disk: the first half of every durable write here.</summary>
    private void Flushed(string path, byte[] bytes)
    {
        System.IO.Directory.CreateDirectory(Directory);
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        file.Write(bytes, 0, bytes.Length);
        file.Flush(flushToDisk: true);
    }

    /// <summary>The flushed file <paramref name="writing"/> put in place of <paramref name="newest"/> in one replace on the same
    /// volume, the newest kept as <paramref name="previous"/> (a first one moved in): the second half of every durable write here.</summary>
    private static void InPlace(string writing, string newest, string previous)
    {
        if (File.Exists(newest)) File.Replace(writing, newest, previous, ignoreMetadataErrors: true);
        else File.Move(writing, newest);
    }

    /// <summary><paramref name="body"/> followed by its checksum (CheckpointCodec.Fnv): every file here.</summary>
    private static byte[] Sealed(byte[] body)
    {
        long sum = CheckpointCodec.Fnv(body, body.Length);
        var bytes = new byte[body.Length + sizeof(long)];
        Buffer.BlockCopy(body, 0, bytes, 0, body.Length);
        Buffer.BlockCopy(BitConverter.GetBytes(sum), 0, bytes, body.Length, sizeof(long));
        return bytes;
    }

    /// <summary>A reader of a file's body (<see cref="Sealed"/>) once its checksum is checked.</summary>
    private static BinaryReader Opened(byte[] bytes)
    {
        if (bytes.Length < sizeof(long)) throw new InvalidDataException("cut short");
        int body = bytes.Length - sizeof(long);
        if (BitConverter.ToInt64(bytes, body) != CheckpointCodec.Fnv(bytes, body)) throw new InvalidDataException("its checksum does not match");
        return new BinaryReader(new MemoryStream(bytes, 0, body, writable: false), System.Text.Encoding.UTF8);
    }

    private byte[] Encode(Kept kept)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(Format);
            w.Write(RoadNetworkGenerator.IslandRoute.CodecVersion);
            w.Write(IslandImage.CodecVersion);
            w.Write(IslandImage.RecordShape);
            WriteStamp(w);
            w.Write(kept.Tag);
            w.Write(kept.Chain.ToByteArray());
            w.Write(kept.Number);
            w.Write(kept.Route.Length); w.Write(kept.Route);
            w.Write(kept.Image.Length); w.Write(kept.Image);
            w.Write(kept.Zones?.Count ?? 0);
            if (kept.Zones != null) foreach (Vector2s zone in kept.Zones) { w.Write(zone.x); w.Write(zone.y); }
        }
        return Sealed(stream.ToArray());
    }

    private Kept Decode(byte[] bytes, int tag)
    {
        using var r = Opened(bytes);
        if (r.ReadInt32() != Magic) throw new InvalidDataException("not a checkpoint");
        Expect(r.ReadInt32(), Format, "the store's format");
        Expect(r.ReadInt32(), RoadNetworkGenerator.IslandRoute.CodecVersion, "the routing's codec");
        Expect(r.ReadInt32(), IslandImage.CodecVersion, "the image's codec");
        if (r.ReadInt64() != IslandImage.RecordShape) throw new InvalidDataException("written for records with other fields");
        ReadStamp(r);
        Expect(r.ReadInt32(), tag, "the island");
        var chain = ReadGuid(r);
        int number = r.ReadInt32();
        byte[] route = r.ReadBytes(CheckpointCodec.Count(r, 1));
        byte[] image = r.ReadBytes(CheckpointCodec.Count(r, 1));
        var zones = new Vector2s[CheckpointCodec.Count(r, 4)];
        for (int i = 0; i < zones.Length; i++) zones[i] = new Vector2s(r.ReadInt16(), r.ReadInt16());
        CheckpointCodec.End(r, "checkpoint file");
        return new Kept(tag, number, route, image, chain, zones);
    }

    /// <summary>The run's stamp (<see cref="Stamp"/>) as every file here carries it.</summary>
    private void WriteStamp(BinaryWriter w)
    {
        w.Write(Run.WorldUid); w.Write(Run.Seed); w.Write(Run.RulesHash);
        w.Write(Run.Build.ToByteArray());
    }

    /// <summary>A file's stamp (<see cref="WriteStamp"/>), refused unless it is this store's run.</summary>
    private void ReadStamp(BinaryReader r)
    {
        var read = new Stamp(r.ReadInt64(), r.ReadInt32(), r.ReadInt64(), ReadGuid(r));
        if (read.Build != Run.Build) throw new InvalidDataException("written by another build of the mod");
        if (read != Run) throw new InvalidDataException("written for another world or other settings");
    }

    private static void Expect(int read, int expected, string what)
    {
        if (read != expected) throw new InvalidDataException($"{what} is {read}, not {expected}");
    }

    private static Guid ReadGuid(BinaryReader r)
    {
        byte[] bytes = r.ReadBytes(16);
        if (bytes.Length != 16) throw new EndOfStreamException("cut short in an id");
        return new Guid(bytes);
    }
}

using System.IO;

namespace ProceduralRoads;

internal sealed partial class CheckpointStore
{
    /// <summary>On the server with a world loaded: beside its own files on this machine (the game's local worlds folder, never the
    /// cloud's: the checkpoints are this server's), "&lt;world&gt;.roads-checkpoints", with the world's uid and seed.</summary>
    static partial void OfLoadedWorld(ref string? directory, ref long uid, ref int seed)
    {
        World? world = ZNet.World;
        if (ZNet.instance == null || !ZNet.instance.IsServer() || world == null) return;
        directory = Path.Combine(world.GetSaveDirectory(FileHelpers.FileSource.Local), world.m_name + ".roads-checkpoints");
        uid = world.m_uid;
        seed = world.m_seed;
    }
}

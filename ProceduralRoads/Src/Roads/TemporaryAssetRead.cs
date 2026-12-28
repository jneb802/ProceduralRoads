using System;

namespace ProceduralRoads;

/// <summary>Balance a synchronous asset read, including a load that throws after acquiring its reference. Never on a thread working
/// side by side with the main one (RoadParallel.SideWork): Unity loads on the main thread alone, and ends the game otherwise.</summary>
internal static class TemporaryAssetRead
{
    internal static T Read<T>(Func<uint> referenceCount, Action load, Action release, Func<T> read)
    {
        if (RoadParallel.SideBySide) throw new RoadParallel.NeedsThisThread();
        uint before = referenceCount();
        bool returned = false;
        try
        {
            load();
            returned = true;
            return read();
        }
        finally
        {
            // The game's loader increments before loading. On an exception,
            // observe the increment rather than releasing somebody else's hold.
            if (returned || referenceCount() > before)
                release();
        }
    }
}

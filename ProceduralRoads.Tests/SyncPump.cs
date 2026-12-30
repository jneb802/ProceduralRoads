namespace ProceduralRoads.Tests;

/// <summary>The server's frames after a publication (RoadNetworkSync.Tick), until no peer waits for the network.</summary>
internal static class SyncPump
{
    internal static void Publish()
    {
        RoadNetworkSync.Publish();
        Deliver();
    }

    internal static void Deliver()
    {
        for (int frame = 0; frame < 50 && RoadNetworkSync.PeersWaitForTests; frame++)
        {
            UntilWritten();
            RoadNetworkSync.Tick();
        }
    }

    /// <summary>Until the network being written for the peers is.</summary>
    internal static void UntilWritten() => RoadNetworkSync.PendingBackgroundSnapshotForTests?.Wait();
}

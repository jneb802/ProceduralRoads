namespace ProceduralRoads;

internal static partial class DevBuild
{
    static partial void RegisterThem()
    {
        if (!Commands) return;
        ConsoleCommands.RegisterDevCommands();
        StairCommands.Register();
        LocationCommands.Register();
        ViaductCommands.Register();
        StairGalleryCommands.Register();
        LaidDumpCommands.Register();
        BridgeKitCommands.Register();
    }
}

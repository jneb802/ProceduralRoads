// Roads-only stand-ins; the game-type doubles come from the Valheim.Testing.Doubles source package.

namespace ProceduralRoads
{
    /// <summary>Shim for the plugin class: its logger and names (the generation entries are the real ones, Plugin.Configuration.cs;
    /// tests bind them through TestConfig).</summary>
    public partial class ProceduralRoadsPlugin
    {
        public static BepInEx.Logging.ManualLogSource ProceduralRoadsLogger { get; } = new();

        /// <summary>As the plugin's: the name and version a package and the version handshake carry.</summary>
        internal const string ModName = "ProceduralRoads";
        internal const string ModVersion = "tests";
        internal const string ModGUID = "warpalicious." + ModName;
    }
}

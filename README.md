# ProceduralRoads

A Valheim mod that generates procedural roads connecting locations across your world.

## Features

- Connects a seeded mix of dungeons, settlements, ruins, bosses and quest locations across selected islands
- Terrain-aware routing that holds a maximum grade and protects the terrain of locations
- River fords and ruined wooden and stone bridges; Dvergr viaducts and bridges in the Mistlands
- Staircases where the ground is too steep for a road
- Bridges and staircases are built from vanilla pieces, so players can repair them
- Server-side: players without the mod see and walk the same roads

## Installation

1. Install [BepInEx](https://valheim.thunderstore.io/package/denikson/BepInExPack_Valheim/)
2. Install [Jotunn](https://valheim.thunderstore.io/package/ValheimModding/Jotunn/)
3. Drop `ProceduralRoads.dll` into `BepInEx/plugins/`

On a dedicated server, install it on the server only. Players can join without the mod. Players running Procedural Roads 1.x must update to 2.0 or later or disable the mod before joining. Players with 2.0 or later also receive the road network for local queries.

## Generation

A world's road network is generated once, the first time the world loads, behind the loading screen. **Road generation is compute and memory intensive and can take a while.** How long depends on your machine, and it happens only once per world. Tip: build the world with its roads on your fastest machine, then copy the world to where you need it (a dedicated server, another PC). Use **Cancel and return to menu** to stop it; the next load starts again. Saved networks load without generating. On a dedicated server, players can join once generation has finished, unless `StagedGeneration` is On.

### Staged generation

A world hosted from the game (single player, or a player hosting) builds the starter island first, and any island within `StagedFirstLoadRadius` of it, shore to shore; the loading screen then offers **Play now**, and the other islands' roads are built in the background while you play (waiting on the loading screen builds every island first). A dedicated server does the same with `StagedGeneration` On. The roads are the same either way; only when they are built changes.

- Order: the island nearest the world's centre first until a player is in the world, then the island nearest a player, never one a player is about to explore.
- Load: the background uses the processor cores the game leaves spare, builds several islands at once when the cores and memory allow and fewer when they do not, and pauses while the frame rate is low.
- While islands are being built, `road_generate` and `road_regen_islands` are refused until it is done, and the manual road commands work only on islands already built (not while an island is being built, nor on or into an island still waiting). `road_staged` says what is left.
- A world saved, quit or crashed with islands still waiting finishes them in the background when it loads again.
- Server owners: islands in progress keep checkpoints in `<world>.roads-checkpoints/` inside the world's save folder. It is deleted once every island is built, is safe to delete, and need not be backed up. A game or mod update starts the islands that were in progress again.

Roads are best on a fresh world. A world explored before it had roads asks once, on its first load with the mod, what to do with the land explored so far:

- **Build roads through explored land too** (recommended): the world is backed up first (`<world>_backup_<date>`, restored from Manage saves). Zones with your buildings or terrain edits are left exactly as they are, and the roads go round them; use `road_connect` to join your builds to the network.
- **Build roads in new land only**: everything explored so far stays as it is.
- **Skip road building**: no roads, and the world stays as it is. Not asked again; `road_generate` can still build them.
- **Back to the menu**: nothing is decided; the next load asks again.

A dedicated server, which has no screen, takes the recommended answer. `ExistingWorldFirstLoadRoads` gives the answer instead of asking.

A world whose roads were made by an older version (1.x) loads with its roads exactly as they are: 2.0 does not update them, add roads to them or build them again, and the log (and the host's screen) says so once per load.

## Configuration

Edit `warpalicious.ProceduralRoads.cfg` in `BepInEx/config/`:

| Setting | Default | Description |
|---------|---------|-------------|
| IslandRoadPercentage | 33 | Percentage of islands selected for roads: starter island guaranteed, the rest chosen by IslandSelectionMode (0 disables generation) |
| IslandSelectionMode | RandomBiomeEqualSpread | Which islands fill IslandRoadPercentage: Random (drawn by world seed weighted by land), LargestFirst, RandomBiomeEqualSpread (drawn by world seed, keeping the chosen land about equal across Meadows, Black Forest, Swamp, Mountains, Plains and Mistlands), LargestFirstBiomeEqualSpread (largest first with the same balance); never changes the number of islands or destinations |
| WorldDestinationBudget | 272 | World target. Each selected island gets at least four slots even if that exceeds the target. Remaining slots are shared by land area and rounded per island. Required locations can exceed the quota, and too few candidates can leave slots unused. Higher targets can increase generation and loading time. Lower IslandRoadPercentage to select fewer islands. (50-2000) |
| CustomLocations | (empty) | Comma-separated list of location names (exact case) to include in road generation |
| RequiredLocations | (empty) | Comma-separated list of location names that are always destinations, past WorldDestinationBudget; an island holding one always gets roads (unless IslandRoadPercentage is 0) |
| ExcludedDestinationBiomes | AshLands, DeepNorth | Biomes whose locations are never destinations (roads may still pass through); None allows every biome. Ashlands and Deep North islands hold no other biome, so with the default list roads do not reach them at all |
| ExistingWorldFirstLoadRoads | Ask | First load of a world explored before it had roads: Ask, IncludeExplored, NewZonesOnly or Skip |
| StagedGeneration | Off | On: a new world's first load builds the starter island and any island within StagedFirstLoadRadius, then lets players in while the rest are built in the background (same roads). Off: every island is built before play. For dedicated servers; a hosted world always works as On, with Play now (see [Staged generation](#staged-generation)). While islands are being built, road_generate and road_regen_islands are refused until it is done and manual roads work only on finished islands. A world with islands still waiting finishes them when it loads again, whatever this says |
| StagedFirstLoadRadius | 300 | A hosted world's first load, and a dedicated server's with StagedGeneration On: metres from the starter island, shore to shore, within which another island's roads are built before play; the starter island always is, 0 builds it alone (0-20000) |
| Weathered (section Structures) | true | Whether road structures (bridges, Dvergr viaducts, and staircases) are laid as old ruins a player can repair (some pieces missing, every piece worn); when false, structures are laid whole and at full health (a bridge's gap for boats stays open either way) (true, false) |
| Enabled, InstanceID (section Analytics) | On, random | One anonymous ping when the game starts; set Enabled to Off to stop it |

Settings apply when a network is generated, not to a saved one. Weathered is saved with the network: islands rebuilt by `road_regen_islands` and roads added by hand keep the wear the network was generated with. Not every selected destination gets a road: some cannot be reached within the grade and location rules. The file is read again when it changes, so no restart is needed. In multiplayer only the server's (or host's) settings are used.

### Custom Locations via Config

Use the `CustomLocations` setting to add locations from other mods (e.g., Expand World Data):

```
CustomLocations = Runestone_Boars,Runestone_Greydwarfs,MerchantCamp
```

## Console Commands

`road_status`, `road_progress`, `road_staged`, `road_topology` and `road_topology_nearest` work for anyone (including multiplayer clients, fetching live server status). Players can also open the **F2** menu at any time to see background road generation progress, active islands, worker count, and RAM usage. The other commands need cheats enabled (`devcommands`); `road_generate`, `road_regen_islands` and the manual road commands run on the host or server.

| Command | Description |
|---------|-------------|
| `road_status` | Detailed generation status: islands completed/left/failed, active island stages and targets, session elapsed time, worker budget, RAM usage, throttle reasons (RAM/FPS/players), and terrain bake progress (works on server and multiplayer clients) |
| `road_progress` | Generation phase, island count, and a one-line background staged summary when active |
| `road_topology [all]` | The road network other mods are answered from (on a client, the server's copy): its points, connected networks and location road ends |
| `road_topology_nearest [radius]` | The road nearest you in that network: route, centre, heading and width |
| `road_connect`, `road_path`, `road_mark` | Build when no other players are connected. You can still edit marks online. `budget <steps>` lets a search go further than the default 30,000 steps; `road_mark cancel` stops a running search. See [manual roads](docs/manual-roads.md) |
| `road_staged` | While islands are built in the background (a hosted world after Play now, or StagedGeneration On): the islands left, active islands, worker/RAM state, and any that failed (also works from multiplayer clients) |
| `road_generate [NewZonesOnly\|IncludeExplored\|Skip] [force]` | Generate the whole network on a world that has none; it can take many minutes. The land explored so far is treated as you choose: `NewZonesOnly` builds only in land explored from now on; `IncludeExplored` (the default) saves and backs up the world, then builds through the explored land too, round your buildings and terrain edits (the backup is the undo); `Skip` runs nothing. On a world with a road network it refuses: `road_regen_islands` builds the unexplored islands again |
| `road_regen_islands [x z] [force]` | Build the roads of every unexplored island again (or only the island at x z), the rest of the network kept as it is. An island with an explored zone or a manual road is never built again. It first lists what it would build again and keep; run it again within 2 minutes, or add `force`. Not on a network an older version (1.x) made |
| `road_pins` | Place map pins at the start point of each generated road |
| `road_islands` | Detect the islands road generation uses and place map pins at their centers |
| `road_clearpins` | Remove all map pins added by ProceduralRoads |

## API for Mod Authors

Other mods can register locations for road generation programmatically.

### Direct Reference (if embedding or referencing the DLL)

```csharp
using ProceduralRoads;

// Register a location
RoadNetworkGenerator.RegisterLocation("MyCustomLocation");

// Unregister if needed
RoadNetworkGenerator.UnregisterLocation("MyCustomLocation");

// Get all registered locations
IReadOnlyCollection<string> locations = RoadNetworkGenerator.GetRegisteredLocations();
```

### Reflection (soft dependency, no DLL reference required)

```csharp
private static void RegisterRoadLocation(string locationName)
{
    var assembly = AppDomain.CurrentDomain.GetAssemblies()
        .FirstOrDefault(a => a.GetName().Name == "ProceduralRoads");

    if (assembly == null) return;

    var generatorType = assembly.GetType("ProceduralRoads.RoadNetworkGenerator");
    var method = generatorType?.GetMethod("RegisterLocation", 
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

    method?.Invoke(null, new object[] { locationName });
}
```

### Available API Methods

| Method | Signature | Description |
|--------|-----------|-------------|
| `RegisterLocation` | `void RegisterLocation(string locationName)` | Add a location to road generation |
| `UnregisterLocation` | `void UnregisterLocation(string locationName)` | Remove a location from road generation |
| `GetRegisteredLocations` | `IReadOnlyCollection<string> GetRegisteredLocations()` | Get all registered location names |

### Notes

- Register locations during mod initialization (Awake/Start)
- Location names must match the prefab name exactly (e.g., `Runestone_Boars`, not `Runestone Boars`)
- Both API registrations and config entries are merged at generation time
- A registered or configured place that shows a map icon (a village, a port) can be a destination; its icon stays
  off the map until a player comes near enough for the game to place it. A unique place (a trader) never is

## Development

Unit tests: `dotnet test ProceduralRoads.Tests`. Speed and looks are checked in the game before a release: [release checks](docs/release-checks.md).

## License

MIT License - see LICENSE.md

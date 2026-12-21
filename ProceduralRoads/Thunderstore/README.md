[![Procedural Roads](https://i.imgur.com/gvWIgpc.png)](https://www.youtube.com/watch?v=E4uMPrtST5k)

# Procedural Roads

Adds roads between dungeons, settlements, ruins, boss altars and quest locations. Roads and stairs are 4 m wide. You'll find fords and ruined bridges along the way and Dvergr viaducts in the Mistlands. You can repair the bridges and stairs with your hammer.

## Updating to 2.0

**Update the server and everyone using Procedural Roads together.** Anyone still on 1.x will get a message to update. You can also install it on the server only. Players without the mod can join.

Your 1.x world keeps its roads. Updating won't extend them or rebuild them. If you want the new roads on unexplored islands, run `road_regen_islands` and check the list before you confirm.

## Installation

For Valheim 1.0.32, install BepInExPack Valheim 5.4.2360 and Jotunn 2.30.3. If you're installing manually, put `ProceduralRoads.dll` in `BepInEx/plugins`.

## When do I get roads?

On a new world hosted from the game, you'll see **Play now** once the starter island and nearby islands have roads. You can wait for all the roads or start playing and let the rest finish in the background. You'll get the same roads either way.

Dedicated servers build all the roads before anyone joins by default. Set `StagedGeneration` to On to let players in sooner. Generation uses a lot of memory and CPU. I suggest generating the world on your fastest machine and copying it over once it's done.

If you've already explored a world without roads, you can back it up and add roads through explored land too, stick to new areas or skip generation. Roads go around zones where you've built or changed the terrain. Dedicated servers include explored land by default.

## Configuration

Edit `warpalicious.ProceduralRoads.cfg` in `BepInEx/config/`. Only the host or server settings apply.

2.0 removes `RoadWidth` and `PathfindingMaxIterations` from your config. Both are fixed now. `WorldDestinationBudget` replaces `MaxLocationsPerIsland`.

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `IslandRoadPercentage` | 33 | 0-100 | Percentage of islands the mod will attempt to generate roads on (starter island guaranteed, the rest chosen by `IslandSelectionMode`). 0 disables generation. Setting this to 100 does not guarantee every island will have roads. See "Why some islands have no roads" below. |
| `WorldDestinationBudget` | 272 | 50-2000 | World target. Each selected island gets at least four slots even if that exceeds the target. Remaining slots are shared by land area and rounded per island. Required locations can exceed the quota, and too few candidates can leave slots unused. Higher targets can increase generation and loading time. Lower IslandRoadPercentage to select fewer islands. |
| `IslandSelectionMode` | RandomBiomeEqualSpread | Random, LargestFirst, RandomBiomeEqualSpread, LargestFirstBiomeEqualSpread | Which islands fill `IslandRoadPercentage`. Random: drawn by the world seed, weighted by island land. LargestFirst: the largest islands. RandomBiomeEqualSpread: drawn by the world seed while keeping the chosen land about equal across Meadows, Black Forest, Swamp, Mountains, Plains and Mistlands. LargestFirstBiomeEqualSpread: the largest islands with that same balance. The number of islands and destinations is the same in every mode. |
| `CustomLocations` | *(empty)* | | Comma-separated list of location names (exact case) to include in road generation. Use this for locations added by Expand World Data or other mods. |
| `RequiredLocations` | *(empty)* | | Comma-separated list of location names that are always destinations, past `WorldDestinationBudget`. An island holding one always gets roads (unless `IslandRoadPercentage` is 0). A listed name counts as a custom location too. |
| `ExcludedDestinationBiomes` | AshLands, DeepNorth | biome names, comma-separated, or None | Biomes whose locations are never chosen as destinations. Roads may still pass through them. Ashlands and Deep North islands hold no other biome, so with the default list roads do not reach them at all. |
| `ExistingWorldFirstLoadRoads` | Ask | Ask, IncludeExplored, NewZonesOnly, Skip | What the first load of a world explored before it had roads does. A dedicated server takes IncludeExplored when set to Ask. |
| `StagedGeneration` | Off | On, Off | Build distant islands while players are online. Always on for worlds hosted from the game. |

| `StagedFirstLoadRadius` | 2000 | 0-20000 | A hosted world's first load, and a dedicated server's with `StagedGeneration` On: how far from the spawn, in metres, an island may be for its roads to be built before play. The starter island always is. 0 builds it alone. |
| `Weathered` (section Structures) | true | true, false | Whether road structures (bridges, Dvergr viaducts, and staircases) are built as old ruins players can repair (some pieces missing, every piece worn). When false, they are built whole and at full health (a bridge's gap for boats stays open either way). Saved with the network when it is generated. |
| `Enabled`, `InstanceID` (section Analytics) | On, random | | One anonymous ping when the game starts. Set `Enabled` to Off to stop it. |

The config reloads when you edit it. Changes apply to future generation. Rebuilt islands and manual roads keep the world's original `Weathered` setting.

## Staged generation

Run `road_staged` to see what's left. The slowest islands go first until someone joins. Then the islands closest to players get priority. Generation pauses if your frame rate drops.

After a quit or crash, unfinished islands resume from checkpoints in `<world>.roads-checkpoints/`. The folder goes away once they're done. Updating the game or mod can restart work on unfinished islands.

You can add manual roads on finished islands. Wait for all islands to finish before using `road_generate` or `road_regen_islands`.

## Why some islands have no roads

Even with IslandRoadPercentage set to 100, some islands may not receive roads. This setting controls which islands the mod *attempts* to place roads on, but road generation can still fail for several reasons:

- **Not enough key locations**: roads are built between recognized points of interest (bosses, dungeons, crypts, etc.). If an island has fewer than 2 recognized locations, no road network can be created.
- **Terrain is impassable**: if no route between two locations holds the grade and location rules, that road is not built.
- **Search limit**: a road's search has a fixed budget. A complex or very long route may run out of it.
- **Island is too small**: very small landmasses are not detected as islands.

To improve road coverage, try raising `WorldDestinationBudget` and adding location names to `CustomLocations`.

## Console commands

`road_progress`, `road_staged`, `road_topology` and `road_topology_nearest` work for anyone. The others need cheats enabled (`devcommands`). `road_generate`, `road_regen_islands` and the manual road commands run on the host or server.

| Command | Description |
|---------|-------------|
| `road_generate [NewZonesOnly\|IncludeExplored\|Skip] [force]` | Generate the network on a world that has none. The land explored so far is treated as you choose: `IncludeExplored` (the default) backs up the world and builds through it, round your buildings and terrain edits. `NewZonesOnly` builds only in land explored from now on. `Skip` does nothing. |
| `road_regen_islands [x z] [force]` | Build every unexplored island again (or the one at x z), keeping the rest. It first lists what it would build again. Run it again within 2 minutes, or add `force`. |
| `road_connect [x z] [budget <steps>] [force]` | Join the network on your island from where you stand (or x z). |
| `road_path x,z x,z ... [budget <steps>] [force]` | Build a road through the given points in order. |
| `road_mark add\|list\|undo\|build\|clear\|cancel` | Collect waypoints while exploring, then build a road through them. `cancel` stops a running search. |
| `road_progress` | Generation phase and island count. |
| `road_topology [all]`, `road_topology_nearest [radius]` | The road network as other mods see it, and the road nearest you. |
| `road_staged` | While islands are built in the background (a hosted world after Play now, or `StagedGeneration` On): islands left, the ones being built, and failures. |
| `road_pins` | Place map pins at road start points. |
| `road_islands` | Detect islands and place pins at their centers. |
| `road_clearpins` | Remove all map pins added by ProceduralRoads. |

Manual roads (`road_connect`, `road_path`, `road_mark build`) are built only while no other players are connected, follow the same rules as generated roads, and go round zones players changed unless `force` is given. `budget <steps>` lets the search go further than the default 30,000 steps. Marks inside protected places are rejected right away.

## Donations

I make mods because I enjoy it. If you'd like to say thanks you can [tip me here](https://ko-fi.com/warpalicious).

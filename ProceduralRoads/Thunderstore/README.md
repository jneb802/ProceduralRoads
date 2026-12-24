[![Procedural Roads](https://i.imgur.com/gvWIgpc.png)](https://www.youtube.com/watch?v=E4uMPrtST5k)

# Procedural Roads

Generates a network of roads throughout the Valheim world, connecting dungeons, settlements, ruins, boss altars and quest places.

Supports Valheim 1.0. Requires Jotunn 2.30.2 or newer.

## Features

- Roads between a seeded mix of locations on selected islands, routed over the terrain at a walkable grade, reaching dungeon and ruin entrances.
- Roads and staircases 4 m wide. Staircases climb ground too steep for a road and hug the hillside.
- River fords, ruined wooden and stone bridges, and Dvergr viaducts and bridges in the Mistlands. Railings where you could fall.
- Bridges and staircases are built from vanilla pieces, so players can repair them. The `Weathered` setting chooses whether they are built as old ruins or whole.
- Server-side: on a dedicated server, install it on the server only. Players can join without the mod and walk the same roads. Players running Procedural Roads 1.x must update to 2.0 or later, or disable the mod, before joining.
- An API for mod developers to register their locations, and support for custom locations from Expand World Data or other mods.
- Anonymous analytics to help improve the mod (opt-out in the config).
- Check out the YouTube video showcasing the mod: click the banner image above.

## Generation

- A world's roads are generated once, the first time it loads, behind the loading screen. **Road generation is compute and memory intensive and can take a while**; how long depends on your machine, and it happens only once per world. Tip: build the world with its roads on your fastest machine, then copy the world to where you need it. **Cancel and return to menu** stops it; the next load starts again. On a dedicated server, players can join once it has finished.
- `IslandRoadPercentage` of the islands are selected (always including the starter island), and each gets a share of `WorldDestinationBudget` destinations.
- Roads are searched between the destinations, holding a maximum grade and keeping clear of locations, then joined into one network per island. Steep ground gets a staircase; rivers get a ford, a bridge or a viaduct.
- Each road is painted as a path, its ground levelled to fit the surrounding terrain, and rocks in its way cleared.

## Existing worlds

- Roads are best on a fresh world. A world explored before it had roads asks on its first load what to do with the land explored so far: build roads through it too (the world is backed up first), build them in new land only, or skip them. Zones with your buildings or terrain edits are left as they are, and the roads go round them. A dedicated server builds through explored land; `ExistingWorldFirstLoadRoads` gives the answer instead of asking.
- A world whose roads were made by 1.x keeps them exactly as they are.

## Configuration

Edit `warpalicious.ProceduralRoads.cfg` in `BepInEx/config/`.

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `IslandRoadPercentage` | 33 | 0-100 | Percentage of islands the mod will attempt to generate roads on (starter island guaranteed, the rest chosen by `IslandSelectionMode`). 0 disables generation. Setting this to 100 does not guarantee every island will have roads; see "Why some islands have no roads" below. |
| `WorldDestinationBudget` | 272 | 50-2000 | World target. Each selected island gets at least four slots even if that exceeds the target. Remaining slots are shared by land area and rounded per island. Required locations can exceed the quota, and too few candidates can leave slots unused. Higher targets can increase generation and loading time. Lower IslandRoadPercentage to select fewer islands. |
| `IslandSelectionMode` | RandomBiomeEqualSpread | Random, LargestFirst, RandomBiomeEqualSpread, LargestFirstBiomeEqualSpread | Which islands fill `IslandRoadPercentage`. Random: drawn by the world seed, weighted by island land. LargestFirst: the largest islands. RandomBiomeEqualSpread: drawn by the world seed while keeping the chosen land about equal across Meadows, Black Forest, Swamp, Mountains, Plains and Mistlands. LargestFirstBiomeEqualSpread: the largest islands with that same balance. The number of islands and destinations is the same in every mode. |
| `CustomLocations` | *(empty)* | | Comma-separated list of location names (exact case) to include in road generation. Use this for locations added by Expand World Data or other mods. |
| `RequiredLocations` | *(empty)* | | Comma-separated list of location names that are always destinations, past `WorldDestinationBudget`; an island holding one always gets roads (unless `IslandRoadPercentage` is 0). A listed name counts as a custom location too. |
| `ExcludedDestinationBiomes` | AshLands, DeepNorth | biome names, comma-separated, or None | Biomes whose locations are never chosen as destinations. Roads may still pass through them. Ashlands and Deep North islands hold no other biome, so with the default list roads do not reach them at all. |
| `ExistingWorldFirstLoadRoads` | Ask | Ask, IncludeExplored, NewZonesOnly, Skip | What the first load of a world explored before it had roads does. A dedicated server takes IncludeExplored when set to Ask. |
| `StagedGeneration` | Off | On, Off | On: a new world's first load builds the starter island and any island within `StagedFirstLoadRadius`, then lets players in while every other island's roads are built in the background (the same roads, only built later). Off: every island's roads are built before play. For dedicated servers; a world hosted from the game always works as On, with **Play now** on the loading screen (waiting there builds every island first). While islands are being built, `road_generate` and `road_regen_islands` are refused until it is done, and manual roads work only on islands already built. A world saved, quit or crashed with islands still waiting finishes them in the background when it loads again. |
| `StagedFirstLoadRadius` | 300 | 0-20000 | A hosted world's first load, and a dedicated server's with `StagedGeneration` On: how far from the starter island, in metres, shore to shore, another island may be for its roads to be built before play. The starter island always is; 0 builds it alone. |
| `Weathered` (section Structures) | true | true, false | Whether road structures (bridges, Dvergr viaducts, and staircases) are built as old ruins players can repair (some pieces missing, every piece worn); when false, they are built whole and at full health (a bridge's gap for boats stays open either way). Saved with the network when it is generated. |
| `Enabled`, `InstanceID` (section Analytics) | On, random | | One anonymous ping when the game starts; set `Enabled` to Off to stop it. |

Settings apply when roads are next generated, never to roads already built (Weathered is saved with the network: rebuilt islands and roads added by hand keep it). The file is read again when it changes, so no restart is needed. In multiplayer only the server's (or host's) settings are used.

## Staged generation

Islands left for the background are built nearest the world's centre first until a player is in the world, then nearest a player, using the processor cores the game leaves spare and pausing while the frame rate is low. `road_staged` says what is left. Islands in progress keep checkpoints in `<world>.roads-checkpoints/` inside the world's save folder: it is deleted once every island is built, is safe to delete, and need not be backed up. A game or mod update starts the islands that were in progress again.

$1
Even with IslandRoadPercentage set to 100, some islands may not receive roads. This setting controls which islands the mod *attempts* to place roads on, but road generation can still fail for several reasons:

- **Not enough key locations**: roads are built between recognized points of interest (bosses, dungeons, crypts, etc.). If an island has fewer than 2 recognized locations, no road network can be created.
- **Terrain is impassable**: if no route between two locations holds the grade and location rules, that road is not built.
- **Search limit**: a road's search has a fixed budget; a complex or very long route may run out of it.
- **Island is too small**: very small landmasses are not detected as islands.

To improve road coverage, try raising `WorldDestinationBudget` and adding location names to `CustomLocations`.

## Console Commands

`road_status`, `road_progress`, `road_staged`, `road_topology` and `road_topology_nearest` work for anyone (including multiplayer clients). You can also open the **F2** menu anytime to view background road generation progress, worker count, and RAM usage. The other commands need cheats enabled (`devcommands`); `road_generate`, `road_regen_islands` and the manual road commands run on the host or server.

| Command | Description |
|---------|-------------|
| `road_generate [NewZonesOnly\|IncludeExplored\|Skip] [force]` | Generate the network on a world that has none. The land explored so far is treated as you choose: `IncludeExplored` (the default) backs up the world and builds through it, round your buildings and terrain edits; `NewZonesOnly` builds only in land explored from now on; `Skip` does nothing. |
| `road_regen_islands [x z] [force]` | Build every unexplored island again (or the one at x z), keeping the rest. It first lists what it would build again; run it again within 2 minutes, or add `force`. |
| `road_connect [x z] [budget <steps>] [force]` | Join the network on your island from where you stand (or x z). |
| `road_path x,z x,z ... [budget <steps>] [force]` | Build a road through the given points in order. |
| `road_mark add\|list\|undo\|build\|clear\|cancel` | Collect waypoints while exploring, then build a road through them; `cancel` stops a running search. |
| `road_status` | Detailed generation progress, active island stages, workers, RAM usage, and terrain bake (works on server and multiplayer clients). |
| `road_progress` | Generation phase, island count, and active staged summary. |
| `road_topology [all]`, `road_topology_nearest [radius]` | The road network as other mods see it, and the road nearest you. |
| `road_staged` | While islands are built in the background (a hosted world after Play now, or `StagedGeneration` On): islands left, active islands, worker/RAM state, and failures. |
| `road_pins` | Place map pins at road start points. |
| `road_islands` | Detect islands and place pins at their centers. |
| `road_clearpins` | Remove all map pins added by ProceduralRoads. |

Manual roads (`road_connect`, `road_path`, `road_mark build`) are built only while no other players are connected, follow the same rules as generated roads, and go round zones players changed unless `force` is given. `budget <steps>` lets the search go further than the default 30,000 steps; it may take longer.

## Donations/Tips
I make mods because I enjoy it and want to make Valheim more enjoyable for everyone. If you feel like saying thanks you can tip me here.

| My Ko-fi: | [![ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/warpalicious) |
|-----------|---------------|

## Source Code
Source code is available on Github.

| Github Repository: | <img height="18" src="https://github.githubassets.com/favicons/favicon-dark.svg"></img><a href="https://github.com/jneb802/ProceduralRoads"> Procedural Roads</a> |
|-----------|---------------|

[![Procedural Roads](https://i.imgur.com/gvWIgpc.png)](https://www.youtube.com/watch?v=E4uMPrtST5k)

# Procedural Roads

Generates a network of roads throughout the Valheim world. Increases world generation time. You'll find ruined wood and stone bridges over rivers, staircases that follow the hillside and Dvergr viaducts in the Mistlands.

For Valheim 1.0.32 install BepInExPack Valheim 5.4.2360 and Jotunn 2.30.3.

Thanks to [Tys von Gaza](https://github.com/tvongaza) for writing most of 2.0!

## Features

- Adds road networks throughout the world.
- Roads on the same island can join up, pass under arches and take you right up to the door of a dungeon.
- Roads and stairs are 4 meters wide. You can repair bridges and stairs with your hammer.
- Roads are generated per island. The IslandRoadPercentage setting controls what percentage of islands the mod will *attempt* to generate roads on.
- API for mod developers to register their locations for road network connection.
- Support for custom locations from Expand World Data or other mods.
- Anonymous analytics to help improve the mod (opt-out available in config).
- You can install the mod on the server only. Players without the mod can join and use the roads.
- Checkout my youtube video showcasing the mod. Click the banner image above.

## Road generation process
- Road generation starts after all locations have been placed.
- First we detect all the islands in the world.
- With road generation on, we start with the starter island. By default the mod tries to spread the rest evenly across biomes.
- Within the island, we find locations and build a network of roads between them. Some locations are prioritized over others, such as bosses and dungeons. Some locations are excluded entirely.
- Once we have locations, we use A* pathfinding to find a route between them. Roads can cross rivers at fords or bridges.
- Once a road is defined, paint it as a stone path and smooth its height to fit the surrounding terrain.

## Instructions
- Roads will automatically generate for new worlds.
- If you're hosting a new world from the game, click Play now once the starter island and nearby islands have roads. The rest will generate in the background.
- In one Windows test it took about 3 minutes to get to Play now. On a 16 GB MacBook Air it took 26 minutes for five islands and about 5 minutes for just the starter island. The rest can take hours in the background.
- Press F2 to see how many islands are done and what's being built. Use `road_status` in the console for more detail.
- Dedicated servers generate all roads before anyone joins by default. Set `StagedGeneration` to On to let players join sooner.
- If you're updating from 1.x, update the server to 2.0. Anyone still using 1.x will need to update or disable the mod to join.
- Your 1.x world keeps its roads. To get 2.0 roads, start a new world or use `road_regen_islands` on unexplored islands.
- Please make a backup before adding roads to an existing world!
- If you've already explored a world without roads, you can add roads to explored areas too, only add them to new areas or skip generation. Roads avoid areas where you've built or changed the terrain.
- To add roads to an existing world, use the road_generate command shown below. This only works if the world has no road network yet. You can validate using the road_pins command to see where roads were placed. Then you can use road_clearpins to remove the road_pins on your map.

## Configuration

Edit `warpalicious.ProceduralRoads.cfg` in `BepInEx/config/`. Only the host or server settings apply to roads.

2.0 removes `RoadWidth` and `PathfindingMaxIterations`. Both are fixed now. `WorldDestinationBudget` replaces `MaxLocationsPerIsland`.

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `IslandRoadPercentage` | 33 | 0-100 | Percentage of islands the mod will attempt to generate roads on. 0 disables road generation. Setting this to 100 does not guarantee every island will have roads. See "Why some islands have no roads" below. |
| `WorldDestinationBudget` | 272 | 50-2000 | Target number of locations to connect across the whole world. Larger islands get a bigger share. |
| `IslandSelectionMode` | RandomBiomeEqualSpread | Random, LargestFirst, RandomBiomeEqualSpread, LargestFirstBiomeEqualSpread | Select islands randomly or start with the largest islands first. The EqualSpread options balance the amount of land picked in each biome. |
| `CustomLocations` | *(empty)* | | Comma-separated list of location names to include in road generation. Use this for locations added by Expand World Data or other mods. Custom locations are prioritized at the same level as dungeons. |
| `RequiredLocations` | *(empty)* | | Comma-separated list of locations to include even if you go over the budget. The mod still needs to find a route. |
| `ExcludedDestinationBiomes` | AshLands, DeepNorth | Comma-separated biome names or None | Roads can pass through these biomes but won't pick locations in them. |
| `ExistingWorldFirstLoadRoads` | Ask | Ask, IncludeExplored, NewZonesOnly, Skip | What to do the first time you load an explored world without roads. Dedicated servers use IncludeExplored for Ask. |
| `StagedGeneration` | Off | On, Off | Generate roads on distant islands while players are online. Always on when hosting from the game. |
| `StagedFirstLoadRadius` | 300 | 0-20000 | How far from the starter island to build roads before you play, in meters from shore to shore. If the starter island gets no roads, we measure from spawn. Set to 0 for just the starter island. If your config already says 2000, it stays at 2000. |
| `Weathered` | true | true, false | Generate bridges, stairs and viaducts as ruins. Set to false to build them intact. Gaps for boats stay open either way. |
| `Enabled` (Analytics) | On | On, Off | Set to Off to disable anonymous analytics. |
| `InstanceID` (Analytics) | Random | | Random ID for analytics. |

Changes apply to future road generation. Rebuilding islands keeps the original `Weathered` setting.

## Why some islands have no roads
Even with IslandRoadPercentage set to 100, some islands may not receive roads. This setting controls which islands the mod *attempts* to place roads on, but road generation can still fail for several reasons:

- **Not enough key locations**. Roads are built between recognized points of interest (bosses, dungeons, crypts, etc.). If an island has fewer than 2 recognized locations, no road network can be created.
- **Terrain is impassable**. If there is no viable path between two locations, that road will not be generated.
- **Pathfinding iteration limit**. Complex or long-distance routes may require more iterations than the fixed limit allows.
- **Island is too small**. Very small landmasses are not detected as islands during the island detection phase.

To improve road coverage, try raising `WorldDestinationBudget` and adding location names to `CustomLocations`.

## Console Commands

Anyone can use `road_status`, `road_progress`, `road_staged`, `road_topology` and `road_topology_nearest`. All other commands require cheats enabled (`devcommands`).

| Command | Description |
|---------|-------------|
| `road_generate [NewZonesOnly\|IncludeExplored\|Skip] [force]` | Generate roads for an existing world without roads. Use NewZonesOnly to leave explored areas alone. |
| `road_regen_islands [x z] [force]` | List unexplored islands to rebuild or specify one island at x z. Run the same command again within 2 minutes to confirm. |
| `road_pins` | Place map pins at road start points for visualization. |
| `road_islands` | Detect islands and place pins at their centers. |
| `road_clearpins` | Remove all map pins added by ProceduralRoads. |
| `road_connect [x z] [budget <steps>] [force]` | Connect your position or the coordinates you give to the road network on your island. |
| `road_path x,z x,z ... [budget <steps>] [force]` | Build a road through the points in order. |
| `road_mark add\|list\|undo\|build\|clear\|cancel` | Mark points as you explore and build a road through them. Use cancel to stop the search. |
| `road_status` | Show islands finished and left to build, what's being built, time spent and memory use. Works on multiplayer clients too. |
| `road_progress` | Show road generation progress. |
| `road_staged` | Show which islands are left, in progress or failed. |
| `road_topology [all]` | Show the road network as other mods see it. |
| `road_topology_nearest [radius]` | Show the road nearest you. |

Run generation and manual road commands on the host or server. Wait for all islands to finish before using `road_generate` or `road_regen_islands`. You can build manual roads on finished islands when no other players are connected.

## Donations/Tips
I make mods because I enjoy it and want to make Valheim more enjoyable for everyone. If you feel like saying thanks you can tip me here.

| My Ko-fi: | [![ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/warpalicious) |
|-----------|---------------|

## Source Code
Source code is available on Github.

| Github Repository: | <img height="18" src="https://github.githubassets.com/favicons/favicon-dark.svg"></img><a href="https://github.com/jneb802/ProceduralRoads"> Procedural Roads</a> |
|-----------|---------------|

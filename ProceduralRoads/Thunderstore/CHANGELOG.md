| `Version` | `Update Notes`    |
|-----------|-------------------|
| 2.0.0     | - Everyone using the mod needs to update together, including the server. Players on 1.x can't join. Players without the mod can, so you can install it on the server only. |
|           | - Your 1.x world keeps its roads. Use `road_regen_islands` for 2.0 roads on unexplored islands or start a new world. |
|           | - Added roads to dungeons, settlements, ruins and boss altars. Cleared boulders from entrances and joined roads on the same island. Removed dead ends along the shore. |
|           | - Made roads and stairs 4 m wide. Added hillside stairs, fords, ruined bridges and Dvergr viaducts. You can repair them. |
|           | - Added railings where you could fall and kept room for boats under bridges. Roads can pass under arches. Added walls and vines to black marble stairs. |
|           | - Added Play now to the loading screen. Once the islands near spawn have roads you can play while the rest finish. Generation pauses if your FPS drops and resumes from checkpoints after a quit or crash. |
|           | - Added `StagedGeneration` for dedicated servers (off by default) and `StagedFirstLoadRadius`. Use `road_staged` to see what's left. |
|           | - Added a choice on first load for explored worlds without roads. Added `ExistingWorldFirstLoadRoads` and `Weathered`. |
|           | - Added `IslandSelectionMode`, `RequiredLocations` and `ExcludedDestinationBiomes`. Replaced `MaxLocationsPerIsland` with `WorldDestinationBudget` (272 by default). Removed `RoadWidth` and `PathfindingMaxIterations`. Only server settings apply. |
|           | - Use `road_generate` on worlds without roads. Wait for staged generation to finish before generating or rebuilding islands. |
|           | - Added `road_connect`, `road_path` and `road_mark` for manual roads. Build on finished islands while nobody else is online. Use `budget <steps>` to search farther or `road_mark cancel` to stop. |
|           | - Reduced memory use. If an island fails the others still get roads. Check the log for the command to retry it. |
|           | - Fixed roads at the edge of the world preventing road networks from loading. Fixed floating stairs, missing landings and grass coming through steps and decks. |
|           | - Added a road travel API for other mods. |
|           | - Updated Jotunn to 2.30.3 and BepInExPack to 5.4.2360. |
| 1.4.4     | - Added Valheim 1.0 compatibility for zone identifiers, debug markers, terrain rebuilds, and saved-world location readiness. |
|           | - Fixed road metadata object initialization. Empty road networks now replace previously saved road data. |
|           | - Added the MaxLocationsPerIsland setting. Updated the Jotunn requirement to 2.30.2 and BepInExPack to 5.4.2351. |
| 1.4.3     | - Fixed an issue where customLocations rarely got roads. I increased their default selection weight from 20 --> 80 |
| 1.4.2     | - Increased default pathfinding iterations to 10,000 to improve road generation success on complex terrain. Added configurable PathfindingMaxIterations setting. |
|           | - Added small analytics code to ping whenever game starts with my mod so I can get usage data. Totally anonymous and no player data is sent. You can disable if you'd like. |
| 1.4.1     | - Increase generation time by decreasing the max pathfinding iterations during A* pathfinding |
| 1.4.0     | - Fixed an issue that caused roads to regenerate every time openning a world. |
| 1.3.1     | - Fixed and issue causing custom locations to not be registered to the road network. |
| 1.3.0     | - Fixed the infinite world generation bug. |
| 1.2.0     | - Fixed road point peristence between world loads, road_pins should work after world reload now. |
| 1.1.0     | - Added ability for road points to persist to world zdo so that road_pins works after world reload. |
| 1.0.0     | - Initial Release |

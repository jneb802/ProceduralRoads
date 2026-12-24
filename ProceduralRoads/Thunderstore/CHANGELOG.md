| `Version` | `Update Notes`    |
|-----------|-------------------|
| 2.0.0     | - Roads to dungeons, settlements, ruins, boss altars and quest places, generated once per world behind the loading screen. |
|           | - Roads and staircases are 4 m wide. Staircases climb steep ground and hug the hillside; fords, ruined bridges and Dvergr viaducts cross rivers and gaps, all built from vanilla pieces players can repair. |
|           | - Roads reach dungeon and ruin entrances through a proper bend, join into one network per island, and pass under viaducts and arches where there is headroom. Railings where you could fall; bridges keep a sailable opening. |
|           | - A world explored before it had roads asks what to do with the explored land (back up and build through it, new land only, or skip); zones with your buildings or terrain edits are left as they are. |
|           | - Server-only install: players without the mod can join. Players on 1.x must update or disable the mod before joining. Only the server's settings are used. |
|           | - 1.x worlds keep their roads exactly as they are; 2.0 does not regenerate or extend them. |
|           | - New settings: IslandSelectionMode, WorldDestinationBudget, RequiredLocations, ExcludedDestinationBiomes, ExistingWorldFirstLoadRoads, Weathered. Removed: RoadWidth, PathfindingMaxIterations and MaxLocationsPerIsland (now fixed or automatic; cleaned out of the config file). |
|           | - road_generate builds a network only on a world with none; road_regen_islands [x z] [force] rebuilds unexplored islands and lists what it will do first. |
|           | - Manual roads (road_connect, road_path, road_mark): built while no other players are online, can search further with `budget <steps>`, show their progress, and can be cancelled with road_mark cancel. |
|           | - Generation uses much less memory and runs as many islands at once as the machine can hold. If one island fails, the rest still get roads and the log names the island and the command to rebuild it. |
|           | - Staged generation: a hosted world's loading screen offers **Play now** once the starter island is built, and the other islands' roads are built in the background while you play; a quit or crash resumes them on the next load. Dedicated servers opt in with StagedGeneration (StagedFirstLoadRadius adds the islands near the spawn to those built first); road_staged shows what is left. |
|           | - A road travel API for other mods. |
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

# Manual roads

Build roads from the host or server console while no other players are connected. If someone joins during planning and is still connected when the result returns, the build is refused and your marks are kept. You can edit marks and cancel a search while others are online. `force` does not override this restriction.

Run them on the host or server, with cheats enabled (`devcommands`). These commands add roads to the saved network without regenerating it. A manual road follows the same grade, turn, river-crossing and location rules as a generated one, and may also run on dry rock standing in a river; a request that cannot meet them is refused.

Coordinates are world X,Z; the height is taken from the ground.

```
road_connect
road_connect 120 -450
road_connect force
road_path 120,-450 180,-470 240,-420
```

- `road_connect` joins the network on your island from where you stand or from the coordinates you supply. If the nearest junction cannot be reached, it tries the next. The search may take a while, and the game may pause while it runs. When nothing can be built, it says why and where, and how many roads it tried.
- Inside a location or its road clearance, `road_connect` builds nothing the first time and names the location. Run the same command again within two minutes to join that location to the network from its landing or approach, as the generator would.
- `road_path` routes through 2 to 32 points in order, all on one island; it can make an island's first road.
- `budget <steps>` (`road_connect budget 60000`, `road_path ... budget 60000`, `road_mark build budget 60000`) lets the search go further than the default 30,000 steps, with staircases searched in proportion. It may take longer, and the world is held meanwhile.

A manual road goes round every zone players changed (something a player built, or a terrain edit in land explored before the roads), and its levelling stays out of them. To build into one on purpose, stand in it for `road_connect` or put a mark in it: the first run builds nothing and names the zones; run the same command again within two minutes to build it there, over whatever stands on its line. `force` at the end (`road_connect force`, `road_path ... force`, `road_mark build force`) builds through any zone at once and says which zones players had changed.

To collect points while exploring, move to each point and add it, then build:

```
road_mark add
road_mark list
road_mark build
```

`road_mark undo` removes the last point and `road_mark clear` empties the draft. `road_mark cancel` stops a running manual road search, which then reports that it was cancelled. A failed build keeps the draft. Drafts last until the world is unloaded or its network is replaced or built again (road_generate, road_regen_islands, or a run of either that publishes nothing). On a dedicated server, use explicit coordinates or `road_mark add player <peer-id>`.

## Saving

A manual road is saved with the network and kept across save and reload. `road_regen_islands` never builds an island with a manual road again, so the road stays as it is. Terrain changes only inside the new road's footprint; zones that are not loaded get the road when they load. There is no undo.

Manual roads are refused on a world whose saved network could not be read. Older builds of the mod cannot read a network with manual roads, so back up the world before downgrading.

Players without the mod get the new road like any other: only the server writes roads.

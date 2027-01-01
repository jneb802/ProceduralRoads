# Built-in bridge kits: sources and credits

ProceduralRoads carries 26 built-in bridge and viaduct kits (17 Nordic, 9 community) laid by its parametric bridge
engine (`ParametricBridgeKits`) from the game's own prefabs. They are off unless the server turns on
`[Bridges] IncludeBuiltInBridgeKits` (default `false`); with it off none is registered and no crossing can choose one.

Each kit is its own code: it lays the game's pieces along a crossing of any length, round the ship lanes and stair ends
the crossing has, and the support rule (`SupportGraph`) reads every structural piece before the kit is chosen. No kit
copies a saved build: each takes its look (its pieces, its proportions, its towers and gates) from the design named
below.

## Permission

The designs below are credited as their kits' inspiration. **The author of Nordic Biome Bridges has given permission for
its look; for the other three sources permission is pending.** Until it is given, their kits are credited but not
cleared for release.

| Source | Kits | Author | Permission or licence |
|---|---|---|---|
| Nordic Biome Bridges (a PlanBuild blueprint pack; blueprints `Nordic_Bridge_<Biome>_*`) | the 17 `nordic_*` kits | not recorded | permission given by the author |
| Val-Con 2026 Showcase (entries #36, #37, #45, #46, #77, #160, #219) | `valcon_stone_arch_footbridge`, `valcon_swamp_boardwalk`, `valcon_rainbow_arch_bridge`, `valcon_grausten_viaduct` | not recorded | permission pending |
| NineByte Adventure Map (RPGWorld) (crossings #12, #13, #14, #18, #35, #40, #43, #79, #80, #82, #83, #84, #88, #89, #90, #108, #145, #464, #492, #521) | `rpgworld_iron_lattice_footbridge`, `rpgworld_covered_stone_pier_bridge`, `rpgworld_plains_suspension_bridge`, `rpgworld_stone_viaduct`, `valcon_swamp_boardwalk` | not recorded | permission pending |
| Vanillaheim 2026 Season 1 (builds #153, #182, #183) | `vanillaheim_corewood_footbridge` | not recorded | permission pending |

## Kits

Spans are the crossing lengths a kit takes; the highest pier is the deepest ground under its deck it takes.

| Kit | Biomes | Kind | Span | Highest pier | Source |
|---|---|---|---|---|---|
| `nordic_meadows_bridge` | Meadows, 600 m or more from the world's centre | bridge | 8–84 m | 14 m | Nordic Biome Bridges, `Nordic_Bridge_Meadows_*` |
| `nordic_blackforest_bridge` | Black Forest | bridge | 8–84 m | 12 m | Nordic Biome Bridges, `Nordic_Bridge_Black_Forest_*` |
| `nordic_swamp_bridge` | Swamp | bridge | 8–96 m | 22 m | Nordic Biome Bridges, `Nordic_Bridge_Swamp_*` |
| `nordic_mountain_bridge` | Mountain | bridge | 8–96 m | 22 m | Nordic Biome Bridges, `Nordic_Bridge_Mountain_*` |
| `nordic_plains_bridge` | Plains | bridge | 8–96 m | 22 m | Nordic Biome Bridges, `Nordic_Bridge_Plains_*` |
| `nordic_mistlands_bridge` | Mistlands | bridge | 8–96 m | 24 m | Nordic Biome Bridges, `Nordic_Bridge_Mistlands_*` |
| `nordic_mistlands_viaduct` | Mistlands | viaduct, clearance 8 m or more | 16–140 m | 36 m | Nordic Biome Bridges, `Nordic_Bridge_Mistlands_*` |
| `nordic_ashlands_bridge` | Ashlands | bridge | 8–96 m | 24 m | Nordic Biome Bridges, `Nordic_Bridge_Ashlands_*` |
| `nordic_deepnorth_bridge` | Deep North | bridge | 8–96 m | 22 m | Nordic Biome Bridges, `Nordic_Bridge_Deep_North_*` |
| `nordic_meadows_high_arch` | Meadows, 3000 m or more from the world's centre | high arch over the ship lanes | 64–120 m | 20 m | Nordic Biome Bridges, `Nordic_Bridge_Meadows_*` |
| `nordic_blackforest_high_arch` | Black Forest, 3000 m or more from the world's centre | high arch | 64–120 m | 20 m | Nordic Biome Bridges, `Nordic_Bridge_Black_Forest_*` |
| `nordic_swamp_high_arch` | Swamp | high arch | 64–120 m | 20 m | Nordic Biome Bridges, `Nordic_Bridge_Swamp_*` |
| `nordic_mountain_high_arch` | Mountain | high arch | 64–120 m | 20 m | Nordic Biome Bridges, `Nordic_Bridge_Mountain_*` |
| `nordic_plains_high_arch` | Plains | high arch | 64–120 m | 20 m | Nordic Biome Bridges, `Nordic_Bridge_Plains_*` |
| `nordic_mistlands_high_arch` | Mistlands | high arch | 64–120 m | 20 m | Nordic Biome Bridges, `Nordic_Bridge_Mistlands_*` |
| `nordic_ashlands_high_arch` | Ashlands | high arch | 64–120 m | 20 m | Nordic Biome Bridges, `Nordic_Bridge_Ashlands_*` |
| `nordic_deepnorth_high_arch` | Deep North | high arch | 64–120 m | 20 m | Nordic Biome Bridges, `Nordic_Bridge_Deep_North_*` |
| `vanillaheim_corewood_footbridge` | Black Forest | bridge | 8–20 m | 10 m | Vanillaheim 2026 Season 1 (#183, #182, #153) |
| `rpgworld_iron_lattice_footbridge` | Swamp, Mountain | bridge | 10–28 m | 12 m | NineByte RPGWorld (#82, #89, #79, #83, #88) |
| `valcon_stone_arch_footbridge` | Swamp, Mountain, Plains | bridge | 10–26 m | 12 m | Val-Con 2026 (#36, #37, #46) |
| `valcon_swamp_boardwalk` | Swamp | bridge | 8–40 m | 12 m | Val-Con 2026 (#219) and NineByte RPGWorld (#521) |
| `rpgworld_covered_stone_pier_bridge` | Plains | bridge | 16–56 m | 16 m | NineByte RPGWorld (#40, #43, #108, #35, #90) |
| `rpgworld_plains_suspension_bridge` | Plains | bridge | 20–64 m | 18 m | NineByte RPGWorld (#12, #14, #464, #13) |
| `rpgworld_stone_viaduct` | Swamp, Mountain, Plains | bridge | 16–110 m | 24 m | NineByte RPGWorld (#84, #18, #80, #145, #492) |
| `valcon_rainbow_arch_bridge` | Plains | high arch | 56–104 m | 20 m | Val-Con 2026 (#45) |
| `valcon_grausten_viaduct` | Ashlands | bridge | 20–120 m | 24 m | Val-Con 2026 (#77, #160) |

The Ashlands kits lay no wood, banner or pier rock (`BuiltInCustomBridgeKitsTests`). The Meadows and Black Forest high
arches, which carry wood-iron spines, stand only 3000 m or more from the world's centre; the Meadows bridge, of core
wood, only 600 m or more.

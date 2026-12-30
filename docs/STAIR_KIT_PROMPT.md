# AI & Modder Starter Prompt Pack — Parametric Staircases (`StairKitApi`)

Copy and adapt the prompt below when asking an AI coding agent (or starting your own mod) to design a structurally sound Valheim staircase kit for ProceduralRoads' zero-dependency **`StairKitApi`** C# reflection API.

---

## Copy-Pasteable Starter Prompt

```markdown
Build a custom Valheim staircase kit for ProceduralRoads using the
zero-dependency C# reflection API (`ProceduralRoads.StairKitApi`, ApiVersion = 1).

### Target Spec
- Kit ID: `<your_kit_id>`
- Target Biome(s): `<Meadows | BlackForest | Swamp | Mountain | Plains | Mistlands | AshLands | DeepNorth | All>`
- Rise range: `<minRise>.. <maxRise>` m (standard 4 m width = two 2 m lanes at `v = -1.0, +1.0`)
- Visual motif: `<describe architecture: e.g. Nordic stave timber steps with carved rails, Ashlands Grausten fortress steps, Deep North ice & timber grand stair>`

### Hard Rules
1. Zero compile-time dependency on `ProceduralRoads.dll` (only `System` and optionally `UnityEngine` primitives).
   Resolve `ProceduralRoads.StairKitApi` via `Type.GetType("ProceduralRoads.StairKitApi, ProceduralRoads", false)`
   with an `AppDomain.CurrentDomain.GetAssemblies()` fallback (works in both Valheim runtime and unit-test hosts).
   - Pull discovery: annotate your static class with your own empty `[ProceduralRoadsStairKit]` attribute and declare
     `TryDescribeStairKit(out string id, out string biomesCsv, out float minRise, out float maxRise, out float maxPierHeight, out float weight)`,
     `TrySolveStairKit(float[] ctx, Func<float, float, float> groundAtUV, out object[] pieces)`,
     and optional `TryPriceStairKit(float[] ctx, out float priceMultiplier)`.
2. **Thread safety (CRITICAL):** `solver` and `pricer` run concurrently on background worker threads — they MUST be
   pure and stateless (no mutable static state, no Unity main-thread API calls like `ZNetScene.instance` or `UnityEngine.Random`).
3. Vanilla Valheim prefabs ONLY so vanilla clients see the staircase with zero client mods.
4. Stair-local coordinate frame:
   - `u` in `[0, ctx[0]]` (`CtxRunLength`) uphill along climb (`+Z` locally)
   - `v` lateral offset (`0` = centerline, `+v` = right; 4 m deck spans `v = -2..+2`, lanes at `v = -1.0, +1.0`)
   - `y` world elevation in the same frame as `StartHeight = ctx[6]`, `EndHeight = ctx[7]`, and `groundAtUV(u, v)`
   - Piece record fields (4..10): `(prefab, u, v, y[, localYaw, localPitch, localRoll, role, health, scale])`
     - `role` byte constants: `0=Auto, 1=Step, 2=Landing, 3=Filler, 4=Support, 5=Rail, 6=RailingPost, 7=Parapet, 8=ParapetSupport, 9=Flair, 10=Debris`.
     - `health`: forced to `1.0f` when intact (`ctx[9] == 0`), clamped to `[0.05f, 1.0f]` when weathered (`ctx[9] == 1`).
     - `scale`: must be `1.0f` on staircase pieces.
   - `ctx` (`CtxLength = 28`):
     `ctx[0]=RunLength`, `ctx[1]=TotalRise`, `ctx[2]=StepCount`, `ctx[3]=StepRun (2 m)`, `ctx[4]=StepRise (1 m)`,
     `ctx[5]=DeckWidth (4 m)`, `ctx[6]=StartHeight`, `ctx[7]=EndHeight`, `ctx[8]=BiomeMask`, `ctx[9]=Weathered`,
     `ctx[10..11]=RuinSeedLo/Hi`, `ctx[12..13]=WorldSeedLo/Hi` (use `StairKitApi.UnpackInt32`),
     `ctx[14]=NearConnectsToBridge`, `ctx[15]=FarConnectsToBridge`, `ctx[16]=MaxPierHeight`,
     `ctx[17]=HasLanding`, `ctx[18]=LandingStartStep`, `ctx[19]=LandingLength`,
     `ctx[20]=HasTopLanding`, `ctx[21]=TopLandingLength`,
     `ctx[22..24]=OriginX/Z/HeadingYaw`, `ctx[25]=MaxGroundDrop`, `ctx[26]=AtLocation`, `ctx[27]=BaseRoutingPrice`.
5. **Tread continuity & landing flushness:**
   - Emit continuous `RoleStep` treads and `RoleLanding` slabs covering every `stepRun` bucket from `u = 0` to `u = RunLength`.
   - Respect intermediate rest landings (`ctx[17] > 0.5f`, insert after step index `ctx[18]` for `ctx[19]` metres) and top landings (`ctx[20] > 0.5f` for `ctx[21]` metres).
   - Align landing walking surfaces flush with step tops: thick 1 m slabs (`stone_floor_2x2`, `blackmarble_floor`, `maxY = +0.5`) sit at **`y = surfaceY - 0.5f`**; Grausten slabs (`Piece_grausten_floor_2x2`, `maxY = +0.25`) sit at **`y = surfaceY - 0.25f`**; thin slabs (`wood_floor`, `iron_floor_2x2`) sit at **`y = surfaceY`**.
6. **Railings & overhead headroom clearance:**
   - Place cheek railings (`RoleRail` / `RoleRailingPost`) or stepped parapets (`RoleParapet` / `RoleParapetSupport`) outside the walking lanes (`|v| >= deckWidth * 0.5f`).
   - Keep the center walking corridor (`|v| < deckWidth * 0.5f - 0.45f`) and overhead headroom (`surface + 0.15 m .. surface + 1.95 m`) 100% clear of beams, arches, and railings!
7. **Real Valheim `WearNTear` support (`SupportGraph`) & weathering:**
   - Every structural support, landing, and masonry stair MUST be SupportGraph-measured (`StairKitApi.IsPrefabMeasured(prefab) == true`) and stand cleanly on grounded supports down past `groundAtUV(u, v) - 0.35f` (`BuriedPieces.Omit` safely prunes wholly underground courses).
   - Call `StairKitApi.EvaluateSupport(pieces, ctx, groundAtUV, out int[] statuses, out string? error, omitBuried: true)` to verify zero falling pieces (`SupportStatusFalls == 2`) on the exact 1 m heightmap lattice.
   - When `ctx[9] > 0.5f` (weathered), never remove load-bearing treads, landings, posts, or lower support courses — only wear piece health and optionally drop non-load-bearing rails or top-only parapet blocks!
8. Keep total piece count `<= 1600`.
```

---

## Verified Valheim Staircase Orientation Reference (`StairKitApi` Local `(u, v)` Frame)

At **`localYaw = 0°`**, piece local **`+X`** aligns with stair-local **`+v`** (right across deck) and piece local **`+Z`** aligns with stair-local **`+u`** (uphill along climb):

| Prefab Family | Valheim Local Axis Convention | Exact `StairKitApi` `localYaw` |
|---|---|---|
| **Stairs** (`stone_stair`, `wood_stair`, `blackmarble_stair`, `dvergrprops_wood_stair`, `Ashland_Stair`) | Climbs **UP toward local `-Z`** | Climb UP toward `+u`: **`180°`** |
| **Sloped cheek rails** (`wood_beam_26`, `darkwood_beam_26`, `wood_log_26`, `woodiron_beam_26`) | Rises **UP toward local `+X`** (`26.5°`) | Rise UP toward `+u`: **`-90°`** |
| **Level rails & wall courses** (`wood_beam`, `stone_wall_2x1`, `blackmarble_2x1x1`, `stave_beam_2m`) | Long axis along local **`X`** | Along climb (`±u`): **`90°`**; Across deck (`±v`): **`0°`** |
| **Black marble parapet** (`blackmarble_base_1`) | Slopes down toward local **`+X`** | Climbing `+u`: **`+90°`** |
| **`blackmarble_out_1` cornice** | Lower block on local **`-X`** | Hillside on `+v`: **`180°`**; Hillside on `-v`: **`0°`** |
| **`stone_arch`** | Tall end on local **`+X`** (`comOffset = (+0.6, 0, 0)`) | Hillside on `+v`: **`0°`**; Hillside on `-v`: **`180°`** |
| **Landing slabs** (`stone_floor_2x2`, `blackmarble_floor`, `Piece_grausten_floor_2x2`, `wood_floor`) | Level horizontal slab | **`0°`** (offset `y` by `-maxY` for thick slabs!) |

---

## All 9 Valheim 1.0.32 `WearNTear` Structural Materials (`SupportGraph`)

All 807 vanilla Valheim 1.0.32 `WearNTear` prefabs with active colliders are measured in `BuriedPieces` / `SupportGraph` and queryable via `StairKitApi.IsPrefabMeasured(prefab)` and `StairKitApi.GetPrefabBounds(prefab)`:

| Material | Max Support | Min Support | Horiz Loss / m | Vert Loss / m | Typical Staircase Prefabs |
|---|---|---|---|---|---|
| `Wood` | `100` | `10` | `0.200` (`1/5`) | `0.125` (`1/8`) | `wood_floor`, `wood_pole`, `wood_pole2`, `wood_beam`, `wood_beam_26`, `darkwood_*` |
| `HardWood` | `140` | `10` | `0.167` (`1/6`) | `0.100` (`1/10`) | `wood_pole_log`, `wood_pole_log_4`, `wood_wall_log`, `wood_log_26` |
| `Timberwood` | `200` | `10` | `0.200` (`1/5`) | `0.077` (`1/13`) | Deep North `stave_pole_4m`, `stave_beam_2m`, `stave_wall_*` |
| `Stone` | `1000` | `100` | `1.000` | `0.125` (`1/8`) | `stone_stair`, `stone_floor_2x2`, `stone_wall_2x1`, `stone_wall_1x1`, `stone_arch`, `stone_pillar` |
| `Ice` | `1000` | `100` | `0.333` (`1/3`) | `0.125` (`1/8`) | Deep North `piece_icecube` (bottom-origin!) |
| `Marble` | `1500` | `100` | `0.500` (`1/2`) | `0.125` (`1/8`) | `blackmarble_stair`, `blackmarble_floor`, `blackmarble_2x1x1`, `blackmarble_1x1`, `blackmarble_base_1`, `blackmarble_out_1` |
| `Iron` | `1500` | `20` | `0.077` (`1/13`) | `0.077` (`1/13`) | `iron_wall_2x2`, `iron_floor_2x2`, `woodiron_pole`, `woodiron_beam_26`, `dvergrprops_wood_pole` |
| `Ashstone` | `2000` | `100` | `0.333` (`1/3`) | `0.100` (`1/10`) | Ashlands `Ashland_Stair`, `Piece_grausten_floor_2x2`, `Piece_grausten_wall_2x2`, `Piece_grausten_pillar_medium` |
| `Ancient` | `5000` | `100` | `0.250` (`1/4`) | `0.067` (`1/15`) | Ashlands `Ashland_Steepstair`, flametal & ancient fortress pieces |

---

## Validation Checklist (Developer Build)

1. Run **`pr_stair_kits`** and confirm your kit appears with expected biomes, rise range, pier ceiling, and `| pricer` (if attached).
2. Run the full 6-scenario suite in one command:
   - **`pr_stair_validate <kitId> suite`**
   Verifies **`flat`**, **`steep`** (mid-landing + hillside drop), **`sloped`** (cross-slope + diagonal heading), **`ruin`** (weathered), **`tall`** (16 steps + 4 m mid-landing), and **`short`** (3-step bridge-end connection) with **`failing=0`**, **`gaps=0`**, **`clrHit=0`**, and **`minSupport >= 1.10x`**.
3. Visually inspect in-game with **`pr_stair_preview <kitId> 12`**, walk up and down the stairs checking treads, railings, and overhead clearance, then clean up with **`pr_stair_preview clear`**.

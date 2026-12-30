# Custom Staircases (`StairKitApi`)

ProceduralRoads supports custom parametric staircase kits via a **zero-dependency C# reflection API (`ProceduralRoads.StairKitApi`)** — requiring **no compile-time reference to `ProceduralRoads.dll`** and **no client-side mod** when using vanilla Valheim prefabs (all spawned pieces are standard persistent ZDOs). When no custom stair kit is registered, ProceduralRoads incurs zero overhead and produces bit-identical worlds.

Every custom staircase automatically runs through ProceduralRoads' single-owner safety pipeline:
- Prefab, scale & finite-coordinate validation (`MaxCustomPieces = 1600`, unit scale `1.0f`)
- `BuriedPieces.Omit` pruning of wholly buried sub-ground pieces
- `StairSupport.Holding` (`SupportGraph` / `WearNTear`) structural stability verification — invalid, collapsing, or throwing kits automatically fall through to the next matching custom stair kit or fall back cleanly to built-in `StairKit`s (`Wood`, `Stone`, `BlackMarble`, `DvergrWood`)
- `BuiltStairs` persistence (`StairKit.Kind.Custom` / `StairKit.Custom`, number `7`, name `"custom"`) & zone-chunked spawning

---

## Thread-Safety Requirement

**`solver` and `pricer` delegates run concurrently on background `RoadParallel` worker threads during road generation.** They MUST be pure and stateless:
- Do **not** read or mutate shared static state (no mutable static counters, caches, or diagnostic buffers).
- Do **not** call Unity main-thread APIs (`ZNetScene.instance`, `GameObject`, `Transform`, `UnityEngine.Random`, etc.).
- Use deterministic math seeded exclusively from `ctx` (`CtxRuinSeedLo/Hi` or `CtxWorldSeedLo/Hi` via `UnpackInt32`).
- Cache reflection `MethodInfo` handles once at startup or in immutable `static readonly` / `Lazy<T>` fields.

---

## Zero-Dependency C# Reflection API (`StairKitApi`)

External mods and server-only stair-kit DLLs can register parametric C# staircase kits using only `System` (and optionally `UnityEngine`) primitives. Every public helper on `ProceduralRoads.StairKitApi` has a **unique method name** (no overloads), so `apiType.GetMethod("...")` never throws `AmbiguousMatchException`.

### Reflection Lookup Pattern (Works in Valheim Runtime & Unit-Test Hosts)

```csharp
private static Type? ResolveStairKitApi()
{
    Type? t = Type.GetType("ProceduralRoads.StairKitApi, ProceduralRoads", throwOnError: false);
    if (t == null)
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            t = asm.GetType("ProceduralRoads.StairKitApi", throwOnError: false);
            if (t != null) break;
        }
    }
    if (t == null) return null;
    int ver = (int)(t.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() ?? 0);
    return ver == 1 ? t : null;
}
```

### Complete `StairKitApi` Public Method Signatures (`ApiVersion == 1`)

```csharp
// Registration & lifecycle
public static bool     RegisterKit(
                           string id, string biomesCsv,
                           float minRise, float maxRise, float maxPierHeight, float weight,
                           Func<float[], Func<float, float, float>, object[]> solver);

public static bool     RegisterKitWithPricer(
                           string id, string biomesCsv,
                           float minRise, float maxRise, float maxPierHeight, float weight,
                           Func<float[], Func<float, float, float>, object[]> solver,
                           Func<float[], float>? pricer);

public static bool     SetKitPricer(string id, Func<float[], float>? pricer);
public static bool     UnregisterKit(string id);
public static string[] ListKits();
public static bool     HasAny { get; }
public static int      DiscoverLoadedPluginKits();
public static int      DiscoverFromAssembly(Assembly assembly);

// In-solver SupportGraph & burial probing (exact staircase world 1 m heightmap lattice)
public static float[]  EvaluateSupport(
                           object[] pieces,
                           float[] ctx,
                           Func<float, float, float> groundAtUV,
                           out int[] statuses,
                           out string? error,
                           bool omitBuried = true);

public static bool     IsPieceBuried(
                           string prefab, float u, float v, float y, float localYaw,
                           float[] ctx, Func<float, float, float> groundAtUV);

// Lossless 32-bit seed unpack & measured vanilla prefab queries
public static int      UnpackInt32(float lo, float hi);
public static bool     IsPrefabMeasured(string prefab);
public static float[]  GetPrefabBounds(string prefab); // float[6] { minX, minY, minZ, maxX, maxY, maxZ }, or float[0]
```

### Stair-Local Coordinate Contract & `ctx` Index Table

ProceduralRoads passes `(float[] ctx, Func<float, float, float> groundAtUV)` to your solver:
- **`u`**: metres along the climb heading from `0` (foot edge of step 0) to `ctx[CtxRunLength]` (top edge, including mid & top landings).
- **`v`**: lateral metres across the stair deck (`0` = centerline, `+v` = right, `-v` = left; a standard 4 m two-lane staircase spans `v = -2..+2` with lane centers at `v = -1.0, +1.0`).
- **`y`**: world elevation in the **same vertical frame** as `StartHeight`, `EndHeight`, and `groundAtUV(u, v)`.

**`ctx` constants (`StairKitApi.CtxLength = 28`):**

| Index | Constant Name | Meaning |
|---|---|---|
| `0` | `CtxRunLength` | Total horizontal run length along `+u` (`0..runLength`, steps + landings, metres) |
| `1` | `CtxTotalRise` | Total vertical climb `EndHeight - StartHeight` (metres, `>= 0`) |
| `2` | `CtxStepCount` | Number of stair step rows (`>= 1`) |
| `3` | `CtxStepRun` | Horizontal run per step row in metres (default `2.0 m`) |
| `4` | `CtxStepRise` | Vertical rise per step row in metres (default `1.0 m`) |
| `5` | `CtxDeckWidth` | Walking deck width across `v` in metres (default `4.0 m`, two 2 m lanes at `v = ±1.0`) |
| `6` | `CtxStartHeight` | World Y of walking surface at stair foot (`u = 0`) |
| `7` | `CtxEndHeight` | World Y of walking surface at stair top (`u = runLength`) |
| `8` | `CtxBiomeMask` | Dominant `(int)Heightmap.Biome` cast to `float` across the staircase |
| `9` | `CtxWeathered` | `1` for weathered/ruined output, `0` for intact/whole layout |
| `10` | `CtxRuinSeedLo` | Low 16 bits (`0..65535`, lossless in float) of 32-bit deterministic stair seed |
| `11` | `CtxRuinSeedHi` | High 16 bits (`0..65535`, lossless in float) of 32-bit deterministic stair seed |
| `12` | `CtxWorldSeedLo` | Low 16 bits of 32-bit `worldSeed` |
| `13` | `CtxWorldSeedHi` | High 16 bits of 32-bit `worldSeed` |
| `14` | `CtxNearConnectsToBridge` | `1` when stair foot (`u = 0`) connects to a bridge/viaduct deck or another staircase, `0` otherwise |
| `15` | `CtxFarConnectsToBridge` | `1` when stair top (`u = runLength`) connects to a bridge/viaduct deck (`StairRun.DeckTop`) or another staircase, `0` otherwise |
| `16` | `CtxMaxPierHeight` | Effective maximum pier/support height budget (metres) |
| `17` | `CtxHasLanding` | `1` when an intermediate rest landing is requested along the flight, `0` otherwise |
| `18` | `CtxLandingStartStep` | 0-based count of steps before the intermediate landing starts (e.g. `6`), or `-1` if none |
| `19` | `CtxLandingLength` | Horizontal length of the intermediate landing along `+u` in metres (`0` if none) |
| `20` | `CtxHasTopLanding` | `1` when the staircase finishes with a level top landing row, `0` otherwise |
| `21` | `CtxTopLandingLength` | Horizontal length of the top landing along `+u` in metres (`0` if none) |
| `22` | `CtxOriginX` | World X of stair foot origin (`u = 0, v = 0`) |
| `23` | `CtxOriginZ` | World Z of stair foot origin (`u = 0, v = 0`) |
| `24` | `CtxHeadingYaw` | Staircase world heading in degrees (`0° = +Z` north, `90° = +X` east) |
| `25` | `CtxMaxGroundDrop` | Measured deepest vertical drop from walking surface to lowest ground under the staircase (metres) |
| `26` | `CtxAtLocation` | `1` when approaching a Location (`StairRun.KeepsLocationRocks`), `0` otherwise |
| `27` | `CtxBaseRoutingPrice` | Built-in stair routing price before custom multiplier (`0` outside pricing) |

### Piece Record Formats (`4..10` Fields)

Any of three zero-dependency record formats is accepted:
1. `object[]`: `new object[] { prefab, u, v, y, localYaw, localPitch, localRoll, role, health, scale }`
2. `ValueTuple` / `Tuple`: `(prefab, u, v, y, localYaw, localPitch, localRoll, role, health[, scale])`
3. Semicolon string: `"stone_stair;1.0;-1.0;40.0;180;0;0;1;1"`

Defaults for omitted trailing fields: `localYaw = 0, localPitch = 0, localRoll = 0, role = 0 (RoleAuto), health = 1.0f, scale = 1.0f`.
- **Health:** Forced to `1.0f` when `ctx[CtxWeathered] == 0`; clamped to `[0.05f, 1.0f]` when `ctx[CtxWeathered] == 1`.
- **Scale:** Must be `1.0f` on staircase pieces (non-unit scale is rejected cleanly so ZDOs match Valheim's `WearNTear` colliders).

### Role Byte Constants

| Value | Constant Name | Mapped `StructurePieceKind` / Notes |
|---|---|---|
| `0` | `RoleAuto` | Auto-classified from prefab name |
| `1` | `RoleStep` | `StairStep` (walkable stair tread) |
| `2` | `RoleLanding` | `StairFloor` (walkable landing / floor slab) |
| `3` | `RoleFiller` | `StairFiller` (walkable turn wedge or step filler) |
| `4` | `RoleSupport` | `StairSupport` (pier, wall course, arch, cornice, or post) |
| `5` | `RoleRail` | `Beam` with `Railing = true` (sloped or level handrail) |
| `6` | `RoleRailingPost` | `Post` with `Railing = true` (railing post / newel) |
| `7` | `RoleParapet` | `Beam` with `Railing = true` (masonry parapet slope, cap, or top course) |
| `8` | `RoleParapetSupport` | `Beam` with `Railing = false` (load-bearing courses under a parapet) |
| `9` | `RoleFlair` | `Flair` (torch, lantern, vine, brazier — never carries support) |
| `10` | `RoleDebris` | `Debris` |

### `EvaluateSupport` Status Codes

| Value | Constant Name | Meaning |
|---|---|---|
| `1` | `SupportStatusHeld` | Measured piece holds up (`share >= 1.0f`) |
| `2` | `SupportStatusFalls` | Measured piece collapses (`share < 1.0f`) |
| `4` | `SupportStatusBuriedPruned` | Wholly underground piece safely pruned by `BuriedPieces.Omit` |
| `5` | `SupportStatusUnmeasured` | Prefab has no `SupportGraph` material (or fell only through an unmeasured neighbour) |
| `6` | `SupportStatusInvalid` | Record failed decode or bounds validation (`error` names exact piece index & reason) |

---

## Verified Valheim Stair, Railing & Support Orientation Table (`StairKitApi` Local `(u, v)` Frame)

At **`localYaw = 0°`**, piece local **`+X`** aligns with stair-local **`+v`** (right across deck) and piece local **`+Z`** aligns with stair-local **`+u`** (uphill along climb). Under Unity `Ry(localYaw)`, local `+X = (-sin(yaw), cos(yaw))` and local `+Z = (cos(yaw), sin(yaw))` in `(u, v)`:

| Prefab Family | Valheim Local Axis Convention | Exact `StairKitApi` `localYaw` |
|---|---|---|
| **Stairs** (`stone_stair`, `wood_stair`, `blackmarble_stair`, `dvergrprops_wood_stair`, `Ashland_Stair`) | 2 m run / 1 m rise, climbs **UP toward local `-Z`** | Climb UP toward `+u`: **`180°`** |
| **Thick landing slabs** (`stone_floor_2x2`, `blackmarble_floor`) | `minY = -0.5, maxY = +0.5` | `0°` at **`y = surfaceY - 0.5f`** (flush top!) |
| **Grausten landing slabs** (`Piece_grausten_floor_2x2`) | `minY = -0.25, maxY = +0.25` | `0°` at **`y = surfaceY - 0.25f`** |
| **Thin landing slabs** (`wood_floor`, `iron_floor_2x2`) | `maxY ≈ +0.05..+0.097` | `0°` at **`y = surfaceY`** |
| **Sloped cheek rails** (`wood_beam_26`, `darkwood_beam_26`, `wood_log_26`, `woodiron_beam_26`) | Rises **UP toward local `+X`** (`26.5°`) | Rise UP toward `+u`: **`-90°`** (or `+270°`) |
| **Level rails & wall courses** (`wood_beam`, `stone_wall_2x1`, `blackmarble_2x1x1`, `stave_beam_2m`) | Long axis along local **`X`**, thin along **`Z`** | Longitudinal along climb (`±u`): **`90°`** (or `-90°`); Transverse across deck (`±v`): **`0°`** |
| **Black marble stepped parapet** (`blackmarble_base_1`) | High flat top at local `-X`, slopes down toward **`+X`** | Slopes down toward `-u` (climbing `+u`): **`+90°`** |
| **Black marble parapet cap** (`blackmarble_1x1`) | 1×1×1 m centered cube | **`+90°`** (or `0°`) at `u = stepTopU + 0.5f, y = stepTopY + 0.5f` |
| **`blackmarble_out_1` cornice** | Lower block on local **`-X`** (faces into hillside) | Hillside on right (`+v`): **`180°`**; Hillside on left (`-v`): **`0°`** |
| **`stone_arch`** | Tall pier-attaching end on local **`+X`** (`comOffset = (+0.6, 0, 0)`) | Hillside on right (`+v`): **`0°`**; Hillside on left (`-v`): **`180°`** |
| **Vertical posts & piers** (`wood_pole`, `wood_pole2`, `wood_pole_log`, `stone_pillar`, `stave_pole_4m`) | Vertical along **`Y`** | **`0°`** |

---

## Copy-Pasteable Zero-Dependency Single-File C# Mod Template

```csharp
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;

namespace MyStairKit;

// Option A (Pull Discovery): ProceduralRoads scans loaded BepInEx plugin assemblies automatically!
[AttributeUsage(AttributeTargets.Class)]
internal sealed class ProceduralRoadsStairKitAttribute : Attribute { }

[ProceduralRoadsStairKit]
public static class MyGraustenStairKit
{
    public static bool TryDescribeStairKit(
        out string id, out string biomesCsv, out float minRise, out float maxRise, out float maxPierHeight, out float weight)
    {
        id = "my_grausten_stair";
        biomesCsv = "AshLands,Mountain";
        minRise = 1f;
        maxRise = 48f;
        maxPierHeight = 20f;
        weight = 1.0f;
        return true;
    }

    // Optional: omit for default 1.0x price; return false / <=0 / NaN to decline a staircase.
    public static bool TryPriceStairKit(float[] ctx, out float priceMultiplier)
    {
        priceMultiplier = 1.0f;
        return true;
    }

    // Must be pure & thread-safe (runs on background worker threads).
    public static bool TrySolveStairKit(float[] ctx, Func<float, float, float> groundAtUV, out object[] pieces)
    {
        int steps = Math.Max(1, (int)Math.Round(ctx[2]));
        float stepRun = ctx[3], stepRise = ctx[4], deckWidth = ctx[5], startY = ctx[6];
        bool hasLanding = ctx[17] > 0.5f;
        int landingStart = (int)Math.Round(ctx[18]);
        float landingLen = ctx[19];
        bool hasTopLanding = ctx[20] > 0.5f;
        float topLandingLen = ctx[21];

        var list = new List<object>();
        float u = 0f, y = startY;
        float halfDeck = deckWidth * 0.5f;

        for (int s = 0; s < steps; s++)
        {
            if (hasLanding && s == landingStart && landingLen > 0.1f)
            {
                int rows = Math.Max(1, (int)Math.Round(landingLen / stepRun));
                for (int r = 0; r < rows; r++)
                {
                    float uMid = u + stepRun * 0.5f;
                    foreach (float v in new[] { -1f, 1f })
                    {
                        list.Add(new object[] { "stone_floor_2x2", uMid, v, y - 0.5f, 0f, 0f, 0f, (byte)2, 1f });
                        float g = groundAtUV(uMid, v);
                        if (float.IsNaN(g)) g = y - 3f;
                        for (float top = y - 1f; top > g - 0.35f; top -= 1f)
                        {
                            list.Add(new object[] { "stone_wall_2x1", uMid, v - 0.5f, top - 0.5f, 90f, 0f, 0f, (byte)4, 1f });
                            list.Add(new object[] { "stone_wall_2x1", uMid, v + 0.5f, top - 0.5f, 90f, 0f, 0f, (byte)4, 1f });
                        }
                    }
                    foreach (int side in new[] { -1, 1 })
                    {
                        list.Add(new object[] { "wood_pole", u, side * halfDeck, y + 0.5f, 0f, 0f, 0f, (byte)6, 1f });
                        list.Add(new object[] { "wood_beam", uMid, side * halfDeck, y + 1.0f, 90f, 0f, 0f, (byte)5, 1f });
                    }
                    u += stepRun;
                }
            }

            float suMid = u + stepRun * 0.5f;
            foreach (float v in new[] { -1f, 1f })
            {
                list.Add(new object[] { "stone_stair", suMid, v, y, 180f, 0f, 0f, (byte)1, 1f });
                float g = groundAtUV(suMid, v);
                if (float.IsNaN(g)) g = y - 3f;
                for (float top = y; top > g - 0.35f; top -= 1f)
                {
                    list.Add(new object[] { "stone_wall_2x1", suMid, v - 0.5f, top - 0.5f, 90f, 0f, 0f, (byte)4, 1f });
                    list.Add(new object[] { "stone_wall_2x1", suMid, v + 0.5f, top - 0.5f, 90f, 0f, 0f, (byte)4, 1f });
                }
            }
            foreach (int side in new[] { -1, 1 })
            {
                list.Add(new object[] { "wood_pole", u, side * halfDeck, y + 0.5f, 0f, 0f, 0f, (byte)6, 1f });
                list.Add(new object[] { "wood_beam_26", suMid, side * halfDeck, y + 1.0f, -90f, 0f, 0f, (byte)5, 1f });
            }
            u += stepRun;
            y += stepRise;
        }

        if (hasTopLanding && topLandingLen > 0.1f)
        {
            int rows = Math.Max(1, (int)Math.Round(topLandingLen / stepRun));
            for (int r = 0; r < rows; r++)
            {
                float uMid = u + stepRun * 0.5f;
                foreach (float v in new[] { -1f, 1f })
                {
                    list.Add(new object[] { "stone_floor_2x2", uMid, v, y - 0.5f, 0f, 0f, 0f, (byte)2, 1f });
                    float g = groundAtUV(uMid, v);
                    if (float.IsNaN(g)) g = y - 3f;
                    for (float top = y - 1f; top > g - 0.35f; top -= 1f)
                    {
                        list.Add(new object[] { "stone_wall_2x1", uMid, v - 0.5f, top - 0.5f, 90f, 0f, 0f, (byte)4, 1f });
                        list.Add(new object[] { "stone_wall_2x1", uMid, v + 0.5f, top - 0.5f, 90f, 0f, 0f, (byte)4, 1f });
                    }
                }
                u += stepRun;
            }
        }

        pieces = list.ToArray();
        return pieces.Length > 0;
    }
}

// Option B (Push Registration via reflection):
[BepInPlugin("com.example.mystairkit", "MyStairKit", "1.0.0")]
public sealed class MyStairKitPlugin : BaseUnityPlugin
{
    private void Start()
    {
        Type? api = Type.GetType("ProceduralRoads.StairKitApi, ProceduralRoads", throwOnError: false);
        if (api == null) return;
        int version = (int)(api.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() ?? 0);
        if (version != 1) return;

        MethodInfo? register = api.GetMethod("RegisterKitWithPricer", BindingFlags.Public | BindingFlags.Static);
        Func<float[], Func<float, float, float>, object[]> solver = (ctx, g) =>
            MyGraustenStairKit.TrySolveStairKit(ctx, g, out var pcs) ? pcs : Array.Empty<object>();
        Func<float[], float> pricer = ctx =>
            MyGraustenStairKit.TryPriceStairKit(ctx, out float mult) ? mult : float.NaN;

        register?.Invoke(null, new object[]
        {
            "my_push_stair", "BlackForest,Mountain", 1f, 48f, 18f, 1.0f, solver, pricer
        });
    }
}
```

---

## In-Game Creator Workflow (Developer Builds)

In a developer build (`PROCEDURALROADS_DEV_COMMANDS=1` / Debug build), open the F5 console (`devcommands` enabled):

1. **`pr_stair_kits [reload]`** — Lists every registered custom staircase kit with its biomes, rise limits, pier ceiling, weight, pricer status, and source. Pass `reload` to rescan loaded plugins.
2. **`pr_stair_validate <kitId> suite`** — Runs the full 6-scenario validation suite (`flat`, `steep`, `sloped`, `ruin`, `tall`, `short`) and prints a compact `PASS`/`WARN`/`FAIL` table covering `BuriedPieces.Omit`, `StairSupport` / `SupportGraph` stability, tread continuity, landing alignment, railing coverage, and overhead headroom clearance.
3. **`pr_stair_validate <kitId> --profile <flat|steep|sloped|ruin|tall|short> [steps] [rise]`** — Runs one named validation profile with full per-piece stair-local `(u, v, y)` diagnostics.
4. **`pr_stair_validate <kitId> [steps=8] [rise=8]`** — Runs a custom synthetic staircase validation.
5. **`pr_stair_preview <kitId|clear> [steps=12]`** — Spawns the staircase directly in front of your character for live visual QA; run `pr_stair_preview clear` to remove preview pieces.

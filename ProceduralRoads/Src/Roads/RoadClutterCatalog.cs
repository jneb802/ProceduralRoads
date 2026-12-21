using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The one owner of RoadClutter pack validation, prefab allowlist/blocklist, deferred embedded-resource &amp; JSON folder discovery,
/// and per-world prefab resolution (docs/OWNERS.md).
/// In v1, built-in and JSON packs use the audited inert vanilla prefab allowlist for full peer compatibility.
/// </summary>
public static class RoadClutterCatalog
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    /// <summary>Stable PackGuid of the opt-in built-in vanilla scenery pack.</summary>
    public const string BuiltInPackGuid = "warpalicious.ProceduralRoads.vanilla";

    /// <summary>Embedded resource suffix scanned across loaded plugin assemblies.</summary>
    public const string EmbeddedResourceSuffix = ".roadclutter.json";

    /// <summary>
    /// Audited allowlist of persistent, inert vanilla prefabs with known bounds and safe drops.
    /// Excludes functional containers, loot chests, mobile vehicles (Cart), workstations, spawners, portals, mist-clearers, and progression items.
    /// Value is the default horizontal clearance radius (metres) when <see cref="BuriedPieces.BoundsOf"/> does not measure the prefab.
    /// </summary>
    private static readonly Dictionary<string, (float radius, bool isLight)> s_vanillaAllowlist = new(StringComparer.Ordinal)
    {
        // Wood & timber structure props (inert)
        ["wood_pole"] = (0.35f, false),
        ["wood_pole2"] = (0.35f, false),
        ["wood_beam"] = (1.05f, false),
        ["wood_beam_1"] = (0.55f, false),
        ["wood_beam_26"] = (1.15f, false),
        ["wood_wall_roof_top"] = (1.30f, false),
        ["wood_stake"] = (0.40f, false),
        ["wood_bench"] = (0.90f, false),
        ["wood_log_bench"] = (1.00f, false),
        ["sign"] = (0.55f, false),
        // Stone & black marble ruins / cairns / arches (inert)
        ["stone_pillar"] = (0.60f, false),
        ["stone_wall_1x1"] = (0.60f, false),
        ["stone_wall_2x1"] = (1.10f, false),
        ["stone_arch"] = (1.10f, false),
        ["stone_floor_2x2"] = (1.25f, false),
        ["blackmarble_column_1"] = (0.60f, false),
        ["blackmarble_1x1"] = (0.60f, false),
        ["blackmarble_2x1x1"] = (1.10f, false),
        ["blackmarble_arch"] = (1.10f, false),
        ["blackmarble_base_1"] = (1.10f, false),
        ["blackmarble_out_1"] = (1.10f, false),
        // Dvergr architectural props (inert)
        ["dvergrprops_wood_pole"] = (0.50f, false),
        ["dvergrprops_wood_beam"] = (1.50f, false),
        // Decorative overgrowth
        ["Vines"] = (0.30f, false),
        // Light prefabs (additionally gated by RoadClutterConfig.AllowLights)
        ["piece_groundtorch_wood"] = (0.45f, true),
        ["piece_groundtorch"] = (0.45f, true),
        ["piece_brazierfloor01"] = (0.65f, true),
    };

    /// <summary>Prefabs explicitly forbidden in clutter packs (containers, mobile vehicles, workstations, portals, mist-clearers, spawners).</summary>
    private static readonly string[] s_blockedPrefixes =
    {
        "piece_chest",
        "TreasureChest",
        "Cart",
        "piece_workbench",
        "forge",
        "blackforge",
        "piece_artisanstation",
        "piece_stonecutter",
        "piece_galdrtable",
        "portal",
        "dverger_demister",
        "Spawner_",
        "BonePileSpawner",
        "GreydwarfNest",
        "DraugrPile",
    };

    private static readonly object s_gate = new();
    private static readonly Dictionary<string, ClutterPackSpec> s_registeredPacks = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, ClutterPackStatus> s_packStatuses = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, byte> s_warnedMissingPrefabs = new(StringComparer.Ordinal);
    private static readonly HashSet<string> s_scannedFiles = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<Assembly> s_scannedAssemblies = new();
    private static List<ClutterRuleSpec> s_frozenActiveRules = new();
    private static string? s_configuredClutterDirectory;
    private static bool s_worldResolved;
    private static int s_registryRevision;

#if ROADS_TESTS
    /// <summary>Test hook overriding live <see cref="ZNetScene"/> prefab availability checks.</summary>
    internal static Func<string, bool>? PrefabExistsOverride { get; set; }
#endif

    /// <summary>Records the standalone JSON clutter pack directory for lazy discovery when clutter activates.</summary>
    public static void ConfigurePackDirectory(string? configClutterDirectory)
    {
        lock (s_gate)
            s_configuredClutterDirectory = string.IsNullOrWhiteSpace(configClutterDirectory) ? null : configClutterDirectory;
    }

    /// <summary>Increments whenever a pack is registered, unregistered, or resolved for a world.</summary>
    public static int RegistryRevision { get { lock (s_gate) return s_registryRevision; } }

    /// <summary>Whether <see cref="ResolveForWorld"/> has frozen the active rule set for the current world.</summary>
    public static bool IsWorldResolved { get { lock (s_gate) return s_worldResolved; } }

    /// <summary>Whether <paramref name="prefabName"/> is on the audited vanilla allowlist (docs/OWNERS.md).</summary>
    public static bool IsVanillaAllowedPrefab(string? prefabName) =>
        !string.IsNullOrWhiteSpace(prefabName) && s_vanillaAllowlist.ContainsKey(prefabName!.Trim());

    /// <summary>Whether <paramref name="prefabName"/> is explicitly blocked as a functional/gameplay object.</summary>
    public static bool IsBlockedPrefab(string? prefabName)
    {
        if (string.IsNullOrWhiteSpace(prefabName)) return true;
        string name = prefabName!.Trim();
        for (int i = 0; i < s_blockedPrefixes.Length; i++)
            if (name.StartsWith(s_blockedPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Whether <paramref name="prefabName"/> is a light/fuel prefab subject to <see cref="RoadClutterConfig.AllowLights"/>.</summary>
    public static bool IsLightPrefab(string? prefabName) =>
        !string.IsNullOrWhiteSpace(prefabName) && s_vanillaAllowlist.TryGetValue(prefabName!.Trim(), out var entry) && entry.isLight;

    /// <summary>
    /// Whether <paramref name="prefabName"/> is allowed to spawn under the v1 inert vanilla prefab allowlist
    /// (docs/OWNERS.md).
    /// </summary>
    public static bool IsAllowedPrefab(string? prefabName, out string reason)
    {
        if (string.IsNullOrWhiteSpace(prefabName))
        {
            reason = "empty prefab name";
            return false;
        }
        string trimmed = prefabName!.Trim();
        if (IsBlockedPrefab(trimmed))
        {
            reason = $"prefab '{trimmed}' is excluded (functional container, vehicle, workstation, portal, mist-clearer, or spawner)";
            return false;
        }
        if (IsVanillaAllowedPrefab(trimmed))
        {
            reason = "";
            return true;
        }
        reason = $"prefab '{trimmed}' is not on the audited inert vanilla prefab allowlist";
        return false;
    }

    /// <summary>Horizontal clearance radius in metres for a piece (explicit override, measured bounds, or audited default).</summary>
    public static float PieceFootprintRadius(ClutterPieceSpec piece)
    {
        if (piece.Radius > 0f) return piece.Radius;
        if (BuriedPieces.BoundsOf(piece.Prefab, out Vector3 min, out Vector3 max))
        {
            float hx = Mathf.Max(Mathf.Abs(min.x), Mathf.Abs(max.x));
            float hz = Mathf.Max(Mathf.Abs(min.z), Mathf.Abs(max.z));
            return Mathf.Max(0.35f, Mathf.Sqrt(hx * hx + hz * hz));
        }
        if (s_vanillaAllowlist.TryGetValue(piece.Prefab, out var fallback))
            return fallback.radius;
        return 0.80f;
    }

    /// <summary>Vertical height above local origin of a prefab for headroom calculations.</summary>
    public static float PieceMinLocalY(string prefab)
    {
        if (BuriedPieces.BoundsOf(prefab, out Vector3 min, out _))
            return min.y;
        return -0.5f;
    }

#if ROADS_TESTS
    /// <summary>Clears all registered packs and resolution state (tests / full reset).</summary>
    public static void ResetAllForTests()
    {
        lock (s_gate)
        {
            s_registeredPacks.Clear();
            s_packStatuses.Clear();
            s_warnedMissingPrefabs.Clear();
            s_scannedFiles.Clear();
            s_scannedAssemblies.Clear();
            s_frozenActiveRules.Clear();
            s_configuredClutterDirectory = null;
            s_worldResolved = false;
            s_registryRevision++;
        }
        PrefabExistsOverride = null;
    }
#endif

    /// <summary>Unfreezes world prefab resolution on world unload while keeping mod-registered packs.</summary>
    public static void ResetWorldResolution()
    {
        lock (s_gate)
        {
            s_frozenActiveRules.Clear();
            s_worldResolved = false;
            s_warnedMissingPrefabs.Clear();
        }
    }

    /// <summary>
    /// Validates and registers a JSON clutter pack under <paramref name="packGuid"/> (docs/OWNERS.md).
    /// Rejects duplicate pack IDs consistently regardless of load order.
    /// Never silently mutates an active frozen world plan on late registration.
    /// </summary>
    public static bool RegisterPackJson(string packGuid, string json, out string reason, string source = "api", string? expectedProviderGuid = null)
    {
        if (string.IsNullOrWhiteSpace(packGuid))
        {
            reason = "packGuid is required";
            return false;
        }
        if (!RoadClutterJson.TryParsePack(packGuid, json, source, expectedProviderGuid, out ClutterPackSpec? spec, out reason) || spec == null)
        {
            RecordRejectedStatus(packGuid.Trim(), reason);
            return false;
        }
        return RegisterPack(spec, out reason);
    }

    /// <summary>Direct-reference typed overload feeding the same validator and immutable pack registry.</summary>
    public static bool RegisterPack(ClutterPackSpec spec, out string reason)
    {
        if (spec == null)
        {
            reason = "pack spec is null";
            return false;
        }
        if (spec.SchemaVersion != RoadClutterJson.SupportedSchemaVersion)
        {
            reason = $"unsupported SchemaVersion {spec.SchemaVersion}";
            RecordRejectedStatus(spec.PackGuid, reason);
            return false;
        }
        if (!string.Equals(spec.Kind, RoadClutterJson.RequiredKind, StringComparison.Ordinal))
        {
            reason = $"invalid Kind '{spec.Kind}'";
            RecordRejectedStatus(spec.PackGuid, reason);
            return false;
        }
        if (string.IsNullOrWhiteSpace(spec.PackGuid))
        {
            reason = "PackGuid is required";
            return false;
        }
        if (spec.Rules == null || spec.Rules.Count == 0)
        {
            reason = "pack must define at least one rule";
            RecordRejectedStatus(spec.PackGuid, reason);
            return false;
        }

        string packGuid = spec.PackGuid.Trim();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < spec.Rules.Count; i++)
        {
            ClutterRuleSpec r = spec.Rules[i];
            if (string.IsNullOrWhiteSpace(r.Id) || !seenIds.Add(r.Id))
            {
                reason = $"missing or duplicate rule Id '{r.Id}' in pack '{packGuid}'";
                RecordRejectedStatus(packGuid, reason);
                return false;
            }
            if (r.Pieces == null || r.Pieces.Count == 0)
            {
                reason = $"rule '{r.Id}' has no pieces";
                RecordRejectedStatus(packGuid, reason);
                return false;
            }
            if (!Enum.IsDefined(typeof(ClutterCategory), r.Category))
            {
                reason = $"rule '{r.Id}' has invalid Category '{r.Category}'";
                RecordRejectedStatus(packGuid, reason);
                return false;
            }
            if (!Enum.IsDefined(typeof(ClutterPriority), r.Priority) || (int)r.Priority < 0 || (int)r.Priority > byte.MaxValue)
            {
                reason = $"rule '{r.Id}' has invalid Priority '{r.Priority}'";
                RecordRejectedStatus(packGuid, reason);
                return false;
            }
            if (!Enum.IsDefined(typeof(ClutterSideRule), r.Placement.Side))
            {
                reason = $"rule '{r.Id}' has invalid Side '{r.Placement.Side}'";
                RecordRejectedStatus(packGuid, reason);
                return false;
            }
            for (int s = 0; s < r.Slots.Count; s++)
            {
                if (!Enum.IsDefined(typeof(ClutterSlotType), r.Slots[s]))
                {
                    reason = $"rule '{r.Id}' has invalid Slot '{r.Slots[s]}'";
                    RecordRejectedStatus(packGuid, reason);
                    return false;
                }
            }
            for (int p = 0; p < r.Pieces.Count; p++)
            {
                if (!Enum.IsDefined(typeof(ClutterPieceRole), r.Pieces[p].Role))
                {
                    reason = $"rule '{r.Id}' piece '{r.Pieces[p].Id}' has invalid Role '{r.Pieces[p].Role}'";
                    RecordRejectedStatus(packGuid, reason);
                    return false;
                }
            }
        }

        lock (s_gate)
        {
            if (s_registeredPacks.ContainsKey(packGuid))
            {
                reason = $"duplicate packGuid '{packGuid}' already registered";
                return false;
            }
            s_registeredPacks[packGuid] = spec;
            s_packStatuses[packGuid] = new ClutterPackStatus(
                packGuid,
                s_worldResolved ? 0 : spec.Rules.Count,
                0,
                s_worldResolved ? "registered after world freeze; takes effect on next world load or replan" : "registered (awaiting world resolution)");
            s_registryRevision++;
        }
        reason = "";
        return true;
    }

    /// <summary>Unregisters a registered pack. Does not mutate an already-frozen world plan until replan/reload.</summary>
    public static bool UnregisterPack(string packGuid, out string reason)
    {
        if (string.IsNullOrWhiteSpace(packGuid))
        {
            reason = "packGuid is required";
            return false;
        }
        string key = packGuid.Trim();
        lock (s_gate)
        {
            if (!s_registeredPacks.Remove(key))
            {
                reason = $"pack '{key}' is not registered";
                return false;
            }
            s_packStatuses.Remove(key);
            s_registryRevision++;
        }
        reason = "";
        return true;
    }

    /// <summary>Returns all registered pack GUIDs (and rejected packs with status) in deterministic sorted order.</summary>
    public static IList<string> GetPackIds()
    {
        lock (s_gate)
        {
            if (s_registeredPacks.Count == 0) return Array.Empty<string>();
            var ids = new List<string>(s_registeredPacks.Keys);
            ids.Sort(StringComparer.Ordinal);
            return ids;
        }
    }

    /// <summary>Returns validation and prefab-resolution status for one pack.</summary>
    public static bool TryGetPackStatus(string packGuid, out int activeRules, out int skippedRules, out string reason)
    {
        activeRules = 0;
        skippedRules = 0;
        reason = "";
        if (string.IsNullOrWhiteSpace(packGuid)) return false;
        lock (s_gate)
        {
            if (!s_packStatuses.TryGetValue(packGuid.Trim(), out ClutterPackStatus? status) || status == null)
                return false;
            activeRules = status.ActiveRules;
            skippedRules = status.SkippedRules;
            reason = status.Reason;
            return true;
        }
    }

    /// <summary>Returns a copy of all known pack statuses (sorted by PackGuid) for diagnostics.</summary>
    public static List<ClutterPackStatus> SnapshotStatuses()
    {
        lock (s_gate)
        {
            var list = new List<ClutterPackStatus>(s_packStatuses.Values);
            list.Sort((a, b) => string.CompareOrdinal(a.PackGuid, b.PackGuid));
            return list;
        }
    }

    /// <summary>Returns the frozen active rule list resolved for the current world.</summary>
    public static IReadOnlyList<ClutterRuleSpec> ActiveRules
    {
        get { lock (s_gate) return s_frozenActiveRules; }
    }

    /// <summary>
    /// Lazily discovers standalone JSON packs in <c>BepInEx/config/ProceduralRoads/clutter/*.json</c> and embedded
    /// <c>*.roadclutter.json</c> resources from all loaded plugin assemblies. Safe to call repeatedly: skips already-scanned
    /// files and assemblies while picking up plugins loaded after ProceduralRoads.
    /// </summary>
    public static void DiscoverInstalledPacks(string? configClutterDirectory = null)
    {
        string? dir;
        lock (s_gate)
        {
            if (!string.IsNullOrWhiteSpace(configClutterDirectory))
                s_configuredClutterDirectory = configClutterDirectory;
            dir = s_configuredClutterDirectory;
        }

        // 1. Admin folder JSON packs (sorted by filename for deterministic load order).
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            string[] files = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                lock (s_gate)
                {
                    if (!s_scannedFiles.Add(file)) continue;
                }
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length > RoadClutterJson.MaxJsonBytes)
                    {
                        string msg = $"file '{Path.GetFileName(file)}' exceeds {RoadClutterJson.MaxJsonBytes} bytes";
                        RecordRejectedStatus(Path.GetFileNameWithoutExtension(file), msg);
                        Log.LogWarning($"[CLUTTER] Skipping pack {Path.GetFileName(file)}: {msg}");
                        continue;
                    }
                    string json = File.ReadAllText(file);
                    if (!RoadClutterJson.TryParsePack(null, json, $"file:{Path.GetFileName(file)}", null, out ClutterPackSpec? spec, out string err) || spec == null)
                    {
                        RecordRejectedStatus(Path.GetFileNameWithoutExtension(file), err);
                        Log.LogWarning($"[CLUTTER] Rejected pack {Path.GetFileName(file)}: {err}");
                        continue;
                    }
                    if (!RegisterPack(spec, out string regErr))
                        Log.LogWarning($"[CLUTTER] Rejected pack {spec.PackGuid} from {Path.GetFileName(file)}: {regErr}");
                }
                catch (Exception ex)
                {
                    Log.LogWarning($"[CLUTTER] Failed reading clutter pack '{file}': {ex.Message}");
                }
            }
        }

        // 2. Generic embedded-resource discovery across loaded BepInEx plugin assemblies.
#if !ROADS_TESTS
        DiscoverEmbeddedPluginPacks();
#endif
    }

#if !ROADS_TESTS
    private static void DiscoverEmbeddedPluginPacks()
    {
        try
        {
            var plugins = new List<(string guid, Assembly asm)>();
            foreach (var kv in BepInEx.Bootstrap.Chainloader.PluginInfos)
            {
                Assembly? asm = kv.Value?.Instance?.GetType().Assembly;
                if (asm != null) plugins.Add((kv.Key, asm));
            }
            plugins.Sort((a, b) => string.CompareOrdinal(a.guid, b.guid));
            foreach (var (guid, asm) in plugins)
                DiscoverEmbeddedPacksFromAssembly(asm, guid);
        }
        catch (Exception ex)
        {
            Log.LogWarning($"[CLUTTER] Embedded pack discovery skipped: {ex.Message}");
        }
    }
#endif

    /// <summary>Inspects one assembly for <c>*.roadclutter.json</c> embedded resources and registers them.</summary>
    public static int DiscoverEmbeddedPacksFromAssembly(Assembly assembly, string providerGuid)
    {
        if (assembly == null || string.IsNullOrWhiteSpace(providerGuid)) return 0;
        lock (s_gate)
        {
            if (!s_scannedAssemblies.Add(assembly)) return 0;
        }
        string[] names;
        try { names = assembly.GetManifestResourceNames(); }
        catch { return 0; }

        Array.Sort(names, StringComparer.Ordinal);
        int loaded = 0;
        foreach (string resName in names)
        {
            if (!resName.EndsWith(EmbeddedResourceSuffix, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using Stream? stream = assembly.GetManifestResourceStream(resName);
                if (stream == null) continue;
                if (stream.CanSeek && stream.Length > RoadClutterJson.MaxJsonBytes)
                {
                    string msg = $"resource '{resName}' exceeds {RoadClutterJson.MaxJsonBytes} bytes";
                    RecordRejectedStatus(resName, msg);
                    Log.LogWarning($"[CLUTTER] Skipping embedded pack '{resName}': {msg}");
                    continue;
                }
                using var reader = new StreamReader(stream);
                string json = reader.ReadToEnd();
                if (!RoadClutterJson.TryParsePack(null, json, $"embedded:{providerGuid}:{resName}", providerGuid, out ClutterPackSpec? spec, out string err) || spec == null)
                {
                    RecordRejectedStatus(resName, err);
                    Log.LogWarning($"[CLUTTER] Rejected embedded pack '{resName}' from '{providerGuid}': {err}");
                    continue;
                }
                if (RegisterPack(spec, out string regErr))
                    loaded++;
                else
                    Log.LogWarning($"[CLUTTER] Rejected embedded pack '{spec.PackGuid}': {regErr}");
            }
            catch (Exception ex)
            {
                Log.LogWarning($"[CLUTTER] Failed reading embedded pack '{resName}' from '{providerGuid}': {ex.Message}");
            }
        }
        return loaded;
    }

    /// <summary>
    /// Lazily discovers installed packs when clutter is active, resolves all registered packs (plus the opt-in built-in
    /// vanilla pack) against <see cref="ZNetScene"/>, server controls (<see cref="RoadClutterConfig"/>), and the audited
    /// inert vanilla prefab allowlist, then freezes the active rule set for the current world (docs/OWNERS.md).
    /// </summary>
    public static IReadOnlyList<ClutterRuleSpec> ResolveForWorld(RoadClutterConfig config)
    {
        if (config.IsActive)
            DiscoverInstalledPacks();

        var active = new List<ClutterRuleSpec>();
        HashSet<string> disabled = config.ParseDisabledIds();

        var packsToEvaluate = new List<ClutterPackSpec>();
        lock (s_gate)
        {
            if (config.UseBuiltInVanillaPack && !s_registeredPacks.ContainsKey(BuiltInPackGuid))
                packsToEvaluate.Add(BuildBuiltInVanillaPack());

            var keys = new List<string>(s_registeredPacks.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (string key in keys)
                packsToEvaluate.Add(s_registeredPacks[key]);
        }

        var updatedStatuses = new Dictionary<string, ClutterPackStatus>(StringComparer.Ordinal);
        foreach (ClutterPackSpec pack in packsToEvaluate)
        {
            if (disabled.Contains(pack.PackGuid))
            {
                updatedStatuses[pack.PackGuid] = new ClutterPackStatus(pack.PackGuid, 0, pack.Rules.Count, "disabled by host config");
                continue;
            }

            int packActive = 0;
            int packSkipped = 0;
            var skipReasons = new List<string>();

            foreach (ClutterRuleSpec rule in pack.Rules)
            {
                if (disabled.Contains(rule.Id) || disabled.Contains(rule.FullId))
                {
                    packSkipped++;
                    AddUniqueReason(skipReasons, $"rule '{rule.Id}': disabled by host config");
                    continue;
                }
                if (rule.Category == ClutterCategory.Arch && !config.AllowArches)
                {
                    packSkipped++;
                    AddUniqueReason(skipReasons, $"rule '{rule.Id}': ClutterAllowArches is off");
                    continue;
                }
                if (rule.Category == ClutterCategory.Light && !config.AllowLights)
                {
                    packSkipped++;
                    AddUniqueReason(skipReasons, $"rule '{rule.Id}': ClutterAllowLights is off");
                    continue;
                }
                if (rule.Category == ClutterCategory.Sign && !config.AllowSigns)
                {
                    packSkipped++;
                    AddUniqueReason(skipReasons, $"rule '{rule.Id}': ClutterAllowSigns is off");
                    continue;
                }

                // Resolve pieces: missing/disallowed mandatory prefab skips the rule; unavailable optional piece is omitted.
                var resolvedPieces = new List<ClutterPieceSpec>(rule.Pieces.Count);
                bool ruleValid = true;
                string failWhy = "";
                bool hasMandatoryRemaining = false;

                foreach (ClutterPieceSpec piece in rule.Pieces)
                {
                    if (IsLightPrefab(piece.Prefab) && !config.AllowLights)
                    {
                        if (piece.IsMandatory)
                        {
                            ruleValid = false;
                            failWhy = $"mandatory light prefab '{piece.Prefab}' requires ClutterAllowLights";
                            break;
                        }
                        continue;
                    }
                    if (!IsAllowedPrefab(piece.Prefab, out string allowErr))
                    {
                        if (piece.IsMandatory)
                        {
                            ruleValid = false;
                            failWhy = allowErr;
                            break;
                        }
                        continue;
                    }
                    if (!PrefabExistsInScene(piece.Prefab))
                    {
                        if (!s_warnedMissingPrefabs.ContainsKey(piece.Prefab))
                        {
                            s_warnedMissingPrefabs[piece.Prefab] = 1;
                            Log.LogWarning($"[CLUTTER] Prefab '{piece.Prefab}' (rule '{rule.FullId}') not found in ZNetScene");
                        }
                        if (piece.IsMandatory)
                        {
                            ruleValid = false;
                            failWhy = $"missing required prefab '{piece.Prefab}'";
                            break;
                        }
                        continue;
                    }
                    if (piece.IsMandatory) hasMandatoryRemaining = true;
                    resolvedPieces.Add(piece);
                }

                if (!ruleValid || !hasMandatoryRemaining || resolvedPieces.Count == 0)
                {
                    packSkipped++;
                    AddUniqueReason(skipReasons, $"rule '{rule.Id}': {(string.IsNullOrEmpty(failWhy) ? "no mandatory pieces available" : failWhy)}");
                    continue;
                }

                // Keep resolved copy (possibly with unavailable optional pieces omitted).
                ClutterRuleSpec resolvedRule = resolvedPieces.Count == rule.Pieces.Count
                    ? rule
                    : new ClutterRuleSpec
                    {
                        Id = rule.Id,
                        PackGuid = rule.PackGuid,
                        Category = rule.Category,
                        Slots = rule.Slots,
                        Pieces = resolvedPieces,
                        Biomes = rule.Biomes,
                        RequiresTarget = rule.RequiresTarget,
                        Affinity = rule.Affinity,
                        Spacing = rule.Spacing,
                        Placement = rule.Placement,
                        RuinProfile = rule.RuinProfile,
                        Priority = rule.Priority,
                        Weight = rule.Weight,
                    };
                active.Add(resolvedRule);
                packActive++;
            }

            string summaryReason = skipReasons.Count == 0 ? "ok" : string.Join("; ", skipReasons);
            updatedStatuses[pack.PackGuid] = new ClutterPackStatus(pack.PackGuid, packActive, packSkipped, summaryReason);
        }

        // Sort rules deterministically by PackGuid then RuleId.
        active.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.PackGuid, b.PackGuid);
            return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
        });

        lock (s_gate)
        {
            s_frozenActiveRules = active;
            s_worldResolved = true;
            foreach (var kv in updatedStatuses)
                s_packStatuses[kv.Key] = kv.Value;
            s_registryRevision++;
        }

        return active;
    }

    internal static bool PrefabExistsInScene(string prefabName)
    {
#if ROADS_TESTS
        if (PrefabExistsOverride != null) return PrefabExistsOverride(prefabName);
#endif
        if (ZNetScene.instance == null) return IsVanillaAllowedPrefab(prefabName);
        return ZNetScene.instance.GetPrefab(prefabName) != null;
    }

    internal static Type? FindTypeByName(string fullName)
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? t = asm.GetType(fullName, throwOnError: false);
            if (t != null) return t;
        }
        return null;
    }

    private static void RecordRejectedStatus(string packGuid, string reason)
    {
        if (string.IsNullOrWhiteSpace(packGuid)) return;
        lock (s_gate)
        {
            if (!s_registeredPacks.ContainsKey(packGuid))
                s_packStatuses[packGuid] = new ClutterPackStatus(packGuid, 0, 0, $"rejected: {reason}");
        }
    }

    private static void AddUniqueReason(List<string> list, string item)
    {
        if (list.Count < 8 && !list.Contains(item))
            list.Add(item);
    }

    /// <summary>
    /// Built-in vanilla proof pack using only audited, persistent, inert vanilla prefabs.
    /// Lights and arches are included as rules gated by <see cref="RoadClutterConfig.AllowLights"/> and <see cref="RoadClutterConfig.AllowArches"/>.
    /// </summary>
    private const float VanillaMaxGrade = 0.15f;
    private const float ArchMaxCrossSlope = 0.15f;
    private const float BridgeJobMaxCrossSlope = 0.20f;

    public static ClutterPackSpec BuildBuiltInVanillaPack()
    {
        RoadBiome.TryParseMask("Mistlands", out Heightmap.Biome mistlandsMask, out _);

        var rules = new List<ClutterRuleSpec>
        {
            // 1. Weathered wooden milepost along open roads
            new()
            {
                Id = "vanilla.milepost_wood",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.BiomeBorder },
                Priority = ClutterPriority.Low,
                Weight = 1.2f,
                Spacing = new ClutterSpacingSpec { Same = 90f, Category = 45f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.2f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.18f, MaxGroundStep = 0.50f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.40f, MaxHealth = 0.80f, TiltJitterDegrees = 6f, VineChance = 0.20f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "post", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.90f },
                    new ClutterPieceSpec { Id = "cross", Prefab = "wood_beam_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.65f, OptionalChance = 0.45f },
                },
            },

            // 2. Ancient stone cairn / mile marker
            new()
            {
                Id = "vanilla.stone_cairn",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.RestLanding, ClutterSlotType.BiomeBorder },
                Priority = ClutterPriority.Low,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 110f, Category = 50f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.4f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.18f, MaxGroundStep = 0.55f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.35f, MaxHealth = 0.78f, TiltJitterDegrees = 4f, VineChance = 0.35f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "base", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.45f },
                    new ClutterPieceSpec { Id = "cap", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.20f, OptionalChance = 0.50f },
                },
            },

            // 3. Ruined low stone wall stub hugging a shoulder
            new()
            {
                Id = "vanilla.ruined_wall_stub",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Ruin,
                Slots = new[] { ClutterSlotType.Roadside, ClutterSlotType.Approach },
                Priority = ClutterPriority.Low,
                Weight = 0.8f,
                Spacing = new ClutterSpacingSpec { Same = 140f, Category = 60f, Any = 26f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.6f, MaxGrade = 0.14f, MaxCrossSlope = 0.16f, MaxGroundStep = 0.50f, MinShoulderWidth = 1.6f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.25f, MaxHealth = 0.65f, TiltJitterDegrees = 5f, VineChance = 0.45f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "wall_main", Prefab = "stone_wall_2x1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.45f },
                    new ClutterPieceSpec { Id = "wall_stub", Prefab = "stone_wall_1x1", Role = ClutterPieceRole.Prop, Along = 1.6f, Across = 0.16f, Y = 0.42f, Yaw = 12f, OptionalChance = 0.65f },
                },
            },

            // 4. Scenic roadside rest bench
            new()
            {
                Id = "vanilla.rest_bench",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Scene,
                Slots = new[] { ClutterSlotType.RestLanding, ClutterSlotType.Roadside },
                Priority = ClutterPriority.Normal,
                Weight = 0.9f,
                Spacing = new ClutterSpacingSpec { Same = 180f, Category = 90f, Any = 32f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.8f, MaxGrade = 0.10f, MaxCrossSlope = 0.14f, MaxGroundStep = 0.40f, MinShoulderWidth = 2.0f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.80f, TiltJitterDegrees = 3f, VineChance = 0.15f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "bench", Prefab = "wood_bench", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.05f },
                    new ClutterPieceSpec { Id = "hitch_post", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = 1.8f, Across = 0.2f, Y = 0.45f, OptionalChance = 0.55f },
                },
            },

            // 5. Selective directional signpost at meaningful forks
            new()
            {
                Id = "vanilla.fork_signpost",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Sign,
                Slots = new[] { ClutterSlotType.Intersection },
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 250f, Category = 250f, Any = 18f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.3f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.18f, MaxGroundStep = 0.55f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.90f, TiltJitterDegrees = 3f, VineChance = 0.10f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "base_post", Prefab = "wood_pole2", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.95f },
                    new ClutterPieceSpec { Id = "arm_primary", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = 0f, Across = 0f, Y = 1.75f },
                    new ClutterPieceSpec { Id = "arm_secondary", Prefab = "sign", Role = ClutterPieceRole.SignArm, Along = 0f, Across = 0f, Y = 1.40f, OptionalChance = 0.95f },
                },
            },

            // 6. Bridge / viaduct / staircase threshold bollards
            new()
            {
                Id = "vanilla.bridge_entry_bollards",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.BridgeEntry },
                Priority = ClutterPriority.Normal,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 24f, Category = 16f, Any = 10f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.PairedBothSides, EdgeOffset = 1.1f, MaxGrade = 0.16f, MaxCrossSlope = 0.18f, MaxGroundStep = 0.55f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.80f, TiltJitterDegrees = 4f, VineChance = 0.25f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "bollard", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.88f },
                },
            },

            // 7. Open BridgeJob warning post outside the uncompleted crossing clear area
            new()
            {
                Id = "vanilla.bridge_job_warning",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Marker,
                Slots = new[] { ClutterSlotType.BridgeJob },
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 16f, Category = 12f, Any = 8f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.2f, MaxGrade = 0.18f, MaxCrossSlope = BridgeJobMaxCrossSlope, MaxGroundStep = 0.60f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.50f, MaxHealth = 0.80f, TiltJitterDegrees = 6f, VineChance = 0.0f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "warn_post", Prefab = "wood_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.45f },
                    new ClutterPieceSpec { Id = "warn_bar", Prefab = "wood_beam_1", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.86f, Roll = 22f, OptionalChance = 0.80f },
                },
            },

            // 8. Approach / bridge-entry lantern torch (gated by AllowLights)
            new()
            {
                Id = "vanilla.approach_torch",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Approach, ClutterSlotType.BridgeEntry },
                Priority = ClutterPriority.Normal,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 24f, Category = 20f, Any = 12f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.2f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.18f, MaxGroundStep = 0.50f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.55f, MaxHealth = 0.90f, TiltJitterDegrees = 4f, LitChance = 0.40f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "torch", Prefab = "piece_groundtorch_wood", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 0.05f },
                },
            },

            // 9. Mistlands Dvergr approach lamp (gated by AllowLights; Mistlands biome mask)
            new()
            {
                Id = "vanilla.dvergr_approach_lamp",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Light,
                Slots = new[] { ClutterSlotType.Approach, ClutterSlotType.BridgeEntry },
                Biomes = mistlandsMask,
                Priority = ClutterPriority.High,
                Weight = 2.5f,
                Affinity = new ClutterAffinitySpec
                {
                    LocationNames = LocationRules.DvergrApproachLocations,
                    Radius = 120f,
                    NearWeight = 4.0f,
                    FarWeight = 0.4f,
                },
                Spacing = new ClutterSpacingSpec { Same = 22f, Category = 18f, Any = 10f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.Either, EdgeOffset = 1.2f, MaxGrade = VanillaMaxGrade, MaxCrossSlope = 0.18f, MaxGroundStep = 0.55f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.70f, MaxHealth = 1.0f, TiltJitterDegrees = 2f, LitChance = 0.80f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "pole", Prefab = "dvergrprops_wood_pole", Role = ClutterPieceRole.Prop, Along = 0f, Across = 0f, Y = 1.80f },
                    new ClutterPieceSpec { Id = "lamp", Prefab = "piece_groundtorch", Role = ClutterPieceRole.Prop, Along = 0f, Across = -0.35f, Y = 1.95f },
                },
            },

            // 10. Over-road stone gateway arch (gated by AllowArches)
            new()
            {
                Id = "vanilla.stone_gateway_arch",
                PackGuid = BuiltInPackGuid,
                Category = ClutterCategory.Arch,
                Slots = new[] { ClutterSlotType.OverRoadArch, ClutterSlotType.BiomeBorder },
                Priority = ClutterPriority.High,
                Weight = 1.0f,
                Spacing = new ClutterSpacingSpec { Same = 800f, Category = 800f, Any = 24f },
                Placement = new ClutterPlacementSpec { Side = ClutterSideRule.SpanRoad, EdgeOffset = 1.0f, MaxGrade = 0.12f, MaxCrossSlope = ArchMaxCrossSlope, MaxGroundStep = 0.50f, MinClearHeadroom = 4.2f },
                RuinProfile = new ClutterRuinProfile { MinHealth = 0.45f, MaxHealth = 0.80f, TiltJitterDegrees = 1.5f, VineChance = 0.35f },
                Pieces = new[]
                {
                    new ClutterPieceSpec { Id = "left_base", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.5f, Y = 1.0f },
                    new ClutterPieceSpec { Id = "left_upper", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = -3.5f, Y = 3.0f },
                    new ClutterPieceSpec { Id = "right_base", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.5f, Y = 1.0f },
                    new ClutterPieceSpec { Id = "right_upper", Prefab = "stone_pillar", Role = ClutterPieceRole.Prop, Along = 0f, Across = 3.5f, Y = 3.0f },
                    new ClutterPieceSpec { Id = "lintel_left", Prefab = "stone_arch", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = -1.75f, Y = 4.75f },
                    new ClutterPieceSpec { Id = "lintel_right", Prefab = "stone_arch", Role = ClutterPieceRole.OverheadSpan, Along = 0f, Across = 1.75f, Y = 4.75f, Yaw = 180f },
                },
            },
        };

        return new ClutterPackSpec
        {
            SchemaVersion = 1,
            Kind = RoadClutterJson.RequiredKind,
            ProviderGuid = "warpalicious.ProceduralRoads",
            PackGuid = BuiltInPackGuid,
            Source = "builtin",
            Rules = rules,
        };
    }
}

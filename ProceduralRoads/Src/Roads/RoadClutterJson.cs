using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ProceduralRoads;

/// <summary>
/// Zero-dependency strict RFC 8259 JSON parser and schema validator for RoadClutter v1 pack files.
/// Works identically across net48/Mono and net10.0 with bounded resource size, depth, rule and piece limits.
/// </summary>
internal static class RoadClutterJson
{
    public const int SupportedSchemaVersion = 1;
    public const string RequiredKind = "RoadClutter";
    public const int MaxJsonBytes = 256 * 1024;
    public const int MaxNestingDepth = 16;
    public const int MaxRulesPerPack = 128;
    public const int MaxPiecesPerRule = 24;
    public const float MaxOffsetMeters = 32f;
    public const float MaxSpacingMeters = 2000f;
    public const float MinArchHeadroomMeters = 4.0f;

    /// <summary>Parses and validates a clutter pack JSON payload.</summary>
    public static bool TryParsePack(
        string? packGuidOverride,
        string? json,
        string source,
        string? expectedProviderGuid,
        out ClutterPackSpec? pack,
        out string reason)
    {
        pack = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            reason = "pack JSON is empty";
            return false;
        }
        if (Encoding.UTF8.GetByteCount(json!) > MaxJsonBytes)
        {
            reason = $"pack JSON exceeds {MaxJsonBytes} byte limit";
            return false;
        }

        if (!TryParseValue(json!, out object? rootObj, out string parseError))
        {
            reason = $"invalid JSON: {parseError}";
            return false;
        }
        if (rootObj is not Dictionary<string, object?> root)
        {
            reason = "pack root must be a JSON object";
            return false;
        }

        if (!TryReadInt(root, "SchemaVersion", out int schemaVersion, required: true, out reason))
            return false;
        if (schemaVersion != SupportedSchemaVersion)
        {
            reason = $"unsupported SchemaVersion {schemaVersion} (expected {SupportedSchemaVersion})";
            return false;
        }

        if (!TryReadString(root, "Kind", out string kind, required: true, out reason))
            return false;
        if (!string.Equals(kind, RequiredKind, StringComparison.Ordinal))
        {
            reason = $"invalid Kind '{kind}' (expected '{RequiredKind}')";
            return false;
        }

        TryReadString(root, "ProviderGuid", out string providerGuid, required: false, out _);
        if (!string.IsNullOrEmpty(expectedProviderGuid)
            && !string.Equals(providerGuid, expectedProviderGuid, StringComparison.Ordinal))
        {
            reason = $"ProviderGuid '{providerGuid}' does not match loaded plugin '{expectedProviderGuid}'";
            return false;
        }

        TryReadString(root, "PackGuid", out string jsonPackGuid, required: false, out _);
        string packGuid = !string.IsNullOrWhiteSpace(packGuidOverride)
            ? packGuidOverride!.Trim()
            : jsonPackGuid.Trim();
        if (string.IsNullOrWhiteSpace(packGuid))
        {
            reason = "PackGuid is required";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(packGuidOverride) && !string.IsNullOrWhiteSpace(jsonPackGuid)
            && !string.Equals(packGuid, jsonPackGuid.Trim(), StringComparison.Ordinal))
        {
            reason = $"PackGuid '{jsonPackGuid}' does not match registration packGuid '{packGuid}'";
            return false;
        }

        if (!TryGetProperty(root, "Rules", out object? rulesObj) || rulesObj is not List<object?> rulesList)
        {
            reason = "Rules array is required";
            return false;
        }
        if (rulesList.Count == 0)
        {
            reason = "Rules array must contain at least one rule";
            return false;
        }
        if (rulesList.Count > MaxRulesPerPack)
        {
            reason = $"Rules count {rulesList.Count} exceeds maximum {MaxRulesPerPack}";
            return false;
        }

        var rules = new List<ClutterRuleSpec>(rulesList.Count);
        var seenRuleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rulesList.Count; i++)
        {
            if (rulesList[i] is not Dictionary<string, object?> ruleObj)
            {
                reason = $"Rules[{i}] must be a JSON object";
                return false;
            }
            if (!TryParseRule(packGuid, i, ruleObj, out ClutterRuleSpec? rule, out reason))
                return false;
            if (!seenRuleIds.Add(rule!.Id))
            {
                reason = $"duplicate rule Id '{rule.Id}' in pack '{packGuid}'";
                return false;
            }
            rules.Add(rule);
        }

        pack = new ClutterPackSpec
        {
            SchemaVersion = schemaVersion,
            Kind = kind,
            ProviderGuid = providerGuid,
            PackGuid = packGuid,
            Source = source,
            Rules = rules,
        };
        reason = "";
        return true;
    }

    private static bool TryParseRule(string packGuid, int index, Dictionary<string, object?> obj, out ClutterRuleSpec? rule, out string reason)
    {
        rule = null;
        string ctx = $"Rules[{index}]";
        if (!TryReadString(obj, "Id", out string id, required: true, out reason) || string.IsNullOrWhiteSpace(id))
        {
            reason = $"{ctx}: {reason}";
            return false;
        }
        id = id.Trim();
        ctx = $"Rule '{id}'";

        if (!TryReadString(obj, "Category", out string catStr, required: true, out reason))
        {
            reason = $"{ctx}: {reason}";
            return false;
        }
        if (!TryParseNamedEnum(catStr, out ClutterCategory category))
        {
            reason = $"{ctx}: unknown Category '{catStr}'";
            return false;
        }

        if (!TryGetProperty(obj, "Slots", out object? slotsObj) || slotsObj is not List<object?> slotsList || slotsList.Count == 0)
        {
            reason = $"{ctx}: Slots must be a non-empty array";
            return false;
        }
        var slots = new List<ClutterSlotType>(slotsList.Count);
        var seenSlots = new HashSet<ClutterSlotType>();
        for (int s = 0; s < slotsList.Count; s++)
        {
            if (slotsList[s] is not string slotStr || !TryParseNamedEnum(slotStr, out ClutterSlotType slot))
            {
                reason = $"{ctx}: unknown slot '{slotsList[s]}'";
                return false;
            }
            if (seenSlots.Add(slot)) slots.Add(slot);
        }

        Heightmap.Biome biomes = Heightmap.Biome.None;
        if (TryGetProperty(obj, "Biomes", out object? biomesObj) && biomesObj != null)
        {
            if (biomesObj is string biomeStr)
            {
                if (!RoadBiome.TryParseMask(biomeStr, out biomes, out string? unknown))
                {
                    reason = $"{ctx}: unknown biome '{unknown}'";
                    return false;
                }
            }
            else if (biomesObj is List<object?> biomeList)
            {
                foreach (object? item in biomeList)
                {
                    if (item is not string bs || !RoadBiome.TryParseMask(bs, out Heightmap.Biome one, out string? unknown))
                    {
                        reason = $"{ctx}: unknown biome '{item}'";
                        return false;
                    }
                    biomes |= one;
                }
            }
            else
            {
                reason = $"{ctx}: Biomes must be a string or string array";
                return false;
            }
        }

        TryReadString(obj, "RequiresTarget", out string requiresTarget, required: false, out _);

        ClutterPriority priority = DefaultPriorityFor(slots);
        if (TryReadString(obj, "Priority", out string prioStr, required: false, out _) && !string.IsNullOrWhiteSpace(prioStr))
        {
            if (!TryParseNamedEnum(prioStr, out priority) || (int)priority < 0 || (int)priority > byte.MaxValue)
            {
                reason = $"{ctx}: unknown Priority '{prioStr}'";
                return false;
            }
        }

        float weight = 1f;
        if (TryGetProperty(obj, "Weight", out object? weightObj) && weightObj != null)
        {
            if (!TryToFiniteFloat(weightObj, out weight) || weight <= 0f || weight > 1000f)
            {
                reason = $"{ctx}: Weight must be a finite number in (0, 1000]";
                return false;
            }
        }

        ClutterSpacingSpec spacing = ClutterSpacingSpec.Default;
        if (TryGetProperty(obj, "Spacing", out object? spObj) && spObj != null)
        {
            if (spObj is not Dictionary<string, object?> spDict)
            {
                reason = $"{ctx}: Spacing must be an object";
                return false;
            }
            if (!TryReadBoundedFloat(spDict, "Same", spacing.Same, 0f, MaxSpacingMeters, out float same, out reason)
                || !TryReadBoundedFloat(spDict, "Category", spacing.Category, 0f, MaxSpacingMeters, out float catSp, out reason)
                || !TryReadBoundedFloat(spDict, "Any", spacing.Any, 0f, MaxSpacingMeters, out float anySp, out reason))
            {
                reason = $"{ctx}.Spacing: {reason}";
                return false;
            }
            spacing = new ClutterSpacingSpec { Same = same, Category = catSp, Any = anySp };
        }

        ClutterPlacementSpec placement = ClutterPlacementSpec.Default;
        if (TryGetProperty(obj, "Placement", out object? plObj) && plObj != null)
        {
            if (plObj is not Dictionary<string, object?> plDict)
            {
                reason = $"{ctx}: Placement must be an object";
                return false;
            }
            ClutterSideRule side = placement.Side;
            if (TryReadString(plDict, "Side", out string sideStr, required: false, out _) && !string.IsNullOrWhiteSpace(sideStr))
            {
                if (!TryParseNamedEnum(sideStr, out side))
                {
                    reason = $"{ctx}.Placement: unknown Side '{sideStr}'";
                    return false;
                }
            }
            if (!TryReadBoundedFloat(plDict, "EdgeOffset", placement.EdgeOffset, 0f, MaxOffsetMeters, out float edgeOff, out reason)
                || !TryReadBoundedFloat(plDict, "MaxGrade", placement.MaxGrade, 0.01f, 1.0f, out float maxGrade, out reason)
                || !TryReadBoundedFloat(plDict, "MaxCrossSlope", placement.MaxCrossSlope, 0.01f, 1.0f, out float maxCross, out reason)
                || !TryReadBoundedFloat(plDict, "MaxGroundStep", placement.MaxGroundStep, 0.05f, 4.0f, out float maxStep, out reason)
                || !TryReadBoundedFloat(plDict, "MinClearHeadroom", placement.MinClearHeadroom, 0f, 20.0f, out float minHead, out reason)
                || !TryReadBoundedFloat(plDict, "MinShoulderWidth", placement.MinShoulderWidth, 0f, 16.0f, out float minShoulder, out reason))
            {
                reason = $"{ctx}.Placement: {reason}";
                return false;
            }
            placement = new ClutterPlacementSpec
            {
                Side = side,
                EdgeOffset = edgeOff,
                MaxGrade = maxGrade,
                MaxCrossSlope = maxCross,
                MaxGroundStep = maxStep,
                MinClearHeadroom = minHead,
                MinShoulderWidth = minShoulder,
            };
        }

        ClutterRuinProfile ruin = ClutterRuinProfile.Default;
        if (TryGetProperty(obj, "RuinProfile", out object? rpObj) && rpObj != null)
        {
            if (rpObj is not Dictionary<string, object?> rpDict)
            {
                reason = $"{ctx}: RuinProfile must be an object";
                return false;
            }
            if (!TryReadBoundedFloat(rpDict, "MinHealth", ruin.MinHealth, 0.05f, 1f, out float minHp, out reason)
                || !TryReadBoundedFloat(rpDict, "MaxHealth", ruin.MaxHealth, 0.05f, 1f, out float maxHp, out reason)
                || !TryReadBoundedFloat(rpDict, "TiltJitterDegrees", ruin.TiltJitterDegrees, 0f, 25f, out float tilt, out reason)
                || !TryReadBoundedFloat(rpDict, "MissingPieceChance", ruin.MissingPieceChance, 0f, 0.9f, out float missing, out reason)
                || !TryReadBoundedFloat(rpDict, "LitChance", ruin.LitChance, 0f, 1f, out float lit, out reason)
                || !TryReadBoundedFloat(rpDict, "VineChance", ruin.VineChance, 0f, 1f, out float vines, out reason))
            {
                reason = $"{ctx}.RuinProfile: {reason}";
                return false;
            }
            if (maxHp < minHp)
            {
                reason = $"{ctx}.RuinProfile: MaxHealth ({maxHp}) must be >= MinHealth ({minHp})";
                return false;
            }
            ruin = new ClutterRuinProfile
            {
                MinHealth = minHp,
                MaxHealth = maxHp,
                TiltJitterDegrees = tilt,
                MissingPieceChance = missing,
                LitChance = lit,
                VineChance = vines,
            };
        }

        ClutterAffinitySpec? affinity = null;
        if (TryGetProperty(obj, "Affinity", out object? afObj) && afObj != null)
        {
            if (afObj is not Dictionary<string, object?> afDict)
            {
                reason = $"{ctx}: Affinity must be an object";
                return false;
            }
            var names = new List<string>();
            if (TryGetProperty(afDict, "LocationNames", out object? lnObj) && lnObj is List<object?> lnList)
            {
                foreach (object? item in lnList)
                    if (item is string s && !string.IsNullOrWhiteSpace(s)) names.Add(s.Trim());
            }
            TryReadString(afDict, "LocationGroup", out string locGroup, required: false, out _);
            bool reqOnly = TryGetProperty(afDict, "RequiredOnly", out object? reqObj) && reqObj is bool b && b;
            if (!TryReadBoundedFloat(afDict, "Radius", 120f, 1f, 1000f, out float afRadius, out reason)
                || !TryReadBoundedFloat(afDict, "NearWeight", 4f, 0.01f, 100f, out float nearW, out reason)
                || !TryReadBoundedFloat(afDict, "FarWeight", 0.2f, 0.01f, 100f, out float farW, out reason))
            {
                reason = $"{ctx}.Affinity: {reason}";
                return false;
            }
            affinity = new ClutterAffinitySpec
            {
                LocationNames = names,
                LocationGroup = locGroup.Trim(),
                RequiredOnly = reqOnly,
                Radius = afRadius,
                NearWeight = nearW,
                FarWeight = farW,
            };
        }

        if (!TryGetProperty(obj, "Pieces", out object? piecesObj) || piecesObj is not List<object?> piecesList || piecesList.Count == 0)
        {
            reason = $"{ctx}: Pieces must be a non-empty array";
            return false;
        }
        if (piecesList.Count > MaxPiecesPerRule)
        {
            reason = $"{ctx}: Pieces count {piecesList.Count} exceeds maximum {MaxPiecesPerRule}";
            return false;
        }

        var pieces = new List<ClutterPieceSpec>(piecesList.Count);
        var seenPieceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasMandatory = false;
        bool hasSignArm = false;
        bool hasOverheadSpan = false;
        bool hasBaseProp = false;

        for (int p = 0; p < piecesList.Count; p++)
        {
            if (piecesList[p] is not Dictionary<string, object?> pObj)
            {
                reason = $"{ctx}.Pieces[{p}] must be a JSON object";
                return false;
            }
            if (!TryReadString(pObj, "Id", out string pid, required: true, out reason) || string.IsNullOrWhiteSpace(pid))
            {
                reason = $"{ctx}.Pieces[{p}]: {reason}";
                return false;
            }
            pid = pid.Trim();
            if (!seenPieceIds.Add(pid))
            {
                reason = $"{ctx}: duplicate piece Id '{pid}'";
                return false;
            }
            if (!TryReadString(pObj, "Prefab", out string prefab, required: true, out reason) || string.IsNullOrWhiteSpace(prefab))
            {
                reason = $"{ctx}.Piece '{pid}': {reason}";
                return false;
            }
            prefab = prefab.Trim();

            ClutterPieceRole role = ClutterPieceRole.Prop;
            if (TryReadString(pObj, "Role", out string roleStr, required: false, out _) && !string.IsNullOrWhiteSpace(roleStr))
            {
                if (!TryParseNamedEnum(roleStr, out role))
                {
                    reason = $"{ctx}.Piece '{pid}': unknown Role '{roleStr}'";
                    return false;
                }
            }

            if (!TryReadBoundedFloat(pObj, "Along", 0f, -MaxOffsetMeters, MaxOffsetMeters, out float along, out reason)
                || !TryReadBoundedFloat(pObj, "Across", 0f, -MaxOffsetMeters, MaxOffsetMeters, out float across, out reason)
                || !TryReadBoundedFloat(pObj, "Y", 0f, -10f, 20f, out float y, out reason)
                || !TryReadBoundedFloat(pObj, "Yaw", 0f, -360f, 360f, out float yaw, out reason)
                || !TryReadBoundedFloat(pObj, "Pitch", 0f, -180f, 180f, out float pitch, out reason)
                || !TryReadBoundedFloat(pObj, "Roll", 0f, -180f, 180f, out float roll, out reason)
                || !TryReadBoundedFloat(pObj, "OptionalChance", 1f, 0f, 1f, out float optChance, out reason)
                || !TryReadBoundedFloat(pObj, "Radius", 0f, 0f, 16f, out float radius, out reason))
            {
                reason = $"{ctx}.Piece '{pid}': {reason}";
                return false;
            }
            if (optChance <= 0f)
            {
                reason = $"{ctx}.Piece '{pid}': OptionalChance must be > 0";
                return false;
            }

            var pieceSpec = new ClutterPieceSpec
            {
                Id = pid,
                Prefab = prefab,
                Role = role,
                Along = along,
                Across = across,
                Y = y,
                Yaw = yaw,
                Pitch = pitch,
                Roll = roll,
                OptionalChance = optChance,
                Radius = radius,
            };
            if (pieceSpec.IsMandatory) hasMandatory = true;
            if (role == ClutterPieceRole.SignArm) hasSignArm = true;
            if (role == ClutterPieceRole.OverheadSpan) hasOverheadSpan = true;
            if (role == ClutterPieceRole.Prop) hasBaseProp = true;
            pieces.Add(pieceSpec);
        }

        if (!hasMandatory)
        {
            reason = $"{ctx}: rule must have at least one mandatory piece";
            return false;
        }
        // Reject invalid role/slot combinations.
        if (hasSignArm)
        {
            if (category != ClutterCategory.Sign || !slots.Contains(ClutterSlotType.Intersection))
            {
                reason = $"{ctx}: SignArm piece role is only valid on Sign rules targeting Intersection slots";
                return false;
            }
            if (!hasBaseProp)
            {
                reason = $"{ctx}: SignArm must be paired with a base Prop piece";
                return false;
            }
        }
        if (hasOverheadSpan)
        {
            bool hasArchSlot = slots.Contains(ClutterSlotType.OverRoadArch) || slots.Contains(ClutterSlotType.BiomeBorder) || slots.Contains(ClutterSlotType.Approach);
            if (category != ClutterCategory.Arch || !hasArchSlot || placement.Side != ClutterSideRule.SpanRoad)
            {
                reason = $"{ctx}: OverheadSpan piece role requires Category=Arch, Placement.Side=SpanRoad, and an arch-capable slot";
                return false;
            }
            if (placement.MinClearHeadroom < MinArchHeadroomMeters)
            {
                reason = $"{ctx}: OverheadSpan requires Placement.MinClearHeadroom >= {MinArchHeadroomMeters:F1} m";
                return false;
            }
        }
        if (placement.Side == ClutterSideRule.SpanRoad && placement.MinClearHeadroom < MinArchHeadroomMeters)
        {
            reason = $"{ctx}: SpanRoad placement requires MinClearHeadroom >= {MinArchHeadroomMeters:F1} m";
            return false;
        }

        rule = new ClutterRuleSpec
        {
            Id = id,
            PackGuid = packGuid,
            Category = category,
            Slots = slots,
            Pieces = pieces,
            Biomes = biomes,
            RequiresTarget = requiresTarget.Trim(),
            Affinity = affinity,
            Spacing = spacing,
            Placement = placement,
            RuinProfile = ruin,
            Priority = priority,
            Weight = weight,
        };
        reason = "";
        return true;
    }

    private static bool TryParseNamedEnum<TEnum>(string? raw, out TEnum value) where TEnum : struct, Enum
    {
        value = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw!.Trim();
        char first = trimmed[0];
        if ((first >= '0' && first <= '9') || first == '-' || first == '+')
            return false;
        if (!Enum.TryParse(trimmed, ignoreCase: true, out TEnum parsed))
            return false;
        if (!Enum.IsDefined(typeof(TEnum), parsed))
            return false;
        value = parsed;
        return true;
    }

    private static ClutterPriority DefaultPriorityFor(List<ClutterSlotType> slots)
    {
        if (slots.Contains(ClutterSlotType.Intersection) || slots.Contains(ClutterSlotType.OverRoadArch))
            return ClutterPriority.High;
        if (slots.Contains(ClutterSlotType.BridgeEntry) || slots.Contains(ClutterSlotType.BridgeJob)
            || slots.Contains(ClutterSlotType.Approach) || slots.Contains(ClutterSlotType.BiomeBorder))
            return ClutterPriority.Normal;
        return ClutterPriority.Low;
    }

    private static bool TryGetProperty(Dictionary<string, object?> obj, string name, out object? value)
    {
        if (obj.TryGetValue(name, out value)) return true;
        foreach (var kv in obj)
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        value = null;
        return false;
    }

    private static bool TryReadString(Dictionary<string, object?> obj, string name, out string value, bool required, out string reason)
    {
        value = "";
        reason = "";
        if (!TryGetProperty(obj, name, out object? raw) || raw == null)
        {
            if (required) { reason = $"missing required string '{name}'"; return false; }
            return true;
        }
        if (raw is not string s)
        {
            reason = $"'{name}' must be a string";
            return false;
        }
        value = s;
        return true;
    }

    private static bool TryReadInt(Dictionary<string, object?> obj, string name, out int value, bool required, out string reason)
    {
        value = 0;
        reason = "";
        if (!TryGetProperty(obj, name, out object? raw) || raw == null)
        {
            if (required) { reason = $"missing required integer '{name}'"; return false; }
            return true;
        }
        if (raw is double d && !double.IsNaN(d) && !double.IsInfinity(d) && Math.Floor(d) == d && d >= int.MinValue && d <= int.MaxValue)
        {
            value = (int)d;
            return true;
        }
        reason = $"'{name}' must be an integer";
        return false;
    }

    private static bool TryReadBoundedFloat(Dictionary<string, object?> obj, string name, float defaultValue, float min, float max, out float value, out string reason)
    {
        value = defaultValue;
        reason = "";
        if (!TryGetProperty(obj, name, out object? raw) || raw == null)
            return true;
        if (!TryToFiniteFloat(raw, out float f))
        {
            reason = $"'{name}' must be a finite number";
            return false;
        }
        if (f < min || f > max)
        {
            reason = $"'{name}' value {f} is outside [{min}, {max}]";
            return false;
        }
        value = f;
        return true;
    }

    private static bool TryToFiniteFloat(object? raw, out float value)
    {
        value = 0f;
        if (raw is double d && !double.IsNaN(d) && !double.IsInfinity(d))
        {
            float f = (float)d;
            if (!float.IsNaN(f) && !float.IsInfinity(f))
            {
                value = f;
                return true;
            }
        }
        return false;
    }

    // ---- Minimal strict RFC 8259 JSON parser ----

    private static bool TryParseValue(string text, out object? value, out string error)
    {
        var parser = new Parser(text);
        if (!parser.ParseRoot(out value))
        {
            error = parser.Error;
            return false;
        }
        error = "";
        return true;
    }

    private ref struct Parser
    {
        private readonly string _s;
        private int _i;
        private int _depth;
        public string Error;

        public Parser(string s) { _s = s; _i = 0; _depth = 0; Error = ""; }

        public bool ParseRoot(out object? value)
        {
            SkipWs();
            if (!ParseAny(out value)) return false;
            SkipWs();
            if (_i != _s.Length)
            {
                Error = $"unexpected trailing character '{_s[_i]}' at position {_i}";
                value = null;
                return false;
            }
            return true;
        }

        private bool ParseAny(out object? value)
        {
            value = null;
            SkipWs();
            if (_i >= _s.Length) { Error = "unexpected end of JSON"; return false; }
            char c = _s[_i];
            if (c == '{') return ParseObject(out value);
            if (c == '[') return ParseArray(out value);
            if (c == '"') { bool ok = ParseString(out string str); value = str; return ok; }
            if (c == 't' && Match("true")) { value = true; return true; }
            if (c == 'f' && Match("false")) { value = false; return true; }
            if (c == 'n' && Match("null")) { value = null; return true; }
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(out value);
            Error = $"unexpected character '{c}' at position {_i}";
            return false;
        }

        private bool ParseObject(out object? value)
        {
            value = null;
            if (++_depth > MaxNestingDepth) { Error = "JSON nesting depth exceeded"; return false; }
            _i++; // '{'
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            SkipWs();
            if (_i < _s.Length && _s[_i] == '}') { _i++; _depth--; value = dict; return true; }
            while (true)
            {
                SkipWs();
                if (_i >= _s.Length || _s[_i] != '"') { Error = $"expected property name at position {_i}"; return false; }
                if (!ParseString(out string key)) return false;
                SkipWs();
                if (_i >= _s.Length || _s[_i] != ':') { Error = $"expected ':' at position {_i}"; return false; }
                _i++;
                if (!ParseAny(out object? propVal)) return false;
                dict[key] = propVal;
                SkipWs();
                if (_i >= _s.Length) { Error = "unterminated object"; return false; }
                if (_s[_i] == '}') { _i++; _depth--; value = dict; return true; }
                if (_s[_i] != ',') { Error = $"expected ',' or '}}' at position {_i}"; return false; }
                _i++;
            }
        }

        private bool ParseArray(out object? value)
        {
            value = null;
            if (++_depth > MaxNestingDepth) { Error = "JSON nesting depth exceeded"; return false; }
            _i++; // '['
            var list = new List<object?>();
            SkipWs();
            if (_i < _s.Length && _s[_i] == ']') { _i++; _depth--; value = list; return true; }
            while (true)
            {
                if (!ParseAny(out object? elem)) return false;
                list.Add(elem);
                SkipWs();
                if (_i >= _s.Length) { Error = "unterminated array"; return false; }
                if (_s[_i] == ']') { _i++; _depth--; value = list; return true; }
                if (_s[_i] != ',') { Error = $"expected ',' or ']' at position {_i}"; return false; }
                _i++;
            }
        }

        private bool ParseString(out string str)
        {
            str = "";
            _i++; // opening '"'
            var sb = new StringBuilder();
            while (_i < _s.Length)
            {
                char c = _s[_i++];
                if (c == '"') { str = sb.ToString(); return true; }
                if (c < 0x20) { Error = $"unescaped control character at position {_i - 1}"; return false; }
                if (c == '\\')
                {
                    if (_i >= _s.Length) { Error = "unterminated string escape"; return false; }
                    char esc = _s[_i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_i + 4 > _s.Length || !int.TryParse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                            { Error = $"invalid unicode escape at position {_i}"; return false; }
                            sb.Append((char)cp);
                            _i += 4;
                            break;
                        default:
                            Error = $"invalid escape '\\{esc}' at position {_i - 1}";
                            return false;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            Error = "unterminated string";
            return false;
        }

        private bool ParseNumber(out object? value)
        {
            value = null;
            int start = _i;
            if (_s[_i] == '-') _i++;
            if (_i >= _s.Length) { Error = "invalid number"; return false; }
            if (_s[_i] == '0') _i++;
            else if (_s[_i] >= '1' && _s[_i] <= '9') { while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++; }
            else { Error = $"invalid number at position {start}"; return false; }

            if (_i < _s.Length && _s[_i] == '.')
            {
                _i++;
                if (_i >= _s.Length || _s[_i] < '0' || _s[_i] > '9') { Error = $"invalid fractional number at position {start}"; return false; }
                while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
            }
            if (_i < _s.Length && (_s[_i] == 'e' || _s[_i] == 'E'))
            {
                _i++;
                if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                if (_i >= _s.Length || _s[_i] < '0' || _s[_i] > '9') { Error = $"invalid exponent at position {start}"; return false; }
                while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
            }

            string slice = _s.Substring(start, _i - start);
            if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double num) || double.IsNaN(num) || double.IsInfinity(num))
            {
                Error = $"number out of range '{slice}'";
                return false;
            }
            value = num;
            return true;
        }

        private bool Match(string literal)
        {
            if (_i + literal.Length > _s.Length) return false;
            for (int k = 0; k < literal.Length; k++)
                if (_s[_i + k] != literal[k]) return false;
            _i += literal.Length;
            return true;
        }

        private void SkipWs()
        {
            while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\t' || _s[_i] == '\r' || _s[_i] == '\n'))
                _i++;
        }
    }
}

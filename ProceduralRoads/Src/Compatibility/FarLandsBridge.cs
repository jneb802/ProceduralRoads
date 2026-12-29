using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The mod's one link to the optional FarLands mod, over its published reflection API (<c>FarLands.FarLandsLand</c>, version
/// <see cref="FarLandsSurface.SupportedApiVersion"/>, and optional <c>FarLands.FarLandsPieces</c>, version
/// <see cref="FarLandsSurface.SupportedPiecesApiVersion"/>): no reference to its DLL, and nothing of this runs where it is not
/// installed (<see cref="Connect(Calls)"/> is never called, so no event is heard).
/// It is told of changes (RoadNetworkSync.NetworkChanged, NetworkCutoff.ExcludedChanged, RoadLifecycleManager.WorldUnloaded) and
/// only notes them; <see cref="Tick"/>, once a frame, takes the network's arrays and planned structures as they are, has a worker
/// make the snapshot of them (one at a time; what changes meanwhile is read after it), and shows it, pushes planned structure zones,
/// and reports the changed zones once it is made. A network is registered with FarLands when it is there and removed when it goes,
/// by the world unloading or being built again. What FarLands reads belongs to the registration: a tile being built as it is removed
/// still sees every road, so no tile with half its road is kept under that road's print.
/// The first fault of any kind, out of memory, the worker's and that of any callback FarLands calls included, is logged once and
/// ends it for the session (<see cref="SwitchOff"/>): no retry, no listening.
/// Main thread, but for the delta, paint, print, and cleared callbacks FarLands calls.
/// </summary>
internal static partial class FarLandsBridge
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    /// <summary>Optional <c>FarLands.FarLandsPieces</c> calls (null on FarLands builds without <c>FarLandsPieces</c>).</summary>
    internal sealed class PiecesCalls
    {
        internal readonly Func<string, object> Add;
        internal readonly Action<object, int, int, int[]?, Vector3[]?, Quaternion[]?, float[]?> SetZone;
        internal readonly Action<object> Clear;
        internal readonly Action<object> Remove;

        internal PiecesCalls(
            Func<string, object> add,
            Action<object, int, int, int[]?, Vector3[]?, Quaternion[]?, float[]?> setZone,
            Action<object> clear,
            Action<object> remove)
        {
            Add = add;
            SetZone = setZone;
            Clear = clear;
            Remove = remove;
        }
    }

    /// <summary>FarLands as this mod calls it.</summary>
    internal sealed class Calls
    {
        internal readonly Func<string, Func<float, float, float, float>?, Func<float, float, float, uint, uint>?, Func<float, float, float, float, float, uint>, Func<float, float, bool>?, object> Add;
        internal readonly Action<object> Remove;
        internal readonly Action<int, int> ZoneChanged;
        internal readonly Func<int, int, bool> PlayerEdited;
        /// <summary>Where the distant land is centred now; null where FarLands draws none.</summary>
        internal readonly Func<Vector2?> Centre;
        /// <summary>Optional <c>FarLands.FarLandsPieces</c> calls; null on older FarLands versions.</summary>
        internal readonly PiecesCalls? Pieces;

        internal Calls(
            Func<string, Func<float, float, float, float>?, Func<float, float, float, uint, uint>?, Func<float, float, float, float, float, uint>, Func<float, float, bool>?, object> add,
            Action<object> remove, Action<int, int> zoneChanged, Func<int, int, bool> playerEdited, Func<Vector2?> centre,
            PiecesCalls? pieces = null)
        {
            Add = add; Remove = remove; ZoneChanged = zoneChanged; PlayerEdited = playerEdited; Centre = centre; Pieces = pieces;
        }
    }

    /// <summary>One network's registration: what its delta, paint, print, and cleared callbacks read, on any thread.</summary>
    private sealed class Registration
    {
        internal volatile FarLandsSurface.Snapshot? Shown;
        internal object? Handle;
        private readonly Func<int, int, bool> m_playerEdited;

        internal Registration(FarLandsSurface.Snapshot shown, Func<int, int, bool> playerEdited) { Shown = shown; m_playerEdited = playerEdited; }

        // A fault goes on to FarLands, which then drops the tile it was building and takes the roads out: answered as no change, the
        // tile would be kept with its road cut off under a valid print.
        internal float Delta(float x, float z, float spacing)
        {
            try { return FarLandsSurface.Delta(Shown, x, z, spacing, m_playerEdited); }
            catch (Exception e) { s_fault = e; throw; }
        }

        internal uint Paint(float x, float z, float spacing, uint mask)
        {
            try { return FarLandsSurface.Paint(Shown, x, z, spacing, mask, m_playerEdited); }
            catch (Exception e) { s_fault = e; throw; }
        }

        internal uint Print(float minX, float minZ, float maxX, float maxZ, float spacing)
        {
            try { return FarLandsSurface.Print(Shown, minX, minZ, maxX, maxZ, spacing); }
            catch (Exception e) { s_fault = e; throw; }
        }

        internal bool Cleared(float x, float z)
        {
            try { return FarLandsSurface.Cleared(Shown, x, z); }
            catch (Exception e) { s_fault = e; throw; }
        }
    }

    private static Calls? s_calls;
    private static Registration? s_registration;
    private static object? s_piecesHandle;
    private static readonly Dictionary<Vector2s, uint> s_pushedPieces = new(RoadGridComparer.Instance);
    /// <summary>A fault of a delta, paint, print, or cleared callback on FarLands' threads: <see cref="Tick"/> switches off for it.</summary>
    private static volatile Exception? s_fault;
    /// <summary>The snapshot being made, with the zones it changes; null for none.</summary>
    private static Task<(FarLandsSurface.Snapshot now, List<Vector2s> changed)>? s_reading;
    private static CancellationTokenSource? s_readingCts;
    /// <summary>The network's version as last told (0: none), and whether what is drawn may differ from it.</summary>
    private static int s_version;
    private static bool s_changed;
    /// <summary>The changed zones not reported yet, from <see cref="s_reported"/> on.</summary>
    private static List<Vector2s> s_pending = new();
    private static int s_reported;

    /// <summary>Whether FarLands is spoken to.</summary>
    internal static bool On => s_calls != null;

    /// <summary>The snapshot being made; null for none.</summary>
    internal static Task? Reading => s_reading;

    /// <summary>Speak to FarLands through <paramref name="calls"/> from now on.</summary>
    internal static void Connect(Calls calls)
    {
        Disconnect();
        s_calls = calls;
        RoadNetworkSync.NetworkChanged += OnNetworkChanged;
        NetworkCutoff.ExcludedChanged += OnExcludedChanged;
        RoadLifecycleManager.WorldUnloaded += OnWorldUnloaded;
    }

    /// <summary>Speak to FarLands no more: what is registered is removed.</summary>
    internal static void Disconnect()
    {
        Calls? calls = s_calls;
        OnWorldUnloaded();
        if (calls != null)
        {
            try { RemovePieces(calls); }
            catch (Exception e) { Log.LogWarning($"[FARLANDS] Planned pieces could not be removed cleanly: {e.Message}"); }
        }
        Forget();
    }

    private static void CancelReading()
    {
        CancellationTokenSource? cts = s_readingCts;
        s_readingCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
        }
        Task? discarded = s_reading;
        s_reading = null;
        if (discarded != null && !discarded.IsCompleted)
            _ = discarded.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private static void Forget()
    {
        RoadNetworkSync.NetworkChanged -= OnNetworkChanged;
        NetworkCutoff.ExcludedChanged -= OnExcludedChanged;
        RoadLifecycleManager.WorldUnloaded -= OnWorldUnloaded;
        s_calls = null;
        s_version = 0;
        s_changed = false;
        CancelReading();
        s_fault = null;
        s_piecesHandle = null;
        s_pushedPieces.Clear();
    }

    private static void OnNetworkChanged(int version) { s_version = version; s_changed = true; }
    private static void OnExcludedChanged() => s_changed = true;

    private static void OnWorldUnloaded()
    {
        s_version = 0;
        s_changed = false;
        CancelReading();
        if (s_calls is not Calls calls) return;
        try { Unregister(calls); }
        catch (Exception e) { SwitchOff(calls, e); }
    }

    /// <summary>Once a frame, after what changes the network: the changes told since the last read are read together, planned
    /// structure zones are synced to <c>FarLandsPieces</c>, and up to <see cref="FarLandsSurface.MaxZoneUpdatesPerFrame"/>
    /// changed zones are reported, the nearest first.</summary>
    internal static void Tick()
    {
        if (s_calls is not Calls calls) return;
        if (s_fault is Exception fault) { SwitchOff(calls, fault); return; }
        try
        {
            if (s_changed && s_version == 0)
            {
                s_changed = false;
                CancelReading();
                Unregister(calls);
            }
            if (s_reading is { IsCompleted: true } read)
            {
                s_reading = null;
                s_readingCts?.Dispose();
                s_readingCts = null;
                var (now, changed) = read.GetAwaiter().GetResult();
                Show(calls, now, changed);
            }
            if (s_changed && s_reading == null) Read(calls);
            if (s_pending.Count > 0) FarLandsSurface.DrainZoneChanges(s_pending, ref s_reported, calls.ZoneChanged);
        }
        catch (Exception e) { SwitchOff(calls, e); }
    }

    private static void Read(Calls calls)
    {
        // Not readable yet: asked again next frame.
        if (FarLandsSurface.Capture() is not FarLandsSurface.Facts facts) return;
        s_changed = false;
        FarLandsSurface.Snapshot? before = s_registration?.Shown;
        Vector2 centre = before == null ? default : calls.Centre() ?? default;
        var cts = new CancellationTokenSource();
        s_readingCts = cts;
        CancellationToken ct = cts.Token;
        // As every worker that may read the natural ground (a Location's body): what it kept of it goes with it.
        s_reading = Task.Run(() => RoadNetworkGenerator.GenerationScratch.ForWorker(() =>
        {
            ct.ThrowIfCancellationRequested();
            FarLandsSurface.Snapshot now = facts.Build(before);
            ct.ThrowIfCancellationRequested();
            return (now, before == null ? new List<Vector2s>() : FarLandsSurface.DiffZones(before, now, centre.x, centre.y));
        }));
    }

    private static void Show(Calls calls, FarLandsSurface.Snapshot now, List<Vector2s> changed)
    {
        if (s_registration == null)
        {
            if (now.Zones.Count > 0)
            {
                // Adding makes FarLands look at every tile again: no zone is reported.
                var registration = new Registration(now, calls.PlayerEdited);
                s_registration = registration;
                registration.Handle = calls.Add(ProceduralRoadsPlugin.ModName, registration.Delta, registration.Paint, registration.Print, registration.Cleared)
                    ?? throw new InvalidOperationException("FarLandsLand.Add gave no handle");
            }
            SyncPieces(calls, now.Pieces);
            return;
        }
        s_registration.Shown = now;
        Vector2 centre = s_pending.Count > s_reported ? calls.Centre() ?? default : default;
        s_pending = FarLandsSurface.MergeZoneChanges(s_pending, s_reported, changed, centre.x, centre.y);
        s_reported = 0;
        SyncPieces(calls, now.Pieces);
    }

    private static void SyncPieces(Calls calls, Dictionary<Vector2s, FarLandsSurface.ZonePieces> current)
    {
        if (calls.Pieces is not PiecesCalls pieces) return;
        if (current.Count == 0 && s_pushedPieces.Count == 0) return;

        if (s_piecesHandle == null)
            s_piecesHandle = pieces.Add(ProceduralRoadsPlugin.ModName)
                ?? throw new InvalidOperationException("FarLandsPieces.Add gave no handle");

        // Clear zones that no longer carry planned pieces.
        List<Vector2s>? removed = null;
        foreach (Vector2s hadZone in s_pushedPieces.Keys)
        {
            if (!current.ContainsKey(hadZone))
                (removed ??= new List<Vector2s>()).Add(hadZone);
        }
        if (removed != null)
        {
            for (int i = 0; i < removed.Count; i++)
            {
                Vector2s z = removed[i];
                pieces.SetZone(s_piecesHandle, z.x, z.y, null, null, null, null);
                s_pushedPieces.Remove(z);
            }
        }

        // Push newly added or changed zones.
        foreach (var kv in current)
        {
            Vector2s z = kv.Key;
            FarLandsSurface.ZonePieces zp = kv.Value;
            if (s_pushedPieces.TryGetValue(z, out uint hadPrint) && hadPrint == zp.Print) continue;
            pieces.SetZone(s_piecesHandle, z.x, z.y, zp.Prefabs, zp.Positions, zp.Rotations, zp.Scales);
            s_pushedPieces[z] = zp.Print;
        }
    }

    /// <summary>Take the registration out of FarLands and clear planned pieces (keeping the pieces handle valid for the next
    /// world or network). Its snapshot stays whole for the tiles still being built with it; only where it could not be taken out
    /// is the snapshot dropped, so that nothing of it is drawn.</summary>
    private static void Unregister(Calls calls)
    {
        s_pending = new List<Vector2s>();
        s_reported = 0;
        Exception? piecesErr = null;
        if (calls.Pieces is PiecesCalls pieces && s_piecesHandle != null)
        {
            s_pushedPieces.Clear();
            try { pieces.Clear(s_piecesHandle); }
            catch (Exception e) { piecesErr = e; }
        }
        if (s_registration is Registration registration)
        {
            s_registration = null;
            bool removed = false;
            try
            {
                if (registration.Handle != null) { calls.Remove(registration.Handle); removed = true; }
            }
            finally { if (!removed) registration.Shown = null; }
        }
        if (piecesErr != null) throw piecesErr;
    }

    private static void RemovePieces(Calls calls)
    {
        s_pushedPieces.Clear();
        if (calls.Pieces is PiecesCalls pieces && s_piecesHandle != null)
        {
            object handle = s_piecesHandle;
            s_piecesHandle = null;
            pieces.Remove(handle);
        }
    }

    private static void SwitchOff(Calls calls, Exception fault)
    {
        // Off first, told last: a warning that fails too, out of memory, leaves it off.
        object? piecesHandle = s_piecesHandle;
        Forget();
        Exception? left = null;
        try { Unregister(calls); }
        catch (Exception e) { left = e; }
        if (calls.Pieces is PiecesCalls pieces && piecesHandle != null)
        {
            try { pieces.Remove(piecesHandle); }
            catch (Exception e) { left ??= e; }
        }
        Log.LogWarning($"[FARLANDS] Roads are not drawn on FarLands' distant land for the rest of this session: {fault}");
        if (left != null) DevBuild.Say($"[FARLANDS] The roads could not be taken out either: {left.Message}");
    }

    /// <summary>FarLands' calls from its assembly; null where it has not the API this mod speaks, with why
    /// (<paramref name="refused"/>).</summary>
    internal static Calls? Bind(Assembly farLands, out string refused)
    {
        const BindingFlags Published = BindingFlags.Public | BindingFlags.Static;
        refused = "";
        Type? land = farLands.GetType("FarLands.FarLandsLand"), reach = farLands.GetType("FarLands.FarLandsReach");
        if (land == null) { refused = "it has no FarLands.FarLandsLand"; return null; }
        object? version = land.GetField("ApiVersion", Published)?.GetValue(null);
        if (!(version is int v && v == FarLandsSurface.SupportedApiVersion))
        {
            refused = $"its API version is {version ?? "unknown"}, not {FarLandsSurface.SupportedApiVersion}";
            return null;
        }
        T? Method<T>(Type target, string name) where T : Delegate => (T?)Delegate.CreateDelegate(typeof(T), target, name, ignoreCase: false, throwOnBindFailure: false);
        var add = Method<Func<string, Func<float, float, float, float>?, Func<float, float, float, uint, uint>?, Func<float, float, float, float, float, uint>, Func<float, float, bool>?, object>>(land, "Add");
        var remove = Method<Action<object>>(land, "Remove");
        var zoneChanged = Method<Action<int, int>>(land, "ZoneChanged");
        var playerEdited = Method<Func<int, int, bool>>(land, "PlayerEdited");
        if (add == null || remove == null || zoneChanged == null || playerEdited == null)
        {
            refused = "FarLands.FarLandsLand lacks a call of its API";
            return null;
        }
        Func<T>? Reach<T>(string name)
        {
            MemberInfo? member = reach?.GetProperty(name, Published)?.GetGetMethod() ?? (MemberInfo?)reach?.GetField(name, Published);
            return member switch
            {
                MethodInfo get when get.ReturnType == typeof(T) => (Func<T>)Delegate.CreateDelegate(typeof(Func<T>), get),
                FieldInfo field when field.FieldType == typeof(T) => () => (T)field.GetValue(null)!,
                _ => null,
            };
        }
        Func<bool>? active = Reach<bool>("Active");
        Func<float>? x = Reach<float>("CenterX"), z = Reach<float>("CenterZ");

        PiecesCalls? piecesCalls = null;
        try
        {
            Type? pieces = farLands.GetType("FarLands.FarLandsPieces");
            if (pieces != null && pieces.GetField("ApiVersion", Published)?.GetValue(null) is int pv && pv == FarLandsSurface.SupportedPiecesApiVersion)
            {
                T? ExactMethod<T>(string name, params Type[] paramTypes) where T : Delegate
                {
                    MethodInfo? mi = pieces.GetMethod(name, Published, null, paramTypes, null);
                    return mi != null ? (T?)Delegate.CreateDelegate(typeof(T), mi, throwOnBindFailure: false) : null;
                }
                var pAdd = ExactMethod<Func<string, object>>("Add", typeof(string));
                var pSetZone = ExactMethod<Action<object, int, int, int[]?, Vector3[]?, Quaternion[]?, float[]?>>(
                    "SetZone", typeof(object), typeof(int), typeof(int), typeof(int[]), typeof(Vector3[]), typeof(Quaternion[]), typeof(float[]));
                var pClear = ExactMethod<Action<object>>("Clear", typeof(object));
                var pRemove = ExactMethod<Action<object>>("Remove", typeof(object));
                if (pAdd != null && pSetZone != null && pClear != null && pRemove != null)
                    piecesCalls = new PiecesCalls(pAdd, pSetZone, pClear, pRemove);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.LogWarning($"[FARLANDS] Optional FarLandsPieces binding failed; falling back to roads only: {e.Message}");
        }

        return new Calls(add, remove, zoneChanged, playerEdited,
            () => active != null && x != null && z != null && active() ? new Vector2(x(), z()) : null,
            piecesCalls);
    }
}

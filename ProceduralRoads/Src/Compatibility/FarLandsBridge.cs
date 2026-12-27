using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The mod's one link to the optional FarLands mod, over its published reflection API (<c>FarLands.FarLandsLand</c>, version
/// <see cref="FarLandsSurface.SupportedApiVersion"/>): no reference to its DLL, and nothing of this runs where it is not installed
/// (<see cref="Connect(Calls)"/> is never called, so no event is heard).
/// It is told of changes (RoadNetworkSync.NetworkChanged, NetworkCutoff.ExcludedChanged, RoadLifecycleManager.WorldUnloaded) and
/// only notes them; <see cref="Tick"/>, once a frame, takes the network's arrays as they are, has a worker make the snapshot of them
/// (one at a time; what changes meanwhile is read after it), and shows it and reports the changed zones once it is made. A network is
/// registered with FarLands when it is there and removed when it goes, by the world unloading or being built again. What FarLands
/// reads belongs to the registration: a tile being built as it is removed still sees every road, so no tile with half its road
/// is kept under that road's print.
/// The first fault of any kind, out of memory, the worker's and that of a paint or print FarLands calls included, is logged once and ends it for the session (<see cref="SwitchOff"/>): no retry, no listening.
/// Main thread, but for the paint and print FarLands calls.
/// </summary>
internal static partial class FarLandsBridge
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    /// <summary>FarLands as this mod calls it.</summary>
    internal sealed class Calls
    {
        internal readonly Func<string, Func<float, float, float, float>?, Func<float, float, float, uint, uint>?, Func<float, float, float, float, float, uint>, Func<float, float, bool>?, object> Add;
        internal readonly Action<object> Remove;
        internal readonly Action<int, int> ZoneChanged;
        internal readonly Func<int, int, bool> PlayerEdited;
        /// <summary>Where the distant land is centred now; null where FarLands draws none.</summary>
        internal readonly Func<Vector2?> Centre;

        internal Calls(
            Func<string, Func<float, float, float, float>?, Func<float, float, float, uint, uint>?, Func<float, float, float, float, float, uint>, Func<float, float, bool>?, object> add,
            Action<object> remove, Action<int, int> zoneChanged, Func<int, int, bool> playerEdited, Func<Vector2?> centre)
        {
            Add = add; Remove = remove; ZoneChanged = zoneChanged; PlayerEdited = playerEdited; Centre = centre;
        }
    }

    /// <summary>One network's registration: what its paint and print read, on any thread.</summary>
    private sealed class Registration
    {
        internal volatile FarLandsSurface.Snapshot? Shown;
        internal object? Handle;
        private readonly Func<int, int, bool> m_playerEdited;

        internal Registration(FarLandsSurface.Snapshot shown, Func<int, int, bool> playerEdited) { Shown = shown; m_playerEdited = playerEdited; }

        // A fault goes on to FarLands, which then drops the tile it was building and takes the roads out: answered as no change, the
        // tile would be kept with its road cut off under a valid print.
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
    }

    private static Calls? s_calls;
    private static Registration? s_registration;
    /// <summary>A fault of a paint or a print, on FarLands' threads: <see cref="Tick"/> switches off for it.</summary>
    private static volatile Exception? s_fault;
    /// <summary>The snapshot being made, with the zones it changes; null for none.</summary>
    private static Task<(FarLandsSurface.Snapshot now, List<Vector2s> changed)>? s_reading;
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
        OnWorldUnloaded();
        Forget();
    }

    private static void Forget()
    {
        RoadNetworkSync.NetworkChanged -= OnNetworkChanged;
        NetworkCutoff.ExcludedChanged -= OnExcludedChanged;
        RoadLifecycleManager.WorldUnloaded -= OnWorldUnloaded;
        s_calls = null;
        s_version = 0;
        s_changed = false;
        s_reading = null;
        s_fault = null;
    }

    private static void OnNetworkChanged(int version) { s_version = version; s_changed = true; }
    private static void OnExcludedChanged() => s_changed = true;

    private static void OnWorldUnloaded()
    {
        s_version = 0;
        s_changed = false;
        s_reading = null;
        if (s_calls is not Calls calls) return;
        try { Unregister(calls); }
        catch (Exception e) { SwitchOff(calls, e); }
    }

    /// <summary>Once a frame, after what changes the network: the changes told since the last read are read together, and up to
    /// <see cref="FarLandsSurface.MaxZoneUpdatesPerFrame"/> changed zones are reported, the nearest first.</summary>
    internal static void Tick()
    {
        if (s_calls is not Calls calls) return;
        if (s_fault is Exception fault) { SwitchOff(calls, fault); return; }
        try
        {
            if (s_changed && s_version == 0)
            {
                s_changed = false;
                s_reading = null;
                Unregister(calls);
            }
            if (s_reading is { IsCompleted: true } read)
            {
                s_reading = null;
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
        // As every worker that may read the natural ground (a Location's body): what it kept of it goes with it.
        s_reading = Task.Run(() => RoadNetworkGenerator.GenerationScratch.ForWorker(() =>
        {
            FarLandsSurface.Snapshot now = facts.Build(before);
            return (now, before == null ? new List<Vector2s>() : FarLandsSurface.DiffZones(before, now, centre.x, centre.y));
        }));
    }

    private static void Show(Calls calls, FarLandsSurface.Snapshot now, List<Vector2s> changed)
    {
        if (s_registration == null)
        {
            if (now.Zones.Count == 0) return;
            // Adding makes FarLands look at every tile again: no zone is reported.
            var registration = new Registration(now, calls.PlayerEdited);
            s_registration = registration;
            registration.Handle = calls.Add(ProceduralRoadsPlugin.ModName, null, registration.Paint, registration.Print, null)
                ?? throw new InvalidOperationException("FarLandsLand.Add gave no handle");
            return;
        }
        s_registration.Shown = now;
        Vector2 centre = calls.Centre() ?? default;
        s_pending = FarLandsSurface.MergeZoneChanges(s_pending, s_reported, changed, centre.x, centre.y);
        s_reported = 0;
    }

    /// <summary>Take the registration out of FarLands. Its snapshot stays whole for the tiles still being built with it; only where it
    /// could not be taken out is the snapshot dropped, so that nothing of it is drawn.</summary>
    private static void Unregister(Calls calls)
    {
        s_pending = new List<Vector2s>();
        s_reported = 0;
        if (s_registration is not Registration registration) return;
        s_registration = null;
        bool removed = false;
        try
        {
            if (registration.Handle != null) { calls.Remove(registration.Handle); removed = true; }
        }
        finally { if (!removed) registration.Shown = null; }
    }

    private static void SwitchOff(Calls calls, Exception fault)
    {
        // Off first, told last: a warning that fails too, out of memory, leaves it off.
        Forget();
        Exception? left = null;
        try { Unregister(calls); }
        catch (Exception e) { left = e; }
        Log.LogWarning($"[FARLANDS] Roads are not drawn on FarLands' distant land for the rest of this session: {fault}");
        if (left != null) Log.LogDebug($"[FARLANDS] The roads could not be taken out either: {left.Message}");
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
        T? Method<T>(string name) where T : Delegate => (T?)Delegate.CreateDelegate(typeof(T), land, name, ignoreCase: false, throwOnBindFailure: false);
        var add = Method<Func<string, Func<float, float, float, float>?, Func<float, float, float, uint, uint>?, Func<float, float, float, float, float, uint>, Func<float, float, bool>?, object>>("Add");
        var remove = Method<Action<object>>("Remove");
        var zoneChanged = Method<Action<int, int>>("ZoneChanged");
        var playerEdited = Method<Func<int, int, bool>>("PlayerEdited");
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
        return new Calls(add, remove, zoneChanged, playerEdited,
            () => active != null && x != null && z != null && active() ? new Vector2(x(), z()) : null);
    }
}

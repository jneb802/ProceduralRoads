using System;
using HarmonyLib;

namespace ProceduralRoads;

/// <summary>
/// Atomic chest-content handoff for Road Supplies containers across multiplayer ownership transfers
/// (<see cref="Container.RPC_RequestOpen"/> -&gt; <see cref="Container.RPC_OpenResponse"/> and
/// <see cref="Container.RPC_RequestStack"/> -&gt; <see cref="Container.RPC_StackResponse"/>).
/// Guarantees the incoming owner receives and loads the previous owner's exact chest items strictly
/// BEFORE <see cref="InventoryGui.Show"/> or <see cref="Container.StackAll"/> runs, preventing stale
/// client inventories from overwriting another player's deposit on dedicated servers.
/// Scoped strictly to <see cref="RoadSupplies.IsYard"/>.
/// </summary>
public static class Container_RoadSupplies_Patch
{
    private static bool SyncBeforeGrant(Container container, long uid, long playerID, string responseRpc)
    {
        if (container == null || container.m_nview == null || !container.m_nview.IsValid()) return true;
        if (!container.m_nview.IsOwner()) return true;
        ZDO zdo = container.m_nview.GetZDO();
        if (zdo == null || !RoadSupplies.IsYard(zdo)) return true;

        if (RoadSupplies.IsSettling(zdo.m_uid))
        {
            container.m_nview.InvokeRPC(uid, responseRpc, false);
            return false;
        }

        if (container.IsInUse()) return true;
        if (container.m_wagon != null && container.m_wagon.InUse()) return true;
        if (!container.CheckAccess(playerID)) return true;

        container.Save();
        RoadSupplies.KeepProgress(zdo, container.GetInventory());
        RoadSupplies.EndUseLeft(zdo, container);

        if (uid != ZDOMan.GetSessionID())
        {
            byte[] items = zdo.GetByteArray(ZDOVars.s_items, null) ?? Array.Empty<byte>();
            string deposited = zdo.GetString(RoadSupplies.DepositedHash, string.Empty);
            var pkg = new ZPackage();
            pkg.Write(items);
            pkg.Write(deposited);
            pkg.Write(zdo.DataRevision);
            pkg.Write((uint)zdo.OwnerRevision);
            container.m_nview.InvokeRPC(uid, RoadSuppliesComponent.ChestSyncRpc, pkg);
        }
        return true;
    }

    private static void ApplyBeforeUse(Container container, bool granted)
    {
        if (container == null || container.m_nview == null || !container.m_nview.IsValid()) return;
        ZDO zdo = container.m_nview.GetZDO();
        if (zdo == null || !RoadSupplies.IsYard(zdo)) return;

        RoadSuppliesComponent? yard = container.m_nview.GetComponent<RoadSuppliesComponent>();
        if (!granted)
        {
            yard?.ClearPendingChestSync();
            return;
        }

        container.m_nview.ClaimOwnership();
        if (yard != null && yard.TryConsumePendingChestSync(out byte[] items, out string deposited, out uint senderDataRev, out ushort senderOwnerRev))
        {
            ushort targetOwnerRev = (ushort)Math.Min(ushort.MaxValue, senderOwnerRev + 2);
            if (zdo.OwnerRevision < targetOwnerRev) zdo.OwnerRevision = targetOwnerRev;
            if (zdo.DataRevision < senderDataRev) zdo.DataRevision = senderDataRev;
            RoadSupplies.ApplySyncedChest(zdo, items, deposited);
            if (zdo.DataRevision <= senderDataRev) zdo.IncreaseDataRevision();
            container.m_lastRevision = uint.MaxValue;
        }
        RoadSupplies.Size(zdo, container);
        container.Load();
    }

    [HarmonyPatch(typeof(Container), nameof(Container.RPC_RequestOpen))]
    public static class Container_RPC_RequestOpen_Patch
    {
        [HarmonyPrefix]
        public static bool Prefix(Container __instance, long uid, long playerID) =>
            SyncBeforeGrant(__instance, uid, playerID, "OpenResponse");
    }

    [HarmonyPatch(typeof(Container), nameof(Container.RPC_OpenResponse))]
    public static class Container_RPC_OpenResponse_Patch
    {
        [HarmonyPrefix]
        public static void Prefix(Container __instance, bool granted) =>
            ApplyBeforeUse(__instance, granted);
    }

    [HarmonyPatch(typeof(Container), nameof(Container.RPC_RequestStack))]
    public static class Container_RPC_RequestStack_Patch
    {
        [HarmonyPrefix]
        public static bool Prefix(Container __instance, long uid, long playerID) =>
            SyncBeforeGrant(__instance, uid, playerID, "StackResponse");
    }

    [HarmonyPatch(typeof(Container), nameof(Container.RPC_StackResponse))]
    public static class Container_RPC_StackResponse_Patch
    {
        [HarmonyPrefix]
        public static void Prefix(Container __instance, bool granted) =>
            ApplyBeforeUse(__instance, granted);

        [HarmonyPostfix]
        public static void Postfix(Container __instance, bool granted)
        {
            if (!granted || __instance == null || __instance.m_nview == null || !__instance.m_nview.IsValid() || !__instance.m_nview.IsOwner()) return;
            ZDO zdo = __instance.m_nview.GetZDO();
            if (zdo == null || !RoadSupplies.IsYard(zdo)) return;
            __instance.Save();
            RoadSupplies.KeepProgress(zdo, __instance.GetInventory());
            RoadSupplies.EndUseLeft(zdo, __instance);
            PlayerRoadSync.FlushYardZdoNow(zdo.m_uid);
            __instance.m_nview.GetComponent<RoadSuppliesComponent>()?.RefreshYardVisuals(force: false);
        }
    }
}

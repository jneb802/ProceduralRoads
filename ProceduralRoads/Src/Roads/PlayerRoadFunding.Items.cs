using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>Materials counted, put in, taken out and dropped: none lost, none doubled.</summary>
public static partial class PlayerRoadFunding
{
    /// <summary>How many of a material the game puts in one stack.</summary>
    internal static int StackSize(string prefabName) =>
        ZNetScene.instance != null && ZNetScene.instance.GetPrefab(prefabName) is { } prefab && prefab != null && prefab.TryGetComponent(out ItemDrop drop)
            ? Math.Max(1, drop.m_itemData.m_shared.m_maxStackSize) : RoadSuppliesLayout.MaxStackSizeFor(prefabName);

    /// <summary>Puts <paramref name="count"/> of a material into an inventory, as many as fit. How many went in: the game tops up open stacks before it
    /// says that the rest found no slot.</summary>
    internal static int AddTo(Inventory inventory, string prefabName, int count)
    {
        if (ZNetScene.instance == null || ZNetScene.instance.GetPrefab(prefabName) is not { } prefab || prefab == null || !prefab.TryGetComponent(out ItemDrop _)) return 0;
        int stack = StackSize(prefabName), added = 0;
        while (added < count)
        {
            int batch = Math.Min(count - added, stack), before = CountInInventory(inventory, prefabName);
            bool whole = inventory.AddItem(prefab, batch);
            added += CountInInventory(inventory, prefabName) - before;
            if (!whole) break;
        }
        return added;
    }

    /// <summary>Gives materials: into an inventory, and what does not fit on the ground.</summary>
    internal static void GiveOrDrop(Inventory inventory, Vector3 at, string prefabName, int count)
    {
        if (count > 0) DropAtPosition(at, prefabName, count - AddTo(inventory, prefabName, count));
    }

    /// <summary>Gives back what was paid for a road torn up: into <paramref name="pack"/>, where there is one here, the rest on the ground. That alone counts, not what
    /// building costs by now. <paramref name="who"/>: where they stand; nobody there now (they left, or lie dead), at the road's end. Whether anything was paid.</summary>
    internal static bool GiveBack(PlayerExtensionRecord road, Inventory? pack, Vector3? who)
    {
        Dictionary<string, int> paid = RoadSupplies.Decode(road.PaidMaterials);
        if (paid.Count == 0) return false;
        Vector3 at = who ?? new Vector3(road.EndX, WorldGenerator.instance is { } world ? Mathf.Max(RoadNetworkGenerator.GroundBeforeRoads(road.EndX, road.EndZ, world), RoadWater.Surface) : 0f, road.EndZ);
        foreach (var kv in paid)
            if (pack != null && who != null) GiveOrDrop(pack, at, kv.Key, kv.Value);
            else DropAtPosition(at, kv.Key, kv.Value);
        return true;
    }

    /// <summary>Drops materials at a place, in whole stacks.</summary>
    internal static void DropAtPosition(Vector3 worldPos, string prefabName, int count)
    {
        if (count <= 0 || ZNetScene.instance == null || ZNetScene.instance.GetPrefab(prefabName) is not { } prefab || prefab == null || !prefab.TryGetComponent(out ItemDrop _)) return;
        int stack = StackSize(prefabName);
        for (int left = count; left > 0; left -= stack)
        {
            GameObject spawned = UnityEngine.Object.Instantiate(prefab, worldPos + Vector3.up * 0.7f, Quaternion.identity);
            if (spawned.TryGetComponent(out ItemDrop dropped)) dropped.SetStack(Math.Min(left, stack));
        }
    }

    /// <summary>Drops all that a chest held as it is (quality, durability and maker kept), as the game does when a chest goes (Container.DropAllItems). One that cannot be
    /// dropped keeps none of the others from it, and is said.</summary>
    internal static void DropAll(Vector3 worldPos, IReadOnlyList<ItemDrop.ItemData> items)
    {
        foreach (ItemDrop.ItemData item in items)
            try
            {
                if (item.m_dropPrefab == null) throw new InvalidOperationException("the game knows no object for it");
                ItemDrop.DropItem(item, item.m_stack, worldPos + Vector3.up * 0.7f, Quaternion.identity);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError(FormattableString.Invariant(
                    $"[RoadSupplies] {item.m_stack} x {(item.m_dropPrefab != null ? item.m_dropPrefab.name : item.m_shared.m_name)} left in the chest of a yard at ({worldPos.x:F0}, {worldPos.z:F0}) could not be dropped and is lost: {ex.Message}"));
            }
    }

    internal static int CountInInventory(Inventory? inv, string prefabName)
    {
        if (inv == null) return 0;
        int sum = 0;
        foreach (ItemDrop.ItemData item in inv.GetAllItems())
            if (MatchesPrefab(item, prefabName)) sum += item.m_stack;
        return sum;
    }

    internal static int RemoveFromInventory(Inventory? inv, string prefabName, int amount)
    {
        if (inv == null || amount <= 0) return 0;
        int removed = 0;
        var items = new List<ItemDrop.ItemData>(inv.GetAllItems());
        for (int i = 0; i < items.Count && removed < amount; i++)
        {
            ItemDrop.ItemData item = items[i];
            if (!MatchesPrefab(item, prefabName)) continue;
            int take = Math.Min(amount - removed, item.m_stack);
            inv.RemoveItem(item, take);
            removed += take;
        }
        return removed;
    }

    internal static bool MatchesPrefab(ItemDrop.ItemData item, string prefabName)
    {
        if (item.m_dropPrefab != null && string.Equals(item.m_dropPrefab.name, prefabName, StringComparison.OrdinalIgnoreCase))
            return true;
        return string.Equals(item.m_shared.m_name, prefabName, StringComparison.OrdinalIgnoreCase);
    }
}

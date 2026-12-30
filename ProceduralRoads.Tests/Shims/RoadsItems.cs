// Roads' part of the item doubles (Valheim.Testing.Doubles): what the game's Inventory, Container, ItemDrop, WearNTear and Piece do as a
// chest is filled, saved, loaded, taken down with a hammer and destroyed (Valheim 1.0).
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public partial class Inventory
{
    /// <summary>At most one stack; false where the last of it found no slot, though open stacks were topped up first.</summary>
    public bool AddItem(GameObject prefab, int amount)
    {
        ItemDrop.ItemData item = prefab.GetComponent<ItemDrop>()!.m_itemData.Clone();
        item.m_dropPrefab = prefab;
        item.m_stack = Math.Min(amount, item.m_shared.m_maxStackSize);
        return AddItem(item);
    }
    public bool RemoveItem(ItemDrop.ItemData item, int amount)
    {
        amount = Math.Min(item.m_stack, amount);
        if (amount == item.m_stack) return RemoveItem(item);
        item.m_stack -= amount;
        m_onChanged?.Invoke();
        return true;
    }
    public void RemoveAll()
    {
        m_inventory.Clear();
        m_onChanged?.Invoke();
    }
    /// <summary>Everything that fits of another inventory, as Take All does.</summary>
    public void MoveAll(Inventory from)
    {
        foreach (ItemDrop.ItemData item in from.m_inventory.ToList())
            if (AddItem(item)) from.m_inventory.Remove(item);
        from.m_onChanged?.Invoke();
    }
    public int GetWidth() => m_width;
    public int GetHeight() => m_height;
    public void SetHeight(int height) => m_height = height;
    public void Save(ZPackage package)
    {
        package.Write(m_inventory.Count);
        foreach (ItemDrop.ItemData item in m_inventory)
        {
            package.Write(item.m_dropPrefab!.name);
            package.Write(item.m_stack);
            package.Write((byte)item.m_gridPos.x);
            package.Write((byte)item.m_gridPos.y);
        }
    }
    /// <summary>What was saved, whatever the size of the inventory it is read into.</summary>
    public void Load(ZPackage package)
    {
        m_inventory.Clear();
        for (int left = package.ReadInt(); left > 0; left--)
        {
            GameObject prefab = ZNetScene.instance!.GetPrefab(package.ReadString())!;
            ItemDrop.ItemData item = prefab.GetComponent<ItemDrop>()!.m_itemData.Clone();
            item.m_dropPrefab = prefab;
            item.m_stack = package.ReadInt();
            item.m_gridPos = new Vector2i(package.ReadByte(), package.ReadByte());
            m_inventory.Add(item);
        }
        m_onChanged?.Invoke();
    }
}

public partial class ItemDrop
{
    public void SetStack(int stack) => m_itemData.m_stack = stack;
    public static ItemDrop DropItem(ItemData item, int amount, Vector3 position, Quaternion rotation)
    {
        ItemDrop dropped = UnityEngine.Object.Instantiate(item.m_dropPrefab!, position, rotation).GetComponent<ItemDrop>()!;
        dropped.m_itemData = item.Clone();
        if (amount > 0) dropped.m_itemData.m_stack = amount;
        return dropped;
    }
}

public partial class Container
{
    private bool m_inUse, m_loading;
    private byte[]? m_lastRevision;

    /// <summary>What the game's Awake wires and this double's does not: the owner saves each change, and the piece's end drops what the chest holds.</summary>
    public void WireAsTheGame()
    {
        m_inventory!.m_onChanged += () => { if (!m_loading && m_nview!.IsOwner()) Save(); };
        if (GetComponent<WearNTear>() is { } wear) wear.m_onDestroyed += () => { if (m_nview!.IsOwner()) DropAllItems(); };
    }
    public bool IsInUse() => m_inUse;
    public void SetInUse(bool inUse) { if (m_nview!.IsOwner()) m_inUse = inUse; }
    public void Save()
    {
        var package = new ZPackage();
        m_inventory!.Save(package);
        m_nview!.GetZDO().Set(ZDOVars.s_items, m_lastRevision = package.GetArray());
    }
    /// <summary>The game asks it once a second.</summary>
    public bool Load()
    {
        byte[]? items = m_nview!.GetZDO().GetByteArray(ZDOVars.s_items, null);
        if (ReferenceEquals(items, m_lastRevision) || m_inUse) return false;
        m_lastRevision = items;
        if (items == null) return true;
        m_loading = true;
        m_inventory!.Load(new ZPackage(items));
        m_loading = false;
        m_inventory.SetHeight(Math.Max(m_height, m_inventory.GetAllItems().Select(i => i.m_gridPos.y + 1).DefaultIfEmpty(0).Max()));
        return true;
    }
    public void DropAllItems()
    {
        foreach (ItemDrop.ItemData item in m_inventory!.GetAllItems()) ItemDrop.DropItem(item, 0, transform.position, Quaternion.identity);
        m_inventory.RemoveAll();
        Save();
    }
}

public partial class Piece
{
    public bool m_canBeRemoved = true;
    /// <summary>What a player's hammer does to a piece it may remove (Player.RemovePiece): one that can wear goes through its own end, which its
    /// owner sees to; any other is destroyed as it stands.</summary>
    public void Hammered()
    {
        if (!m_canBeRemoved) return;
        if (GetComponent<WearNTear>() is { } wear) { wear.Remove(); return; }
        GetComponent<ZNetView>()!.ClaimOwnership();
        ZNetScene.instance!.Destroy(gameObject!);
    }
}

public partial class WearNTear
{
    public Action? m_onDestroyed;
    public bool m_noRoofWear = true, m_noSupportWear = true, m_snowDamageImmune, m_ashDamageImmune, m_burnable = true, m_supports = true, m_autoCreateFragments = true, m_triggerPrivateArea = true;
    public HitData.DamageModifiers m_damages;
    public void Remove()
    {
        if (!GetComponent<ZNetView>()!.IsOwner()) return;
        m_onDestroyed?.Invoke();
        ZNetScene.instance!.Destroy(gameObject!);
    }
}

public partial class HitData
{
    public enum DamageModifier { Normal, Resistant, Weak, Immune, Ignore, VeryResistant, VeryWeak, SlightlyResistant, SlightlyWeak }
    public struct DamageModifiers
    {
        public DamageModifier m_blunt, m_slash, m_pierce, m_chop, m_pickaxe, m_fire, m_frost, m_lightning, m_poison, m_spirit, m_nonPlayer;
    }
}

public static partial class ZDOVars { public static readonly int s_items = "items".GetStableHashCode(), s_inUse = "InUse".GetStableHashCode(); }

public partial class ZDOMan
{
    /// <summary>What was put ahead of all else to a peer, in order.</summary>
    public readonly List<(long peer, ZDOID id)> ForceSent = new();
    public void ForceSendZDO(long peerID, ZDOID id) => ForceSent.Add((peerID, id));
}

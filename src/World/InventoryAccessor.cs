using System;
using System.Collections.Generic;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using ValheimJS.Scripting.Binding;
using ValheimJS.Scripting.Types;

namespace ValheimJS.World;

/// <summary>Native inventory backing for one accessor instance.</summary>
internal interface IInventoryProvider
{
    bool Available { get; }
    string Kind { get; }
    Inventory? Inventory { get; }
    Humanoid? Owner { get; }
    bool CanWrite { get; }
    bool CanEquip { get; }
    bool BeginWrite(out string? reason);
    string? Save();
    void EndWrite();
}

internal sealed class ContainerInventoryProvider : IInventoryProvider
{
    private readonly string _requester;
    private ZDOID _id;
    private ZNetView? _activeView;
    private Inventory? _activeInventory;

    internal ContainerInventoryProvider(string handle, string requester = "world:container")
    {
        _requester = requester;
        WorldManager.TryParseHandle(handle, out _id);
    }

    internal ContainerInventoryProvider(ZDOID id, string requester = "world:container")
    {
        _id = id;
        _requester = requester;
    }

    private Container? Container
    {
        get
        {
            var instance = ZNetScene.instance?.FindInstance(_id);
            return instance != null ? instance.GetComponent<Container>() : null;
        }
    }

    public bool Available => Container != null;

    public string Kind => "container";

    public Inventory? Inventory
    {
        get
        {
            if (_activeInventory != null)
            {
                return _activeInventory;
            }

            var container = Container;
            if (container == null || !WorldContainer.Load(container))
            {
                return null;
            }

            return container.GetInventory();
        }
    }

    public Humanoid? Owner => null;

    public bool CanWrite => Available && WorldManager.Instance?.Authority == true;

    public bool CanEquip => false;

    public bool BeginWrite(out string? reason)
    {
        var container = Container;
        if (!WorldContainer.TryBeginWrite(container, _requester, out _activeView, out reason))
        {
            _activeInventory = null;
            return false;
        }

        _activeInventory = container?.GetInventory();
        if (_activeInventory == null)
        {
            EndWrite();
            reason = "no-inventory";
            return false;
        }

        return true;
    }

    public string? Save() =>
        WorldContainer.Save(Container) ? null : "save-failed";

    public void EndWrite()
    {
        _activeInventory = null;
        var view = _activeView;
        _activeView = null;
        WorldContainer.EndWrite(view, _requester);
    }
}

/// <summary>
/// Generic inventory accessor returned by <c>world().container</c> and <c>npc.inventory</c>.
/// The provider decides which verbs are legal: bodies own equipment, containers do not.
/// </summary>
[JsType("Inventory", Description = "A native inventory or container with query and mutation verbs.")]
public sealed class InventoryAccessor
{
    private readonly Engine _engine;
    private readonly IInventoryProvider _provider;

    internal InventoryAccessor(Engine engine, IInventoryProvider provider)
    {
        _engine = engine;
        _provider = provider;
    }

    public bool Available => _provider.Available;

    public string Kind => _provider.Kind;

    public bool Writable => _provider.CanWrite;

    public bool EquipmentSupported => _provider.CanEquip;

    public double Weight => _provider.Inventory?.GetTotalWeight() ?? 0d;

    public int Capacity
    {
        get
        {
            var inventory = _provider.Inventory;
            return inventory != null ? inventory.GetWidth() * inventory.GetHeight() : 0;
        }
    }

    public int FreeSlots
    {
        get
        {
            var inventory = _provider.Inventory;
            return inventory != null ? Math.Max(0, Capacity - inventory.NrOfItems()) : 0;
        }
    }

    [JsReturns("InventoryItem[]")]
    public JsValue Items
    {
        get
        {
            var snapshot = VjsInventory.Snapshot(_provider.Owner, _provider.Inventory);
            return JsPayload.FromPlain(_engine, snapshot["items"]);
        }
    }

    [JsReturns("NpcEquipment | null")]
    public JsValue Equipment
    {
        get
        {
            if (!_provider.CanEquip)
            {
                return JsValue.Null;
            }

            var snapshot = VjsInventory.Snapshot(_provider.Owner, _provider.Inventory);
            return JsPayload.FromPlain(_engine, snapshot["equipment"]);
        }
    }

    public bool Has(JsValue selector, double count = 1d) => Count(selector) >= Math.Max(1d, count);

    public int Count(JsValue selector)
    {
        var (prefab, name, _, _) = Parse(selector);
        return VjsInventory.Count(_provider.Inventory, prefab, name);
    }

    [JsReturns("ActionResult")]
    public JsValue Add(string prefab, double count = 1d, double quality = 0d)
    {
        if (!_provider.CanWrite) return Result(false, "not-supported");
        if (!_provider.BeginWrite(out var beginReason)) return Result(false, beginReason ?? "not-supported");
        try
        {
            var inventory = _provider.Inventory;
            if (inventory == null) return Result(false, "no-inventory");
            var requested = Math.Max(1, (int)Math.Round(count));
            var added = VjsInventory.Add(inventory, prefab, requested, (int)Math.Round(quality));
            if (added == 0) return Result(false, "no-room", 0);
            var reason = _provider.Save();
            if (added < requested) return Result(false, reason ?? "partial", added);
            return Result(reason == null, reason, added);
        }
        finally
        {
            _provider.EndWrite();
        }
    }

    [JsReturns("ActionResult")]
    public JsValue Remove(JsValue selector, double count = 1d)
    {
        if (!_provider.CanWrite) return Result(false, "not-supported");
        if (!_provider.BeginWrite(out var beginReason)) return Result(false, beginReason ?? "not-supported");
        try
        {
            var inventory = _provider.Inventory;
            if (inventory == null) return Result(false, "no-inventory");
            var requested = Math.Max(1, (int)Math.Round(count));
            var remaining = requested;
            var removed = 0;
            while (remaining > 0)
            {
                var item = Resolve(selector);
                if (item == null) break;
                var taken = VjsInventory.Remove(inventory, item, remaining);
                if (taken <= 0) break;
                removed += taken;
                remaining -= taken;
            }

            if (removed == 0) return Result(false, "no-item", 0);
            var reason = _provider.Save();
            if (removed < requested) return Result(false, reason ?? "partial", removed);
            return Result(reason == null, reason, removed);
        }
        finally
        {
            _provider.EndWrite();
        }
    }

    [JsReturns("ActionResult")]
    public JsValue Use(JsValue selector) => _provider.CanEquip
        ? ConsumeOrEquip(selector, null)
        : Result(false, "not-supported");

    [JsReturns("ActionResult")]
    public JsValue Consume(JsValue selector) => ConsumeOrEquip(selector, "consume");

    [JsReturns("ActionResult")]
    public JsValue Equip(JsValue selector) => _provider.CanEquip
        ? ConsumeOrEquip(selector, "equip")
        : Result(false, "not-supported");

    [JsReturns("ActionResult")]
    public JsValue Unequip(JsValue selector)
    {
        if (!_provider.CanEquip) return Result(false, "not-supported");
        var owner = _provider.Owner;
        if (owner == null) return Result(false, "not-owner");
        var item = Resolve(selector);
        if (item == null) return Result(false, "no-item");
        var ok = VjsInventory.Unequip(owner, item);
        var reason = _provider.Save();
        return Result(ok, ok ? reason : "not-equipped");
    }

    [JsReturns("ActionResult")]
    public JsValue Drop(JsValue selector, double count = 1d)
    {
        var owner = _provider.Owner;
        if (owner == null) return Result(false, "not-owner");
        var item = Resolve(selector);
        if (item == null) return Result(false, "no-item");
        var ok = VjsInventory.Drop(owner, item, (int)Math.Round(count));
        var reason = _provider.Save();
        return Result(ok, ok ? reason : "no-item");
    }

    public bool CanUse(JsValue selector) => VjsInventory.CanUse(_provider.Owner, Resolve(selector));

    public bool CanConsume(JsValue selector)
    {
        var item = Resolve(selector);
        return item != null && VjsInventory.Kind(item) is "food" or "mead" &&
               VjsInventory.CanUse(_provider.Owner, item);
    }

    public bool CanEquip(JsValue selector)
    {
        if (!_provider.CanEquip) return false;
        var item = Resolve(selector);
        return item != null && VjsInventory.Kind(item) is "weapon" or "tool" or "armor" &&
               VjsInventory.CanUse(_provider.Owner, item);
    }

    private JsValue ConsumeOrEquip(JsValue selector, string? mode)
    {
        var owner = _provider.Owner;
        if (owner == null) return Result(false, "not-owner");
        var item = Resolve(selector);
        if (item == null) return Result(false, "no-item");
        var kind = VjsInventory.Kind(item);
        if (mode == "consume" && kind is not ("food" or "mead")) return Result(false, "not-food");
        if (mode == "equip" && kind is not ("weapon" or "tool" or "armor")) return Result(false, "not-equipment");
        var ok = VjsInventory.Use(owner, item);
        var reason = _provider.Save();
        return Result(ok, ok ? reason : mode == "equip" ? "not-equipped" : "cannot-use");
    }

    private ItemDrop.ItemData? Resolve(JsValue selector)
    {
        var (prefab, name, x, y) = Parse(selector);
        return VjsInventory.Resolve(_provider.Inventory, prefab, name, x, y);
    }

    private static (string? Prefab, string? Name, int? X, int? Y) Parse(JsValue value)
    {
        if (value.IsString())
        {
            return (value.AsString(), null, null, null);
        }

        if (value is ObjectInstance obj)
        {
            var prefabValue = obj.Get("prefab");
            var nameValue = obj.Get("name");
            string? prefab = prefabValue.IsString() ? prefabValue.AsString() : null;
            string? name = nameValue.IsString() ? nameValue.AsString() : null;
            int? x = null;
            int? y = null;
            if (obj.Get("slot") is ObjectInstance slot)
            {
                var slotX = slot.Get("x");
                var slotY = slot.Get("y");
                if (slotX.IsNumber()) x = (int)slotX.AsNumber();
                if (slotY.IsNumber()) y = (int)slotY.AsNumber();
            }

            return (prefab, name, x, y);
        }

        return (null, null, null, null);
    }

    private JsValue Result(bool ok, string? reason, int count = 0) =>
        JsPayload.FromPlain(_engine, new Dictionary<string, object?>
        {
            ["ok"] = ok,
            ["reason"] = reason,
            ["count"] = count
        });
}

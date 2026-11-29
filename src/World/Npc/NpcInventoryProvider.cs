namespace ValheimJS.World;

internal sealed class NpcInventoryProvider : IInventoryProvider
{
    private readonly string _plugin;
    private readonly string _handle;

    internal NpcInventoryProvider(string plugin, string handle)
    {
        _plugin = plugin;
        _handle = handle;
    }

    private WorldObject? Object => WorldManager.Instance?.Resolve(_plugin, _handle);

    public bool Available => Object?.Character != null;

    public string Kind => "body";

    public Inventory? Inventory => (Object?.Character as Humanoid)?.GetInventory();

    public Humanoid? Owner => Object?.Character as Humanoid;

    public bool CanWrite => Available;

    public bool CanEquip => Available;

    public bool BeginWrite(out string? reason)
    {
        if (!Available)
        {
            reason = "body-inactive";
            return false;
        }

        reason = null;
        return true;
    }

    public string? Save()
    {
        var owner = Owner;
        var zdo = WorldManager.Zdo(_handle);
        if (owner == null || zdo == null) return "body-inactive";
        VjsInventory.Save(owner, zdo);
        return null;
    }

    public void EndWrite()
    {
    }
}

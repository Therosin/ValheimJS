using System;
using ValheimJS.Scripting.Binding;
using ValheimJS.Utils;

namespace ValheimJS.Bindings;

/// <summary>
/// Server-authoritative player inventory operations. Requests ride the owning client's
/// ValheimJS responder (see the inventory contract): a vanilla-only client cannot answer and
/// the request fails after the timeout — degrade to <c>players.dropItem</c> there.
/// </summary>
[JsBinder("inventory", Phase = JsBindPhase.Gameplay, Order = 145,
    Description = "Server-side reads and mutations of a player's inventory via their ValheimJS client.")]
internal sealed class InventoryBindings : JsBindings
{
    public InventoryBindings(JsBindingContext context) : base(context)
    {
    }

    private Networking.PlayerInventoryService Service =>
        Context.Inventory ?? throw new InvalidOperationException(
            "inventory: the host did not supply the inventory service");

    /// <summary>Cancels this plugin's pending inventory requests; the service itself is host-owned.</summary>
    public override void Release(string plugin) => Service.Release(plugin);

    [JsBinding(Scoped = true,
        Description = "Requests a player's inventory snapshot; callback(error, replyJson) runs on the game thread.")]
    public void Read(string plugin, string id, JsCallback done) =>
        Service.Request(plugin, id, "inv:read", "{}", (error, reply) => done.Invoke(error, reply));

    [JsBinding(Scoped = true,
        Description = "Adds an item stack to a player's inventory (full inventory drops it at their feet); callback(error, replyJson).")]
    public void Grant(string plugin, string id, string prefab, int count, int quality, JsCallback done)
    {
        if (string.IsNullOrWhiteSpace(prefab) || count < 1)
        {
            throw new ArgumentException("inventory.grant: prefab and a count of at least 1 are required");
        }

        var request = "{\"prefab\":" + ValheimJS.Utils.Json.Quote(prefab) + ",\"count\":" + count +
                      ",\"quality\":" + Math.Max(1, quality) + ",\"variant\":0}";
        Service.Request(plugin, id, "inv:grant", request, (error, reply) => done.Invoke(error, reply));
    }

    [JsBinding(Scoped = true,
        Description = "Removes up to a count of an item prefab from a player's inventory; quality -1 matches any. Replies {ok:false, reason:'missing'} when short; callback(error, replyJson).")]
    public void Take(string plugin, string id, string prefab, int count, int quality, JsCallback done)
    {
        if (string.IsNullOrWhiteSpace(prefab) || count < 1)
        {
            throw new ArgumentException("inventory.take: prefab and a count of at least 1 are required");
        }

        var request = "{\"prefab\":" + ValheimJS.Utils.Json.Quote(prefab) + ",\"count\":" + count +
                      ",\"quality\":" + quality + "}";
        Service.Request(plugin, id, "inv:take", request, (error, reply) => done.Invoke(error, reply));
    }
}

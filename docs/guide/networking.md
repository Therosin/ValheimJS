---
title: Networking & Sync
description: Send routed JSON events, synchronous request/reply calls, and compact binary sync frames between ValheimJS peers.
---

# Networking & Sync

`Rpc` gives JavaScript plugins named channels and events over Valheim's `ZRoutedRpc`. A channel is a logical namespace — not a separate socket — and both peers must run ValheimJS with matching event names and payload shapes.

`Core/Networking.cs` owns channels, registration scopes, dispatch adaptation, request completion, and cleanup over `Utils.RpcBus`. The JS binding only adapts JS values and callbacks, and the SDK only shapes calls. This is a routed event API, not a Socket.IO wire protocol or a raw TCP socket.

## JavaScript events & request/reply

```ts
import { definePlugin, log, Rpc } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",

    setup() {
        const shop = Rpc.channel("my_mod.shop");

        // Receive a notification. Keep the returned function to unsubscribe.
        const off = shop.on<{ coins: number }>("stock", (data, meta) => {
            log(`peer ${meta.sender} has ${data.coins} coins`);
        });

        // One synchronous responder per channel/event on each peer.
        shop.handle<{ amount: number }, { ok: boolean }>("buy", (data, meta) => {
            // Check meta.sender's permission and validate data before mutating state.
            return { ok: data.amount > 0 };
        });

        void off;
    }
});
```

Send notifications from an event or timer once networking is available:

```ts
if (Rpc.available()) {
    const shop = Rpc.channel("my_mod.shop");
    shop.emit("stock", { coins: 50 }); // Broadcast to all current peers

    const peer = Rpc.serverPeer();
    if (peer) shop.emit("stock", { coins: 50 }, peer); // Send to server only
}
```

Ask one peer for a reply:

```ts
const reply = await Rpc.channel("my_mod.shop").request<{ amount: number }, { ok: boolean }>(
    peerId,
    "buy",
    { amount: 10 },
    5000
);
```

- `timeoutMs` defaults to **30 000 ms**. A missing responder, handler throw, disconnected network, or timeout rejects the returned `Promise`. A timeout does not undo remote work already performed.
- Notifications have no delivery confirmation.
- Handlers can be registered in `setup()` before networking starts; sending requires `Rpc.available()`.
- `Rpc.serverPeer()` returns the server peer id when known, or `0`.

## Rules & trust boundary

::: warning Channel names are process-wide, not plugin-scoped
- **Shared namespace:** Subscriptions and pending requests are owner-checked so `off(id)` / `Release(plugin)` cannot touch another plugin's registrations, **but** channel and event names themselves are process-wide. Any plugin on a peer can subscribe to or emit on `my_mod.shop`.
- **Untrusted sender metadata:** `meta.sender` is a routed peer id and carries **no plugin attribution**. Validate sender permissions and treat incoming payloads as untrusted. Namespace your channel names carefully.
:::

- **Responders must be synchronous.** The routed call expects a return value synchronously; returning a `Promise` rejects with a clear error.
- **JSON only (256 KiB cap).** Payloads must match JSON types on both ends.
- **Multiple listeners, one responder** per channel/event on each peer.
- **Unsubscribe cleanly:** Call the function returned by `on`/`handle`; plugin unload removes all registrations owned by that plugin.
- **Transient delivery:** `Rpc` notifications are transient and joining peers may not have registered handlers yet — use an application-level readiness handshake where join-time delivery matters, and prefer Valheim **ZDOs** for persistent/late-join world state.

## Explicit binary sync

`Core/NetworkSync.cs` owns the compact binary frame codec, delta calculation, and stream scopes. It shares `RpcBus`'s raw byte transport and bypasses JSON event serialization — `Sync.send` crosses the JS boundary once and sends raw bytes on the wire (no base64/JSON framing).

```ts
import { Sync } from "@valheimjs/sdk";

const off = Sync.on("my_mod.markers", (entities, meta) => {
    // Validate meta.sender before applying transient presentation state.
});

Sync.send("my_mod.markers", [{ id: 7, x: 10, z: 20 }], peerId);
```

Each frame has a version byte, a big-endian `u16` entity count, and partial entities with `u16` ids, field masks, optional `f32` `x`/`y`/`z`/`rotY`, and optional `u8` `flags`.

- Ids and flags must fit wire ranges; duplicate ids, invalid masks, non-finite values, truncation, and trailing bytes are rejected.
- Maximum frame size is **256 KiB**; float precision is `f32`; ids are scoped to your stream.
- `encodeFrame` / `decodeFrame` in `@valheimjs/sdk/sync` (`scripting/lib/sync.ts`) are thin host-backed inspection helpers.
- `Sync` is an explicit payload path over routed RPC — not an unreliable priority channel, automatic per-tick broadcast, state cache, authority layer, or late-join replay. Prefer real ZDOs for world objects and use binary streams sparingly for transient state.

## Native C# services

`Plugin` creates one process-owned `Networking` service and pumps its completion queue on the Unity main thread. Native services open scopes and dispose them on shutdown:

```csharp
// network is the shared ValheimJS.Core.Networking instance supplied by the host.
using var scope = network.OpenScope();
var channel = scope.Channel("my_mod.controller");
channel.On<string>("notice", (message, text) => { /* validate message.Sender */ });
channel.Handle<int, int>("double", (message, value) => value * 2);
channel.Emit(peerId, "notice", "hello");
```

- `OnJson`, `HandleJson`, `EmitJson`, and `RequestJson` accept JSON text for binding adapters.
- `Networking/CommandService.cs` receives private `!` command submissions on `valheimjs:commands`, resolves callers from the actual connected peer, and replies only to that caller.
- `Networking/ChatService.cs` is active on every process: it displays `chat.announce` announcements as a `Server` shout-style line on `valheimjs:chat`. It is not command transport (that is `CommandService`). See [Contracts](/runtime/contracts) for the trust model.

See [C# RPC Bus](/runtime/rpc-bus) for low-level `RpcBus` transport details.

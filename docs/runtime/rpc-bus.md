---
title: C# RPC Bus
description: Low-level typed C# message multiplexing over Valheim's routed RPC via ValheimJS.Utils.RpcBus.
---

# C# RPC Bus

`ValheimJS.Utils.RpcBus` multiplexes typed C# messages over a single Valheim `ZRoutedRpc` handler. Both peers must run a compatible ValheimJS version and agree on case-sensitive channel, event, and payload types.

The plugin installs the bus as networking starts. Call its methods on the Unity main thread; incoming handlers execute on the routed RPC dispatch thread, and returned `Task`s can be awaited (marshal back to Unity's main thread before touching Unity objects).

## Registering and sending

::: code-group
```csharp [Direct registration]
using ValheimJS.Utils;

// Retain the registration and dispose it when its owner is destroyed.
IDisposable registration = RpcBus.Channel("my_mod.controller")
    .On<Ping, Pong>("ping", (ctx, ping) => new Pong { Value = ping.Value });

Pong reply = await RpcBus.Send<Ping, Pong>(
    peerId,
    "my_mod.controller",
    "ping",
    new Ping { Value = 42 }
);

RpcBus.Notify(peerId, "my_mod.controller", "notice", new Notice { Text = "hello" });
```

```csharp [Attributed handler class]
using ValheimJS.Utils;

[RpcChannel("my_mod.controller")]
class Controller
{
    [RpcEvent("ping")]
    private Pong Ping(RpcContext context, Ping message)
        => new Pong { Value = message.Value };

    [RpcEvent("notice")]
    private void Notice(Notice message)
    {
        // handle notification
    }
}

// Retain and dispose when the controller should stop receiving messages:
IDisposable registration = RpcBus.Register(new Controller());
```
:::

## Semantics & limits

- **Synchronous handlers:** Handlers accept one payload (optionally preceded by `RpcContext`). Non-void handlers answer requests; void handlers receive notifications. Multiple notification listeners are allowed per channel/event, but only **one** responding handler may register.
- **Requests & timeouts:** Requests target a specific peer, default to a **30-second** timeout, and accept custom timeouts and `CancellationToken`. Notifications can target a specific peer or `ZRoutedRpc.Everybody` and have no delivery confirmation. A timeout does not undo remote work already performed.
- **Serialization & caps:** Payloads serialize via `DataContractJsonSerializer` (use compatible DTOs on both peers). Payloads are capped at **256 KiB** and up to **1 024** pending requests may be in flight.
- **Errors:** Missing handlers and handler exceptions raise `RpcRemoteException`; local cancellation, timeout, and network shutdown fail the task separately. Late and mismatched responses are ignored.
- **Authorization:** `RpcContext.Sender` is the routed peer id; handlers must validate payloads and enforce authorization themselves.

## JavaScript binding architecture

`Core/Networking.cs` wraps `RpcBus` via `Networking/RoutedRpcTransport.cs`, and `NetBindings` adapts JS values and callbacks to that service:

- JSON payloads interoperate with matching typed C# DTOs on the same channel/event (e.g. a C# `string` corresponds to a JS `string`, not an arbitrary JSON object).
- Incoming handlers execute on the routed call; outgoing JS callbacks dispatch through the main-thread networking pump.
- Scopes own registrations and cancel pending requests when their owner unloads.
- `Core/NetworkSync.cs` shares the same raw-byte transport for compact binary frames independently of JSON events.

See [Networking & Sync](/guide/networking) for JS `Rpc` / `Sync` usage and native `Core.Networking` scopes.

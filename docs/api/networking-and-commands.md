---
title: Networking, Commands & Accounts
description: API reference for net/Rpc, sync/Sync, chat, console, inventory, ChatCommands, AccountService, and PermissionService.
---

# Networking, Commands & Accounts

## `chat`

```ts
chat.announce(text: string): void
```

- Broadcasts a server announcement that appears in **every connected player's chat window** (sender line: `Server`), on dedicated servers and player hosts alike.
- Requires **live world authority** (`game().isServer()`); other processes throw `chat.announce: this process does not have live world authority`.
- Empty/whitespace text throws; longer text is truncated at **512 characters**.
- Announcements are events, not commands — role/permission gates do not apply; the emitting plugin owns the content.

## `console`

```ts
console.run(command: string): void
```

- Runs a vanilla terminal command (e.g. `kick`, `ban`, `save`, `help`) through this process's console, as if typed by the server operator.
- Requires **live world authority**; the escape hatch for commands with no dedicated binding.
- Vanilla command syntax is **not version-stable** — prefer dedicated bindings where one exists; `console.run` is the fallback, not the primary tool.

## `inventory`

Server-side operations on a player's inventory, applied by the player's own ValheimJS client over the `valheimjs:player` channel — see the [inventory contract](/runtime/contracts#3-player-inventory-contract-inventory).

```ts
inventory.read(id: string, done: (error: string | null, reply: string | null) => void): void
inventory.grant(id: string, prefab: string, count: number, quality: number, done: (error: string | null, reply: string | null) => void): void
inventory.take(id: string, prefab: string, count: number, quality: number, done: (error: string | null, reply: string | null) => void): void
```

- Replies are JSON: `read` → `{ ok, items: [{ prefab, count, quality, variant }] }`; `grant` → `{ ok, dropped, count }` (a full inventory drops the stack at the player's feet); `take` → `{ ok, count }` or `{ ok: false, reason: "missing", held }`.
- `quality`: exact quality to take, `-1` for any.
- **Requires ValheimJS on the player's client**; requests to vanilla-only clients time out (10 s default) — degrade to `players.dropItem` there.
- Callbacks run on the game thread. Trust model: the client applies changes and acknowledges; a modified client can misreport, so keep authoritative ledgers server-side.

## `net`

```ts
// Low-level binding
net.available(): boolean
net.everybody(): number
net.serverPeer(): number
net.on(channel, event, response, handler): number // subscription id
net.off(id): void
net.emit(target, channel, event, dataJson): void
net.request(target, channel, event, dataJson, timeoutMs, callback): void

// Preferred SDK channel facade
Rpc.available(): boolean
Rpc.serverPeer(): number
const channel = Rpc.channel("my_mod.shop");
channel.on<T>(event, (data, meta) => void): () => void
channel.handle<T, R>(event, (data, meta) => R): () => void
channel.emit<T>(event, data, target?: number): void
channel.request<T, R>(target, event, data, timeoutMs?): Promise<R>
```

- Handlers receive `(data, meta)` where `meta` is `{ sender, channel, event }`.
- Responders run synchronously on the routed call and must return a value (never a Promise).
- Default request timeout is **30 000 ms**; payload limit is **256 KiB** JSON.
- Channel/event names are **process-wide** (not plugin-scoped), and `meta.sender` is a peer id without plugin attribution — namespace channel names carefully and authorize callers yourself.

See [Networking & Sync](/guide/networking).

## `sync`

```ts
import { Sync } from "@valheimjs/sdk";

Sync.on(stream, (entities, meta) => void): () => void
Sync.send(stream, entities, target?: number): void
```

- `SyncEntity` contains a `u16` `id` and optional `f32` `x`, `y`, `z`, `rotY`, plus optional `u8` `flags`.
- Sends raw bytes directly over `RpcBus` (`target` omitted broadcasts to all peers). No automatic tick broadcast, late-join replay, or authority checks — prefer ZDOs for persistent world state.
- `@valheimjs/sdk/sync` (`scripting/lib/sync.ts`) exposes `encodeFrame`, `decodeFrame`, `diffEntity`, and `quantise` backed by the host.

See [Explicit binary sync](/guide/networking#explicit-binary-sync).

## `ChatCommands`

Use `ChatCommand` and `ChatCommands.registerCommand(instance)` during `setup()`:

- `ChatCommands.registerCommand(instance)` returns a registration id; `unregisterCommand(id)` removes it and cancels active invocations; `list()` inspects registered metadata.
- `roles` requires **any** listed role; `permissions` requires **every** listed permission (checked via `PermissionService` before `validate` and again before `execute`).
- `help` accepts static text or a synchronous `(query: string) => string` callback; players query `!help` and `!help command [query]`.
- Commands invoke with `!name` or `!category:name`; replies and errors stay private. Both `validate` and `execute` may be `async`.

See [Chat Commands](/guide/chat-commands) and [Help text and contextual help](/guide/chat-commands#help-text-and-contextual-help).

## `AccountService` and `PermissionService`

Both install on either process branch, while queries and writes require a **live session with server authority** (connected clients do not receive replicas):

```ts
import { AccountService, PermissionService } from "@valheimjs/sdk";

AccountService.available(): boolean
AccountService.get(id): Account | null
AccountService.findByPlatform(platformId): Account | null
AccountService.fromPeer(peerId: string): Account | null
AccountService.getData<T>(id): T | null
AccountService.readPublishedData<T>(id, publisher): T | null
AccountService.setData(id, object): void
AccountService.deleteData(id): void

PermissionService.available(): boolean
PermissionService.hasRole(id, role): boolean
PermissionService.hasPermission(id, permission): boolean
```

- `getData`, `setData`, and `deleteData` operate only in the calling plugin's publisher namespace; `readPublishedData` reads any publisher's shared metadata object (**16 KiB** UTF-8 limit).
- The raw `ctx.host.api.AccountService.setData` expects serialized JSON text; the SDK facade handles serialization.
- Profile and policy editing exist only in native `!manage:*` commands, not JS bindings. Default roles: `admin` (`*`), `staff`, and `player`.

See [Accounts & Permissions](/guide/accounts) and [Server Management](/guide/management).

---
title: Contracts
description: The authority, networking and inventory contracts ValheimJS plugin code operates under, with sequence diagrams.
---

# Contracts

These are the load-bearing agreements between the game, the ValheimJS host, and plugin code.
Plugin authors can rely on them; the runtime guarantees them. See [Ownership & Limits](/runtime/)
for the folder layout rule and verification coverage.

## 1. Authority and ownership

Every piece of game state has exactly one **owner process** — the process that executes writes —
and every other process reads replicated state. Plugin code inherits the game's model; ValheimJS
adds no authority of its own.

```mermaid
flowchart LR
    subgraph owner ["Owner process (executes writes)"]
        A["player inventory<br/>player stamina<br/>player skills"]
        B["mob + NPC simulation<br/>(world authority)"]
        C["client UI state"]
    end
    subgraph replica ["Every other process (reads)"]
        D["ZDO-replicated state:<br/>position, health, custom data"]
    end
    B -->|ZDO replication| D
    A -->|ZDO replication| D
```

Two consequences for plugins:

- **Server plugins** observe and mutate replicated state freely (ZDO data, spawned objects,
  NPC simulation) and reach *player-owned* state only through the owner-relay contracts below.
- **Client plugins** own their local player's inventory and can observe their own local events
  (`onPlayerPickup`, `onItemAdded`, `onContainerOpened`) that the server can never see.

**Mob ownership transfers.** Vanilla moves a mob's ZDO ownership to the player engaging it, so
mob AI and death (`Character.OnDeath`) execute on that player's client — the authority only
simulates mobs nobody is fighting. The host handles this with the **event relay**: the host
publishes one-time world events to plugins with at-most-once delivery no matter which process
observed them; plugin code just subscribes.

### Event relay contract (`onCharacterDied`)

```mermaid
sequenceDiagram
    participant H as Hook (Character.OnDeath)
    participant O as Owning process<br/>(engaging player's client)
    participant A as Authority (dedup)
    participant P as Plugins (JS)
    H->>O: death observed, key = character ZDOID
    O->>A: relay (key, payload) over valheimjs:relay
    A->>A: first report of key within 30 s window?
    alt first report
        A->>P: onCharacterDied payload
    else duplicate (ownership race)
        A-->>A: drop silently
    end
```

- **Agreement model**: every report of the same occurrence carries the same stable key (the
  character's ZDOID). The authority publishes the *first* report of a key within a 30-second
  window and drops later ones — races where two processes observe the same death during an
  ownership transfer collapse into one plugin event. First-report-wins, not quorum: with a
  stable identity there is nothing to agree on and no observer is privileged. Delivery is
  best effort: a vanilla-only client has no reporter, so deaths of vanilla-client-owned mobs
  are not observed at all.
- **Scope**: relayed content is observational. Relayable event names are an allowlist in the
  host; per-process observation events (`onPlayerPickup`, `onItemAdded`, `onContainerOpened`)
  and body-activation (`onCharacterSpawned`) are *not* relayed — those are local-view events by
  definition. `onCharacterSpawned` still fires on every process where a body activates.
- **Trust**: relayed sender ids are client assertions (see the networking contract below); the
  relay gives uniform event visibility, not anti-cheat.

### Owner-relay contract (`players.*` mutations)

Server-initiated player mutations are **relays of vanilla owner-executed RPCs**. The server
resolves the target's character ZDO and routes a vanilla RPC to the ZDO owner; the owner's client
executes the change through vanilla code. This works against vanilla clients and is exactly how
the game's own admin commands work.

```mermaid
sequenceDiagram
    participant P as Plugin (JS)
    participant S as Authority process
    participant O as Owning client
    P->>S: players.heal(id, 25)
    S->>S: resolve player -> character ZDO
    S->>O: routed RPC (e.g. "RPC_Heal") to ZDO owner
    O->>O: vanilla handler executes (owner-gated)
    Note over P,O: fire-and-forget: no delivery acknowledgement
```

Guarantees: authority-checked at the binding (`world is not ready` / `no live world authority`
errors otherwise); vanilla compatibility. Non-guarantees: delivery, ordering, and no veto —
`onDamage` observes, never cancels.

## 2. Networking contract (`net` / `sync`)

All plugin networking rides one multiplexed routed-RPC bus (`RpcBus` → vanilla `ZRoutedRpc`).

```mermaid
sequenceDiagram
    participant A as Plugin A (process 1)
    participant B as RpcBus
    participant C as Handler (process 2)
    A->>B: channel.emit / channel.request
    B->>B: envelope: kind, channel, event, id, payload (JSON, 256 KiB max)
    B->>C: routed RPC via ZRoutedRpc (server relays)
    C-->>B: response bytes (requests) or nothing (notifications)
    B-->>A: callback(error, dataJson) on the game thread
```

- **Scopes** group registrations and pending requests per plugin; unloading a plugin releases
  everything it registered. Scoped handlers receive the calling plugin's name through a closure —
  never a mutable global.
- **Names are process-wide**: channel/event names are shared by C# services and all plugins, and
  `meta.sender` carries no plugin attribution. Name channels carefully and authorize callers
  yourself.
- **Requests** have a timeout (default 30 s) and exactly one responder per (channel, event);
  duplicate responders are rejected. **Notifications** have no delivery guarantee.
- **Trust model, stated honestly**: the routed sender id is asserted by the sending peer, not
  derived from the connection. "Server-verified" checks (`sender == ServerPeer`) are peer-id
  comparisons and can be spoofed by a modified client. The bus is anti-cheat-transparent — it
  gives mods vanilla-level trust, not more. Countersigning is future work.

## 3. Player inventory contract (`inventory`)

A player's inventory is **owned by their own client** (vanilla: character file, no ZDO
replication). The dedicated server cannot read or mutate it natively. The `inventory` binding is
therefore a **server-authoritative request, client-applied change, acknowledged** contract over
the `valheimjs:player` channel:

```mermaid
sequenceDiagram
    participant P as Plugin (JS, authority)
    participant S as PlayerInventoryService
    participant C as Owning client (ValheimJS)
    P->>S: inventory.grant(id, "Amber", 3, 1, done)
    S->>S: resolve id -> routed peer id
    S->>C: request "inv:grant" {prefab, count, quality}
    C->>C: verify sender == server peer<br/>apply Inventory.AddItem
    alt inventory full
        C->>C: drop the stack at the player's feet
        C-->>S: {ok: true, dropped: true, count}
    else applied
        C-->>S: {ok: true, dropped: false, count}
    end
    S-->>P: done(error, replyJson)
```

- `inventory.read(id, done)` returns a snapshot `{items: [{prefab, count, quality, variant}]}`.
- `inventory.take(id, prefab, count, quality, done)` removes owned items; `quality: -1` matches
  any stack. Replies `{ok: false, reason: "missing", held}` when the client does not hold enough.
- **Availability is conditional**: only a peer running ValheimJS (same protocol) can answer.
  Requests to vanilla-only clients time out — degrade to `players.dropItem` there.
- **Trust model**: the client applies changes and reports honestly *if unmodified*. A modified
  client can claim possession, refuse debits, or mint drops — identical to vanilla's client-owned
  model and to the reference economy mods. Server-side permission checks gate who may *ask*;
  they cannot make a client trustworthy. High-stakes economies should treat the client ack as
  advisory and keep ledgers server-side.

## 4. Plugin lifecycle contract

- Shared code runs on every process, then the selected branch entry (`shared.js` → `server.js` /
  `client.js`). A player host runs the *client* branch; gate work with `game.isServer()`.
- Plugins load in manifest dependency order; `apiVersion` mismatch is a load error.
- **Failure isolation**: a throwing hook disables only that plugin (`plugin disabled` in its log);
  a throwing setup fails only its load. Teardown releases timers, RPC scopes and command
  registrations; reload clears in-memory `ctx.state`.
- All handlers run on the owning process's main thread; hooks must be cheap, and async results
  after an event hook are ignored (handle your own errors).

See the [hook map](/runtime/hook-map) for every capture point and which side observes it.

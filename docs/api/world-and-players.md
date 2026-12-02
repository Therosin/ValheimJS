---
title: Game, World & Players
description: API signatures and semantics for game, world, players, and draw namespaces.
---

# Game, World & Players

## `game`

```ts
game.side(): "server" | "client"   // fixed at startup
game.dedicated(): boolean          // server-process branch
game.isServer(): boolean           // confirmed live authority; false before session
game.isClient(): boolean           // client-process branch, including player hosts
game.sessionReady(): boolean       // ZNet exists; not world/player readiness
game.singlePlayer(): boolean
game.peers(): number
game.instance(): string            // stable per process start
game.worldName(): string | null
game.day(): number
game.dayFraction(): number
game.timeOfDay(): "day" | "night" | "unknown"
game.snapshot(): GameSnapshot
game.peerList(): PeerInfo[]        // connected peers, names and ids
```

```ts
interface PeerInfo {
    uid: number;        // routed peer id for Rpc targets
    name: string;
    playerId: string;   // text to avoid 64-bit precision loss
    server: boolean;
    ready: boolean;
}

interface GameSnapshot {
    world: string | null;
    peers: number;
    day: number;
    dayFraction: number;
    timeOfDay: "day" | "night" | "unknown";
}
```

Values are read live on each call. Until a world loads, fields read as `null`, `0`, or `"unknown"` — normal startup state, not an error.

## `world`

```ts
world.available(): boolean                            // native scene/object table ready
world.clientReady(): boolean                          // local player loaded; false on dedicated
world.zdoCount(): number
world.zdoAvailable(): boolean
world.spawn(prefab: string, x: number, y: number, z: number): string | null
world.createContainer(prefabName: string, x: number, y: number, z: number, name?: string | null): string | null
world.destroy(handle: string): void
world.alive(handle: string): boolean
world.prefabs(query: string, limit: number): string[] // limit 0 = all
world.exists(prefab: string): boolean
world.getData(handle: string, key: string): string | null
world.setData(handle: string, key: string, value: string): void
world.idOf(handle: string): string | null             // stable ZDO id for a spawn handle
world.charactersNear(x, y, z, radius, limit): WorldCharacter[]
world.containersNear(x, y, z, radius, limit): WorldContainer[]
world.container(target: string): Inventory            // session handle or durable ZDO id
```

```ts
interface WorldCharacter {
    id: string | null; prefab: string | null; name: string;
    x: number; y: number; z: number; distance: number;
    health: number; maxHealth: number;
    isPlayer: boolean; isDead: boolean; isTamed: boolean;
}

interface WorldContainer {
    id: string | null; prefab: string | null;
    x: number; y: number; z: number; distance: number;
    slots: number; items: number;
}
```

### Spawning, ownership & containers

- **`spawn`:** Instantiates an **existing** networked prefab (`ZNetView` required) and returns a session-scoped handle. Requires live world authority; on a non-authoritative client or before session start, logs a warning and returns `null`. ZDO replication handles syncing to clients, and `setData` persists onto the ZDO across saves.
- **Owner-checked handles:** `destroy`, `alive`, `getData`, and `setData` accept only handles spawned by the calling plugin (foreign handles warn and do nothing). Handles clear on plugin unload — store `world().idOf(handle)` (`user:counter`) when you need a durable ZDO reference across restarts.
- **`zdoCount` / `zdoAvailable`:** Reads (`zdoCount`, `prefabs`, `exists`) work on clients; `zdoAvailable()` is `false` if the server build hides the ZDO table.
- **`charactersNear` / `containersNear`:** Read-only proximity scans sorted nearest-first (`limit = 0` returns all). Use for discovery/diagnostics rather than every-tick calls.
- **`createContainer` & `container`:** `world().createContainer(prefabName, x, y, z, name?)` spawns a managed container prefab and returns a session handle. `world().container(target)` accepts either an owned session handle or a durable ZDO id and returns the shared `Inventory` facade (reads on either side, `add`/`remove` on server authority; equipment verbs return `not-supported`).

## `players`

```ts
players.local(): ValheimPlayer | null        // client (and player host) only
players.get(id: string): ValheimPlayer | null   // routed uid or platform id
players.online(): ValheimPlayer[]            // dedicated server only

// Authority-only mutations (dedicated server or player host). All are
// fire-and-forget relays of vanilla owner-executed RPCs: they work with
// vanilla clients and have no delivery acknowledgement.
players.heal(id, amount): void
players.teleport(id, x, y, z): void
players.applyStatus(id, statusName): void    // StatusEffect prefab name, e.g. 'Rested'
players.dropItem(id, prefabName, count, quality?): string | null   // ItemDrop ZDO id
```

`ValheimPlayer` is read-only state resolved from the replicated player ZDO:

```ts
interface ValheimPlayer {
    readonly uid: string;                 // routed peer id, session-scoped (Rpc, fromPeer)
    readonly platformId: string | null;   // SteamID64 digits (or raw platform id); null if unknown
    readonly name: string;                // display only, never a storage key
    readonly isLocal: boolean;            // true only on the process owning that local player
    readonly x: number; readonly y: number; readonly z: number;
    readonly health: number; readonly maxHealth: number;
    readonly isAlive: boolean;
}
```

- `online()` returns the authority-owned roster (connected peers with spawned characters plus the host's local player; loading players without character ZDOs are omitted until spawned). This method is not installed on clients.
- `get(id)` resolves a known player on either side (`null` when offline/unknown).
- Always map `uid` or `platformId` to a persistent account id via `AccountService.fromPeer(uid)` instead of keying durable data by `name` or `uid`.
- The RPC mutations (`heal`/`teleport`/`applyStatus`) relay vanilla owner-executed RPCs — vanilla's own authority model — and work for vanilla clients. `dropItem` is different: it instantiates an item on the authority at the player's position (no RPC, no relay).
- Real inventory operations (`inventory.read/grant/take`) are applied by the player's own ValheimJS client and need it installed; vanilla-only clients cannot answer them. Stamina and skill writes have no vanilla authority path and remain unavailable.

## `draw`

```ts
draw.line(a, b, { color?: string; duration?: number }): void
draw.polyline(points, { color?, duration? }): void
draw.box(center, size, { color?, duration? }): void
draw.circle(center, radius, { color?, duration?, segments? }): void
draw.mesh(vertices, indices, { color?, duration?, filled? }): void
draw.clear(): void
```

World-space lines and meshes:
- **Server calls** broadcast to connected clients (and draw locally on a player host).
- **Client calls** draw only on that local client.
- `color` accepts HTML hex strings (`#rrggbb` or `#rrggbbaa`); `duration` is seconds. Primitives are depth-tested and excluded from depth writes so they do not make world geometry translucent.

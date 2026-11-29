---
title: Recipes
description: Copy-pasteable TypeScript patterns for spawning ZDO objects, status files, persistence, RPC, keyboard toggles, and config.
---

# Recipes

Ready-to-use plugin patterns for common ValheimJS tasks.

::: tip Monorepo vs standalone imports
These recipes import from `@valheimjs/sdk` for standalone plugin projects (see [Getting Started](/guide/getting-started)). If you are testing inside the ValheimJS repository under `scripting/testing/<name>/shared/main.ts` or `scripting/plugins/<name>/shared/main.ts`, replace `@valheimjs/sdk` with `../../../sdk/index`.
:::

## Spawn an object and remember its data

```ts
import { authorityHandler, definePlugin, log, world } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",

    onServerTick: authorityHandler(ctx => {
        if (ctx.state.handle !== undefined) return; // once per load
        if (!world().exists("WoodPile")) return;    // prefabs arrive with the world

        const handle = world().spawn("WoodPile", 120, 8, -40);
        if (!handle) return;

        world().setData(handle, "owner", ctx.name);
        world().setData(handle, "stock", "12");
        ctx.state.handle = handle;
        log(`spawned ${handle}`);
    })
});
```

ZDO custom data replicates with the object and saves with the world so restarts and late joiners converge. Handles are session-scoped — persist `world().idOf(handle)` if you need to look up the object after a restart.

## Status file other tools can read

```ts
import { database, definePlugin, fs, game, world } from "@valheimjs/sdk";

const FILE = "status.json";

function publish(): void {
    const snapshot = game().snapshot();
    const payload = {
        ...snapshot,
        objects: world().zdoCount(),
        collections: database().collections(),
        updated: Date.now()
    };

    fs().write(FILE, JSON.stringify(payload, null, 2));
}

export default definePlugin({
    version: "1.0.0",
    setup() {
        publish();
        setInterval(publish, 30_000);
    }
});
```

External monitors, websites, or backup scripts can read `ValheimJS/data/<plugin>/status.json` directly.

## Persist progress with the database

```ts
import { AccountService, authorityHandler, database, definePlugin } from "@valheimjs/sdk";

interface Counter {
    id: string;
    value: number;
}

export default definePlugin({
    version: "1.0.0",

    onPlayerJoin: authorityHandler((ctx, player) => {
        const account = AccountService.fromPeer(String(player.uid));
        if (!account) return;

        const seen = database().use<Counter>("seen");
        const entry = seen.upsert(
            account.id,
            () => ({ id: account.id, value: 1 }),
            doc => ({ value: doc.value + 1 })
        );

        ctx.state.seen = `${player.name}: ${entry.value}`;
    })
});
```

Peer `uid` is only a live-connection lookup; `account.id` persists across reconnects and character renames. Keep detailed state in your own `database()`, and publish only small shared links on [Accounts & Permissions](/guide/accounts).

## Broadcast state changes without per-tick spam

```ts
import { authorityHandler, definePlugin, log, Rpc } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",

    setup() {
        Rpc.channel("my_mod.market").on<{ stock: number }>("stock", (data, meta) => {
            log(`peer ${meta.sender} reports ${data.stock} items`);
        });
    },

    onServerTick: authorityHandler((ctx, snapshot) => {
        if (ctx.state.day === snapshot.day) return;
        ctx.state.day = snapshot.day;

        Rpc.channel("my_mod.market").emit("stock", { stock: 50 }); // emit once on change
    })
});
```

Never broadcast on every tick — use `onServerTick` to detect state transitions and emit only when something changed.

## Keyboard toggle (client)

Place this entry in `client/main.ts` (`input` is unavailable on dedicated servers):

```ts
import { definePlugin, input, log } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",
    setup() {
        input.bind("toggle-panel", "F8");
        input.on("toggle-panel", "press", () => {
            log("toggled");
            return true; // claim the key for this frame
        });
    },
    teardown() {
        input.clear(); // removes only this plugin's entries
    }
});
```

## Request/reply across processes

```ts
import { definePlugin, game, Rpc } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",

    setup() {
        Rpc.channel("my_mod.shop").handle<{ amount: number }, { ok: boolean }>("buy", data => {
            if (!game().isServer() || data.amount <= 0) return { ok: false };
            return { ok: true }; // must return synchronously
        });
    },

    onServerTick(ctx) {
        const peer = Rpc.serverPeer();
        if (!peer || !Rpc.available() || ctx.state.requestStarted) return;
        ctx.state.requestStarted = true;

        void Rpc.channel("my_mod.shop")
            .request<{ amount: number }, { ok: boolean }>(peer, "buy", { amount: 5 }, 5000)
            .then(reply => {
                if (!reply.ok) ctx.host.log("warn", "purchase rejected");
            })
            .catch(error => ctx.host.log("warn", String(error)));
    }
});
```

A timeout rejects the promise without rolling back remote work, and joining peers may not have registered handlers yet (add a readiness handshake if join-time delivery matters). Real responders must authorize `meta.sender` and validate payloads before changing state.

## Config-driven behaviour

```ini
# ValheimJS/config/greeter/config.ini
enabled=true
welcome=Welcome!
```

```ts
import { context, definePlugin, log } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",
    onPlayerJoin(ctx, player) {
        if (context().host.config("enabled") !== "true") return;
        log(`${context().host.config("welcome") ?? "Welcome"} ${player.name}`);
    }
});
```

Reading `config()` inside handlers ensures live edits to `config.ini` take effect on the next call without reloading the plugin.

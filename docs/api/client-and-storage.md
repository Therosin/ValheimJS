---
title: Client UI, Input & Storage
description: API reference for ui, input, fs, assets, and db/database namespaces.
---

# Client UI, Input & Storage

## `ui`

::: warning Client-only API
`ui` is available only on the `client` process branch (including player hosts).
:::

```ts
ui.define(yaml, { source?, imports? }): string
ui.open(document, { mount?, modal?, get?, set?, onEvent? }): string
ui.close(panel): void
ui.invalidate(panel): void
```

Compiles and mounts declarative YAML panels with one root `panel`, optional reusable `components`, symbolic `{ bind: "key" }` bindings resolved via `get`/`set`, `{ local: key }` state, and `onEvent` callbacks. See [Declarative UI](/guide/ui) for panel kinds, focus suppression, and limits.

## `input`

::: warning Client-only API
`input` is available only on the `client` process branch. Action names are scoped per plugin so different plugins can bind the same action names without colliding.
:::

```ts
input.bind(action: string, key: string): void        // "F5", "LeftShift", ...
input.unbind(action: string): void
input.on(action, "press" | "hold" | "release", handler): void
input.off(action, phase): void
input.state(action): KeyState | null
input.rawState(key): KeyState | null
input.handledAny(): boolean
input.clear(): void
```

```ts
interface KeyState {
    isPressed: boolean;
    wasPressedThisFrame: boolean;
    wasReleasedThisFrame: boolean;
}
```

Return `true` from a handler to claim the key for the frame and mask matching `ZInput` button reads. Callbacks skip and `Player.TakeInput` is suppressed while a declarative UI text field is focused. All bindings clean up automatically on reload/unload. See [Keyboard Input](/guide/keyboard).

## `fs`

Every path resolves strictly inside `ValheimJS/data/<your-plugin>/`; path traversal outside the sandbox throws:

```ts
fs.root(): string
fs.exists(path: string): boolean
fs.read(path: string): string | null          // null when missing
fs.write(path: string, content: string): void // creates parent folders
fs.append(path: string, content: string): void
fs.list(path: string): string[]               // names, not full paths
fs.mkdir(path: string): void
fs.delete(path: string): void                 // file, or folder recursively
fs.join(a: string, b: string): string
```

## `assets`

Read-only access to static files shipped inside your plugin folder (next to `shared.js`, such as `assets/` and `behaviours/`). Escaping the plugin folder throws:

```ts
assets.root(): string
assets.exists(path: string): boolean
assets.read(path: string): string | null // raw text; null when missing
assets.yaml(path: string): unknown       // parsed YAML object/array
assets.toml(path: string): unknown       // parsed TOML object
assets.list(path: string): string[]
```

SDK synchronous helpers:

```ts
import { importText, importToml, importYaml } from "@valheimjs/sdk";

const treeText = importText("behaviours/wander.yaml");                     // raw text (e.g. ai.compile)
const config = importYaml<{ enabled: boolean }>("config/defaults.yaml");   // parsed YAML
const toml = importToml<{ owner: { name: string } }>("config/defaults.toml"); // parsed TOML
const notes = importText("notes.txt");
```

Missing files throw. `build.ts` copies `assets/` and `behaviours/` automatically when bundling repository plugins.

## `db`

Per-plugin atomic document database stored at `ValheimJS/data/<plugin>/db/<collection>/<id>.json`. The `database()` SDK facade wraps the low-level `db` binding:

```ts
const quests = database().use<Quest>("quests");

quests.save({ id: "intro", title: "Wake up", done: false });
quests.insert({ id: "hv", title: "Hugin visits", done: false }); // throws if id exists
quests.get("intro");
quests.has("intro");
quests.update("intro", { done: true });
quests.upsert(id, () => ({ ...init }), doc => ({ visits: doc.visits + 1 }));
quests.all();
quests.keys();
quests.count();
quests.find(quest => !quest.done);                               // predicate runs in JS
quests.first(quest => quest.done);
quests.updateWhere(quest => !quest.done, () => ({ done: true }));
quests.remove("intro");
quests.clear();
```

### Rules & key constraints

| Rule | Why |
|---|---|
| Every document requires `id: string \| number` | String form must satisfy key naming rules below |
| Use stable ids (`account.id`, SteamID64, lowercase slug) | Object references and timestamps break lookups |
| `all()` / `find()` read the full collection | Avoid inside `onServerTick` |
| `save()` writes atomically per document | Durable immediately; batch rather than writing every tick |
| Data is per plugin, per machine | Write authoritative state on the server |

- `find` and `updateWhere` iterate in the host while running predicates/patches in JS; patches return the fields to merge (`updateWhere` merges in the facade).
- Collection names and document ids must be `1–80` characters using only lowercase ASCII letters, digits, and hyphens (`-`), excluding Windows device names (`con`, `com1`, etc.). Legacy files with unsupported keys are not auto-migrated; see [Storage boundaries and known limits](/runtime/#storage-boundaries-and-known-limits).

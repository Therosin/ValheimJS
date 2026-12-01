---
title: Publishing
description: Package, document, version, and safely distribute a ValheimJS plugin to server owners and players.
---

# Publishing

A ValheimJS plugin distributes as a portable folder for compatible hosts. Package the built entries and `apiVersion` you tested, and document clearly which process sides require them; live authority still governs which operations succeed.

## 1. Package it

For plugins developed inside the ValheimJS monorepo under `scripting/plugins/`:

```bash
cd scripting
bun run typecheck
bun run build.ts myplugin
```

For standalone plugin projects using `@valheimjs/sdk`, bundle each entry with Bun (or an equivalent ESM bundler) as described in [Getting Started](/guide/getting-started).

Ship the built folder (`scripting/dist/myplugin/` or your `dist/` folder) with `manifest.ini` and its built entries. Keep the folder name identical to `name=` in `manifest.ini` (`build.ts` rejects mismatches, and `data/` / `config/` namespaces derive from that name):

```text
myplugin/
  manifest.ini
  shared.js       # optional
  shared.js.map   # keep next to the bundle for TS stack traces
  server.js       # optional
  server.js.map
  client.js       # optional
  client.js.map
```

Users install the folder into `<game root>/ValheimJS/plugins/myplugin/`. Keep `.js.map` files alongside the bundles so host error logs map back to original TypeScript lines.

## 2. Ship a config template

Include a sample `config.ini` beside your release and instruct users to copy it to `ValheimJS/config/myplugin/config.ini`:

```ini
# myplugin settings — every value is a string
enabled=true
welcome=Welcome to the server!
announce_interval=300
```

Read config keys with `ctx.host.config(...)` and always supply safe defaults so a missing file cannot crash `setup`:

```ts
const interval = Number(ctx.host.config("announce_interval") ?? "300");
```

## 3. Tell users what you need

In your plugin README, state clearly:

- Target `apiVersion` (`1`)
- Any `depends` entries and where to obtain them
- Which entries belong on dedicated servers, clients, or player hosts, and whether peers must also install the plugin
- All `!` command names, aliases, contextual `!help` usage, and required roles/permissions
- Any `AccountService` metadata you publish and `exports` other plugins can call
- Supported `config.ini` keys and defaults
- What files or collections the plugin writes under `ValheimJS/data/<name>/`
- Whether enabling the plugin on an existing world is safe

## 4. Versioning

Follow semantic versioning for `manifest.ini` (and keep `definePlugin({ version })` in sync — `depends` checks use the manifest):

- **patch** — bug fix with no user-facing config or API changes
- **minor** — additive commands, config keys, or `exports`
- **major** — breaking changes to commands, config keys, or `exports`

## 5. Safety checklist

- Handlers execute on the owning process's main thread: document heavy work and gate authority explicitly.
- RPC notifications have no delivery guarantee — do not rely on them for flows requiring acknowledgement.
- Never store credentials or secrets inside `ValheimJS/data/` (plain text files next to world saves).
- Key persistent per-player records by `AccountService` account id, never by character name or session `uid`.
- If a feature depends on an API ValheimJS does not yet expose (stamina/skills writes, damage veto, custom content), state the gap explicitly instead of shipping fragile workarounds.

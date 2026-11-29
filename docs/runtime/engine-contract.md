---
title: Engine Contract
description: The standing C# architecture contract every binding, native service, and game facade type must follow.
---

# Engine Contract

This is the standing contract for ValheimJS runtime development. New bindings, game facades, and refactors must follow it; existing ones are migrated when touched. Internal C# shapes may evolve freely — only the public JS surface documented in the [API Reference](/api/) is stabilized.

## Core layers

| Layer | File | Rule |
|---|---|---|
| Native values | `src/Scripting/Binding/JsPayload.cs` | Return structured data as `JsValue` with `ReturnKind.Native`; never build JSON strings for API responses. `JsPayload` constructs plain JS objects/arrays so no CLR type leaks into script. |
| Cadence | `src/Scripting/Binding/Ticker.cs` | Bindings never own a `Stopwatch`. Use `Ticker.Due()` (interval) or `Ticker.Sample()` (elapsed ms). |
| Scoped registries | `src/Scripting/Binding/ScopedBindings.cs` | Bindings with per-plugin registrations derive from `ScopedBindings<TKey, TValue>` and override `OnRelease` for cleanup. Never duplicate `Dictionary<string, Dictionary<...>>` release walks. |
| Callbacks & context | `src/Scripting/Binding/JsCallback.cs`, `JsContextScope.cs` | Single save/restore for `__vjs_context`. Always use `JsCallback.Invoke` / `InvokeOn`; no private context helpers or per-binding try/catch reformatting. |
| Native classes | `src/Scripting/Types/` | Game-facing classes are registered once (`RegisterType<T>()` / `Define<T>(name)`), yielding a real `Constructor` + prototype + per-plugin instance cache. |
| Declarations | `src/Scripting/Binding/JsBindingDeclarations.cs` | TypeScript signatures generate from binding metadata. `Returns` is mandatory for `ReturnKind.Native` so TS types cannot drift. |

## Game facade types

- A C# class represents the game entity (`ValheimJS.BaseNPC`, `ValheimJS.Player`, `ValheimJS.Container`); the JS class name is declared explicitly via `[JsType("ValheimBaseNPC")]` or `Define<T>("ValheimNPC")`.
- Expose only user-facing, long-lived, owner-checked members; mark internal members `[JsIgnore]`.
- Reflection runs once at registration; members compile to `ClrFunction` descriptors.
- Resolve the calling plugin per call from `__vjs_context`; **never** capture a plugin name on a facade instance.
- One native handle per game entity, one JS instance per plugin, identity stable for that plugin.
- Constructors accept an opaque native handle and validate existence/ownership. Plugin subclasses (`class Settler extends ValheimBaseNPC`) call `super(handle)`; the host constructs them via `Engine.Construct(subclass, [handle])`.
- Classes are engine-global; unloading a plugin drops only that plugin's instance cache. Never rely on GC for native resource cleanup.

## Binding checklist

1. Structured return? Use `ReturnKind.Native` + `JsPayload` + `Returns`.
2. Per-plugin registrations? Derive from `ScopedBindings<...>`.
3. Periodic cadence? Use `Ticker`.
4. JS callbacks? Use `JsCallback` (and `InvokeOn` when `this` matters).
5. Engine-global game type? Register in `Install(JsTypeRegistry)` and resolve instances via `JsTypeRegistry.Instance`; owner-check all projections.
6. Tests & declarations: Add or extend the matching `harness/` probe and verify `task declarations` regenerates cleanly with zero drift (`task declarations:check`).

## Migration status

- **Core infrastructure implemented:** `JsPayload`, `Ticker`, `JsContextScope`, `ScopedBindings`, `JsCallback.InvokeOn`, `JsTypeRegistry` (`[JsType]`, `[JsName]`, `[JsIgnore]`, `[JsNullable]`), `ReturnKind.Native`, and wiring across `JsBindingContext` / `JsRuntime` / `JsBindings.Install`.
- **Migrated & active:** `game`, `world` proximity queries, `signals`, `players` (`ValheimPlayer`), `npc` (`ValheimBaseNPC`, perception store `npc.sensed`, durable memory, intent lifecycle, inventory, vanilla container UI), `ai` (YAML bridge with `ctx.state.senses` injection), `planning` (native plan, planner, and utility hosts + behaviour goals), and cooking/fireplace interaction adapters.
- **Next:** NPC dormancy records and broader player-owned inventory APIs. See [API Roadmap](/runtime/roadmap) and [NPCs & AI](/npc/).

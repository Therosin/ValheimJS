---
title: Keyboard Input
description: Bind client-side keyboard actions, handle press/hold/release phases, and claim keys cleanly against ZInput.
---

# Keyboard Input

`input` maps named actions to keyboard keys and optional `press`, `hold`, and `release` callbacks. All binding state is host-owned and scoped per plugin.

::: warning Client-only API
Keyboard bindings require the `UseInput` build group and are **only installed on the client branch** (not on a dedicated server). There is no mouse API yet.
:::

## Basic usage

```ts
import { definePlugin, input, log } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",

    setup() {
        input.bind("togglePanel", "F8");
        input.on("togglePanel", "press", () => {
            log("toggle");
            return true; // claim this key for the current frame
        });
    },

    teardown() {
        input.clear(); // removes only this plugin's bindings and callbacks
    }
});
```

## Semantics & `ZInput` masking

- Each action supports at most one callback per phase (`"press"`, `"hold"`, `"release"`); remove one with `input.off(action, phase)`.
- `hold` callbacks fire every frame while the key remains held.
- Calling `input.bind(action, newKey)` updates the key for that action.
- `input.state(action)` binds a raw key name on first lookup if not yet bound; `input.rawState(key)` reads state without registering an action. State returns `null` when the key or keyboard is unavailable.
- Returning `true` from a handler sets `input.handledAny()` for that frame and masks Valheim's named `ZInput` button reads whose resolved keyboard control matches the claimed key (unrelated controls and alternative gamepad/mouse bindings are untouched).
- While a [Declarative UI](/guide/ui) text field is focused, keyboard callbacks are skipped and `Player.TakeInput` is suppressed. Direct low-level key reads or external UI mods are not suppressed — check context in your handlers where needed.
- All bindings and callbacks are scoped per plugin and automatically removed on plugin unload or reload.

## Native C# access

C# modules on the client can call `ValheimJS.Input.KeyboardManager` directly. Avoid `Clear()` outside global shutdown, as it removes every native and script binding across the process.

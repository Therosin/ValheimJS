---
title: Declarative UI
description: Build client-side YAML panels, reusable components, imports, data bindings, and input-safe events.
---

# Declarative UI

ValheimJS owns the UI runtime. Plugins declare YAML panels; the host compiles and renders them with ValheimJS's flat dark theme, native layout engine, and input handling. Each document contains **one root `panel`** and optional reusable **`components`**.

::: warning Client-only API
`ui` is installed only on the **`client`** process branch (including player hosts). It is not available on a dedicated server — place UI code in `client/main.ts` or guard with `clientOnly` / `clientHandler`.
:::

## Define and open a panel

```ts
import { ui } from "@valheimjs/sdk";

const document = ui.define(`
imports:
  widgets: ./widgets.yaml

components:
  field:
    type: row
    children:
      - type: text
        props: { text: { param: label } }
      - slot: control

panel:
  type: window
  props: { title: Player Settings, width: 720, height: 520 }
  children:
    - type: section
      props: { title: General, description: Profile and UI options }
      children:
        - use: field
          args: { label: Name }
          slots:
            control:
              - type: input
                props: { value: { bind: "player.name" } }
`);

const panel = ui.open(document, {
    mount: "window",             // "overlay" | "window" | "popup"
    modal: true,
    get: key => values[key],
    set: (key, value) => { values[key] = value; },
    onEvent: (path, event, value) => { /* press, change, close, ... */ }
});

ui.invalidate(panel);            // refresh bound values on next tick
ui.close(panel);
```

## Imports

```yaml
imports:
  widgets: ./widgets.yaml
```

Pass imported documents in memory via `ui.define(yaml, { source?, imports: { widgets: widgetsYaml } })` (`source` is shown in compiler diagnostics). Imports are recursive; missing or circular imports fail at compile time.

An imported document contributes its `components`; if it also defines a root `panel`, that panel is exposed as a component under the import alias. Component names are scoped per plugin and collisions fail compilation.

## Value syntax

| Syntax | Meaning |
|---|---|
| literal | `"text"`, `42`, `true`, YAML lists and maps |
| `{ param: name }` | Component argument supplied by `args` |
| `{ bind: "key" }` | Host-resolved value backed by `get` / `set` on the open panel |
| `{ local: key }` | State scoped to the expanded component/panel instance |
| `slot: name` / `slots:` | Named content insertion point |

Bindings are symbolic (the compiler never evaluates them), so a `text` node and an `input` node can bind to the same key. `get` is polled on host tick (or immediately after `ui.invalidate`), and `set` is called when controls commit. Focused `input` fields are never overwritten by `get` while typing; they commit on end-edit/submit.

## Panel types

Supported host-owned panel kinds:

`window`, `panel`, `row`, `column`, `grid`, `scroll`, `spacer`, `divider`, `text`, `image`, `icon`, `button`, `input`, `toggle`, `slider`, `select`, `tabs`, `tab`, `section`, `setting-row`, `list-row`, `footer`.

- **`window`:** `title`, `subtitle`, `icon`, close/collapse controls, drag, fixed `width`/`height`, and `anchor`.
- **`row` / `column`:** horizontal/vertical layout with `gap`, `padding`, `align`, `width`, `height`, `grow`.
- **`text`:** `text`, `size` (`sm`, `md`, `lg`, `title`, `section`), `tone`, `bold`, `align`.
- **`button`:** `label`, `variant` (`primary`, `secondary`, `ghost`, `danger`), `onPress` event name.
- **`input`:** `value`, `placeholder`, `change`/`submit` events.
- **`toggle`:** `value`, `label`.
- **`slider`:** `value`, `min`, `max`, `whole`, `format`.
- **`select`:** `value`, `options` (string list).
- **`tabs`:** children are `tab` panels; `active` can use `{ local: ... }` or `{ bind: ... }`.
- **`section` / `setting-row` / `list-row` / `footer`:** flat settings layout components matching the host theme.

## Input and focus

- `modal: true` suppresses `Player.TakeInput` and `PlayerController.TakeInput` while the panel is open.
- Focusing any text `input` field blocks player movement/combat input and skips `input.*` keyboard callbacks until focus leaves the field.
- Holding **`Alt`** while any panel is open releases the mouse cursor so players can click non-modal panels; releasing `Alt` recaptures the cursor.
- Closing a panel, unloading a plugin, or reloading the host destroys all panel instances and cleans up the canvas.

## Local state

```yaml
components:
  section:
    type: panel
    state: { open: false }
    children:
      - type: button
        props: { label: Toggle, onPress: toggle }
```

`{ local: open }` resolves from the nearest expanded panel or component scope, keeping independent state per component instance. Window collapse, dragging, and tab selection are owned by the host; observe events only when you need to persist them.

## Validation and limits

- Exactly **1** root `panel` per document.
- Unknown panel types/props, missing parameters/slots, and cyclic component expansions fail at compile time.
- Component names are per plugin; imported aliases cannot collide.
- Maximum **2 048** nodes, depth **32**, **128** components per document, and **512 KiB** YAML size.
- No expressions or inline scripts in YAML — all logic stays in TypeScript callbacks.

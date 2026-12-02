---
layout: home
title: ValheimJS
description: Server and client TypeScript scripting for Valheim executed in-process by Jint inside BepInEx 5.

hero:
  name: ValheimJS
  text: TypeScript Scripting for Valheim
  tagline: Build server-authoritative mods, scripted NPCs, declarative UI, and private chat commands in TypeScript — bundled with Bun and executed in-process by Jint inside BepInEx 5.
  image:
    src: /logo.svg
    alt: ValheimJS
  actions:
    - theme: brand
      text: Get Started
      link: /guide/getting-started
    - theme: alt
      text: API Reference
      link: /api/
    - theme: alt
      text: NPCs & AI
      link: /npc/

features:
  - title: Process-Aware Branches
    details: Split plugins cleanly across shared, dedicated-server, and client entries with live authority checks and shared context state.
    link: /guide/process-branches
    linkText: Explore branches
  - title: Scripted NPCs & AI
    details: Spawn server-authoritative NPCs with native perception stores, durable ZDO memory, YAML behaviour trees, and utility planning.
    link: /npc/
    linkText: Build NPCs
  - title: Declarative YAML UI
    details: Author client-side windows, inputs, tabs, and reusable components in YAML with host-owned layout and focus suppression.
    link: /guide/ui
    linkText: Design UI
  - title: Private Chat Commands
    details: Register `!` commands with async validation, contextual `!help`, role/permission gates, and private replies.
    link: /guide/chat-commands
    linkText: Register commands
  - title: Authority-Side Player Mutations
    details: Heal, teleport, apply status effects, and drop items — server-authoritative relays of vanilla owner-executed RPCs. Reading and granting inventory needs ValheimJS on the player's client; drop-based grants work for vanilla clients too.
    link: /runtime/contracts
    linkText: Read the contracts
  - title: Networking & Binary Sync
    details: Multiplex JSON RPC channels and request/reply calls over Valheim's routed RPC, or emit compact binary frames.
    link: /guide/networking
    linkText: Send messages
  - title: Generated TypeScript SDK
    details: Signatures in @valheimjs/sdk are generated directly from C# [JsBinder] metadata so editor types match the running host.
    link: /api/
    linkText: Browse API
---

## At a glance

ValheimJS plugins are standalone TypeScript bundles built with Bun (or any compatible ESM bundler) and loaded inside BepInEx 5 by the Jint JavaScript engine. The C# host owns the authoritative API (`JS API v1`), per-plugin data sandboxes, timers, and lifecycle isolation.

```ts
import { authorityHandler, definePlugin, log, world } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",

    setup(ctx) {
        log(`Plugin ready; data directory: ${ctx.paths.data}`);
    },

    onServerTick: authorityHandler((ctx, snapshot) => {
        if (ctx.state.day === snapshot.day) return;
        ctx.state.day = snapshot.day;
        log(`Day ${snapshot.day} begins (${world().zdoCount()} world objects)`);
    })
});
```

## Documentation map

| Section | Focus | Start here |
|---|---|---|
| **Guide** | Setup, plugin lifecycle, commands, accounts, networking, UI, web/LLM, troubleshooting | [Introduction](/guide/) |
| **NPCs & AI** | Perception store, movement & affordances, crafting, YAML behaviour trees, utility planning | [Overview & Spawning](/npc/) |
| **API Reference** | Every namespace, method signature, host helper, and SDK utility in JS API v1 | [Overview & Helpers](/api/) |
| **Runtime** | C# service ownership, execution boundaries, engine contract, Harmony hook map, roadmap | [Ownership & Limits](/runtime/) |

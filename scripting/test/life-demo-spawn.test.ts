import { afterEach, expect, test } from "bun:test";
import lifeDemo from "../testing/life-demo/shared/main";

afterEach(() => { delete (globalThis as { __vjs_context?: unknown }).__vjs_context; });

test("claimed or reconfigured homes never replace existing villagers or discard duplicates", () => {
    const villagers = [
        { id: "bob", name: "Bob", inventory: ["Club"] },
        { id: "astrid", name: "Astrid", inventory: ["AxeStone"], home: { x: 317, y: 80, z: -429 } },
        { id: "extra", name: "Astrid", inventory: ["Wood"] },
        { id: "other", name: "Other", inventory: ["Stone"] }
    ];
    const before = JSON.stringify(villagers);
    const spawned: unknown[] = [];
    const despawned: unknown[] = [];
    let configured = "298,80,-435";
    const ctx = {
        state: { spawnAt: 1 },
        host: {
            config: (key: string) => key === "home" ? configured : null,
            log: () => {},
            api: {
                game: { isServer: () => true },
                players: { online: () => [{ x: 298, y: 80, z: -435 }] },
                npc: {
                    available: () => true,
                    handles: () => villagers,
                    spawn: (...args: unknown[]) => { spawned.push(args); return null; },
                    despawn: (value: unknown) => { despawned.push(value); return true; },
                    memory: () => { throw new Error("spawn checks must not inspect mutable homes"); },
                    perception: () => { throw new Error("spawn checks must not inspect mutable homes"); }
                }
            }
        }
    };
    (globalThis as { __vjs_context?: unknown }).__vjs_context = ctx;
    const handler = (lifeDemo as unknown as { value: { onServerTick(ctx: unknown): void } }).value.onServerTick;
    handler(ctx);
    configured = "1000,80,1000";
    handler(ctx);
    expect(spawned).toEqual([]);
    expect(despawned).toEqual([]);
    expect(JSON.stringify(villagers)).toBe(before);
});

test("spawn fills only missing named villagers even when other handles exist", () => {
    const villagers = [
        { id: "bob", name: "Bob" },
        { id: "duplicate", name: "Bob" },
        { id: "other", name: "Other" }
    ];
    const spawned: unknown[][] = [];
    const despawned: unknown[] = [];
    const ctx = {
        state: { spawnAt: 1, spawned: false },
        host: {
            config: (key: string) => key === "home" ? "298,80,-435" : null,
            log: () => {},
            api: {
                game: { isServer: () => true },
                players: { online: () => [{ x: 298, y: 80, z: -435 }] },
                npc: {
                    available: () => true,
                    handles: () => villagers,
                    spawn: (...args: unknown[]) => { spawned.push(args); return { id: "astrid", name: "Astrid" }; },
                    despawn: (value: unknown) => { despawned.push(value); return true; }
                }
            }
        }
    };
    (globalThis as { __vjs_context?: unknown }).__vjs_context = ctx;
    const handler = (lifeDemo as unknown as { value: { onServerTick(ctx: unknown): void } }).value.onServerTick;
    handler(ctx);
    expect(spawned).toEqual([["villager", 300, 80, -435, "Astrid"]]);
    expect(despawned).toEqual([]);
    expect(ctx.state.spawned).toBe(true);
});

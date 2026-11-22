import { expect, test } from "bun:test";
import { canTrySpawn, spawnFailed, spawnSucceeded } from "../testing/life-demo/lib/spawn-retry";

test("spawn retries pause without players, back off when an area is unavailable, and resume", () => {
    const state: Record<string, unknown> = {};
    expect(canTrySpawn(state, 1000, false)).toBe(false);
    expect(canTrySpawn(state, 2000, true)).toBe(true);
    let now = 2000;
    for (const delay of [5000, 10000, 20000, 40000, 60000, 60000]) {
        spawnFailed(state, now);
        expect(canTrySpawn(state, now + delay - 1, true)).toBe(false);
        now += delay;
        expect(canTrySpawn(state, now, true)).toBe(true);
    }
    spawnFailed(state, now);
    expect(canTrySpawn(state, now + 1, false)).toBe(false);
    expect(canTrySpawn(state, now + 2, true)).toBe(true);
    spawnFailed(state, now + 2);
    expect(state.spawnRetryAt).toBe(now + 5002);
    spawnSucceeded(state);
    expect(canTrySpawn(state, now + 3, true)).toBe(true);
});

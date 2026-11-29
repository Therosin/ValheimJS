import { afterEach, describe, expect, test } from "bun:test";
import { board } from "../sdk/board";

const calls: Array<[string, ...unknown[]]> = [];

function installContext(): void {
    const boardApi = {
        get: (_key: string, _channel: string | null) => null,
        set: (_key: string, _value: unknown, channel: string | null) => {
            calls.push(["set", channel]);
        },
        has: (_key: string, _channel: string | null) => false,
        snapshot: (_channel: string | null) => ({}),
        emit: (_name: string, _data: unknown, channel: string | null) => {
            calls.push(["emit", channel]);
        },
        onChange: (_key: string, _handler: unknown, channel: string | null) => {
            calls.push(["change", channel]);
            return 1;
        },
        onSignal: (_name: string, _handler: unknown, channel: string | null) => {
            calls.push(["signal", channel]);
            return 2;
        },
        use: (_handler: unknown, channel: string | null, interceptor: boolean) => {
            calls.push(["use", channel, interceptor]);
            return 3;
        },
        drop: (channel: string | null) => {
            calls.push(["drop", channel]);
            return true;
        },
        off: (id: number) => {
            calls.push(["off", id]);
            return true;
        }
    };

    Object.defineProperty(globalThis, "__vjs_context", {
        value: { host: { api: { board: boardApi } } },
        configurable: true
    });
}

afterEach(() => {
    Reflect.deleteProperty(globalThis, "__vjs_context");
    calls.length = 0;
});

describe("board scope SDK", () => {
    test("encodes local, shared and membership lifetimes", () => {
        installContext();

        const local = board.local("npc:1");
        const shared = board.shared("village:oak");
        const membership = board.join("village:oak");

        local.set("activity", "wander");
        shared.emit("alarm", true);
        expect(calls).toContainEqual(["set", "@local/npc:1"]);
        expect(calls).toContainEqual(["emit", "@shared/village:oak"]);

        membership.onChange("", () => {});
        membership.onSignal("alarm", () => {});
        expect(calls).toContainEqual(["change", "@shared/village:oak"]);
        expect(calls).toContainEqual(["signal", "@shared/village:oak"]);
        membership.dispose();
        expect(calls.filter(call => call[0] === "off")).toEqual([
            ["off", 1],
            ["off", 2]
        ]);

        const intercept = local.intercept(() => {});
        intercept.dispose();
        expect(calls).toContainEqual(["use", "@local/npc:1", true]);
        expect(calls).toContainEqual(["off", 3]);

        expect(local.release()).toBe(true);
        expect(calls).toContainEqual(["drop", "@local/npc:1"]);
        expect(shared.release()).toBe(false);
    });

    test("disposed membership throws before registering and individual dispose prunes tracked handles", () => {
        installContext();

        const membership = board.join("village:oak");
        const sub = membership.onChange("x", () => {});
        sub.dispose();
        expect(sub.closed).toBe(true);

        membership.dispose();
        // Individually disposed subscription was pruned, so membership.dispose() did not call off() again.
        expect(calls.filter(call => call[0] === "off")).toEqual([["off", 1]]);

        const beforeCount = calls.length;
        expect(() => membership.onChange("a", () => {})).toThrow("disposed");
        expect(() => membership.onSignal("a", () => {})).toThrow("disposed");
        expect(() => membership.use(() => {})).toThrow("disposed");
        expect(() => membership.intercept(() => {})).toThrow("disposed");
        expect(calls.length).toBe(beforeCount);
    });
});

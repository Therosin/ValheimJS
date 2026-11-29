import { afterEach, describe, expect, test } from "bun:test";
import { board } from "../sdk";

const calls: Array<[string, ...unknown[]]> = [];

function installContext(): void {
    const boardApi = {
        get: (key: string, channel: string | null) => {
            calls.push(["get", key, channel]);
            return key === "muted" ? false : null;
        },
        set: (_key: string, _value: unknown, channel: string | null) => {
            calls.push(["set", channel]);
        },
        has: (key: string, channel: string | null) => {
            calls.push(["has", key, channel]);
            return key === "muted";
        },
        snapshot: (channel: string | null) => {
            calls.push(["snapshot", channel]);
            return { muted: false };
        },
        emit: (_name: string, data: unknown, channel: string | null) => {
            calls.push(["emit", channel, data]);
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
        expect(calls).toContainEqual(["emit", "@shared/village:oak", true]);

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
        expect(() => membership.get("x")).toThrow("disposed");
        expect(() => membership.has("x")).toThrow("disposed");
        expect(() => membership.set("x", 1)).toThrow("disposed");
        expect(() => membership.emit("alarm")).toThrow("disposed");
        expect(calls.length).toBe(beforeCount);
    });

    test("normalizes scope names without crossing local and shared roots", () => {
        installContext();
        const localRoot = board.local("   ");
        const sharedRoot = board.shared();

        expect(localRoot.name).toBeNull();
        expect(localRoot.get("missing")).toBeNull();
        expect(sharedRoot.get<boolean>("muted")).toBe(false);
        expect(board.local("  oak ").has("muted")).toBe(true);
        expect(board.shared(" oak  ").snapshot()).toEqual({ muted: false });
        expect(board.get("muted")).toBe(false);
        expect(localRoot.release()).toBe(false);
        expect(sharedRoot.release()).toBe(false);
        expect(() => board.join("  ")).toThrow("named scope");
        expect(calls).toEqual([
            ["get", "missing", "@local"],
            ["get", "muted", "@shared"],
            ["has", "muted", "@local/oak"],
            ["snapshot", "@shared/oak"],
            ["get", "muted", null]
        ]);
    });

    test("shared membership owns middleware and preserves signal payloads", () => {
        installContext();
        const membership = board.join(" oak ");
        const observer = membership.use(() => {});

        expect(membership.name).toBe("oak");
        expect(membership.get("muted")).toBe(false);
        expect(membership.has("muted")).toBe(true);
        membership.emit("alarm", 0);
        membership.emit("clear");
        membership.unregister();
        observer.unregister();
        membership.dispose();

        expect(observer.closed).toBe(true);
        expect(calls).toEqual([
            ["use", "@shared/oak", false],
            ["get", "muted", "@shared/oak"],
            ["has", "muted", "@shared/oak"],
            ["emit", "@shared/oak", 0],
            ["emit", "@shared/oak", null],
            ["off", 3]
        ]);
    });
});

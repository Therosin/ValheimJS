import { afterEach, expect, test } from "bun:test";
import { web } from "../sdk/web";

afterEach(() => { (globalThis as { __vjs_context?: unknown }).__vjs_context = undefined; });

test("request handles register locally, pass call overrides and resolve independently", async () => {
    const calls: unknown[] = [];
    const listeners = new Map<number, (...args: unknown[]) => void>();
    const callbacks: Array<(error: string | null, response: string | null) => void> = [];
    const api = {
        create: (url: string, defaults: string) => { calls.push(["create", url, JSON.parse(defaults)]); return 7; },
        on: (handle: number, event: string, callback: (...args: unknown[]) => void) => { calls.push(["on", handle, event]); listeners.set(1, callback); return 1; },
        off: (handle: number, id: number) => { calls.push(["off", handle, id]); listeners.delete(id); },
        send: (handle: number, method: string, path: string, body: string, hasBody: boolean, options: string, callback: (error: string | null, response: string | null) => void) => {
            calls.push(["send", handle, method, path, body, hasBody, JSON.parse(options)]); callbacks.push(callback); return callbacks.length;
        },
        cancel: (_handle: number, id: number) => id === 2,
        close: (handle: number) => calls.push(["close", handle])
    };
    (globalThis as { __vjs_context?: unknown }).__vjs_context = { name: "test", host: { api: { web: api } } };
    const request = web.createRequest("https://api.example.com/messages", { headers: { "Content-Type": "application/json" } });
    const chunks: unknown[] = [];
    const off = request.on("data", (chunk, meta) => chunks.push([chunk, meta.requestId]));
    expect(calls).toEqual([["create", "https://api.example.com/messages", { headers: { "Content-Type": "application/json" } }], ["on", 7, "data"]]);
    const first = request.post("?x=1", "hello", { headers: { "X-Test": "yes" } });
    const second = request.get("/status", { stream: false });
    expect(first.id).toBe(1);
    expect(second.cancel()).toBe(true);
    listeners.get(1)!("abc", { requestId: first.id });
    expect(chunks).toEqual([["abc", 1]]);
    callbacks[1]("cancelled", null);
    callbacks[0](null, '{"status":200,"ok":true,"body":"","headers":{},"requestId":1}');
    await expect(second).rejects.toThrow("cancelled");
    expect((await first).requestId).toBe(1);
    expect(calls[2]).toEqual(["send", 7, "POST", "?x=1", "hello", true, { headers: { "X-Test": "yes" } }]);
    off();
    request.close();
    expect(calls.slice(-2)).toEqual([["off", 7, 1], ["close", 7]]);
});

import { context } from "./runtime";

/** Defaults on a handle, or overrides for an individual call. */
export interface WebRequestOptions {
    headers?: Record<string, string>;
    timeoutMs?: number;
    /** Stream response text rather than buffering it. Defaults to true when a data listener is registered. */
    stream?: boolean;
    /** Maximum raw response bytes in streaming mode; omitted means no total byte limit. */
    maxStreamedBytes?: number;
}

export interface WebResponse {
    status: number;
    ok: boolean;
    body: string;
    headers: Record<string, string>;
    requestId: number;
}
export interface WebEventMeta { requestId: number }
export type WebOperation = Promise<WebResponse> & { readonly id: number; cancel(): boolean };
export type WebDataHandler = (chunk: string, meta: WebEventMeta) => void;
export type WebCompleteHandler = (response: WebResponse, meta: WebEventMeta) => void;
export type WebHeadersHandler = (response: WebResponse, meta: WebEventMeta) => void;
export type WebErrorHandler = (message: string, meta: WebEventMeta) => void;

/** A reusable plugin-owned endpoint; creating it and adding listeners make no network request. */
export class WebRequest {
    private readonly api = context().host.api.web;
    private readonly handle: number;

    constructor(baseUrl: string, defaults: WebRequestOptions = {}) {
        this.handle = this.api.create(baseUrl, JSON.stringify(defaults));
    }

    on(event: "data", listener: WebDataHandler): () => void;
    on(event: "headers", listener: WebHeadersHandler): () => void;
    on(event: "complete", listener: WebCompleteHandler): () => void;
    on(event: "error", listener: WebErrorHandler): () => void;
    on(event: "headers" | "data" | "complete" | "error", listener: WebDataHandler | WebHeadersHandler | WebCompleteHandler | WebErrorHandler): () => void {
        const id = this.api.on(this.handle, event, (value, metadata) => {
            (listener as (value: never, metadata: WebEventMeta) => void)(value as never, metadata as WebEventMeta);
        });
        return () => this.api.off(this.handle, id);
    }

    get(path = "", options: WebRequestOptions = {}): WebOperation { return this.send("GET", path, undefined, options); }
    head(path = "", options: WebRequestOptions = {}): WebOperation { return this.send("HEAD", path, undefined, options); }
    post(path = "", body?: string, options: WebRequestOptions = {}): WebOperation { return this.send("POST", path, body, options); }
    put(path = "", body?: string, options: WebRequestOptions = {}): WebOperation { return this.send("PUT", path, body, options); }
    patch(path = "", body?: string, options: WebRequestOptions = {}): WebOperation { return this.send("PATCH", path, body, options); }
    delete(path = "", options: WebRequestOptions = {}): WebOperation { return this.send("DELETE", path, undefined, options); }

    private send(method: string, path: string, body: string | undefined, options: WebRequestOptions): WebOperation {
        let id = 0;
        const promise = new Promise<WebResponse>((resolve, reject) => {
            id = this.api.send(this.handle, method, path, body ?? "", body !== undefined, JSON.stringify(options), (error, response) => {
                if (error) { reject(new Error(String(error))); return; }
                try { resolve(JSON.parse(String(response)) as WebResponse); }
                catch (failure) { reject(failure); }
            });
        });
        return Object.assign(promise, { id, cancel: () => id !== 0 && this.api.cancel(this.handle, id) });
    }

    /** Cancel pending operations and remove listeners. */
    close(): void { this.api.close(this.handle); }
}

export const web = {
    createRequest: (baseUrl: string, defaults: WebRequestOptions = {}): WebRequest => new WebRequest(baseUrl, defaults)
};

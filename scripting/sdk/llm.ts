import { context, type Json } from "./runtime";

export interface LlmClientOptions {
    baseUrl: string;
    model: string;
    /** Explicit API protocol; defaults to Chat Completions. */
    mode?: "chat" | "responses";
    headers?: Record<string, string>;
    timeoutMs?: number;
}
export interface LlmMessage { role: string; content: string }
export type LlmResponseFormat =
    | { type: "text" }
    | { type: "json_object" }
    | { type: "json_schema"; name: string; schema: { [key: string]: Json }; strict?: boolean };
export interface LlmChatOptions {
    messages: LlmMessage[];
    responseFormat?: LlmResponseFormat;
    stream?: boolean;
    maxTokens?: number;
    temperature?: number;
    headers?: Record<string, string>;
    timeoutMs?: number;
}
export interface LlmResult {
    text: string;
    refusal: string | null;
    status: string;
    finishReason: string | null;
    responseId: string | null;
    structured: boolean;
    /** Parsed JSON for a completed structured response; absent on refusal or incomplete output. */
    value?: Json;
}
export interface LlmOperation extends Promise<LlmResult> {
    readonly id: number;
    cancel(): boolean;
    on(event: "text", listener: (delta: string) => void): () => void;
    on(event: "complete", listener: (result: LlmResult) => void): () => void;
    on(event: "error", listener: (message: string) => void): () => void;
}

function resultFrom(value: unknown): LlmResult {
    const result = value as LlmResult;
    if (result.structured && result.refusal == null && result.status === "completed") result.value = JSON.parse(result.text) as Json;
    return result;
}

export class Llm {
    private readonly api = context().host.api.llm;
    private readonly handle: number;
    constructor(settings: LlmClientOptions) { this.handle = this.api.create(JSON.stringify(settings)); }

    chat(options: LlmChatOptions): LlmOperation {
        const format = options.responseFormat;
        const responseFormat = format?.type === "json_schema"
            ? { type: format.type, name: format.name, schemaJson: JSON.stringify(format.schema), strict: format.strict }
            : format;
        let id = 0;
        const promise = new Promise<LlmResult>((resolve, reject) => {
            id = this.api.chat(this.handle, JSON.stringify({ ...options, responseFormat }), (error, value) => {
                if (error) { reject(new Error(String(error))); return; }
                try { resolve(resultFrom(JSON.parse(String(value)))); }
                catch (failure) { reject(failure); }
            });
        });
        const on = (event: "text" | "complete" | "error", listener: (value: never) => void): (() => void) => {
            if (!id) return () => {};
            const subscription = this.api.on(this.handle, id, event, value => {
                listener((event === "complete" ? resultFrom(value) : value) as never);
            });
            return () => this.api.off(this.handle, id, subscription);
        };
        return Object.assign(promise, { id, cancel: () => id !== 0 && this.api.cancel(this.handle, id), on }) as LlmOperation;
    }

    close(): void { this.api.close(this.handle); }
}

export const llm = { createClient: (settings: LlmClientOptions): Llm => new Llm(settings) };

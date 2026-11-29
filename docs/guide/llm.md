---
title: Language Models
description: Call OpenAI-compatible Chat Completions and Responses APIs with streaming and structured JSON Schema output.
---

# Language Models

The `llm` SDK talks to OpenAI-compatible HTTP endpoints through ValheimJS's `web` client. Server owners or players must allow the target hostname in their [Web Requests](/guide/web#allow-destinations) configuration; allowlists are checked when `chat()` starts, not when `createClient()` is called.

Supply the endpoint, model, and API token from your plugin's own configuration — ValheimJS never stores credentials for you. Clients are reusable across calls, though each call passes its own `messages` array without automatic conversation history.

## Streaming chat completions

```ts
import { llm } from "@valheimjs/sdk";

function makeAssistant(baseUrl: string, model: string, token: string) {
    return llm.createClient({
        baseUrl, // e.g. "https://api.example.com/v1"
        model,
        headers: { Authorization: `Bearer ${token}` }
    });
}

const assistant = makeAssistant(baseUrl, model, token);
const request = assistant.chat({
    messages: [{ role: "user", content: "Describe a Viking village in one sentence." }],
    stream: true
});

request.on("text", delta => {
    // Update UI or accumulate streamed delta on the Unity main thread
});

const result = await request;
if (result.refusal) {
    // Provider declined the request
} else if (result.status === "completed") {
    // Use result.text
}
```

- `chat(...)` returns a `Promise` augmented with `on("text" | "complete" | "error", handler)` and `cancel()`.
- Register listeners immediately after calling `chat()`; callbacks run on the Unity main thread. Each `on` returns an unsubscribe function.
- Streaming uses the same bounded queue as `web`, applying backpressure to slow consumers.
- Call `assistant.close()` when finished to cancel active operations.

## Structured JSON output

Pass a JSON Schema made of plain JSON values when the provider supports strict structured outputs:

```ts
const result = await assistant.chat({
    messages: [{ role: "user", content: "Choose a name for a Viking." }],
    responseFormat: {
        type: "json_schema",
        name: "viking_name",
        schema: {
            type: "object",
            properties: { name: { type: "string" } },
            required: ["name"],
            additionalProperties: false
        }
    }
});

if (result.status === "completed" && !result.refusal) {
    // result.value holds the parsed JSON object; validate its shape before use.
}
```

- `responseFormat` accepts `{ type: "text" }`, `{ type: "json_object" }`, or `{ type: "json_schema", ... }` (`strict` defaults to `true`).
- ValheimJS verifies that a completed structured response parses as valid JSON and populates `result.value`, while the provider enforces the schema. Refused or incomplete responses have no `result.value`.

## Protocol modes & limits

- `mode` defaults to `"chat"` (Chat Completions); pass `mode: "responses"` to target the Responses API where supported. The client never silently falls back between protocols or retries failed calls.
- Per-call `headers`, `timeoutMs`, `maxTokens`, `temperature`, and `stream` override client defaults.
- All allowlist rules, concurrency caps, and timeout rules are shared with the [Web Requests](/guide/web) client; assembled response text is capped at **1 MiB**.

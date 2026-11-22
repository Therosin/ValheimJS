---
title: Language model clients
---

# Language model clients

The `llm` SDK talks to an OpenAI-compatible endpoint through ValheimJS's web client. The server owner or player must allow the endpoint's domain in their local [web configuration](web.md). The check happens when a request starts; creating a client does not contact the endpoint.

Supply the endpoint, model and any credentials from your plugin's own configuration or other source. ValheimJS does not store credentials for you. A client is reusable, but each call supplies its own messages; it does not maintain conversation history.

```ts
import { llm } from "@valheimjs/sdk";

function makeAssistant(baseUrl: string, model: string, token: string) {
    return llm.createClient({
        baseUrl, // For example, https://api.example.com/v1
        model,
        headers: { Authorization: `Bearer ${token}` },
    });
}

const assistant = makeAssistant(baseUrl, model, token);
const request = assistant.chat({
    messages: [{ role: "user", content: "Describe a Viking village in one sentence." }],
    stream: true,
});
request.on("text", delta => { /* update your UI or accumulate text */ });
const result = await request;
if (result.refusal) {
    // The provider declined the request.
} else if (result.status === "completed") {
    // Use result.text.
}
```

The operation is a promise with `on("text", ...)`, `on("complete", ...)`, `on("error", ...)` and `cancel()` methods. Register listeners immediately after calling `chat`; callbacks run on the Unity thread. Each `on` returns an unsubscribe function. Streaming data is buffered with a bounded queue, so a slow consumer applies backpressure to the network reader. Call `assistant.close()` when the client is no longer needed; closing cancels its active operations.

For structured output, pass a JSON Schema made of JSON values. This example requests an object from a provider that supports strict schemas:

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
            additionalProperties: false,
        },
    },
});
if (result.status === "completed" && !result.refusal) {
    // result.value contains the parsed JSON; check its shape before using it.
}
```

`responseFormat` also accepts `{ type: "text" }` and `{ type: "json_object" }`. Schema `strict` defaults to `true`. The provider is responsible for enforcing the schema: ValheimJS checks that a completed structured response is valid JSON and exposes its parsed value, but does not validate that value against the schema. Refused or incomplete responses do not have a parsed value. Providers differ in which formats and schema features they support.

The default `mode` is `"chat"` (Chat Completions); set `mode: "responses"` to use the Responses API when the provider supports it. The client does not automatically switch protocols or retry requests. Per-call `headers` and `timeoutMs` override client settings; `maxTokens`, `temperature` and `stream` are also per-call options. Errors reject the operation. Request limits and destination rules are shared with the web client, and assembled response text is limited to 1 MiB.

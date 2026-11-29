---
title: Web Requests
description: Configure process domain allowlists and make buffered or streaming HTTP/HTTPS requests with backpressure.
---

# Web Requests

The `web` SDK issues asynchronous HTTP and HTTPS requests from the process running the plugin. A dedicated server can call a community backend or webhook, and a client plugin can call endpoints from the player's machine. Shared code runs on whichever process loads it — a request made on a client does not automatically run on the server.

## Allow destinations

Web access is **disabled by default**. Each server or client operator must allow destinations explicitly in `BepInEx/config/com.svaltek.valheimjs.cfg`:

```ini
[Web]
AllowedDomains = api.example.com, *.community.example, api-*.example.net
```

- List hostnames only (no schemes, paths, or ports), separated by commas, semicolons, or whitespace.
- Matching is case-insensitive. `*` matches zero or more letters, digits, or hyphens **within a single hostname segment** (so `*.example.com` matches `api.example.com`, but not `example.com` or `a.b.example.com`). Wildcards can appear anywhere within a segment.
- Use ASCII punycode for internationalized domain names.
- Restart the process after editing `com.svaltek.valheimjs.cfg`.

::: warning Security & trust boundary
The allowlist is shared across **all** JS plugins on that process — it authorizes a destination host, not a specific plugin or HTTP route. Only allow services you trust every installed plugin to contact. Ports are not restricted by the allowlist, explicitly allowing local/internal hosts grants plugins access to them, and hostname matching does not pin DNS resolution. Requests do not use system proxies or a shared cookie jar.
:::

## Call an API

Create a reusable request handle for a base endpoint. Creating a handle or attaching listeners sends nothing; the host resolves the final URL and checks the allowlist at request time.

```ts
import { definePlugin, log, web } from "@valheimjs/sdk";

export default definePlugin({
    setup() {
        const messages = web.createRequest("https://api.example.com/messages", {
            headers: { "Content-Type": "application/json" }
        });

        // setup must return synchronously; each HTTP call returns a Promise.
        void messages.post("?channel=general", JSON.stringify({ text: "Hello from Valheim" }))
            .then(response => {
                if (!response.ok) log(`Service returned HTTP ${response.status}`);
                else log(`Service replied: ${response.body}`);
            })
            .catch(error => log(`Request failed: ${String(error)}`));
    }
});
```

- Methods: `get(path?, options?)`, `head(path?, options?)`, `post(path?, body?, options?)`, `put`, `patch`, `delete`.
- Path resolution: an empty/omitted path uses the base URL; `"42"` or `"/42"` appends to the base path (e.g. `/messages/42`); `"?channel=general"` applies a query string; absolute or network-path URLs resolve normally and are checked against the allowlist on every call.
- Per-call `headers` override handle defaults case-insensitively. Pass sensitive authorization headers per call rather than as handle defaults if you do not want them retained in memory on the handle.
- Returned operations are `Promise<{ status, ok, headers, body, requestId }>` with `.id` and `.cancel()`. `ok` is `true` for HTTP `2xx` (non-`2xx` responses still resolve; disallowed hosts, invalid URLs, network failures, cancellations, and timeouts reject).
- Call `handle.close()` when done to remove listeners and cancel pending calls; plugin unload cleans up automatically.

## Stream a response

```ts
const request = web.createRequest("https://api.example.com/stream");
const off = request.on("data", (chunk, meta) => {
    log(`request ${meta.requestId}: ${chunk}`);
});

const operation = request.get();
void operation
    .then(response => log(`HTTP ${response.status}`))
    .catch(error => log(`Stream failed: ${String(error)}`));

// Later: operation.cancel(); off(); request.close();
```

- Attaching a `data` listener before calling a method enables streaming by default; override explicitly with `stream: true` or `stream: false` in handle defaults or call options.
- `data` emits incremental UTF-8 text chunks (not necessarily line- or JSON-aligned). In streaming mode, the resolved `response.body` is empty (`""`); in buffered mode it holds the full text.
- You can also subscribe to `headers`, `complete`, and `error` (receiving value + `{ requestId }`). Attach `headers` and `data` listeners before starting the operation; earlier events are not replayed.

### Limits & transport rules

| Limit | Value |
|---|---|
| Default timeout | `30 000 ms` (configurable `1..600 000 ms`, includes consumer backpressure wait time) |
| Max request body | `256 KiB` |
| Max buffered response | `1 MiB` |
| Max streamed response | Unbounded by default; set `maxStreamedBytes` per handle or per call |
| Stream queue & drain | Max `8` queued chunks per operation (reader backpressure); max `32` web events drained per tick |
| Concurrency | Max `8` pending operations per plugin, `64` per process |
| Redirects | **Not followed** — `3xx` responses resolve with their `Location` header so you can validate and re-request explicitly |
| Unsupported URLs | URLs with embedded credentials (`user:pass@`) and IPv6 literal URLs are rejected |

This is a text HTTP client, not a binary file downloader.

## Native C# services

Native services can inject the process-owned `Core.WebClient` and call `SendAsync(owner, url, method, options, cancellationToken, onChunk)` directly. It enforces the exact same allowlist and resource caps; chunk callbacks run off the Unity main thread and must honor the cancellation token and marshal Unity/script work back to the main thread.

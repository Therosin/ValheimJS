---
title: Web requests
description: Allow trusted destinations and call community APIs from plugins.
---

# Web requests

The `web` SDK sends HTTP and HTTPS requests from the process running the plugin. A dedicated
server can call a community service or website backend; a client plugin can also make requests
from the player's computer. Shared code runs in each process where it is installed. A request
from a client does not automatically run on the server.

## Allow destinations

Web access is **off by default**. The operator of each server or client enables destinations in
that process's `BepInEx/config/com.svaltek.valheimjs.cfg`:

```ini
[Web]
AllowedDomains = api.example.com, *.community.example, api-*.example.net
```

Use hostnames only, separated by commas, semicolons or whitespace. Do not include a scheme,
path or port in the list. Matching ignores case; `*` matches zero or more letters, digits or
hyphens **within one hostname segment**. Use ASCII punycode for internationalized domains.
Thus `*.example.com` matches `api.example.com`, but not
`example.com` or `a.b.example.com`. Wildcards can appear in any segment, including as part of a
segment. Add each trusted host or pattern explicitly. Restart the process after editing its file.

The allowlist is shared by all JS plugins on that process: it authorizes a destination, not a
particular plugin or API action. Include only services you trust all installed plugins to contact.
Ports are not restricted by the allowlist. Explicitly allowing local or internal hosts gives
plugins access to them. Hostname matching does not restrict DNS resolution or protect against a
trusted domain changing its addresses. Requests do not use system proxies or a shared cookie jar.

## Call an API

Create a handle for an endpoint and reuse it. Creating the handle or attaching listeners performs
no request; the host resolves the final URL and checks its current allowlist when a method is called.

```ts
import { definePlugin, log, web } from "@valheimjs/sdk";

export default definePlugin({
    setup() {
        const messages = web.createRequest("https://api.example.com/messages", {
            headers: { "Content-Type": "application/json" }
        });

        // setup must return synchronously. Each call returns a Promise.
        void messages.post("?channel=general", JSON.stringify({ text: "Hello from Valheim" }))
            .then(response => {
                if (!response.ok) log(`Service returned HTTP ${response.status}`);
                else log(`Service replied: ${response.body}`);
            })
            .catch(error => log(`Request failed: ${String(error)}`));
    }
});
```

Use `get(path?, options?)`, `head`, `post(path?, body?, options?)`, `put`, `patch` or `delete`.
An omitted or empty path uses the base URL. A route like `"42"` or `"/42"` extends the base path:
for a base ending in `/messages`, it reaches `/messages/42`. A query such as `"?channel=general"`
applies to the base endpoint. Absolute or network-path URLs are resolved normally. The host checks
the **resolved** destination each time, including if a path resolves to another host. Headers from
the per-call options override handle defaults case-insensitively. Timeouts and
stream mode can also be set as defaults or overridden per call. Callers provide any authorization
headers themselves; the web client does not persist credentials. Headers supplied as handle
defaults stay in memory until the handle is closed or unloaded; a sensitive header can instead be
passed in a single call's options.

The returned operation is a Promise with an `id` and `cancel()` method. It resolves to
`{ status, ok, headers, body, requestId }`; `ok` means HTTP 2xx. A non-2xx response still resolves;
invalid or disallowed requests, network failures, cancellation and timeouts reject. Use
`JSON.parse(response.body)` for buffered JSON. Call `handle.close()` when finished with a handle;
it removes listeners and cancels its pending operations. Plugin unload also cleans them up.

## Stream a response

```ts
const request = web.createRequest("https://api.example.com/stream");
const off = request.on("data", (chunk, meta) => {
    log(`request ${meta.requestId}: ${chunk}`);
});

const operation = request.get();
void operation.then(response => log(`HTTP ${response.status}`))
    .catch(error => log(`Stream failed: ${String(error)}`));
// Later: operation.cancel(); off(); request.close();
```

Registering a `data` listener before a call makes that call stream by default. Set `stream: true`
or `stream: false` in the handle defaults or call options to choose explicitly. In streaming mode,
`data` events carry incremental UTF-8 text, not necessarily complete lines, JSON objects or
server-sent events. The final response's `body` is empty; in buffered mode it contains the full
text. The host does not keep a duplicate full response for streamed calls.

Listeners can also subscribe to `headers`, `complete` and `error`; each receives its value and
metadata with `requestId`. `headers` provides the response status and headers before the `data`
events, with an empty body. `on` returns an unsubscribe function. Concurrent calls on one handle have different
IDs, also available as `operation.id` and `response.requestId`. All queued data for a successful
operation is delivered before its `complete` event and Promise completion. Register `headers` and
`data` listeners before starting an operation; earlier events are not replayed.

HTTP reading runs off the game thread; the host delivers callbacks on its tick. Each operation has
at most eight queued chunks, and the host drains at most 32 web events per tick. When a queue is
full the reader waits for the host, applying backpressure rather than dropping chunks. The default
total timeout is 30 seconds, configurable from 1 to 600,000 milliseconds; it includes time spent
waiting for the consumer. Request bodies are limited to 256 KiB and buffered responses to 1 MiB.
Streamed responses have no total byte limit by default, but are subject to the timeout and bounded queue.
Set `maxStreamedBytes` on the handle defaults or per call to cap raw response bytes; exceeding it
rejects the operation. A
plugin can have at most eight operations pending, and a process
at most 64. Pending operations are cancelled on plugin unload or host shutdown.

Redirects are **not followed**: a 3xx response is returned to the plugin, including its
`Location` header. To follow one deliberately, validate the target and make a new request; the
host checks its allowlist again. URLs containing credentials are rejected. IPv6 URLs are not
currently supported. This is a text HTTP client, not a binary download API.

## Native services

Native services can receive the process-owned `Core.WebClient` as a dependency and use its typed
`SendAsync` method directly. Pass an owner, URL, method, request options, cancellation token and
optionally an asynchronous chunk consumer. The transport applies the same allowlist and limits as
the JS binding. Its chunk callback runs off the Unity thread and is awaited, so the native consumer
can apply backpressure; it must honor the supplied cancellation token and marshal game or script
work onto the appropriate host thread.
The service does not persist API keys: the caller supplies headers for each request.

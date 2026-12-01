---
title: Chat Commands
description: Register private ! chat commands with async validation, role/permission gates, aliases, leading options, and contextual !help.
---

# Chat Commands

Register commands during plugin `setup`. When a player types `!hello` in chat, ValheimJS intercepts it privately on the client, routes it over `valheimjs:commands` to the world authority, validates policy and arguments, executes it, and sends replies **only** to that player.

Both peers must run ValheimJS. Register authoritative commands in `shared/main.ts` to support both dedicated servers and player hosts, or in `server/main.ts` for dedicated servers only.

ValheimJS also registers native [Server Management](/guide/management) commands for users, roles, and permissions using the same private transport.

::: code-group
```ts [TypeScript command]
import { ChatCommand, ChatCommands, definePlugin } from "@valheimjs/sdk";
import type { ChatCommandContext } from "@valheimjs/sdk";

class HelloCommand extends ChatCommand {
    constructor() {
        super({
            name: "hello",
            namespace: "demo",
            aliases: ["hello"],
            description: "Send a private greeting.",
            roles: []
        });
    }

    async validate(ctx: ChatCommandContext) {
        if ((ctx.options.name?.length ?? 0) > 80) {
            throw new Error("Name is too long.");
        }
    }

    async execute(ctx: ChatCommandContext) {
        ctx.user.sendMessage(`Hello, ${ctx.options.name ?? ctx.user.name}! ${ctx.text}`);
    }
}

export default definePlugin({
    version: "1.0.0",
    setup() {
        ChatCommands.registerCommand(new HelloCommand());
    }
});
```

```csharp [Native C# command]
using System.Threading.Tasks;
using ValheimJS.Commands;

[Command("hello", Namespace = "demo", Aliases = new[] { "hello" },
    Description = "Send a private greeting.")]
public sealed class HelloCommand : ChatCommand
{
    public override Task Execute(ChatCommandContext ctx)
        => ctx.User.SendMessage($"Hello, {ctx.User.Name}!");
}

// registry is the process-owned ValheimJS.Core.ChatCommands instance.
using var scope = registry.OpenScope();
scope.Register("my-service", new HelloCommand());
// Dispose scope when the owning service stops.
```
:::

Both `!demo:hello name="Some Player" welcome home` and `!hello name="Some Player" welcome home` invoke the same command. The `namespace` is an optional category independent of plugin identity. `aliases` are complete routes (use `hello` for `!hello` or `other:hello` for `!other:hello`). Names and aliases are case-insensitive; duplicate routes fail registration.

## Help text and contextual help

Add an optional `help` string or synchronous callback alongside `name` and `description`:

```ts
super({
    name: "greet",
    description: "Send a private greeting.",
    help: '!greet [name="Some Player"] [message]'
});

// Or compute help dynamically from the trailing query:
super({
    name: "greet",
    description: "Send a private greeting.",
    help: (query: string) => query.trim() === "name"
        ? 'Use name="Some Player" to choose the greeting name.'
        : '!greet [name="Some Player"] [message]'
});
```

Players invoke `!help greet` or `!help greet name`. The callback receives the remaining text with quotes and `key=value` intact, must return a string **synchronously**, and runs in the owning plugin's context (with the command instance as `this` for regular functions).

- `!help` never runs `validate` or `execute`. Missing or empty help falls back to `description`, then a default no-help message.
- `!help` alone lists up to **20** accessible commands. Aliases work as help targets (with or without `!`).
- Role, permission, and custom access rules also filter `!help` output.
- Native commands use `[Command(..., Help = "...")]` or override `GetHelp(string query)` and `CanAccess(CommandUser)`.
- Built-in management commands support action-level help: `!help manage:roles create`, `!help manage:permission update`, and `!help manage:user grant`.

## Input parsing and privacy

- **Leading options:** Named `key=value` options must appear immediately after the command before ordinary text. In `!hello name="Some Player" welcome home`, `options.name` is `"Some Player"` and `text` is `"welcome home"`. All option values are strings. Once an ordinary word appears, everything remaining is literal `text` (`!hello welcome name=Sam` has no options).
- **Quoting & keys:** Use double quotes for spaces, with `\"` and `\\` escapes. Option keys must start with a letter or `_` and contain only letters, digits, `_`, or `-`. Duplicate keys, unclosed quotes, and malformed routes produce private errors. Routes allow letters, digits, `_`, `-`, and at most one `:` category separator.
- **No public leak:** Every chat input starting with `!` is consumed — including unknown or malformed commands — and never enters public chat. Native `/` commands and normal chat keep their existing behavior. Replies appear as private `Commands` lines.
- **Verified caller identity:** `ctx.user` exposes the session peer id (`string`), player name, nullable platform id, and `sendMessage(text)`. Identity is resolved from the connected peer, never trusted from client payload JSON.

### Role and permission gates

- `roles: ["admin", "moderator"]` requires **any** listed role.
- `permissions: ["chat.use"]` requires **every** listed permission.
- `PermissionService` evaluates policy **before `validate`** and again **before `execute`**; explicit account denials override grants. Empty lists impose no requirement.
- `ctx.user.account` provides the account snapshot along with `hasRole(name)` and `hasPermission(name)` helpers. See [Accounts & Permissions](/guide/accounts).

::: info Role nuances
- A caller without a resolved account is denied when roles are required.
- An `admin` permission wildcard (`*`) does **not** automatically make an account a member of every role — include `"admin"` in `roles` explicitly if admins should satisfy a role gate.
- Valheim's admin-list recovery access applies only to the built-in `!manage:*` commands, not arbitrary plugin commands.
:::

## Lifecycle and registry

- `validate(ctx)` completes before `execute(ctx)` begins; both may return a `Promise`.
- Validation errors are sent privately to the caller; execution errors return a generic private failure and write full details to the host log.
- `ChatCommands.registerCommand(instance)` returns a registration id; `unregisterCommand(id)` removes it early, and `list()` inspects registered metadata.
- Unload/reload releases all plugin routes and cancels active invocations (late replies are rejected).
- Invocations have a **30-second** timeout, capped at **4** concurrent invocations per caller and **64** per process. Cancellation does not roll back work already completed.

## Native implementation notes

- The TypeScript SDK holds no registry; `Bindings/ChatCommandsBindings.cs` adapts JS callbacks into `Core/ChatCommands.cs`, while `Networking/CommandService.cs` handles private submission and replies over `valheimjs:commands`.
- For native C# commands, `Validate` defaults to a completed task, `ctx.Cancellation` exposes the cancellation token, and any Unity API calls after an `await` must be marshaled onto the host's main-thread queue.
- `Networking/ChatService.cs` is active on every process: it displays authority-sourced announcements (`chat.announce`) in the chat window. It does not participate in command transport — command routing/replies use `CommandService`.

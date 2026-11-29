---
title: Accounts & Permissions
description: Resolve persistent player accounts across sessions, publish small shared lookup links, and query roles and permissions.
---

# Accounts & Permissions

An **account** identifies a player across reconnects and character-name changes. ValheimJS resolves it from the verified connection's platform identity and assigns a persistent account id. Session peer ids (`uid`) are valid only as lookups for the current connection.

- `AccountService` owns persistent identity, profile fields, and small publisher-scoped shared records.
- `PermissionService` owns role definitions, role assignments, and direct permission grants/denials.

Plugins can query both services and publish small shared lookup records, but cannot create accounts, edit profiles, or modify access policy through JS. Administrators manage those through native [Server Management](/guide/management) commands.

## Publish something another plugin needs

Keep detailed plugin state (such as bank ledgers and transactions) in your own `database()`. Publish only a small lookup link on the ValheimJS account so other plugins can discover it and call your exported API:

```ts
import { AccountService, use } from "@valheimjs/sdk";

// In the bank plugin, during an authoritative callback:
AccountService.setData(userAccountId, { accountId: bankAccountId });

// In a shop plugin (with manifest: depends=bank@*):
type BankApi = {
    get_account(id: string): {
        withdraw(amount: number): void;
        deposit(amount: number): void;
    };
};

const link = AccountService.readPublishedData<{ accountId: string }>(
    userAccountId,
    "bank"
);

if (link) {
    use<BankApi>("bank", bank => {
        const account = bank.get_account(link.accountId);
        account.withdraw(10); // Bank validates and executes the debit
    });
}
```

### Shared record rules

- **Owner-scoped writes:** The host supplies the writing plugin's identity automatically. A plugin can read any publisher's record via `readPublishedData(accountId, publisher)`, but `getData(accountId)`, `setData(accountId, data)`, and `deleteData(accountId)` only touch its own namespace. Missing records return `null`.
- **Size and shape limits:** Records must be JSON objects at most **16 KiB** in UTF-8, with nesting capped at **32** levels. `setData` replaces the entire record — merge explicitly if needed.
- **No secrets:** Published data is readable by any plugin on the authority. Store secrets and bulk data in your own `database()`.
- **Same-process exports:** Declare `depends=bank@*` in `manifest.ini` so the provider loads first. `use` calls exports within the same process (see [Sharing code between plugins](/guide/plugin-anatomy#sharing-code-between-plugins)); cross-process calls still use [Networking](/guide/networking).

## Find an account

```ts
const account = AccountService.fromPeer(String(peerId));
const sameAccount = AccountService.findByPlatform("Steam_76561198000000000");
const offlineAccount = AccountService.get(accountId);
```

Queries return a detached snapshot or `null`:

| Field | Description |
|---|---|
| `id` | Persistent ValheimJS account id |
| `platformId` | Canonical platform identity (e.g. SteamID64 normalized from `Steam_`, `steam:`, or bare digits; other providers use lowercase prefix) |
| `knownName` | Latest observed character/player name |
| `createdAt` | Account creation timestamp (Unix ms) |
| `lastSeenAt` | Latest connection/name observation timestamp (Unix ms, not a continuous presence heartbeat) |
| `profile` | `{ displayName, locale }` (host-owned) |

Mutating the returned snapshot does not persist anything. IP addresses are never used as account identities, and this API version binds one platform identity per account. Disconnecting clears the live `fromPeer` lookup while preserving the account and all published records.

## Authority and storage

::: warning Live server authority required
Both `AccountService` and `PermissionService` require a **live session with server authority**. Check `AccountService.available()` or `PermissionService.available()` first. Before a session exists — or on a client connected to another server — queries and writes **throw** rather than reading a stale local file. A player host gains access while hosting, even though its process branch remains `client`.
:::

Host records live outside plugin sandboxes:
- `ValheimJS/services/accounts/`
- `ValheimJS/services/permissions/`

Both reuse the atomic document backend independently of `data/<plugin>/db/`. Back them up alongside plugin data. Account metadata survives plugin unload and reload, and failed writes throw without corrupting the cached value.

## Roles and permissions

```ts
import { PermissionService } from "@valheimjs/sdk";

PermissionService.hasRole(accountId, "moderator");
PermissionService.hasPermission(accountId, "bank.read");
```

- Role and permission names are **case-insensitive**.
- Permissions are exact names (`*` grants all permissions); there are no hierarchical wildcards or role inheritance.
- An **explicit account denial** overrides both direct grants and role grants (including `*`). Unassigned permissions are denied.
- Accounts without a saved access record receive the default `player` role.
- Default roles seeded once on first initialization: `admin` (`*`), `staff` (no grants), and `player` (no grants). Customizations survive restarts.
- Valheim's admin list is **not** imported into account policy; it only grants recovery access to native [Server Management](/guide/management) commands.

Native C# host code can configure policy via `PermissionService.DefineRole(name, permissions)` and `SetAccess(accountId, roles, grants, denials)` on the Unity main thread; no policy-editing methods are exposed to JS plugins.

### Inside chat commands

Commands can declare `roles` (any listed role suffices) and `permissions` (all are required). Policy is rechecked before both `validate` and `execute`, so revoking access during async validation stops `execute` (without rolling back already-started work):

```ts
async execute(ctx: ChatCommandContext) {
    if (!ctx.user.account) throw new Error("Account identity is unavailable.");
    const published = AccountService.getData(ctx.user.account.id) ?? {};
    AccountService.setData(ctx.user.account.id, { ...published, greeted: true });
    ctx.user.sendMessage("Your account metadata is saved.");
}
```

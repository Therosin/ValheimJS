---
title: Server Management
description: Administer ValheimJS users, roles, and permissions privately in chat using native !manage commands.
---

# Server Management

Valheim administrators can manage users, roles, and permissions directly in chat with the built-in `!manage:roles`, `!manage:permission`, and `!manage:user` commands. Access can also be delegated to any account by granting the `valheimjs.manage` permission.

All commands and replies are **private**, execute on the world authority (dedicated server or player host), and require no JS plugin.

## Inspecting plugins (`!inspect`)

`!inspect` lists loaded plugins with their version and status (`ok` / `failed`). `!inspect <name>`
reports one plugin's discovered hooks, live timer count, export names and its current `ctx.state`
as JSON (clamped). Access is gated exactly like `!manage:*`: Valheim admin or the
`valheimjs.manage` permission. Use it to see a plugin's live state without touching its files.

::: info Admin list vs ValheimJS roles
ValheimJS checks the caller's verified platform identity against Valheim's admin list (`ZNet.IsAdmin`). Being a Valheim admin grants **recovery access** to `!manage:*` commands even if your ValheimJS account has an explicit denial — it does **not** automatically assign the ValheimJS `admin` role or grant plugin permissions.

For delegated users (`valheimjs.manage`), normal permission rules and explicit denials apply. Access is rechecked before execution.
:::

## Quick start: create a role and assign it

On first initialization, ValheimJS seeds three default roles (editable and persisted across restarts):

| Role | Initial permissions |
|---|---|
| `admin` | `*` (all permissions) |
| `staff` | None |
| `player` | None (default for accounts without saved access records) |

If `player` is deleted, new accounts without saved policy start with no roles. Accounts with an explicitly saved empty role list stay empty.

Assign yourself the ValheimJS `admin` role or create a custom role:

```text
!manage:user assign self=true role=admin

!manage:permission create name=bank.read description="Read bank account links"
!manage:roles create name=banker permissions=bank.read description="Bank staff"
!manage:user assign name="Some Player" role=banker
!manage:user check name="Some Player" permission=bank.read
```

The first word after the command is the **action**, followed by `key=value` options (double-quoted for spaces). Unlike free-text commands, management actions reject trailing text, duplicate options, and unknown options. Run any command without an action (or with `help`) or use contextual help: `!help manage:roles create`, `!help manage:permission update`, `!help manage:user grant`.

## Roles (`!manage:roles`)

| Command | Effect |
|---|---|
| `!manage:roles list page=1` | List role names (8 per page) |
| `!manage:roles show name=banker` | Show description and permission grants |
| `!manage:roles create name=banker permissions="bank.read,bank.deposit"` | Create a new role; duplicates fail |
| `!manage:roles update name=banker permissions="bank.read"` | Replace the role's complete permission list |
| `!manage:roles update name=banker description="Bank staff"` | Update its description |
| `!manage:roles update name=banker permissions=""` | Clear all permission grants |
| `!manage:roles delete name=banker` | Delete an unassigned role |

- `permissions=` accepts a comma-separated list; omitted fields in `update` are preserved.
- Role and permission names are case-insensitive.
- Renaming is not supported — create a new role and reassign users explicitly.
- Assigned roles cannot be deleted until unassigned from all accounts.

## Permission catalogue (`!manage:permission`)

```text
!manage:permission list
!manage:permission show name=bank.read
!manage:permission create name=bank.read description="Read bank links"
!manage:permission update name=bank.read description="Inspect bank account links"
!manage:permission delete name=bank.read
```

The catalogue documents permission nodes; creating an entry grants nobody access on its own, and plugins/admins can check permission names that have no catalogue entry. Deleting a catalogue entry does not disable checks for that permission, though entries still referenced by roles or account grants/denials must have those references removed before deletion.

## Select and inspect users (`!manage:user`)

```text
!manage:user list page=1
!manage:user show
!manage:user show self=true
!manage:user show name="Some Player"
!manage:user show platform=Steam_76561198000000000
!manage:user show id=0123456789abcdef0123456789abcdef
```

`show` with no selector displays your own account. All other user actions require **exactly one** selector (`id=`, `platform=`, `name=`, or `self=true`). `name=` matches the complete known player name case-insensitively and fails if ambiguous (use `id=` or `platform=` instead). Offline accounts created from prior verified connections can be managed as well.

## Change profiles and access

```text
!manage:user update name="Some Player" displayName="Bank Teller" locale=en-GB
!manage:user assign name="Some Player" role=banker
!manage:user unassign name="Some Player" role=banker
!manage:user grant name="Some Player" permission=bank.read
!manage:user deny name="Some Player" permission=bank.read
!manage:user revoke name="Some Player" permission=bank.read
!manage:user check name="Some Player" permission=bank.read
```

- `update` modifies only `displayName` and `locale` (pass empty quotes `""` to clear). Account id, platform identity, and observed player name are host-managed.
- `grant` adds a direct grant and removes any matching direct denial; `deny` does the reverse; `revoke` removes both direct overrides so inherited role grants can apply again.
- Explicit denials override role grants and `*` wildcards. `permission="*"` works as a global direct grant/denial.
- Delegate management access to trusted players with:

```text
!manage:user grant name="Trusted Player" permission=valheimjs.manage
```

All successful mutations log the actor, command/action, and target; query replies remain private. See [Accounts & Permissions](/guide/accounts) for querying accounts and shared records from JS.

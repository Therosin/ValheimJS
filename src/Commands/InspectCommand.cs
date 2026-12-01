using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ValheimJS.Services;

namespace ValheimJS.Commands;

/// <summary>
/// Live plugin inspection for server operators: <c>!inspect</c> lists loaded plugins with their
/// version and status; <c>!inspect &lt;name&gt;</c> reports one plugin's hooks, timers, exports and
/// <c>ctx.state</c>. Gated exactly like the management commands.
/// </summary>
public sealed class InspectCommand : ChatCommand
{
    private readonly Func<IReadOnlyList<(string Name, string Version, bool Failed)>> _roster;
    private readonly Func<string, string?> _inspect;
    private readonly Func<CommandUser, bool> _isGameAdmin;

    public InspectCommand(
        Func<IReadOnlyList<(string Name, string Version, bool Failed)>> roster,
        Func<string, string?> inspect,
        Func<CommandUser, bool> isGameAdmin)
        : base(new ChatCommandDefinition
        {
            Name = "inspect",
            Description = "Inspect loaded ValheimJS plugins.",
            Help = "!inspect [plugin]\nWithout an argument lists loaded plugins; with a name shows hooks, timers, exports and ctx.state.",
        })
    {
        _roster = roster;
        _inspect = inspect;
        _isGameAdmin = isGameAdmin;
    }

    public override bool CanAccess(CommandUser user) => user.AccountId != null &&
        (_isGameAdmin(user) || user.HasPermission(ManagementCommands.ManagePermission));

    public override Task Execute(ChatCommandContext context)
    {
        if (!CanAccess(context.User))
        {
            throw new UnauthorizedAccessException(
                "Inspect requires Valheim admin access or the 'valheimjs.manage' permission.");
        }

        var query = context.Text.Trim();
        if (query.Length == 0)
        {
            var lines = _roster()
                .Select(plugin => $"{plugin.Name} {plugin.Version} {(plugin.Failed ? "failed" : "ok")}")
                .ToList();
            return context.User.SendMessage(lines.Count > 0
                ? string.Join("\n", lines)
                : "No plugins loaded.");
        }

        var report = _inspect(query);
        return context.User.SendMessage(report ?? $"Unknown plugin '{query}'. Use !inspect for the list.");
    }
}

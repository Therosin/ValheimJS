using System;
using ValheimJS.Core;
using ValheimJS.Scripting.Binding;

namespace ValheimJS.Bindings;

/// <summary>
/// Runs vanilla terminal commands (kick, ban, save, help, ...) through this process's console.
/// This is the escape hatch for commands ValheimJS has no dedicated binding for; plugin APIs
/// should stay preferred because command syntax is not version-stable.
/// </summary>
[JsBinder("console", Phase = JsBindPhase.Gameplay, Order = 160,
    Description = "Vanilla terminal command execution from the world authority.")]
internal sealed class ConsoleBindings : JsBindings
{
    public ConsoleBindings(JsBindingContext context) : base(context)
    {
    }

    [JsBinding(Description = "Runs a vanilla terminal command (e.g. 'kick', 'ban', 'save'); requires live world authority.")]
    public void Run(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            throw new ArgumentException("console.run: command is required");
        }

        if (!GameEnvironment.IsServer())
        {
            throw new InvalidOperationException(
                "console.run: this process does not have live world authority");
        }

        var console = global::Console.instance
            ?? throw new InvalidOperationException("console.run: no console instance on this process");
        console.TryRunCommand(command, silentFail: true, skipAllowedCheck: true);
        Plugin.Logger.LogInfo($"[console] {command}");
    }
}

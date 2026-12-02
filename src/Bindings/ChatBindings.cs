using System;
using ValheimJS.Core;
using ValheimJS.Networking;
using ValheimJS.Scripting.Binding;

namespace ValheimJS.Bindings;

/// <summary>
/// Server chat output. Announcements ride the shared channel/event system; every process with a
/// chat window displays them, including vanilla clients of a player host's world.
/// </summary>
[JsBinder("chat", Phase = JsBindPhase.Gameplay, Order = 155,
    Description = "Server chat announcements shown in every connected player's chat window.")]
internal sealed class ChatBindings : JsBindings
{
    private const int MaxLength = 512;
    private NetworkScope? _scope;

    public ChatBindings(JsBindingContext context) : base(context)
    {
    }

    [JsBinding(Description = "Shows an announcement in every connected player's chat; requires live world authority.")]
    public void Announce(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("chat.announce: text is required");
        }

        if (!GameEnvironment.IsServer())
        {
            throw new InvalidOperationException(
                "chat.announce: this process does not have live world authority");
        }

        if (text.Length > MaxLength)
        {
            text = text[..MaxLength];
        }

        var scope = _scope ??= Context.Networking.OpenScope();
        scope.Emit(Context.Networking.Everybody, ChatService.Channel, "message", NetworkJson.Write(text));
        Plugin.Logger.LogInfo($"[chat] {text}");
    }

    public override void Dispose()
    {
        _scope?.Dispose();
        _scope = null;
    }
}

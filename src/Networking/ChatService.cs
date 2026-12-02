using System;
using ValheimJS.Core;
using Network = ValheimJS.Core.Networking;

namespace ValheimJS.Networking;

/// <summary>
/// Server chat output over the shared channel/event system. The authority emits on
/// <see cref="Channel"/>; every process displays messages whose sender is its server peer, and
/// the world authority also accepts its own locally-delivered emission.
/// </summary>
internal sealed class ChatService : IDisposable
{
    internal const string Channel = "valheimjs:chat";
    private readonly Network _network;
    private readonly NetworkScope _scope;
    internal ChatService(Network network)
    {
        _network = network;
        _scope = network.OpenScope();
        _scope.Channel(Channel).On<string>("message", Handle);
        Plugin.Logger.LogInfo($"Chat service listening on '{Channel}'");
    }

    private void Handle(NetworkMessage message, string text)
    {
        var accepted = message.Sender != 0 && message.Sender == _network.ServerPeer;
        if (!accepted && GameEnvironment.IsServer())
        {
            // A player host delivers its own emission locally; the sender is this process's id.
            accepted = message.Sender == ZNet.GetUID();
        }

        if (!accepted) return;
        try { Show(text); }
        catch (Exception exception) { Plugin.Logger.LogWarning("[ChatService] " + exception.Message); }
    }
    internal static void Show(string text)
    {
        var chat = Chat.instance;
        if (chat == null || string.IsNullOrEmpty(text)) return;
        chat.AddString("Server", text, Talker.Type.Shout);
        Plugin.Logger.LogInfo($"[ChatService] {text}");
    }
    public void Dispose() => _scope.Dispose();
}

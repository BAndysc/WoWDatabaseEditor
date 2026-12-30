using WDE.Common.Database;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// What is said.
public partial class SniffReplayBuilder
{
    // some are told to speak right before the server shows them
    private void AddSaidBefore(UniversalGuid guid, SniffObject speaker)
    {
        foreach (var chat in reply.UnseenChats)
            if (chat.Speaker.Equals(guid))
                AddChat(speaker, chat.Time, chat.Message);
        reply.UnseenChats.RemoveAll(chat => chat.Speaker.Equals(guid));
    }

    private static void AddChat(SniffObject speaker, long time, in ChatMessage message)
    {
        if (IsSaidAlready(speaker, time, message.Text))
            return;
        // (two lines at once are both said)
        if (speaker.Chats.Count > 1 && speaker.Chats.LastValue.IsEmpty && speaker.Chats.LastTimestamp >= time)
            speaker.Chats.RemoveLast();
        speaker.Chats.AddEvent(time, message);
        speaker.Chats.Add(time + Math.Clamp(3000 + message.Text.Length * 55, 5000, 15000), default); // long enough to be read
    }

    /// <summary>The server sends one line several times when it goes to several channels, e.g. an achievement to
    /// those around and to the guild.</summary>
    private static bool IsSaidAlready(SniffObject speaker, long time, string text) =>
        speaker.Chats.Count > 1 && speaker.Chats.GetEntry(speaker.Chats.Count - 2) is var last &&
        time - last.Time <= SameLineMs && last.Value.Text == text;

    private const long SameLineMs = 100;

    /// <summary>The client puts the link of the achievement in, the packet tells of it apart from the text.</summary>
    private static string ReadableText(string text) => text.Replace("the achievement $a", "an achievement", StringComparison.Ordinal);

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketChat packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // who speaks is named with what they say: for many the only word of their name in the sniff
        if (packet.SenderName.ToString() is { Length: > 0 } name)
        {
            if (packet.Sender.Type is UniversalHighGuid.Player)
                reply.PlayerNames.TryAdd(packet.Sender, name);
            else if (IsCreature(packet.Sender.Type))
                reply.CreatureNames.TryAdd(packet.Sender.Entry, name);
        }
        if (packet.IsAddonMessage())
            return false;
        var message = new ChatMessage(basePacket.Number, ReadableText(packet.Text.ToString() ?? ""), (CreatureTextType)packet.Type);
        if (TryGetObject(packet.Sender, out var obj))
        {
            AddChat(obj, time, message);
            GoesOnUntil(obj.Chats.LastTimestamp ?? time);
        }
        else if (!packet.Sender.IsEmpty())
            reply.UnseenChats.Add(new SniffUnseenChat(time, packet.Sender, message));
        return base.Process(in basePacket, in packet);
    }
}

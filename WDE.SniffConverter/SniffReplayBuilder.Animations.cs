using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// Emotes and animation kits.
public partial class SniffReplayBuilder
{
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketEmote packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;

        if (!TryGetObject(packet.Sender, out var obj))
            return false;

        obj.OneShotEmotes.Add(time, new OneShotEmote(basePacket.Number, packet.Emote));

        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectCustomAnim packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.GameObject, out var obj))
            return false;
        obj.GameObjectAnimations.Add(time, new GameObjectAnimation(basePacket.Number, packet.Anim));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectDespawn packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.GameObject, out var obj))
            return false;
        obj.GameObjectAnimations.Add(time, new GameObjectAnimation(basePacket.Number, GameObjectAnimation.Despawn));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectAnimKit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.GameObject, out var obj))
            return false;
        obj.GameObjectAnimations.Add(time, new GameObjectAnimation(basePacket.Number, 0, packet.AnimKit, packet.Maintain));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSetAnimKit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.Unit, out var obj))
            return false;
        obj.AiAnimKit.Add(time, packet.AnimKit);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketOneShotAnimKit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.Unit, out var obj))
            return false;
        obj.OneShotAnimKits.Add(time, new OneShotAnimKit(basePacket.Number, packet.AnimKit));
        return base.Process(in basePacket, in packet);
    }
}

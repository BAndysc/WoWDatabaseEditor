using WDE.Common.Database;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// The names which the server tells.
public partial class SniffReplayBuilder
{
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryPlayerNameResponseWrapper packet)
    {
        foreach (ref var response in packet.Responses.AsSpan())
        {
            if (response.HasData && response.PlayerName.ToString() is { Length: > 0 } name)
                reply.PlayerNames[response.PlayerGuid] = name;
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponse packet)
    {
        if (packet.HasData && packet.Name.ToString() is { Length: > 0 } name)
            reply.CreatureNames[packet.Entry] = name;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponses packet)
    {
        foreach (ref readonly var response in packet.Responses.AsSpan())
        {
            if (response.HasData && response.Name.ToString() is { Length: > 0 } name)
                reply.CreatureNames[response.Entry] = name;
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryGameObjectResponse packet)
    {
        if (packet.HasData && packet.Name.ToString() is { Length: > 0 } name)
            reply.GameObjectNames[packet.Entry] = name;
        if (packet.HasData && packet.Data.Count > 0)
        {
            var data = new int[packet.Data.Count];
            for (int i = 0; i < data.Length; ++i)
                data[i] = packet.Data[i];
            reply.GameObjectData[packet.Entry] = (packet.Type, data);
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryQuestResponse packet)
    {
        if (packet.Title.ToString() is { Length: > 0 } title)
            reply.QuestNames[packet.QuestId] = title;
        if (packet.Objectives.Count > 0)
        {
            var objectives = new SniffQuestObjective[packet.Objectives.Count];
            for (int i = 0; i < objectives.Length; ++i)
            {
                ref readonly var objective = ref packet.Objectives.AsSpan()[i];
                objectives[i] = new SniffQuestObjective((QuestObjectiveType)objective.Type, objective.ObjectId, objective.Amount,
                    objective.Description.ToString() is { Length: > 0 } description ? description : null);
            }
            reply.QuestObjectives[packet.QuestId] = objectives;
        }
        return base.Process(in basePacket, in packet);
    }
}

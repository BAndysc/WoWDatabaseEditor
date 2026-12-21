using System.Collections.Generic;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.PacketViewer.Processing.Processors
{
    public class CreatureGameObjectNameProcessor : PacketProcessor<IEnumerable<(string prefix, string name, uint entry)>>
    {
        protected override IEnumerable<(string prefix, string name, uint entry)> Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponse packet)
        {
            return ("Creature", packet.Name.ToString() ?? "", packet.Entry).ToSingletonList();
        }

        // 12.x answers several creature queries in one packet
        protected override IEnumerable<(string prefix, string name, uint entry)> Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponses packet)
        {
            var names = new List<(string prefix, string name, uint entry)>();
            foreach (ref readonly var response in packet.Responses.AsSpan())
                names.Add(("Creature", response.Name.ToString() ?? "", response.Entry));
            return names;
        }

        protected override IEnumerable<(string prefix, string name, uint entry)> Process(ref readonly PacketBase basePacket, ref readonly PacketQueryGameObjectResponse packet)
        {
            return ("Gameobject", packet.Name.ToString() ?? "", packet.Entry).ToSingletonList();
        }
    }
}
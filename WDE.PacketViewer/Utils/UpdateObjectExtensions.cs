using WowPacketParser.Proto;

namespace WDE.PacketViewer.Utils;

public static class UpdateObjectExtensions
{
    /// <summary>Does the packet say on which map it is? Clients before 4.0.1 don't send it: the parser leaves 0 there when
    /// it doesn't know the map, which is a real map as well.</summary>
    public static bool TellsMap(this ref readonly PacketUpdateObject packet, ulong gameBuild) =>
        packet.MapId != 0 || gameBuild >= (ulong)ClientVersionBuild.V4_0_1_13164;
}

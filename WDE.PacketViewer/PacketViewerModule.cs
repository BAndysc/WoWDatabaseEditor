using System.Runtime.CompilerServices;
using WDE.Module;

[assembly: InternalsVisibleTo("WDE.PacketViewer.Test")]
[assembly: InternalsVisibleTo("WDE.MapSpawns.Test")] // builds replays of packets it makes
namespace WDE.PacketViewer
{
    public class PacketViewerModule : ModuleBase
    {
    }
}
using Prism.Ioc;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing;
using WDE.PacketViewer.Processing.ProcessorProviders;

namespace WDE.SniffRenderer.Rendering;

[AutoRegister]
[SingleInstance]
public class SniffReplyDumperProvider : IDocumentPacketDumperProvider
{
    private readonly IContainerProvider containerProvider;

    public SniffReplyDumperProvider(IContainerProvider containerProvider)
    {
        this.containerProvider = containerProvider;
    }

    public string Name => "Sniff Replay";
    public string Description => "Presents sniffs as 3D";
    public string Extension => "txt";
    public bool RequiresSplitUpdateObject => false;
    public bool IsReplay => true;
    public Task<IPacketDocumentDumper> CreateDumper(IParsingSettings settings) => Task.FromResult<IPacketDocumentDumper>(containerProvider.Resolve<SniffReplayDumper>());
}
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Prism.Ioc;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Indexes a sniff once (all packets) and keeps the result while the document is open and its packets keep their numbers.</summary>
[AutoRegister]
[SingleInstance]
public class SniffEventIndexService
{
    private readonly IContainerProvider containerProvider;
    private readonly ConditionalWeakTable<PacketDocumentViewModel, Index> cache = new();

    /// <param name="IsSplit">the packets have the numbers of the split ones</param>
    /// <param name="Sniff">the events of all the packets</param>
    private sealed record Index(bool IsSplit, Task<SniffEventCollector> Sniff);

    public SniffEventIndexService(IContainerProvider containerProvider)
    {
        this.containerProvider = containerProvider;
    }

    public Task<SniffEventCollector> Get(PacketDocumentViewModel document)
    {
        lock (cache)
        {
            var isSplit = document.IsSplit;
            if (cache.TryGetValue(document, out var known) && known.IsSplit == isSplit && known.Sniff is { IsFaulted: false, IsCanceled: false })
                return known.Sniff;
            var collector = containerProvider.Resolve<SniffEventCollector>();
            collector.ClientMajorVersion = document.ClientMajorVersion;
            var task = document.RunOverAllPackets(collector, CancellationToken.None).ContinueWith(t =>
            {
                t.GetAwaiter().GetResult();
                return collector;
            });
            cache.AddOrUpdate(document, new Index(isSplit, task));
            return task;
        }
    }
}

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
    private readonly SpellsOfDifficulties difficulties;
    private readonly ConditionalWeakTable<PacketDocumentViewModel, Index> cache = new();

    /// <param name="IsSplit">the packets have the numbers of the split ones</param>
    /// <param name="Packets">how many the document had: a live one gets more</param>
    /// <param name="Sniff">the events of all the packets</param>
    private sealed record Index(bool IsSplit, int Packets, Task<SniffEventCollector> Sniff);

    public SniffEventIndexService(IContainerProvider containerProvider, SpellsOfDifficulties difficulties)
    {
        this.difficulties = difficulties;
        this.containerProvider = containerProvider;
    }

    public Task<SniffEventCollector> Get(PacketDocumentViewModel document)
    {
        lock (cache)
        {
            var (isSplit, packets) = (document.IsSplit, document.TotalPacketCount);
            if (cache.TryGetValue(document, out var known) && known.IsSplit == isSplit && known.Packets == packets && known.Sniff is { IsFaulted: false, IsCanceled: false })
                return known.Sniff;
            var collector = containerProvider.Resolve<SniffEventCollector>();
            collector.ClientMajorVersion = document.ClientMajorVersion;
            var run = document.RunOverAllPackets(collector, CancellationToken.None);
            var task = Task.Run(async () =>
            {
                await run;
                await difficulties.UseNormal(collector);
                collector.FinishMoves();
                return collector;
            });
            cache.AddOrUpdate(document, new Index(isSplit, packets, task));
            return task;
        }
    }
}

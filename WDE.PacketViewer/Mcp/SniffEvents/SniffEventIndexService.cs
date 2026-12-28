using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Prism.Ioc;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Indexes a sniff once (all packets) and keeps the result while the document is open.</summary>
[AutoRegister]
[SingleInstance]
public class SniffEventIndexService
{
    private readonly IContainerProvider containerProvider;
    private readonly ConditionalWeakTable<PacketDocumentViewModel, Task<SniffEventCollector>> cache = new();

    public SniffEventIndexService(IContainerProvider containerProvider)
    {
        this.containerProvider = containerProvider;
    }

    public Task<SniffEventCollector> Get(PacketDocumentViewModel document)
    {
        lock (cache)
        {
            if (cache.TryGetValue(document, out var task) && !task.IsFaulted && !task.IsCanceled)
                return task;
            var collector = containerProvider.Resolve<SniffEventCollector>();
            collector.ClientMajorVersion = document.ClientMajorVersion;
            task = document.RunOverAllPackets(collector, CancellationToken.None).ContinueWith(t =>
            {
                t.GetAwaiter().GetResult();
                return collector;
            });
            cache.AddOrUpdate(document, task);
            return task;
        }
    }
}

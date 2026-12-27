using Prism.Ioc;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.ViewModels;

namespace WDE.SniffRenderer.Rendering;

/// <summary>
/// Editor-side adapter: wraps the reusable <see cref="SniffReplayBuilder"/> (in WDE.SniffConverter)
/// as an <see cref="IPacketDocumentDumper"/> and turns the built <see cref="SniffReplay"/> into the
/// 3D document. All the proto->model conversion lives in the base class; only the UI hand-off is here.
/// </summary>
[AutoRegister]
public class SniffReplayDumper : SniffReplayBuilder, IPacketDocumentDumper
{
    private readonly IContainerProvider containerProvider;
    private readonly IParameterFactory parameterFactory;

    public SniffReplayDumper(IContainerProvider containerProvider,
        IAuraSlotTracker auraSlotTracker,
        IDbcSpellService spellService,
        ICachedDatabaseProvider cachedDatabase,
        IWaypointProcessor waypointProcessor,
        IParameterFactory parameterFactory)
        : base(auraSlotTracker, spellService, cachedDatabase, waypointProcessor)
    {
        this.containerProvider = containerProvider;
        this.parameterFactory = parameterFactory;
    }

    private void FindLootNames(SniffReplay replay)
    {
        for (int i = 0; i < replay.PlayerUpdates.Count; ++i)
            if (replay.PlayerUpdates.GetEntry(i).Value.Loot is { } loot)
                foreach (var item in loot.Items)
                    if (parameterFactory.Factory(item.IsCurrency ? "CurrencyTypeParameter" : "ItemParameter").Items is { } names && names.TryGetValue(item.Item, out var name))
                        replay.LootNames[(item.Item, item.IsCurrency)] = name.Name;
    }

    public Task<IDocument> Generate(PacketDocumentViewModel? packetDocumentViewModel)
    {
        var reply = BuildReplay();
        FindLootNames(reply);
        return Task.FromResult<IDocument>(containerProvider.Resolve<FakeSniffDocumentViewModel>((typeof(SniffReplay), reply), (typeof(PacketDocumentViewModel), packetDocumentViewModel)));
    }
}

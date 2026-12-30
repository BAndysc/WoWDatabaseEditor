using Prism.Ioc;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Services;
using WDE.PacketViewer.ViewModels;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>
/// Editor-side adapter: wraps the reusable <see cref="SniffReplayBuilder"/> (in WDE.SniffConverter)
/// as an <see cref="IPacketDocumentDumper"/> and turns the built <see cref="SniffReplay"/> into the
/// 3D document. All the proto->model conversion lives in the base class; only the UI hand-off is here.
/// </summary>
[AutoRegister]
public class SniffReplayDumper : SniffReplayBuilder, IPacketDocumentDumper, IUnfilteredPacketProcessor
{
    private readonly IContainerProvider containerProvider;
    private readonly IParameterFactory parameterFactory;
    private readonly IDatabaseProvider databaseProvider;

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
        databaseProvider = cachedDatabase;
    }

    // the ones which are only in the tables of the client
    private void FindNames(SniffReplay replay)
    {
        for (int i = 0; i < replay.PlayerUpdates.Count; ++i)
        {
            var update = replay.PlayerUpdates.GetEntry(i).Value;
            if (update.Loot is { } loot)
                foreach (var item in loot.Items)
                    FindLootName(replay, item.Item, item.IsCurrency);
            if (update.Gain is { } gain)
                FindLootName(replay, gain.Item.Item, gain.Item.IsCurrency);
            if (update.VendorList is { } vendor)
                foreach (var (item, _) in vendor.Items)
                    FindLootName(replay, item.Item, item.IsCurrency);
            if (update.Credit is { Type: QuestObjectiveType.Item or QuestObjectiveType.Currency } credit)
                FindLootName(replay, (int)credit.ObjectId, credit.Type == QuestObjectiveType.Currency);
            if (update.UpdateKind == PlayerUpdateKind.TextEmote && FindName("TextEmoteParameter", update.TextEmoteId) is { } emote)
                replay.TextEmoteNames[update.TextEmoteId] = emote;
            if (update.UpdateKind == PlayerUpdateKind.AreaExplored && FindName("ZoneAreaParameter", update.AreaId) is { } area)
                replay.AreaNames[update.AreaId] = area;
        }
    }

    private void FindSoundNames(SniffReplay replay)
    {
        for (int i = 0; i < replay.WorldEvents.Count; ++i)
            if (replay.WorldEvents.GetEntry(i).Value is { Kind: SniffWorldEventKind.Sound or SniffWorldEventKind.Music, Id: var sound } &&
                !replay.SoundNames.ContainsKey(sound) && FindName("SoundParameter", sound) is { } name)
                replay.SoundNames[sound] = name;
    }

    // the client asks only once for what an npc says: from then on the texts are not in its sniffs
    private async Task FindNpcTexts(SniffReplay replay)
    {
        for (int i = 0; i < replay.PlayerUpdates.Count; ++i)
        {
            if (replay.PlayerUpdates.GetEntry(i).Value is not { Menu: { Text: not 0 and var id } } || replay.NpcTexts.ContainsKey(id))
                continue;
            var text = await databaseProvider.GetNpcText(id);
            var broadcast = text is { BroadcastTextId: not 0 } ? await databaseProvider.GetBroadcastTextByIdAsync(text.BroadcastTextId) : null;
            replay.NpcTexts[id] = FirstText(broadcast?.Text, broadcast?.Text1, text?.Text0_0, text?.Text0_1);
        }
    }

    private static string FirstText(params ReadOnlySpan<string?> texts)
    {
        foreach (var text in texts)
            if (!string.IsNullOrEmpty(text))
                return text;
        return "";
    }

    private void FindLootName(SniffReplay replay, int item, bool isCurrency)
    {
        if (FindName(isCurrency ? "CurrencyTypeParameter" : "ItemParameter", item) is { } name)
            replay.LootNames[(item, isCurrency)] = name;
    }

    private string? FindName(string parameter, long value) =>
        parameterFactory.Factory(parameter).Items is { } names && names.TryGetValue(value, out var option) ? option.Name : null;

    /// <summary>What the filter of the sniff leaves out is not replayed, but it tells how those who are replayed look,
    /// where they are and on what they ride.</summary>
    public void ProcessUnfiltered(ref PacketHolder unfiltered) => ProcessOther(in unfiltered);

    public bool WantsAfterTheLast(ref readonly PacketHolder unfiltered) => WantsOther(in unfiltered);

    public async Task<IDocument> Generate(PacketDocumentViewModel? packetDocumentViewModel)
    {
        var filter = packetDocumentViewModel is { DisableFilters: false } ? packetDocumentViewModel.FilterData : null;
        var reply = BuildReplay(guid => filter?.ExcludedEntries?.Contains(guid.Entry) == true || filter?.ExcludedGuids?.Contains(guid) == true,
            filter?.ShowsOnlySome() == true ? guid => filter.IncludedEntries?.Contains(guid.Entry) == true || filter.IncludedGuids?.Contains(guid) == true : null);
        FindNames(reply);
        FindSoundNames(reply);
        await FindNpcTexts(reply);
        return containerProvider.Resolve<FakeSniffDocumentViewModel>((typeof(SniffReplay), reply), (typeof(PacketDocumentViewModel), packetDocumentViewModel));
    }
}

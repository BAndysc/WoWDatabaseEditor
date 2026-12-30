using WDE.Common.Database;
using WDE.Common.Services;
using WDE.MapRenderer.Managers;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>How the things of a sniff are called: as the database knows them, else as the server told the client.</summary>
public sealed class ReplayNames
{
    public const string Unknown = "unknown";

    private readonly SniffReplay replay;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ISpellService spellService;
    private readonly DbcManager? dbc;

    public ReplayNames(SniffReplay replay, ICachedDatabaseProvider databaseProvider, ISpellService spellService, DbcManager? dbc)
    {
        this.replay = replay;
        this.databaseProvider = databaseProvider;
        this.spellService = spellService;
        this.dbc = dbc;
    }

    public string Of(UniversalGuid guid) => guid.Type is UniversalHighGuid.Player
        ? replay.PlayerNames.GetValueOrDefault(guid) ?? "Player"
        : ReplayScene.IsGameObject(guid) ? OfGameObject(replay.GetEntry(guid)) : OfCreature(replay.GetEntry(guid));

    /// <summary>With the entry of who has one</summary>
    public string WithEntry(UniversalGuid guid) => guid.Type is not UniversalHighGuid.Player && replay.GetEntry(guid) is > 0 and var entry
        ? $"{Of(guid)} ({entry})"
        : Of(guid);

    public string OfCreature(uint entry) =>
        First(databaseProvider.GetCachedCreatureTemplate(entry)?.Name, replay.CreatureNames.GetValueOrDefault(entry));

    public string OfGameObject(uint entry) =>
        First(databaseProvider.GetCachedGameObjectTemplate(entry)?.Name, replay.GameObjectNames.GetValueOrDefault(entry));

    public string OfQuest(uint quest) =>
        First(databaseProvider.GetCachedQuestTemplate(quest)?.Name, replay.QuestNames.GetValueOrDefault(quest));

    private static string First(string? ofDatabase, string? ofSniff) =>
        !string.IsNullOrEmpty(ofDatabase) ? ofDatabase : !string.IsNullOrEmpty(ofSniff) ? ofSniff : Unknown;

    /// <summary>One which the client's tables don't have (of another build, or only on the server) is told by its number</summary>
    public string OfSpell(uint spell)
    {
        var name = spellService.Exists(spell) ? spellService.GetName(spell) : dbc?.GetSpellName(spell);
        return string.IsNullOrEmpty(name) ? "Spell " + spell : name;
    }

    public string OfLoot(SniffLootItem item) =>
        replay.LootNames.GetValueOrDefault((item.Item, item.IsCurrency)) ?? (item.IsCurrency ? "currency" : "item");
}

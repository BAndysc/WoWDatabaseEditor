using System.Runtime.InteropServices;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.MapRenderer.Managers;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>How the things of a sniff are called: as the database knows them, else as the server told the client.</summary>
public sealed class ReplayNames
{
    private const string Unknown = "unknown";

    private readonly SniffReplay replay;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ISpellService spellService;
    private readonly DbcManager? dbc;
    private readonly Dictionary<(uint Entry, bool IsGameObject), string> namesOfUnnamed = new();
    private readonly Dictionary<(string Name, uint Entry), string> namesWithEntries = new();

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

    /// <summary>At a time: a script can turn a creature into another one</summary>
    public string Of(UniversalGuid guid, long time) => IsAnother(guid, time, out var entry) ? OfCreature(entry) : Of(guid);

    private bool IsAnother(UniversalGuid guid, long time, out uint entry) => (entry = replay.GetEntry(guid, time)) != replay.GetEntry(guid);

    /// <summary>With the entry of who has one, at a time</summary>
    public string WithEntry(UniversalGuid guid, long time)
    {
        var name = Of(guid, time);
        if (guid.Type is UniversalHighGuid.Player || replay.GetEntry(guid, time) is not (> 0 and var entry) ||
            namesOfUnnamed.TryGetValue((entry, ReplayScene.IsGameObject(guid)), out var unnamed) && ReferenceEquals(unnamed, name))
            return name;
        ref var withEntry = ref CollectionsMarshal.GetValueRefOrAddDefault(namesWithEntries, (name, entry), out _);
        return withEntry ??= $"{name} ({entry})";
    }

    public string OfCreature(uint entry) =>
        First(databaseProvider.GetCachedCreatureTemplate(entry)?.Name, replay.CreatureNames.GetValueOrDefault(entry)) ?? OfUnnamed(entry, false);

    public string OfGameObject(uint entry) =>
        First(databaseProvider.GetCachedGameObjectTemplate(entry)?.Name, replay.GameObjectNames.GetValueOrDefault(entry)) ?? OfUnnamed(entry, true);

    // (windows ask in every frame)
    private string OfUnnamed(uint entry, bool isGameObject)
    {
        ref var name = ref CollectionsMarshal.GetValueRefOrAddDefault(namesOfUnnamed, (entry, isGameObject), out _);
        return name ??= (isGameObject ? "Gameobject " : "Creature ") + entry;
    }

    public string OfQuest(uint quest) =>
        First(databaseProvider.GetCachedQuestTemplate(quest)?.Name, replay.QuestNames.GetValueOrDefault(quest)) ?? Unknown;

    private static string? First(string? ofDatabase, string? ofSniff) =>
        !string.IsNullOrEmpty(ofDatabase) ? ofDatabase : !string.IsNullOrEmpty(ofSniff) ? ofSniff : null;

    /// <summary>One which the client's tables don't have (of another build, or only on the server) is told by its number</summary>
    public string OfSpell(uint spell)
    {
        var name = spellService.Exists(spell) ? spellService.GetName(spell) : dbc?.GetSpellName(spell);
        return string.IsNullOrEmpty(name) ? "Spell " + spell : name;
    }

    /// <summary>How far the player is with a quest: "Wolf slain: 3/8"</summary>
    public string OfCredit(uint quest, SniffQuestCredit credit)
    {
        var text = DescriptionOf(quest, credit) ?? credit.Type switch
        {
            QuestObjectiveType.Monster => OfCreature(credit.ObjectId) + " slain",
            QuestObjectiveType.TalkTo => OfCreature(credit.ObjectId),
            QuestObjectiveType.GameObject => OfGameObject(credit.ObjectId),
            QuestObjectiveType.Item => OfLoot(new SniffLootItem((int)credit.ObjectId, false, 1)),
            QuestObjectiveType.Currency => OfLoot(new SniffLootItem((int)credit.ObjectId, true, 1)),
            QuestObjectiveType.LearnSpell => OfSpell(credit.ObjectId),
            QuestObjectiveType.AreaTrigger => OfQuest(quest) + ": place found",
            _ => OfQuest(quest)
        };
        return credit.Required > 0 ? $"{text}: {credit.Count}/{credit.Required}" : text;
    }

    private string? DescriptionOf(uint quest, SniffQuestCredit credit)
    {
        if (replay.QuestObjectives.TryGetValue(quest, out var objectives))
            foreach (var objective in objectives)
                if (objective.Type == credit.Type && objective.ObjectId == credit.ObjectId)
                    return objective.Description;
        return null;
    }

    /// <summary>What the player did with somebody and what came of it, in short</summary>
    public string OfClick(long time, in PlayerUpdate update) => update.UpdateKind switch
    {
        PlayerUpdateKind.SpellClicked => "Click" + OutcomeOf(time, update.GameObject),
        PlayerUpdateKind.UseGameObject => "Use" + OutcomeOf(time, update.GameObject),
        PlayerUpdateKind.GossipOpened => "Talk",
        PlayerUpdateKind.GossipSelected => update.Text == null ? $"Option {update.OptionId}" : $"\"{update.Text}\"",
        PlayerUpdateKind.TextEmote => OfTextEmote(update.TextEmoteId),
        _ => ""
    };

    /// <summary>": rides Wagon (41744), seat 1", nothing when nothing came of a click</summary>
    public string OutcomeOf(long time, UniversalGuid clicked)
    {
        var outcome = ClickOutcome.Find(replay, time, clicked);
        if (outcome.IsNothing)
            return "";
        var text = outcome.Spell != 0 ? $": {OfSpell(outcome.Spell)} ({outcome.Spell})" : ":";
        return outcome.Vehicle.IsEmpty() ? text : $"{text}{(outcome.Spell != 0 ? "," : "")} rides {WithEntry(outcome.Vehicle, time)}, seat {outcome.Seat}";
    }

    public string OfTextEmote(uint textEmote) => replay.TextEmoteNames.GetValueOrDefault(textEmote) ?? "Emote " + textEmote;

    public string OfArea(uint area) => replay.AreaNames.GetValueOrDefault(area) ?? "area " + area;

    /// <summary>With its number</summary>
    public string OfSound(uint sound) => replay.SoundNames.TryGetValue(sound, out var name) ? $"{name} ({sound})" : sound.ToString();

    public string OfLoot(SniffLootItem item) =>
        replay.LootNames.GetValueOrDefault((item.Item, item.IsCurrency)) ?? (item.IsCurrency ? "currency" : "item");
}

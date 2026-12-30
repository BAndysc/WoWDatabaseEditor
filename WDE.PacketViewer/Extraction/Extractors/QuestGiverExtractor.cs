using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.GameEvents;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Who gave a quest to the player and who took it back.</summary>
[AutoRegister]
[SingleInstance]
public class QuestGiverExtractor : ISniffCandidateExtractor
{
    private readonly ICachedDatabaseProvider database;
    private readonly IQuestRelationProvider? relations;
    private readonly IQueryGenerator<CreatureTemplateUpdate> templates;

    public QuestGiverExtractor(ICachedDatabaseProvider database, IEnumerable<IQuestRelationProvider> relations, IQueryGenerator<CreatureTemplateUpdate> templates)
    {
        this.templates = templates;
        this.database = database;
        this.relations = relations.FirstOrDefault();
    }

    public string Kind => "questgiver";
    public string Description => "Creatures and gameobjects which start or end a quest in the sniff, but not in the database";

    public sealed record Relation(bool Starts, bool IsGameObject, uint Entry, uint Quest);

    /// <summary>The relations with the packets they are seen in.</summary>
    public static Dictionary<Relation, List<int>> Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs)
    {
        var result = new Dictionary<Relation, List<int>>();
        foreach (var events in sniffs)
            foreach (var e in events)
            {
                // the windows are enough: the player doesn't have to take the quest or the reward
                bool starts = e.Type is SniffEventType.QuestAccept or SniffEventType.QuestDetails;
                if (!starts && e.Type is not (SniffEventType.QuestReward or SniffEventType.QuestOfferReward) || e.Quest is not { } quest
                    || e.Entry is not { } entry || e.ObjectType is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.GameObject))
                    continue;
                var relation = new Relation(starts, e.ObjectType == UniversalHighGuid.GameObject, entry, quest);
                if (!result.TryGetValue(relation, out var packets))
                    result[relation] = packets = new List<int>();
                packets.Add(e.Packet);
            }
        return result;
    }

    /// <summary>Who takes a quest back by the word of the server, without those the player saw doing it.</summary>
    public static Dictionary<Relation, List<int>> FindNamed(IEnumerable<NamedQuestEnder> enders, IReadOnlyDictionary<Relation, List<int>> seen)
    {
        var result = new Dictionary<Relation, List<int>>();
        foreach (var ender in enders)
        {
            var relation = new Relation(false, ender.IsGameObject, ender.Entry, ender.Quest);
            if (seen.ContainsKey(relation))
                continue;
            if (!result.TryGetValue(relation, out var packets))
                result[relation] = packets = new List<int>();
            packets.Add(ender.Packet);
        }
        return result;
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (relations == null)
            return;
        var spawnEvents = await context.SpawnEventsOf(database);
        var eventQuests = new EventQuests(await relations.GetEventQuests(), quest => database.GetCachedQuestTemplate(quest)?.QuestSortId);
        var seen = Find(context.Sniffs.Select(s => s.Events));
        var named = FindNamed(context.Sniffs.SelectMany(s => s.QuestEnders), seen);
        foreach (var (relation, packets) in seen.Concat(named))
        {
            token.ThrowIfCancellationRequested();
            var name = NameOf(relation.IsGameObject, relation.Entry);
            if (context.OnlyEntry is { } only && relation.Entry != only || name == null || await database.GetQuestTemplate(relation.Quest) is not { } quest)
                continue;
            var type = relation.IsGameObject ? QuestRelationObjectType.GameObject : QuestRelationObjectType.Creature;
            var known = (relation.Starts ? await database.GetQuestStarters(relation.Quest) : await database.GetQuestEnders(relation.Quest))
                .Select(k => new QuestGiver(k.Type, k.Entry)).ToList();
            if (relation.Starts)
                known = known.Union(eventQuests.StartersOf(relation.Quest)).ToList();
            var exists = known.Contains(new QuestGiver(type, relation.Entry));
            if (exists && !context.IncludeExisting)
                continue;
            var verb = relation.Starts ? "starts" : "ends";
            var notes = new List<string>();
            if (exists)
                notes.Add("The database has it already");
            else if (known.Count == 0)
                notes.Add($"Nothing {verb} the quest in the database");
            else
                notes.Add($"In the database it is {string.Join(", ", known.Select(k => $"{NameOf(k.Type == QuestRelationObjectType.GameObject, k.Entry) ?? k.Type.ToString()} ({k.Entry})"))}: " +
                    "both, or one of them instead of the other? It can be the same person in another phase");
            var isOnlyNamed = named.ContainsKey(relation);
            if (isOnlyNamed)
                notes.Add("The server names it as the one who takes the quest back, the player doesn't hand it in there in the sniff");
            // others took over quests in later expansions
            var canBeLater = isOnlyNamed && !exists && known.Count > 0 && context.HasNewerClient;
            if (canBeLater)
                notes.Add("The sniff is of a newer client than the core: the quest can have got another ender since then");
            var gameEvent = relation.Starts && !exists ? eventQuests.Find(relation.Quest, quest.QuestSortId, EventsOf(relation)) : null;
            if (gameEvent is { } holiday)
                notes.Add($"It is offered only during {spawnEvents.Name(holiday)}");
            var withoutFlag = relation.IsGameObject || database.GetCachedCreatureTemplate(relation.Entry) is not { } template || (template.NpcFlags & GameDefines.NpcFlags.QuestGiver) != 0 ? null : template;
            if (withoutFlag != null && !exists)
                notes.Add("The creature has no quest giver npc flag in the database: it gets it as well, without it nobody sees the quest");
            result.Add(new SniffCandidate
            {
                Id = $"questgiver:{verb}:{type}:{relation.Entry}:{relation.Quest}", Kind = Kind, Quest = relation.Quest, Entry = relation.Entry, Packets = packets.Take(SniffCandidate.MaxPackets).ToList(), Notes = notes,
                Confidence = canBeLater ? ExtractionConfidence.Low : known.Count == 0 || exists ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = $"{name} ({relation.Entry}) {verb} \"{quest.Name}\" ({relation.Quest})",
                Details = new { quest = relation.Quest, relation.Starts, inDatabase = known.Select(k => new { type = k.Type.ToString(), entry = k.Entry }).ToList() },
                CreateQuery = exists ? null : _ =>
                {
                    var insert = gameEvent is { } id ? relations.InsertStarter(id, type, relation.Entry, relation.Quest) : relations.Insert(relation.Starts, type, relation.Entry, relation.Quest);
                    if (withoutFlag == null)
                        return Task.FromResult<IQuery?>(insert);
                    var both = Queries.BeginTransaction(DataDatabaseType.World);
                    both.Add(templates.Update(new CreatureTemplateUpdate { Entry = relation.Entry, AddNpcFlags = (uint)GameDefines.NpcFlags.QuestGiver, Comment = name }));
                    both.Add(insert);
                    return Task.FromResult<IQuery?>(both.Close());
                }
            });
        }

        string? NameOf(bool isGameObject, uint entry) => isGameObject ? database.GetCachedGameObjectTemplate(entry)?.Name : database.GetCachedCreatureTemplate(entry)?.Name;

        IReadOnlyList<short> EventsOf(Relation relation) => spawnEvents.UsualOf(relation.IsGameObject, relation.IsGameObject
            ? context.GameObjectSpawns.Of(relation.Entry).Select(s => s.Guid)
            : context.CreatureSpawns.GetValueOrDefault(relation.Entry, []).Select(s => s.Guid));
    }
}

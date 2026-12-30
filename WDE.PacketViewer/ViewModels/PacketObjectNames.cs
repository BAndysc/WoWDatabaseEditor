using System.Collections.Concurrent;
using System.Collections.Generic;
using WDE.Common.Database;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.ViewModels;

/// <summary>How those of a sniff are called: as the sniff tells it, else as the database has them.
/// Learns while the sniff is read, and is asked by the list at the same time.</summary>
public sealed class PacketObjectNames(ICachedDatabaseProvider database)
{
    private readonly ConcurrentDictionary<uint, string> creatures = new();
    // the client asks only for those it doesn't know from before, but a line has the name of who says it
    private readonly ConcurrentDictionary<uint, string> speakers = new();
    private readonly ConcurrentDictionary<uint, string> gameObjects = new();
    private readonly ConcurrentDictionary<uint, string> quests = new();
    private readonly ConcurrentDictionary<UniversalGuid, string> players = new();

    /// <summary>Takes the names out of a packet which has some</summary>
    public void Learn(ref readonly PacketHolder packet)
    {
        switch (packet.KindCase)
        {
            case PacketHolder.KindOneofCase.QueryGameObjectResponse:
                Learn(gameObjects, packet.QueryGameObjectResponse.Entry, packet.QueryGameObjectResponse.Name.ToString());
                break;
            case PacketHolder.KindOneofCase.QueryCreatureResponse:
                Learn(creatures, packet.QueryCreatureResponse.Entry, packet.QueryCreatureResponse.Name.ToString());
                break;
            case PacketHolder.KindOneofCase.QueryCreatureResponses:
                foreach (ref readonly var response in packet.QueryCreatureResponses.Responses.AsSpan())
                    Learn(creatures, response.Entry, response.Name.ToString());
                break;
            case PacketHolder.KindOneofCase.QueryPlayerNameResponse:
                foreach (ref readonly var response in packet.QueryPlayerNameResponse.Responses.AsSpan())
                    if (response.PlayerGuid != default)
                        Learn(players, response.PlayerGuid, response.PlayerName.ToString());
                break;
            case PacketHolder.KindOneofCase.Chat when IsCreature(packet.Chat.Sender.Type) && !speakers.ContainsKey(packet.Chat.Sender.Entry):
                Learn(speakers, packet.Chat.Sender.Entry, packet.Chat.SenderName.ToString());
                break;
            case PacketHolder.KindOneofCase.GossipMessage:
                foreach (ref readonly var quest in packet.GossipMessage.Quests.AsSpan())
                    Learn(quests, quest.QuestId, quest.Title.ToString());
                break;
            case PacketHolder.KindOneofCase.QuestGiverRequestItems:
                Learn(quests, packet.QuestGiverRequestItems.QuestId, packet.QuestGiverRequestItems.QuestTitle.ToString());
                break;
            case PacketHolder.KindOneofCase.QueryQuestResponse:
                Learn(quests, packet.QueryQuestResponse.QuestId, packet.QueryQuestResponse.Title.ToString());
                break;
        }
    }

    private static void Learn<T>(ConcurrentDictionary<T, string> names, T id, string? name) where T : notnull
    {
        if (!string.IsNullOrEmpty(name))
            names[id] = name;
    }

    private static bool IsCreature(UniversalHighGuid type) => type is UniversalHighGuid.Creature or UniversalHighGuid.Pet or UniversalHighGuid.Vehicle;

    private static string? NotEmpty(string? name) => string.IsNullOrEmpty(name) ? null : name;

    public string? NameOf(UniversalGuid guid, uint entry) => guid.Type switch
    {
        UniversalHighGuid.Creature or UniversalHighGuid.Pet or UniversalHighGuid.Vehicle =>
            creatures.GetValueOrDefault(entry) ?? NotEmpty(database.GetCachedCreatureTemplate(entry)?.Name) ?? speakers.GetValueOrDefault(entry),
        UniversalHighGuid.GameObject or UniversalHighGuid.WorldTransaction or UniversalHighGuid.Transport =>
            gameObjects.GetValueOrDefault(entry) ?? NotEmpty(database.GetCachedGameObjectTemplate(entry)?.Name),
        UniversalHighGuid.Player => players.TryGetValue(guid, out var player) ? "Player: " + player : null,
        _ => null
    };

    public string? NameOfQuest(uint quest) => NotEmpty(database.GetCachedQuestTemplate(quest)?.Name) ?? quests.GetValueOrDefault(quest);
}

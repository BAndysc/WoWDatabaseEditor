using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>The place of a spawn in a formation of the database.</summary>
/// <param name="Leader">the guid of the spawn which the others follow, itself for the leader</param>
/// <param name="PathId">of the path which the formation gives to its leader, null = the leader walks its own</param>
public readonly record struct FormationPlace(uint Leader, uint? PathId);

/// <summary>Which spawns walk with others in the database.</summary>
public sealed class SpawnFormations(IReadOnlyDictionary<uint, FormationPlace> places)
{
    /// <returns>null = it walks alone</returns>
    public FormationPlace? Of(uint guid) => places.TryGetValue(guid, out var place) ? place : null;

    /// <summary>It goes where another one goes, so it needs no path.</summary>
    public bool IsFollower(uint guid) => Of(guid) is { } place && place.Leader != guid;

    /// <summary>The formation tells where it goes: it follows, or it leads on the path of the formation.</summary>
    public bool IsLed(uint guid) => IsFollower(guid) || Of(guid)?.PathId != null;
}

/// <summary>Reads the formations with the tables of the current core.</summary>
[AutoRegister]
[SingleInstance]
public class SpawnFormationsLoader(ICachedDatabaseProvider database, IEnumerable<ICreatureFormationConventions> conventions)
{
    /// <summary>creature_linking (CMaNGOS): the slave follows its master.</summary>
    private const uint LinkFollows = 0x200;
    /// <summary>spawn_group_spawn (CMaNGOS)</summary>
    private const int LeaderSlot = 0;

    private readonly ICreatureFormationConventions? conventions = conventions.FirstOrDefault();

    public async Task<SpawnFormations> Load()
    {
        var places = new Dictionary<uint, FormationPlace>();
        if (conventions != null)
            foreach (var row in await database.GetCreatureFormations())
                if (row.LeaderGuid != row.MemberGuid && (row.GroupAi & conventions.Follows) != 0)
                    Link(row.LeaderGuid, row.MemberGuid);

        foreach (var link in await database.GetCreatureLinkingsAsync() ?? [])
            if ((link.Flag & LinkFollows) != 0)
                Link(link.MasterGuid, link.Guid);

        if (await database.GetSpawnGroupFormations() is { Count: > 0 } formations)
        {
            var members = (await database.GetSpawnGroupSpawnsAsync()).Where(s => s.SlotId >= LeaderSlot).ToLookup(s => s.TemplateId);
            foreach (var formation in formations)
                if (members[formation.Id].FirstOrDefault(m => m.SlotId == LeaderSlot) is { } leader)
                    foreach (var member in members[formation.Id])
                        places[member.Guid] = new FormationPlace(leader.Guid, formation.PathId > 0 ? (uint)formation.PathId : null);
        }
        return new SpawnFormations(places);

        void Link(uint leader, uint member)
        {
            places[member] = new FormationPlace(leader, null);
            places.TryAdd(leader, new FormationPlace(leader, null));
        }
    }
}

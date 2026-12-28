using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>Creatures which have to walk together.</summary>
/// <param name="Leader">goes along the path</param>
/// <param name="Followers">where the others walk around it</param>
/// <param name="Members">the spawns of all of them, by their guids</param>
/// <param name="LeaderName">for comments</param>
/// <param name="Name">of all of them, for people</param>
/// <param name="Path">of the leader, null = it has one in the database</param>
public sealed record NewFormation(ICreature Leader, IReadOnlyList<Follower> Followers, IReadOnlyDictionary<uint, ICreature> Members, string? LeaderName, string Name, PatrolPath? Path);

/// <summary>Writes formations into the tables of a core.</summary>
[NonUniqueProvider]
public interface IFormationWriter
{
    /// <param name="formation">to write</param>
    /// <param name="execute">false = the query is only shown: no ids are taken for it</param>
    Task<IQuery?> Write(NewFormation formation, bool execute);

    /// <summary>What the tables can't say exactly.</summary>
    /// <returns>null = nothing</returns>
    string? NoteOf(NewFormation formation);
}

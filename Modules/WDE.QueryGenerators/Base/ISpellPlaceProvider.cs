using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Where a spell goes.</summary>
/// <param name="Map">the id</param>
/// <param name="Position">on the map</param>
/// <param name="Orientation">of who comes there</param>
public readonly record struct SpellPlace(int Map, Vector3 Position, float Orientation);

/// <summary>Some spells go to a place which is not in the client, only in the database: without it the server casts nothing.</summary>
[NonUniqueProvider]
public interface ISpellPlaceProvider
{
    /// <returns>all places of the spell</returns>
    Task<IReadOnlyList<SpellPlace>> GetPlaces(uint spell);

    /// <summary>Replaces the places which the spell has.</summary>
    /// <param name="spell">the spell</param>
    /// <param name="effects">the indexes of the effects which go there</param>
    /// <param name="place">the new one</param>
    /// <param name="comment">for the reader of the query</param>
    IQuery Set(uint spell, IReadOnlyList<int> effects, SpellPlace place, string? comment);
}

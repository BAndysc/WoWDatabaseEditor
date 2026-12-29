using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction;

/// <summary>Something of an entry which the database has nowhere.</summary>
internal readonly record struct NewcomerPlace(bool IsGameObject, uint Entry, int Map, Vector3 Position);

/// <summary>Many different entries without any spawn stand close together: not one of them was forgotten, all came at once, with a game event or a scene.</summary>
internal sealed class NewCamps(IEnumerable<NewcomerPlace> newcomers)
{
    /// <summary>In yards.</summary>
    private const float Around = 40;
    /// <summary>One or two can be missing in any place.</summary>
    private const int LeastOthers = 3;

    private readonly ILookup<int, NewcomerPlace> ofMaps = newcomers.ToLookup(n => n.Map);

    /// <returns>how many other entries came with it, null = it is no camp</returns>
    public int? OthersAround(NewcomerPlace place)
    {
        var others = ofMaps[place.Map].Where(o => (o.IsGameObject, o.Entry) != (place.IsGameObject, place.Entry) && Vector3.Distance(o.Position, place.Position) <= Around)
            .DistinctBy(o => (o.IsGameObject, o.Entry)).Count();
        return others >= LeastOthers ? others : null;
    }
}

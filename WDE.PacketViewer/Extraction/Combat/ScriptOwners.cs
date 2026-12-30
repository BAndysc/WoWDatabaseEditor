using System.Collections.Generic;
using System.Linq;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Those of an entry which did something that the others did not do: the script is theirs, and not of the entry.</summary>
/// <param name="Spawns">the guids in the database</param>
/// <param name="Homeless">where those were seen which have no spawn yet</param>
internal readonly record struct ScriptOwners(IReadOnlyList<uint> Spawns, IReadOnlyList<Vector3> Homeless)
{
    /// <param name="creatures">of the entry</param>
    /// <param name="doers">the guids of the ones which did it</param>
    public static ScriptOwners Of(IEnumerable<SniffedObject> creatures, IReadOnlySet<string> doers)
    {
        var did = creatures.Where(c => doers.Contains(c.GuidString)).ToList();
        return new ScriptOwners([.. did.Where(c => c.DatabaseGuid != null).Select(c => c.DatabaseGuid!.Value).Distinct().Order()],
            [.. did.Where(c => c is { DatabaseGuid: null, IsSummon: false, Position: not null }).Select(c => c.Position!.Value)]);
    }

    /// <summary>The end of a note, empty = nothing is known of them.</summary>
    public string Describe()
    {
        var ofSpawns = Spawns.Count == 0 ? "" : $": give it only to the spawns which did it (guid {Spawns.First(ShownItems.InNote)}), when they have something in common";
        if (Homeless.Count == 0)
            return ofSpawns;
        var places = Homeless.First(ShownItems.InNote, at => $"{at.X:0} {at.Y:0}", ", ");
        return Spawns.Count == 0
            ? $". No spawn of the database did it, but new ones at {places}: add them first, and give the script only to them"
            : $"{ofSpawns}. New ones did it as well, at {places}: add them first, they need the same script";
    }
}

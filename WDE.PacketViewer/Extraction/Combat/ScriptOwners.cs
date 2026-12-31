using System;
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
    /// <summary>All of them have it when they come into sight, and none of the others.</summary>
    public uint? OnlyAura { get; init; }

    /// <summary>One of each can be an accident.</summary>
    private const int EnoughForAura = 2;

    /// <param name="creatures">of the entry</param>
    /// <param name="doers">the guids of the ones which did it</param>
    /// <param name="spell">which they cast: its own aura tells nothing. 0 = none</param>
    public static ScriptOwners Of(IEnumerable<SniffedObject> creatures, IReadOnlySet<string> doers, uint spell = 0)
    {
        var all = creatures.ToLookup(c => doers.Contains(c.GuidString));
        return new ScriptOwners([.. all[true].Select(c => c.DatabaseGuid ?? c.SpawnOfOtherPhase).OfType<uint>().Distinct().Order()],
            [.. all[true].Where(c => c is { DatabaseGuid: null, SpawnOfOtherPhase: null, IsSummon: false, Position: not null }).Select(c => c.Position!.Value)])
        {
            OnlyAura = OnlyAuraOf([.. all[true]], [.. all[false]], spell)
        };
    }

    private static uint? OnlyAuraOf(IReadOnlyList<SniffedObject> doers, IReadOnlyList<SniffedObject> others, uint spell)
    {
        if (doers.Count < EnoughForAura || others.Count < EnoughForAura)
            return null;
        foreach (var aura in AurasOf(doers[0]))
            if (aura != spell && doers.All(unit => AurasOf(unit).Contains(aura)) && !others.Any(unit => AurasOf(unit).Contains(aura)))
                return aura;
        return null;
    }

    private static IReadOnlyList<uint> AurasOf(SniffedObject unit) => unit.First.State?.Auras ?? [];

    /// <param name="nameOf">of a spell</param>
    /// <returns>which ones, with what they have in common</returns>
    public string DescribeNames(Func<uint, string> nameOf) => OnlyAura is { } aura ? $"the ones with the aura {nameOf(aura)}: {Names}" : Names;

    /// <summary>Which ones, e.g. "guid 12, 13 and new ones at 5 6". Empty = nothing is known of them.</summary>
    public string Names => string.Join(" and ", new[]
    {
        Spawns.Count > 0 ? $"guid {Spawns.First(ShownItems.InNote)}" : "", Homeless.Count > 0 ? $"new ones at {Places}" : ""
    }.Where(names => names.Length > 0));

    private string Places => Homeless.First(ShownItems.InNote, at => $"{at.X:0} {at.Y:0}", ", ");

    /// <param name="nameOf">of a spell</param>
    /// <returns>the end of a note, empty = nothing is known of them</returns>
    public string Describe(Func<uint, string> nameOf)
    {
        if (OnlyAura is { } aura)
            return $". They are the ones with the aura {nameOf(aura)}, no other has it: one script of the entry with a condition on that aura is enough, and no spawn needs its own ({Names})";
        var ofSpawns = Spawns.Count == 0 ? "" : $": give it only to the spawns which did it (guid {Spawns.First(ShownItems.InNote)}), when they have something in common";
        if (Homeless.Count == 0)
            return ofSpawns;
        return Spawns.Count == 0
            ? $". No spawn of the database did it, but new ones at {Places}: add them first, and give the script only to them"
            : $"{ofSpawns}. New ones did it as well, at {Places}: add them first, they need the same script";
    }
}

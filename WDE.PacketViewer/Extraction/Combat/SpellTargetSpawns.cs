using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A spell which hit a creature though another one of the entry is closer to the caster: it means this very spawn.</summary>
internal static class SpellTargetSpawns
{
    /// <summary>In yards: the places of the sniff and of the database differ a bit.</summary>
    private const float SurelyCloser = 2;

    /// <returns>the guid in the database, null = the entry says enough, or it is not known</returns>
    public static uint? Find(IEnumerable<SpellHit> hits, SpellTargetEntry target, IReadOnlyDictionary<string, SniffedObject> creatures, IReadOnlyList<ICreature> spawns)
    {
        if (target.Kind != SpellTargetKind.Creature)
            return null;
        uint? only = null;
        var isFarther = false;
        foreach (var hit in hits.Where(h => h.Entry == target))
        {
            if (!creatures.TryGetValue(hit.Target, out var unit) || unit is not { DatabaseCreature: { } spawn and not ChosenCreature, AlternativeSpawns.Count: 0 } || only is { } other && other != spawn.Guid)
                return null;
            only = spawn.Guid;
            if (creatures.TryGetValue(hit.Caster, out var caster) && caster is { Position: { } place } && caster.Map == spawn.Map)
                isFarther |= spawns.Any(s => s.Map == spawn.Map && s.Guid != spawn.Guid && Distance(place, s) + SurelyCloser < Distance(place, spawn));
        }
        return isFarther ? only : null;
    }

    private static float Distance(Vector3 place, ICreature spawn) => Vector3.Distance(place, new Vector3(spawn.X, spawn.Y, spawn.Z));
}

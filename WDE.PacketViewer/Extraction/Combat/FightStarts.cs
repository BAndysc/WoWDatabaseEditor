using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.DBC.Structs;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Finds the creatures which never fight on the server on their own, e.g. trainees who hit a dummy: the player can't attack them, and they don't hate whom they fight in the sniff.</summary>
/// <param name="factions">who hates whom</param>
/// <param name="database">for the factions of the creatures</param>
internal sealed class FightStarts(IFactionTemplateStore factions, ICachedDatabaseProvider database)
{
    /// <param name="creature">who fights in the sniff</param>
    /// <param name="opponents">the entries of the creatures it was seen fighting with</param>
    /// <returns>null = something starts its fights, or it is not known</returns>
    public string? NoteOf(ICreatureTemplate creature, IEnumerable<uint> opponents)
    {
        if (!creature.UnitFlags.HasFlag(GameDefines.UnitFlags.ImmuneToPc) || factions.GetFactionTemplate(creature.FactionTemplate) is not { } own)
            return null;
        ICreatureTemplate? example = null;
        foreach (var opponent in opponents.Distinct().Where(o => o != creature.Entry).Select(database.GetCachedCreatureTemplate))
        {
            if (opponent == null || factions.GetFactionTemplate(opponent.FactionTemplate) is not { } other || IsFightBetween(own, other))
                return null;
            example ??= opponent;
        }
        return example == null ? null : DraftQuestion.Of($"what starts its fights? Players can't attack it, and {example.Name} ({example.Entry}), which it fights in the sniff, is no enemy of its faction: " +
            "the events of a fight never run until a script makes it attack, e.g. after a while out of combat");
    }

    private static bool IsFightBetween(in FactionTemplate one, in FactionTemplate other) => one.IsHostileTo(other) || other.IsHostileTo(one);
}

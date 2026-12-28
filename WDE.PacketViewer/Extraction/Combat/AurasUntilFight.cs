using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <param name="Spell">of the aura</param>
/// <param name="Times">how many fights ended it</param>
/// <param name="Packet">the first end</param>
public readonly record struct AuraUntilFight(uint Spell, int Times, int Packet);

/// <summary>The auras without an end which the creatures of an entry have until they see an enemy, e.g. the one of a creature under the ground.</summary>
public sealed class AurasUntilFight
{
    private const int MinTimes = 2;
    /// <summary>In percent of the ends of the aura.</summary>
    private const int MostEnds = 80;

    private readonly SpellPackets endedByFight = new();
    private readonly Dictionary<uint, int> ends = new();

    /// <summary>The state of one creature.</summary>
    internal sealed class Pending
    {
        public HashSet<uint> Active { get; } = [];
        /// <summary>The last ends, which a fight can explain a moment later.</summary>
        public List<SniffEvent> Ended { get; } = [];
        public long? EnemyAt;
    }

    internal void Add(Pending unit, SniffEvent e, IDbcSpellService spells)
    {
        switch (e)
        {
            case { Type: SniffEventType.AuraApplied, Spell: { } spell, DurationMs: null } when (e.Target == null || e.Target == e.Guid) && spells.Exists(spell) && !spells.HasEnd(spell) && !spells.IsChannel(spell) && !spells.IsStealth(spell):
                unit.Active.Add(spell);
                break;
            case { Type: SniffEventType.AuraRemoved, Spell: { } spell } when unit.Active.Remove(spell):
                ends[spell] = ends.GetValueOrDefault(spell) + 1;
                if (e.TimeMs - unit.EnemyAt <= FightRecorder.SameUpdateMs)
                    endedByFight.Add(spell, e.Packet);
                else
                    unit.Ended.Add(e);
                break;
            case { Type: SniffEventType.AiReaction or SniffEventType.CombatEnter }:
                unit.EnemyAt = e.TimeMs;
                foreach (var ended in unit.Ended)
                    if (e.TimeMs - ended.TimeMs <= FightRecorder.SameUpdateMs)
                        endedByFight.Add(ended.Spell!.Value, ended.Packet);
                unit.Ended.Clear();
                break;
        }
    }

    public IEnumerable<AuraUntilFight> Find() =>
        endedByFight.Spells.Select(spell => new AuraUntilFight(spell, endedByFight.Of(spell)!.Count, endedByFight.Of(spell)![0]))
            .Where(aura => aura.Times >= MinTimes && Amounts.IsAtLeast(aura.Times, ends[aura.Spell], MostEnds));
}

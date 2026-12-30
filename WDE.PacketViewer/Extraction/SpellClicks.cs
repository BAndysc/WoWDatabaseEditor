using System.Collections.Generic;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds the spell which the server cast because the player clicked a creature.</summary>
public static class SpellClicks
{
    /// <summary>The spell which only puts somebody on a vehicle. It is not among the events, the ride is.</summary>
    public const uint RideVehicle = 46598;
    private const int AnswerMs = 1500;

    /// <param name="Packet">the click</param>
    /// <param name="Entry">the clicked creature</param>
    /// <param name="Guid">the clicked creature</param>
    /// <param name="Spell">null = nothing was cast that could come from it</param>
    /// <param name="Flags">who cast it on whom</param>
    /// <param name="BetweenBoth">the clicked creature and the player are the caster and the target: it is hardly something else</param>
    public readonly record struct Click(int Packet, uint Entry, string Guid, uint? Spell, NpcSpellClickFlags Flags, bool BetweenBoth);

    public static List<Click> Find(IReadOnlyList<SniffEvent> events, string? player)
    {
        var result = new List<Click>();
        if (player == null)
            return result;
        // what the player also casts without a click is a spell of the player. (A quest or a talk can put the player on the same vehicle)
        var ownSpells = new HashSet<uint>();
        long lastCause = long.MinValue / 2;
        foreach (var e in events)
        {
            if (e.Type is SniffEventType.PlayerSpellClick or SniffEventType.QuestAccept or SniffEventType.QuestReward or SniffEventType.GossipSelect)
                lastCause = e.TimeMs;
            else if (IsCast(e) && e.Guid == player && e.TimeMs - lastCause > AnswerMs)
                ownSpells.Add(e.Spell!.Value);
        }

        for (int i = 0; i < events.Count; ++i)
        {
            var click = events[i];
            if (click.Type != SniffEventType.PlayerSpellClick || click.Entry is not { } entry || click.Guid is not { } clicked)
                continue;
            SniffEvent? between = null, alone = null;
            bool rides = false;
            for (int j = i + 1; j < events.Count && events[j].TimeMs - click.TimeMs <= AnswerMs && events[j].Type != SniffEventType.PlayerSpellClick; ++j)
            {
                var e = events[j];
                if (e.Type == SniffEventType.VehicleEnter)
                    rides |= e.Guid == player && e.Target == clicked;
                if (!IsCast(e) || e.Guid != player && e.Guid != clicked || ownSpells.Contains(e.Spell!.Value))
                    continue;
                var other = e.Guid == player ? clicked : player;
                if (e.Target == other || e.Targets is { Count: 1 } && e.Targets[0] == other)
                {
                    // the click made the player cast, and a script of the creature answers that
                    if (e.Guid != clicked || alone?.Guid != player)
                        between ??= e;
                }
                else if (e.Target == null || e.Target == e.Guid)
                    alone ??= e;
            }
            // (also of a spell without a target, e.g. a summon: this is how the databases have them)
            const NpcSpellClickFlags playerOnCreature = NpcSpellClickFlags.CasterClicker | NpcSpellClickFlags.TargetClickee;
            if (between != null)
                result.Add(new Click(click.Packet, entry, clicked, between.Spell, between.Guid == player ? playerOnCreature
                    : NpcSpellClickFlags.CasterClickee | NpcSpellClickFlags.TargetClicker, true));
            else if (rides)
                result.Add(new Click(click.Packet, entry, clicked, RideVehicle, playerOnCreature, true));
            else
                result.Add(new Click(click.Packet, entry, clicked, alone?.Spell, alone?.Guid == player ? playerOnCreature : default, false));
        }
        return result;
    }

    private static bool IsCast(SniffEvent e) => e.Type is SniffEventType.SpellCast or SniffEventType.SpellCastStart && e.Spell.HasValue;
}

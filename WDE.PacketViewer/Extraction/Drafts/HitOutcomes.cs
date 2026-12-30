using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What all creatures of an entry do when the same spell of a player hits them: some fight then, the others do something else.</summary>
/// <param name="Attacks">the packets of the hits after which a fight begins</param>
/// <param name="Others">the packets of the other hits</param>
public sealed record HitOutcomes(IReadOnlyList<int> Attacks, IReadOnlyList<int> Others)
{
    /// <summary>A fight which begins so soon after the hit begins because of it.</summary>
    private const int AnswerMs = 3000;
    private const int MaxShownPackets = 4;

    /// <summary>The spell alone doesn't begin a fight, so the script does.</summary>
    public bool IsChoice => Attacks.Count > 0 && Others.Count > 0;

    public string Describe() => $"{Attacks.Count}× it attacks (packets {Show(Attacks)}), {Others.Count}× it does not (packets {Show(Others)})";

    private static string Show(IReadOnlyList<int> packets) => string.Join(", ", packets.Take(MaxShownPackets)) + (packets.Count > MaxShownPackets ? "…" : "");

    /// <param name="events">of the sniff</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="entry">of the creatures which are hit</param>
    /// <param name="spell">of the player</param>
    public static HitOutcomes Of(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, uint entry, uint spell)
    {
        var (attacks, others) = (new List<int>(), new List<int>());
        var fights = new FightTimes(events);
        var known = new HashSet<string>();
        foreach (var e in events)
        {
            if (e.Spell != spell || !SceneTrigger.IsSpellOfPlayer(e))
                continue;
            foreach (var target in e.Target is { } single ? (e.Targets ?? []).Append(single) : e.Targets ?? [])
            {
                if (objects.GetValueOrDefault(target) is not { } info || info.Entry != entry || !info.IsCreature || !known.Add(target))
                    continue;
                var around = fights.Of(target).Where(f => f.EndMs >= e.TimeMs && f.StartMs <= e.TimeMs + AnswerMs).ToList();
                // (it fights already: nobody knows what it would do. And what dies at once can't answer)
                if (around.Exists(f => f.StartMs < e.TimeMs || f.IsDeath && f.EndMs == f.StartMs))
                    continue;
                (around.Count > 0 ? attacks : others).Add(e.Packet);
            }
        }
        return new HitOutcomes(attacks, others);
    }
}

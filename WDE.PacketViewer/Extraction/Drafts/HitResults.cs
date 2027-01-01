using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What came of one hit of a spell of the player.</summary>
/// <param name="Packet">of the hit</param>
/// <param name="Guid">who was hit</param>
/// <param name="Credit">which a script gave for it, null = none</param>
/// <param name="Line">which the creature said, null = none</param>
/// <param name="Auras">of the creature right before the hit</param>
public sealed record HitResult(int Packet, string Guid, uint? Credit, string? Line, IReadOnlySet<uint> Auras);

/// <summary>All hits of a quest spell on the creatures of an entry: some get the credit and others don't, or another one.</summary>
/// <param name="All">in the order of time</param>
public sealed record HitResults(IReadOnlyList<HitResult> All)
{
    private const int CreditMs = 300, LineMs = 1500;
    /// <summary>With fewer hits it can be chance.</summary>
    private const int FewestOfEach = 2;
    private const int MaxShown = 6;

    /// <summary>The ones with a credit, each with a spawn which gives it.</summary>
    public IReadOnlyList<HitResult> Credits => [.. All.Where(r => r.Credit != null).DistinctBy(r => r.Credit)];

    /// <summary>Each time when the player got a credit the creature had it, and it never had it when there was none. null = no aura is like that</summary>
    public uint? AuraOfCredit
    {
        get
        {
            var (with, without) = (All.Where(r => r.Credit != null).ToList(), All.Where(r => r.Credit == null).ToList());
            if (with.Count < FewestOfEach || without.Count < FewestOfEach)
                return null;
            foreach (var aura in with[0].Auras.Order())
                if (with.TrueForAll(r => r.Auras.Contains(aura)) && !without.Exists(r => r.Auras.Contains(aura)))
                    return aura;
            return null;
        }
    }

    /// <param name="events">of the sniff</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="entry">of the creatures which are hit</param>
    /// <param name="spell">of the player</param>
    public static HitResults Of(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, uint entry, uint spell)
    {
        var results = new List<HitResult>();
        var auras = new Dictionary<string, HashSet<uint>>();
        // (what the server does at the hit can be sent before it)
        var next = 0;
        for (int i = 0; i < events.Count; ++i)
        {
            if (events[i] is not { } hit || hit.Spell != spell || !SceneTrigger.IsSpellOfOwnPlayer(hit))
                continue;
            for (; events[next].TimeMs < hit.TimeMs; ++next)
                Follow(events[next]);
            foreach (var target in (hit.Targets ?? []).Prepend(hit.Target).OfType<string>().Distinct())
                if (objects.GetValueOrDefault(target) is { IsCreature: true } info && info.Entry == entry)
                    results.Add(ResultOf(hit, target));
        }
        return new HitResults(results);

        void Follow(SniffEvent e)
        {
            if (e.Guid == null || objects.GetValueOrDefault(e.Guid)?.Entry != entry)
                return;
            if (e.Type is SniffEventType.InRange or SniffEventType.Spawn)
                auras.Remove(e.Guid);
            else if (e is { Type: SniffEventType.AuraApplied, Spell: { } applied })
                (auras.TryGetValue(e.Guid, out var known) ? known : auras[e.Guid] = []).Add(applied);
            else if (e is { Type: SniffEventType.AuraRemoved, Spell: { } removed })
                auras.GetValueOrDefault(e.Guid)?.Remove(removed);
        }

        HitResult ResultOf(SniffEvent hit, string target)
        {
            uint? credit = null;
            string? line = null;
            for (int i = events.FirstAt(hit.TimeMs); i < events.Count && events[i].TimeMs <= hit.TimeMs + LineMs; ++i)
                if (events[i] is { Type: SniffEventType.QuestKillCredit, Guid: null, Id: { } given } && events[i].TimeMs <= hit.TimeMs + CreditMs)
                    credit ??= given;
                else if (events[i] is { Type: SniffEventType.Chat, Text: { Length: > 0 } text } && events[i].Guid == target)
                    line ??= text;
            return new HitResult(hit.Packet, target, credit, line, new HashSet<uint>(auras.GetValueOrDefault(target) ?? []));
        }
    }

    /// <param name="entry">of the creatures</param>
    /// <param name="spell">of the player</param>
    /// <param name="hasCredit">the draft gives one</param>
    /// <param name="spells">for the names</param>
    /// <returns>what one play alone doesn't tell</returns>
    public IEnumerable<string> Describe(uint entry, uint spell, bool hasCredit, IDbcSpellService spells)
    {
        if (hasCredit && Credits is { Count: > 1 } credits)
            yield return DraftQuestion.Of($"The credit after {spells.Named(spell)} is not the same for all creatures {entry}: {credits.ToList().First(MaxShown, c => $"{c.Credit} of {c.Guid} (packet {c.Packet})")}. " +
                $"With the draft each {entry} gives the one of this play: give the scripts to the guids of the spawns, each with its own credit");
        if (AuraOfCredit is not { } aura)
            yield break;
        var without = All.Where(r => r.Credit == null).ToList();
        var says = without.Find(r => r.Line != null)?.Line is { } line ? $"it says '{line}'" : "there is none";
        yield return hasCredit
            ? $"{entry} only gives the credit while it has the aura {spells.Named(aura)} ({All.Count - without.Count} of {All.Count - without.Count} times), without it {says} (packets {without.First(MaxShown, r => r.Packet.ToString())}): " +
              "the event of the draft has that condition. The other answer is a scene of its own, and what gives it the aura as well"
            : $"This is the answer of {entry} without the aura {spells.Named(aura)} ({without.Count} times). With it the player gets a credit (packet {Credits[0].Packet}): the event needs the opposite condition, and that is a scene of its own";
    }
}

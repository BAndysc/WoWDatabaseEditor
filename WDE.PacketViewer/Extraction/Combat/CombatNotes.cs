using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Tells what the casts and the lines in fights are, when they are no timers.</summary>
/// <param name="record">of the creatures of one entry</param>
/// <param name="spells">for the names</param>
internal sealed class CombatNotes(CombatRecord record, IDbcSpellService spells)
{
    private const int ShownLines = 5;
    private const int WithLineMs = 500;
    private readonly List<string> notes = [];

    public IReadOnlyList<string> Write()
    {
        AddLines();
        AddAnswers();
        AddSteps();
        AddStates();
        AddEffects();
        notes.AddRange(FightEmotes.Describe(record.Fights, spells));
        AddDeaths();
        return notes;
    }

    /// <summary>The casts which were interrupted, or ended out of sight: the creature has the spell, but nothing tells its times.</summary>
    public static IEnumerable<string> DescribeUnfinished(CombatRecord record, IDbcSpellService spells)
    {
        foreach (var spell in record.UnfinishedSpells)
            yield return $"Not in the draft: {spells.Named(spell)}. It began to cast it {record.BegunCasts.Of(spell)!.Count.Times()} (first in packet {record.BegunCasts.Of(spell)![0]}), but the end of the cast was never seen: " +
                "it was interrupted, or out of sight. The creature has the spell, look when it begins";
    }

    /// <summary>What it says in fights.</summary>
    private void AddLines()
    {
        foreach (var lines in record.SpellLines.OfSpells)
            notes.Add($"Says {string.Join(" and ", lines.Select(line => string.Join(" or ", line.Texts.Select(t => $"'{t}'"))))} when it casts {spells.Named(lines.Key)}");
        if (record.UnclearLines > 0)
            notes.Add($"Says {record.UnclearLines} lines in a language which the player does not speak (first in packet {record.FirstUnclearLine}): the client got random words, so the texts are not in the draft");
        if (record.SpellLines is { Before: { } before, Others: var waiting })
            notes.Add($"Says always {before.After} after it begins to cast {spells.Named(before.Spell)} ({before.Count} times): {string.Join(", ", waiting.Take(ShownLines).Select(l => $"'{l.Text}'"))}. " +
                "The event of the cast has to wait and then say one of them");
        else if (record.SpellLines.Others.Count > 0)
            notes.Add($"Says in the middle of fights, nothing tells for sure why: {string.Join(", ", record.SpellLines.Others.Take(ShownLines))}. " +
                "See sniff_events: health, a timer, an answer to another creature?");
    }

    /// <summary>The casts which answer to something, and their next steps.</summary>
    private void AddAnswers()
    {
        foreach (var reaction in record.Reactions.Values)
            notes.Add($"{spells.Named(reaction.Spell)} always comes {reaction.Describe(spells.Named(reaction.To))} ({reaction.Count} times, " +
                $"packet {record.AllCasts.Of(reaction.Spell)?[0]}): an event of that hit casts it, and not a timer of the fight{reaction.UnexplainedNote}");
        foreach (var step in record.StepsOfReactions)
            notes.Add($"{spells.Named(step.Spell)} always comes {step.After} after it casts {spells.Named(step.First)} ({step.Count} times): the next step of that answer, and not a timer of the fight");
        foreach (var step in record.StepsOfAnyTime)
            notes.Add($"Left out: {spells.Named(step.Spell)}. It always comes {step.After} after {spells.Named(step.First)} ({step.Count} times, also outside of fights): the next step of that, and not a timer of the fight");
    }

    /// <summary>The casts which are steps of scenes.</summary>
    private void AddSteps()
    {
        foreach (var step in record.StepsOfFights)
            notes.Add($"Left out: {spells.Named(step.Spell)}. It always comes {step.After} after {spells.Named(step.First)} ({step.Count} times, first in packet {record.PacketsOf(step.Spell).First()}), " +
                "which has no regular pauses: one event does both, the second one after a wait, and no timer of its own");
        foreach (var spell in record.CommonSpells)
            notes.Add($"Left out: {spells.Named(spell)}. Several creatures cast it in the same moment, again and again (first in packet {record.PacketsOf(spell).First()}), in and out of fights: " +
                "one signal makes all of them cast it, e.g. data which an invisible creature sends, and no timer of a fight");
        foreach (var spell in record.SpellsBetweenFights)
            notes.Add($"Left out: {spells.Named(spell)}. It comes when a fight is over or right before one begins, without an enemy in sight ({record.Moments[spell].AtEnter + record.Moments[spell].AtExit + record.Moments[spell].InPeace} of {record.Moments[spell].All} casts, " +
                $"first in packet {record.PacketsOf(spell).First()}): an event outside of fights casts it, and it can be what starts the fight");
        foreach (var spell in record.SpellsAfterDeaths)
            notes.Add($"Left out: {spells.Named(spell)}. All {record.PacketsOf(spell).Count()} casts came right after somebody died (first in packet {record.PacketsOf(spell).First()}): " +
                "a kill event when the creature killed them, or what it does before its next enemy, and no timer");
        foreach (var spell in record.SpellsAfterLines)
            notes.Add($"Left out: {spells.Named(spell)}. It always begins {(record.Moments[spell].SinceLine.Max() <= WithLineMs ? "together with" : $"{TimeRange.Of(record.Moments[spell].SinceLine)} after")} a line of its own ({record.Moments[spell].All} times, first in packet {record.PacketsOf(spell).First()}), " +
                "also outside of fights: what makes it speak makes it cast, too, e.g. somebody it sees. sniff_scene_draft from the line on drafts both");
        foreach (var spell in record.FarewellSpells)
            notes.Add($"{spells.Named(spell)} is cast only {(CombatObserver.IsAtExit(record, spell) ? "in the moment in which it stops to fight" : "right before it despawns or dies")} " +
                $"(packet {record.PacketsOf(spell).First()}): it belongs to what makes the creature leave, and not to the fight");
        if (record.StepSpells.Count > 0)
            notes.Add($"{string.Join(" and ", record.StepSpells.Select(s => spells.Named(s)))}: cast once, in the same moment as each other (packet {record.PacketsOf(record.StepSpells[0]).First()}). " +
                "Rather a step of a scene in the fight than timers, so they are not drafted: see with sniff_events what comes before them");
        foreach (var spell in record.ChangeSpells)
            notes.Add($"{spells.Named(spell)}: cast only in the moment in which a script gives it another faction, or its passenger leaves (packet {record.PacketsOf(spell).First()}): a step of a scene and no timer, so it is not drafted");
        if (record.FeignedDeathSpells.Count > 0)
            notes.Add($"It seems to die, and casts without health {spells.Named(record.FeignedDeathSpells)} (packet {record.PacketsOf(record.FeignedDeathSpells[0]).First()}): " +
                "the steps of a scene, which begins when its health would be 0. They are not drafted: sniff_scene_draft from that packet on drafts them. " +
                "Something has to keep it alive until then, and its other spells have to stop");
        if (record.SpellsWithFeignedDeath.Count > 0)
            notes.Add($"Left out: {spells.Named(record.SpellsWithFeignedDeath)}. In fights this comes only in the moment in which the creature begins to seem dead " +
                $"(packet {record.PacketsOf(record.SpellsWithFeignedDeath[0]).First()}): steps of one scene, and no timers. sniff_scene_draft from that packet on drafts them");
        if (record.CastWhileControlled.Spells.ToList() is { Count: > 0 } controlled)
            notes.Add($"Cast on its own while a player controls it: {spells.Named(controlled)} (packet {controlled.Min(s => record.CastWhileControlled.Of(s)![0])}). " +
                "More likely the steps of a scene than timers of a fight, see sniff_events. In SmartAI only events with the flag 'while charmed' occur then");
        if (record.SpellsAfterSurrender.Count > 0)
            notes.Add($"{spells.Named(record.SpellsAfterSurrender)}: cast only after it gives up (packet {record.AllCasts.Of(record.SpellsAfterSurrender[0])![0]}), so a step of that scene");
        foreach (var spell in record.SpellsBeforeFights)
            notes.Add($"{spells.Named(spell)} is cast right before a fight begins on somebody it was not seen fighting with ({string.Join(", ", record.TargetEntries.GetValueOrDefault(spell) ?? [])}, packet {record.CastsOnBystanders.Of(spell)![0]}): " +
                "a step of a scene or an answer to that creature, so it is not drafted");
        foreach (var spell in record.PreparingSpells)
            notes.Add($"{spells.Named(spell)} is cast on itself some time before a fight begins ({record.Moments[spell].BeforeFight} of {record.Moments[spell].All} times, packet {record.PacketsOf(spell).First()}): " +
                "what starts the fight makes it cast, e.g. an option of its gossip. It is not drafted: see sniff_events");
    }

    /// <summary>What changes in the creature before, in and after its fights.</summary>
    private void AddStates()
    {
        foreach (var spell in record.KeptAuras)
            notes.Add($"Left out: {spells.Named(spell)}. {record.AurasInPeace.Of(spell)!.Count} creatures had the aura already when they came into sight, outside of fights: it always has it, " +
                "so it belongs to the addon of the creature (sniff_extract_candidates, kind addon) or to an event of its spawn, and not to a fight");
        foreach (var ofSpell in record.Fights.SelectMany(f => f.Breaks).GroupBy(b => b.Spell))
            notes.Add($"It does not attack while it has {spells.Named(ofSpell.Key)} ({ofSpell.Count()} times, for {TimeRange.Of([.. ofSpell.Select(b => (int)b.LengthMs)])}): " +
                "a phase or a scene of the fight. The timers of the draft leave that time out, but nothing in the draft stops the attacks then");
        if (record.SpawnFaction is { } becomes)
            notes.Add($"Takes the faction {becomes.Faction} {becomes.After} after its spawn ({becomes.Count} times, packet {becomes.Packet}), which the draft does not add, unless the script which is there does it already: without it the creature can be friendly and never fight. " +
                $"An event of the spawn has to do it, sniff_scene_draft with the actor {becomes.Guid} drafts it");
        if (record.QuietDeaths is { Timer: { } dies } deaths)
            notes.Add(DraftQuestion.Of($"It dies by itself {dies} after its spawn ({deaths.Count} times, first in packet {deaths.FirstPacket}), nobody fought it. The draft does not do that: " +
                "a timer from its spawn on has to kill it, unless a spell or the script which is there does it already"));
        if (record.TimedStates.Find().ToList() is { Count: > 0 } states)
            notes.Add($"Something changes always the same time after its spawn, before anybody fights it: {string.Join(", ", states.Select(s => $"{s.What} after {s.After} ({s.Count} times, first in packet {s.FirstPacket})"))}. " +
                "The draft does not do that: a list which starts with the spawn, or the end of its way, has to, unless the script which is there does it already. sniff_scene_draft from its spawn on drafts it");
        if (record.Enablers.Describe(record.SpawnFaction?.Faction) is { } enabled)
            notes.Add(enabled);
        foreach (var (spell, times, packet) in record.AurasUntilFight.Find())
            notes.Add($"{spells.Named(spell)} is on it until its fight begins ({times} times, first in packet {packet}): when the script has no event of the aggro which removes it, it needs one, " +
                "and one of the reset which gives it back, unless the aura ends in fights on its own");
    }

    /// <summary>What something else casts.</summary>
    private void AddEffects()
    {
        foreach (var (spell, channel, count) in record.Ticks)
            notes.Add($"Left out: {spells.Named(spell)}. It comes only while the creature {(spells.IsEndlessAura(channel) ? "has the aura" : "channels")} {spells.Named(channel)} ({count} times, first in packet {record.PacketsOf(spell).First()}): " +
                "a tick of that, and no timer. Check that the core has a script for it when the data of the spell does not cast it");
        if (record.UnexplainedCasts.Count > 0)
            notes.Add($"Not in the draft, marked as cast by something else, and nothing which was seen does it: {string.Join(", ", record.UnexplainedCasts.Select(s =>
                $"{spells.Named(s)} {record.TriggeredCasts.Of(s)!.Count} times, first in packet {record.TriggeredCasts.Of(s)![0]}"))}. An effect which only the server knows, or a script casts it as triggered");
        foreach (var spell in record.UnexplainedCasts)
            if (record.TriggeredPauses.TryGetValue(spell, out var pauses) && TriggeredTimer.Of(pauses) is { } pause)
                notes.Add(DraftQuestion.Of($"{spells.Named(spell)} comes again after {pause} in fights ({pauses.Count} times), as regular as a timer: add an event which casts it with the triggered flag, unless the core does it already"));
    }

    /// <summary>The casts in the moment of a death.</summary>
    private void AddDeaths()
    {
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.EndOfSpell))
            notes.Add($"{spells.Named(death.Spell)} comes with the death only when the creature cast {spells.Named(death.EndOf!.Value)} before (packet {death.Packets[0]}): " +
                "the end of that spell casts it, and no event of the death");
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.NeedsAura))
            notes.Add($"{spells.Named(death.Spell)} comes with the death only when the creature has the aura {spells.Named(death.Aura!.Value)} ({death.Deaths} deaths, packet {death.Packets[0]}): " +
                "an event of the death alone would cast it too often, so it is not drafted. A script which knows of the aura is needed");
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.Unclear))
            notes.Add($"{spells.Named(death.Spell)} was cast only in the moment of a death (packet {death.Packets[0]}), " +
                "too few times to tell if the death makes it: it is not drafted");
    }
}

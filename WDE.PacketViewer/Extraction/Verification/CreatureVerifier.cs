using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares what the script of a creature does on its own with what the creatures did in the sniffs. The fights of
/// a sniff are short and few, so what was not seen is only a mistake when it had to be seen.</summary>
public static class CreatureVerifier
{
    /// <summary>With fewer it can be a step of something.</summary>
    private const int EnoughRenewals = 3;
    private const int ShownCasts = 6;
    private const int ShownLines = 3;

    /// <param name="script">of the creature</param>
    /// <param name="fights">of the sniffs</param>
    /// <param name="ambient">what it did outside of fights, null = nothing</param>
    /// <param name="spells">of the client of the core</param>
    /// <param name="emotes">for the names</param>
    /// <param name="hasNewerClient">a sniff is of a later expansion than the core</param>
    public static CreatureVerification Verify(ScriptedCreature script, CombatRecord fights, AmbientRecord? ambient, IDbcSpellService spells, EmoteNames emotes, bool hasNewerClient = false)
    {
        var comparison = new CreatureComparison(script.In(fights.Modes), fights, ambient, spells, emotes) { HasNewerClient = hasNewerClient };
        var events = new EventVerifier(comparison);
        events.VerifyDifficulties();
        new CastVerifier(comparison).Verify();
        new LineVerifier(comparison, new CastTimes(comparison)).Verify();
        new AmbientVerifier(comparison).Verify();
        events.VerifyStarted();
        events.VerifyCredits();
        events.VerifyOthers();
        TellOtherCasts(comparison);
        TellOtherLines(comparison);
        return ResultOf(comparison);
    }

    /// <summary>What it cast, and what is neither in the script nor told somewhere else: too rare for a timer, or a part of a scene.</summary>
    private static void TellOtherCasts(CreatureComparison comparison)
    {
        var (script, fights, spells) = (comparison.Script, comparison.Fights, comparison.Spells);
        var known = script.Casts.Select(c => c.Spell).Concat(script.CastsElsewhere).Concat(script.Ambient.Select(a => a.Action.Spell)).ToHashSet();
        known.UnionWith(known.SelectMany(spells.TriggeredSpells).ToList());
        known.UnionWith(comparison.Missing.Select(m => m.Spell).OfType<uint>());
        known.UnionWith(comparison.Checks.Select(c => c.RightSpell).OfType<uint>());
        known.UnionWith(fights.DeathSpells.Select(d => d.Spell));
        known.UnionWith(fights.FollowingSpells.Keys);
        known.UnionWith(fights.Reactions.Keys);
        known.UnionWith(fights.Ticks.Select(t => t.Spell));
        known.UnionWith(fights.SpellsAfterLines);
        known.UnionWith(fights.KeptAuras);
        known.UnionWith(fights.SpellsWithFeignedDeath);
        known.UnionWith(fights.StepsOfFights.Select(s => s.Spell));
        known.UnionWith(comparison.Ambient?.AnswersToSeveral.Select(a => a.Reaction.Spell) ?? []);
        known.UnionWith(comparison.Ambient?.StepsOfAnswers.Select(s => s.Spell) ?? []);
        known.UnionWith(fights.SpellsBeforeFights);
        known.UnionWith(fights.StepsOfAnyTime.Select(s => s.Spell));
        known.UnionWith(fights.PreparingSpells);
        known.UnionWith(comparison.Ambient?.Answers.Keys ?? Enumerable.Empty<uint>());
        known.UnionWith(comparison.Ambient?.EndlessChannels.Select(c => c.Spell) ?? []);
        known.UnionWith(fights.FarewellSpells);
        known.UnionWith(fights.StepSpells);
        known.UnionWith(fights.ChangeSpells);
        known.UnionWith(fights.FeignedDeathSpells);
        known.UnionWith(fights.SpawnSpells.Keys);
        known.UnionWith(fights.UnknownSpells);
        known.UnionWith(script.CastsOfOthers.Keys);

        // the cast itself is not in the sniff when nobody saw the creature yet
        foreach (var aura in fights.AurasOfEachSpawn(spells).Where(a => !known.Contains(a.Spell)))
            comparison.AddNote($"It has {spells.Named(aura.Spell)} each time when it spawns ({aura.Times} times, packet {fights.SpawnAuras.Of(aura.Spell)![0]}), and neither the script nor creature_template_addon gives it");

        // (what comes with the start of a fight is often told right before it)
        var onlyOfFights = script.Casts.Where(c => c.How?.Cast is CombatCast.Timed or CombatCast.Range or CombatCast.LowHealth).Select(c => c.Spell).Where(s => fights.AllCasts.Contains(s) && !fights.Spells.ContainsKey(s) && !fights.SpellsBeforeFights.Contains(s) && !fights.DeathSpells.Any(d => d.Spell == s)
            && !fights.SpawnSpells.ContainsKey(s) && script.Ambient.All(a => a.Action.Spell != s) && !script.CastsElsewhere.Contains(s)).Distinct().ToList();
        if (onlyOfFights.Count > 0)
            comparison.AddNote($"The script casts it in fights, but it was only seen outside of them: {string.Join(", ", onlyOfFights.Select(s => $"{spells.Named(s)} {fights.AllCasts.Of(s)!.Count} times (packet {fights.AllCasts.Of(s)![0]})"))}. " +
                               "Check with sniff_events what makes the creature cast it then");

        var others = fights.AllCasts.Spells.Where(s => !known.Contains(s)).Select(s => (Spell: s, Packets: fights.AllCasts.Of(s)!)).OrderBy(c => c.Packets[0]).ToList();
        // nothing of a scene: whenever it is gone they do it again
        foreach (var again in others.ToList())
            if (spells.IsOnlyEndlessAura(again.Spell) && comparison.Ambient?.Actions.GetValueOrDefault(AmbientKey.Of(again.Spell)) is { ReplacesItsAura: true, Intervals: { Count: >= EnoughRenewals } pauses } seen
                && AmbientPlanner.TimerOf(pauses) is var timer && timer.Max <= timer.Min * AmbientObservation.MaxSpread)
            {
                comparison.AddNote($"Casts {spells.Named(again.Spell)} on itself every {timer}, {seen.Count} times by {seen.Units.Count.Creatures()} (packet {again.Packets[0]}), though the aura never ends: " +
                                   (seen.IsShownAgain ? "each cast shows its effect again, so a timer outside of fights does it, and it is no aura of creature_template_addon"
                                       : "the server only renews it, so it belongs to the auras of creature_template_addon, and no timer casts it"));
                others.Remove(again);
            }
        foreach (var arrival in others.Where(c => comparison.Ambient?.SpellsOfArrivals.Contains(c.Spell) == true).ToList())
        {
            comparison.AddNote($"Casts {spells.Named(arrival.Spell)} soon after it comes to a place ({arrival.Packets.Count} times, packet {arrival.Packets[0]}): " +
                               $"no timer does that, but scripts of the points of its path (sniff_extract_candidates with kind '{PathScriptExtractor.KindName}'). When that has nothing for it, what it does there is a scene: sniff_scene_draft from that packet on");
            others.Remove(arrival);
        }
        if (others.Where(c => c.Packets.Count >= EnoughRenewals && spells.IsOnlyEndlessAura(c.Spell) && spells.IsOnCaster(c.Spell)).ToList() is { Count: > 0 } renewed)
        {
            comparison.AddNote($"Casts on itself, and never ends: {string.Join(", ", renewed.Select(c => $"{spells.Named(c.Spell)} {c.Packets.Count} times (packet {c.Packets[0]})"))}. " +
                               "It renews the aura when it was lost, e.g. after a fight: rather an event which repeats outside of fights than a part of a scene, or an aura of creature_template_addon when it only has it from its spawn on");
            others.RemoveAll(renewed.Contains);
        }
        foreach (var late in others.ToList())
            if (comparison.Ambient?.Actions.GetValueOrDefault(AmbientKey.Of(late.Spell))?.LateAfterSpawn is { } after)
            {
                comparison.AddNote($"Also cast, but not in the script: {spells.Named(late.Spell)} {late.Packets.Count} times (packet {late.Packets[0]}), always {after} after the spawn. " +
                                   "It is a step of what starts with the spawn, so it belongs to that list and has no timer of its own: sniff_scene_draft from the spawn on shows all of it");
                others.Remove(late);
            }
        if (others.Count == 0)
            return;
        var shown = others.Take(ShownCasts).Select(c => $"{spells.Named(c.Spell)} {c.Packets.Count} times (packet {c.Packets[0]})");
        comparison.AddNote($"Also cast, but not in the script: {string.Join(", ", shown)}{(others.Count > ShownCasts ? $" and {others.Count - ShownCasts} more" : "")}. " +
                           "Rather a part of a scene, or an answer to something, than a timer: see sniff_events");
    }

    /// <summary>What it says outside of fights, and what is neither in the script nor told somewhere else.</summary>
    private static void TellOtherLines(CreatureComparison comparison)
    {
        if (comparison.Ambient is not { } ambient || !ambient.Actions.TryGetValue(AmbientKey.Lines, out var said))
            return;
        var script = comparison.Script;
        var known = script.Ambient.SelectMany(a => a.Action.Line?.Texts ?? []).Concat(comparison.Missing.Select(m => m.Text).OfType<string>()).ToList();
        var others = said.Lines.Where(l => !script.Says(l.Key) && !script.LinesOfOthers.ContainsKey(l.Key) && !known.Exists(text => SceneText.Same(text, l.Key))).ToList();
        if (others.Count == 0 || comparison.Missing.Any(m => m.IsOfLines))
            return;
        var shown = others.Take(ShownLines).Select(l => $"'{l.Key}' {l.Value.Count} times (packet {l.Value.First.Packet})");
        comparison.AddNote($"Also says outside of fights, but not in the script: {string.Join(", ", shown)}{(others.Count > ShownLines ? $" and {others.Count - ShownLines} more" : "")}. " +
                           "A part of a scene (sniff_extract_candidates), or a timer which is too rare to tell");
    }

    private static CreatureVerification ResultOf(CreatureComparison comparison)
    {
        var (script, fights, checks) = (comparison.Script, comparison.Fights, comparison.Checks);
        if (fights.SurrenderNote is { } surrender)
            comparison.AddNote(surrender);
        var confirmed = checks.Count(c => c.Result == VerificationResult.Confirmed);
        var plausible = checks.Count(c => c.Result == VerificationResult.Plausible);
        var notCompared = checks.Count(c => c.Result == VerificationResult.CantTell);
        var compared = checks.Count - notCompared + comparison.Missing.Count;
        if (compared > 0 && notCompared >= compared)
            comparison.AddNote($"Only {compared} things could be compared, {notCompared} not (CantTell, each tells why): the score is only about the compared ones");
        return new CreatureVerification
        {
            Origin = script.Origin, Events = script.Events, Fights = fights.Fights.Count, Deaths = fights.Deaths,
            Confirmed = confirmed, Plausible = plausible, WithReservation = checks.Count(c => c.HasReservation), NotCompared = notCompared, Score = Amounts.Percent(confirmed + plausible, compared),
            Checks = checks.OrderBy(c => c.Place.Part).ThenBy(c => c.Place.Index).ToList(), Missing = comparison.Missing,
            Notes = script.Notes.Concat(fights.LineNotes.Where(note => !script.Dies || note != fights.QuietDeaths.Question)).Distinct().ToList()
        };
    }
}

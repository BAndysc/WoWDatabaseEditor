using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares what the script of a creature does on its own with what the creatures did in the sniffs. The fights of
/// a sniff are short and few, so what was not seen is only a mistake when it had to be seen.</summary>
public static class CreatureVerifier
{
    private const int ShownCasts = 6;

    public static CreatureVerification Verify(ScriptedCreature script, CombatRecord fights, AmbientRecord? ambient, IDbcSpellService spells)
    {
        var comparison = new CreatureComparison(script.In(fights.Modes), fights, ambient, spells);
        var events = new EventVerifier(comparison);
        events.VerifyDifficulties();
        new CastVerifier(comparison).Verify();
        new LineVerifier(comparison, new CastTimes(comparison)).Verify();
        new AmbientVerifier(comparison).Verify();
        events.VerifyStarted();
        events.VerifyOthers();
        TellOtherCasts(comparison);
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
        known.UnionWith(fights.SpellsBeforeFights);
        known.UnionWith(comparison.Ambient?.Answers.Keys ?? Enumerable.Empty<uint>());
        known.UnionWith(fights.FarewellSpells);
        known.UnionWith(fights.StepSpells);
        known.UnionWith(fights.FeignedDeathSpells);
        known.UnionWith(fights.SpawnSpells.Keys);
        known.UnionWith(fights.UnknownSpells);

        var others = fights.AllCasts.Spells.Where(s => !known.Contains(s)).Select(s => (Spell: s, Packets: fights.AllCasts.Of(s)!)).OrderBy(c => c.Packets[0]).ToList();
        if (others.Count == 0)
            return;
        var shown = others.Take(ShownCasts).Select(c => $"{spells.Named(c.Spell)} {c.Packets.Count} times (packet {c.Packets[0]})");
        comparison.AddNote($"Also cast, but not in the script: {string.Join(", ", shown)}{(others.Count > ShownCasts ? $" and {others.Count - ShownCasts} more" : "")}. " +
                           "Rather a part of a scene, or an answer to something, than a timer: see sniff_events");
    }

    private static CreatureVerification ResultOf(CreatureComparison comparison)
    {
        var (script, fights, checks) = (comparison.Script, comparison.Fights, comparison.Checks);
        if (fights.SurrenderNote is { } surrender)
            comparison.AddNote(surrender);
        var confirmed = checks.Count(c => c.Result == VerificationResult.Confirmed);
        var notCompared = checks.Count(c => c.Result == VerificationResult.CantTell);
        var compared = checks.Count - notCompared + comparison.Missing.Count;
        if (compared > 0 && notCompared >= compared)
            comparison.AddNote($"Only {compared} things could be compared, {notCompared} not (CantTell, each tells why): the score is only about the compared ones");
        return new CreatureVerification
        {
            Origin = script.Origin, Events = script.Events, Fights = fights.Fights.Count, Deaths = fights.Deaths,
            Confirmed = confirmed, NotCompared = notCompared, Score = Amounts.Percent(confirmed, compared),
            Checks = checks.OrderBy(c => c.Place.Part).ThenBy(c => c.Place.Index).ToList(), Missing = comparison.Missing,
            Notes = script.Notes.Concat(fights.LineNotes).Distinct().ToList()
        };
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using static WDE.PacketViewer.Extraction.Verification.VerificationLimits;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares the spells which the script casts in fights, at the spawn and at the death.</summary>
internal sealed class CastVerifier(CreatureComparison comparison)
{
    private const int Always = CombatSpell.Always;
    internal const int EnoughSpawns = CombatRecord.EnoughSpawns;
    /// <summary>With more deaths a script which always casts can't be right when only some deaths have it.</summary>
    private const int EnoughDeaths = 5;
    /// <summary>From the aggro to the death by one hit.</summary>
    private const int AtOnceMs = 100;

    private readonly ScriptedCreature script = comparison.Script;
    private readonly CombatRecord fights = comparison.Fights;
    private readonly IDbcSpellService spells = comparison.Spells;
    private readonly CastTargets targets = new(comparison);
    private readonly CastTimes times = new(comparison);

    public void Verify()
    {
        foreach (var casts in script.Casts.GroupBy(c => c.Spell).Select(c => c.ToList()))
            for (int i = 0; i < casts.Count; ++i)
            {
                var part = comparison.Part(casts[i].Place, $"{casts[i].Describe()} {spells.Named(casts[i].Spell)}");
                if (TwinOf(casts, i) is { } twin)
                    VerifyTwin(part, casts[i], twin);
                else
                    VerifyCast(part, casts[i], casts.Count == 1);
            }
        AddMissing();
    }

    // ---- not in the script -------------------------------------------------------------------------

    private void AddMissing()
    {
        var scripted = script.Casts.Select(c => c.Spell).Concat(script.CastsElsewhere).Concat(script.Ambient.Where(a => a.AlsoInFights).Select(a => a.Action.Spell)).ToHashSet();
        // a spell which a scripted one casts
        scripted.UnionWith(scripted.SelectMany(spells.TriggeredSpells).ToList());
        scripted.UnionWith(comparison.Checks.Where(c => c.Result == VerificationResult.CantTell).Select(c => c.RightSpell).OfType<uint>());

        foreach (var (spell, seen) in fights.Spells)
            if (!scripted.Contains(spell))
                AddMissing(spell, $"casts {spells.Named(spell)} in fights", fights.PacketsOf(spell), TimesOf(seen));
        foreach (var (spell, seen) in fights.Spells)
            if (seen.Sides is { OnFriends: var onFriends } && script.HealsOnlyItself(spell))
                AddMissing(spell, $"casts {spells.Named(spell)} on hurt friends, not only on itself", fights.PacketsOf(spell), TimesOf(onFriends));
        foreach (var (spell, first) in fights.FollowingSpells)
            if (!scripted.Contains(spell) && !spells.IsPartOf(spell, first))
                comparison.AddNote($"Not in the script: {spells.Named(spell)}. It always came at once after {spells.Named(first)} (packet {fights.PacketsOf(spell).First()}): " +
                                   "right if that spell casts it, or else the event of that spell has to cast both");
        foreach (var spell in fights.UnfinishedSpells.Where(s => !scripted.Contains(s) && !script.AllCasts.Contains(s)))
            comparison.AddNote($"Not in the script: {spells.Named(spell)} (first in packet {fights.BegunCasts.Of(spell)![0]}). {OnlyBegun(fights.BegunCasts.Of(spell)!.Count)}");
        foreach (var death in fights.DeathSpells.Because(DeathSpellReason.KillsCreature).Where(d => !scripted.Contains(d.Spell)))
            if (spells.IsSuicide(death.Spell) && script.Dies)
                comparison.AddNote($"{spells.Named(death.Spell)} killed it {death.Deaths} times (packet {death.Packets[0]}). The script lets it die with another action, which does the same");
            else if (spells.IsSuicide(death.Spell))
                AddMissing(death.Spell, $"casts {spells.Named(death.Spell)}, which kills it", death.Packets);
            else
                comparison.AddNote($"Not in the script: {spells.Named(death.Spell)} came with {death.Deaths} of {fights.Deaths} deaths (packet {death.Packets[0]}). " +
                                   "The spell itself kills nobody, so it belongs to the event which does");
        foreach (var death in fights.UsualSpellsOfMany.Where(d => !scripted.Contains(d.Spell)))
            comparison.AddNote($"{spells.Named(death.Spell)} came with {death.Deaths} of {fights.Deaths} deaths, and the script lacks it. " +
                               "Other creatures cast it in their death, too: look if their scripts do it");
        foreach (var death in fights.DeathSpells.Because(DeathSpellReason.Death).Where(d => !scripted.Contains(d.Spell)))
            AddMissing(death.Spell, $"casts {spells.Named(death.Spell)} when it dies", death.Packets);
        foreach (var atSpawn in fights.SpawnSpells.Values.Where(s => !scripted.Contains(s.Spell)))
            if (atSpawn.Kind == SpawnSpellKind.Script)
                AddMissing(atSpawn.Spell, $"casts {spells.Named(atSpawn.Spell)} when it spawns ({atSpawn.Times} of {fights.Spawns} times)", fights.AllCasts.Of(atSpawn.Spell));
            // (an aura which the addon lacks is no fault of the script)
            else if (!script.Auras.Contains(atSpawn.Spell))
                comparison.AddNote(atSpawn.Describe(fights, spells.Named(atSpawn.Spell)) + (atSpawn.Kind == SpawnSpellKind.Aura ? SpawnSpell.Aura : SpawnSpell.Unclear));
    }

    private void AddMissing(uint spell, string what, IEnumerable<int>? packets, SeenTimes? seen = null) =>
        comparison.AddMissing(new MissingInScript { What = what, Spell = spell, Seen = seen }, packets);

    // ---- several events with one spell -------------------------------------------------------------

    /// <param name="casts">of one spell</param>
    /// <param name="index">of the cast</param>
    /// <returns>an earlier event which always does the same. null = there is none, or the sniff has the spell in pairs</returns>
    private ScriptedCast? TwinOf(List<ScriptedCast> casts, int index)
    {
        var cast = casts[index];
        return cast.How is not { Cast: not (CombatCast.Death or CombatCast.Spawn) } || fights.Spells.TryGetValue(cast.Spell, out var seen) && seen.IsTwice ? null
            : casts.Take(index).FirstOrDefault(c => c.How == cast.How && c.Chance == cast.Chance && script.AlwaysRunTogether(c.Place, cast.Place));
    }

    private void VerifyTwin(CheckedPart part, ScriptedCast cast, ScriptedCast twin)
    {
        var same = $"{twin.Place.Part} {twin.Place.Index} does the same";
        if (fights.Spells.TryGetValue(cast.Spell, out var seen) && seen.Twice > 0)
            part.CantTell($"{same}. It was cast twice in one moment, but only {seen.Twice} of {seen.OnSelf + seen.OnOthers} times", fights.PacketsOf(cast.Spell));
        else
            part.Differ($"{same}, so it would be cast twice");
    }

    // ---- one cast ----------------------------------------------------------------------------------

    /// <summary>Only one = no other event of the script casts the spell.</summary>
    private void VerifyCast(CheckedPart part, ScriptedCast cast, bool isOnlyOne)
    {
        if (spells.SpellCount > 0 && !spells.Exists(cast.Spell))
            VerifyUnknownSpell(part, cast.Spell);
        else if (cast.How is { Cast: CombatCast.Range } range && spells.GetSpellRange(cast.Spell) is { Max: > 0 } reach && (range.RangeMin >= reach.Max || range.RangeMax <= reach.Min))
            part.Differ($"The spell reaches from {reach.Min:0.#} to {reach.Max:0.#} yd: it would always fail", fights.AllCasts.Of(cast.Spell));
        else if (cast.How is { Cast: CombatCast.Death })
            VerifyDeathCast(part, cast);
        else if (cast.How is { Cast: CombatCast.Spawn })
            VerifySpawnCast(part, cast);
        else if (cast.Answers is { } answer && ReactionOf(cast.Spell) is { } reaction)
            VerifyAnswer(part, cast.Spell, answer, reaction);
        else if (cast.Answers is { Hit: var awaited } && comparison.Ambient?.WasHitBy(awaited) == false && fights.AllCasts.TryGet(cast.Spell, out var casts))
            VerifyWithoutHit(part, awaited, casts, isOnlyOne);
        else if (fights.Spells.TryGetValue(cast.Spell, out var seen))
            VerifySeen(part, cast, seen, isOnlyOne);
        else if (!IsCastAtOtherMoment(part, cast) && !IsCastInAnotherWay(part, cast))
            VerifyUnseen(part, cast);
    }

    /// <summary>The client data does not have it. (Such a spell can be known to the server only)</summary>
    private void VerifyUnknownSpell(CheckedPart part, uint spell)
    {
        var wasCast = fights.AllCasts.Contains(spell);
        if (!wasCast && fights.BegunCasts.TryGet(spell, out var begun))
            part.CantTell("The client data has no such spell, but the sniff has the beginning of its cast: only the server knows it", begun);
        else if (wasCast || fights.Auras.Contains(spell))
            part.CantTell($"The client data has no such spell, but the sniff has {(wasCast ? "its cast" : "its aura on the creature")}", fights.AllCasts.Of(spell));
        else
            part.Differ("The client data has no such spell: the number is wrong, or only the server knows it");
    }

    private SpellReaction? ReactionOf(uint spell) =>
        comparison.Ambient?.Answers.TryGetValue(spell, out var answer) == true ? answer.Reaction
        : fights.Reactions.TryGetValue(spell, out var reaction) ? reaction : null;

    /// <summary>The hit of a spell makes it cast this one.</summary>
    private void VerifyAnswer(CheckedPart part, uint spell, SpellAnswer answer, SpellReaction seen)
    {
        var packets = fights.AllCasts.Of(spell);
        var comes = $"{seen.Describe(spells.Named(seen.To))} ({seen.Count} times)";
        var when = new SeenTimes { Count = seen.Count, First = SeenRange.Of(seen.After) };
        if (answer.Hit != seen.To && comparison.Ambient?.WasHitBy(answer.Hit) == true)
            part.CantTell($"{spells.Named(answer.Hit)} hit it, but the cast comes {comes}: find out with sniff_events which one it is", packets);
        else if (answer.Hit != seen.To)
            part.Differ($"The script waits for {spells.Named(answer.Hit)}, in the sniff it comes {comes}", packets, when);
        else if (answer.After.Max < seen.After.Min - ListTolerance || answer.After.Min > seen.After.Max + ListTolerance)
            part.Differ($"It comes {comes}, the script casts it {(answer.IsAtOnce ? "at once" : $"after {answer.After}")}", packets, when);
        else
            part.Confirm(packets: packets, seen: when);
    }

    /// <summary>It cast the spell, but the hit which the script waits for never came.</summary>
    private void VerifyWithoutHit(CheckedPart part, uint awaited, IReadOnlyList<int> casts, bool isOnlyOne)
    {
        if (!isOnlyOne)
        {
            part.CantTell($"{spells.Named(awaited)} never hit it in the sniff, and other events have the spell, too", casts);
            return;
        }
        var why = $"It was cast {casts.Count} times, but {spells.Named(awaited)} never hit it in the sniff: something else makes it cast";
        // (the hits of a spell which only the server knows are in no sniff)
        if (casts.Count >= EnoughOccasions && spells.Exists(awaited))
            part.Differ(why, casts);
        else
            part.CantTell(why, casts);
    }

    private void VerifySpawnCast(CheckedPart part, ScriptedCast cast)
    {
        if (fights.SpawnAuras.TryGet(cast.Spell, out var applied))
            part.Confirm(packets: applied);
        else if (!fights.AllCasts.TryGet(cast.Spell, out var casts))
            part.Unseen(cast.Chance, fights.Spawns, "spawns");
        else if (fights.SpawnsWith(cast.Spell) > 0)
            part.Confirm(packets: casts);
        else if (fights.Spawns >= EnoughSpawns)
            part.Differ($"It was cast {casts.Count} times, but never when it spawned ({fights.Spawns} times)", casts);
        else
            part.CantTell($"It was cast {casts.Count} times, but its spawn was seen {fights.Spawns} times: too few to tell", casts);
    }

    private void VerifyDeathCast(CheckedPart part, ScriptedCast cast)
    {
        if ((fights.DeathSpellOf(cast.Spell, DeathSpellReason.Death) ?? fights.DeathSpellOf(cast.Spell, DeathSpellReason.OfMany)) is { } death)
            VerifyDeathCast(part, cast, death);
        else if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.NeedsAura) is { Aura: { } aura } marked)
            part.Differ($"It comes only when the creature dies with the aura {spells.Named(aura)}: right if something else checks that", marked.Packets);
        else if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.Unclear) is { } unclear)
            part.Plausible("It was cast in the moment of a death, too few times to tell that the death is the reason", unclear.Packets);
        else if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.KillsCreature) is { } sometimes)
            part.CantTell($"It came with {sometimes.Deaths} of {fights.Deaths} deaths: the script needs a chance, or something else than the death makes it", sometimes.Packets);
        else if (fights.FarewellSpells.Contains(cast.Spell))
            part.CantTell("It was cast only right before the creature died or despawned: nothing tells if the death makes it cast, or the end of its event", fights.PacketsOf(cast.Spell));
        else if (fights.Spells.TryGetValue(cast.Spell, out var seen))
            part.Differ("It was cast in the middle of fights", fights.PacketsOf(cast.Spell), TimesOf(seen));
        else
            part.Unseen(cast.Chance, fights.Deaths, "deaths");
    }

    private void VerifyDeathCast(CheckedPart part, ScriptedCast cast, DeathSpell death)
    {
        var ofDeaths = $"It was cast in {death.Deaths} of {fights.Deaths} deaths";
        if (cast.Chance is > 0 and < Always && TimerComparison.IsTooOften(death.Deaths, fights.Deaths, cast.Chance))
            part.Differ($"{ofDeaths}, the script does it in {cast.Chance}%", death.Packets, faults: ScriptFaults.Chance);
        else if (cast.Chance == Always && death.IsOneOfSeveral && fights.Deaths >= EnoughDeaths && death.ChanceIn(fights.Deaths) is < Always and var chance && script.IsAlwaysCast(cast))
            part.Differ($"{ofDeaths}, about {chance}%, the others had another spell instead of it", death.Packets, faults: ScriptFaults.Chance);
        else if (script.Casts.Count(c => c.Spell == cast.Spell && c.Chance == Always && c.How is { Cast: CombatCast.Death } && script.IsAlwaysCast(c)) > 1)
            part.Differ("Several events cast it at the death, it was cast once", death.Packets);
        else if (cast.How is { Target: CombatTarget.Self } && death.IsNeverOnSelf && !spells.IsAroundCaster(cast.Spell))
            part.Differ($"{ofDeaths}, never on itself" + (fights.TargetEntries.TryGetValue(cast.Spell, out var creatures) ? $", but on {string.Join(", ", creatures)}" : ""),
                death.Packets, faults: ScriptFaults.Target);
        else
            part.Confirm(packets: death.Packets);
    }

    // ---- not cast in fights ------------------------------------------------------------------------

    /// <returns>false = it was cast at no other moment, then nothing is told</returns>
    private bool IsCastAtOtherMoment(CheckedPart part, ScriptedCast cast)
    {
        var spell = cast.Spell;
        if (fights.DeathSpellOf(spell, DeathSpellReason.Death) is { } death)
            // (killed by one hit: both came in the same moment)
            if (cast.How is { Cast: CombatCast.Aggro } && fights.Fights.Count > 0 && fights.Fights.All(f => f.StartMs is { } start && f.EndMs - start <= AtOnceMs))
                part.Plausible("The creatures died in the moment of the aggro, so it can be of the death as well", death.Packets);
            else
                part.Differ("It was cast only in the moment of the death", death.Packets);
        else if (fights.DeathSpellOf(spell, DeathSpellReason.Unclear) is { } unclear)
            part.CantTell("It was cast only in the moment of a death, too few times to tell why", unclear.Packets);
        else if (cast.How == null && fights.AllCasts.TryGet(spell, out var casts))
            part.Confirm(packets: casts);
        else if (fights.DeathSpellOf(spell, DeathSpellReason.KillsCreature) is { } killing)
            if (cast.How == null)
                part.Confirm(packets: killing.Packets);
            else
                part.Differ("It was cast only when it killed the creature", killing.Packets);
        else if (fights.DeathSpellOf(spell, DeathSpellReason.EndOfSpell) is { EndOf: { } cause } end)
            part.Differ($"It comes only when {spells.Named(cause)} ends with the death", end.Packets);
        else if (fights.DeathSpellOf(spell, DeathSpellReason.NeedsAura) is { Aura: { } aura } marked)
            part.Differ($"It comes only when the creature dies with the aura {spells.Named(aura)}", marked.Packets);
        else if (fights.SpellsBeforeFights.Contains(spell))
            part.Differ("It was cast only right before a fight, on a creature which it was not seen fighting with", fights.PacketsOf(spell));
        else if (fights.PreparingSpells.Contains(spell))
            part.Differ("It was cast only some time before a fight: what starts the fight makes it cast", fights.PacketsOf(spell));
        else if (fights.FarewellSpells.Contains(spell))
            part.Differ("It was cast only right before the creature despawned, died or stopped to fight", fights.PacketsOf(spell));
        else if (fights.ChangeSpells.Contains(spell))
            part.Differ("It was cast only in the moment in which its faction changed or a passenger left: a step of a scene, and no timer", fights.PacketsOf(spell));
        else if (fights.CommonSpells.Contains(spell))
            part.CantTell("Several creatures cast it in the same moment, again and again: one signal makes all of them cast it, or their fights began together", fights.PacketsOf(spell));
        else if (fights.SpellsBetweenFights.Contains(spell))
            part.Differ("It was cast only between its fights: when one was over, or right before one began without an enemy in sight", fights.PacketsOf(spell));
        else if (fights.SpellsAfterDeaths.Contains(spell))
            part.Differ("It was cast only right after somebody died: a kill makes it cast, or the look for the next enemy", fights.PacketsOf(spell));
        else if (fights.StepSpells.Contains(spell))
            part.CantTell("It was cast once, in the same moment as other spells: rather a step of a scene than a timer", fights.PacketsOf(spell));
        else if (fights.FeignedDeathSpells.Contains(spell))
            if (cast.How is { Cast: CombatCast.LowHealth })
                part.CantTell("It was cast only without health, when the creature seems to die: right if the event comes in that moment", fights.PacketsOf(spell));
            else
                part.Differ("It was cast only without health, when the creature seems to die", fights.PacketsOf(spell));
        else if (fights.Reactions.TryGetValue(spell, out var reaction))
            part.Differ($"It always comes {reaction.Describe(spells.Named(reaction.To))} ({reaction.Count} times): an event of that hit casts it", fights.PacketsOf(spell));
        else if (fights.SpawnSpells.ContainsKey(spell))
            part.Differ("It was cast only when the creature spawned", fights.PacketsOf(spell));
        else if (fights.StepsOfAnyTime.FirstOrDefault(s => s.Spell == spell) is { Spell: > 0 } later)
            part.Differ($"It always comes {later.After} after {spells.Named(later.First)}, also outside of fights: the next step of that, and not a timer of the fight", fights.PacketsOf(spell));
        else if (fights.SpellsOfAnyTime.Contains(spell) && fights.AllCasts.TryGet(spell, out var ofAnyTime))
            part.CantTell("It was cast outside of fights as often as in them, so rather something else makes it cast", ofAnyTime);
        else
            return false;
        return true;
    }

    /// <summary>Another spell was cast instead, or somebody else makes it cast.</summary>
    /// <returns>false = no, then nothing is told</returns>
    private bool IsCastInAnotherWay(CheckedPart part, ScriptedCast cast)
    {
        if (!fights.AllCasts.Contains(cast.Spell) && SameNamed(cast.Spell) is { } other)
        {
            if (script.CastsInOtherModes.Contains(other))
            {
                part.StandsFor(other, $"Never cast, but {other} with the same name was, which the script casts in the other difficulties. Newer clients show that one in all of them", fights.PacketsOf(other));
                return true;
            }
            if (fights.TriggeredCasts.Contains(cast.Spell))
            {
                if (cast.How == null || !part.IsOnlyEffect(cast.Spell, cast.How.RepeatMin, isCauseSeen: true))
                    part.StandsFor(other, $"The creature casts {other} with the same name, and that one casts it: the script does it directly", fights.PacketsOf(other));
                return true;
            }
            if (spells.IsOnlyDummy(other) && !spells.IsOnlyDummy(cast.Spell))
            {
                part.StandsFor(other, $"Never cast, but {other} with the same name was. That one does nothing without a script of the server: take it only when the server has one", fights.PacketsOf(other));
                return true;
            }
            if (comparison.CanBeOfItsTime(cast.Spell))
            {
                part.StandsFor(other, CreatureComparison.OtherOfNewerClient(other.ToString()), fights.PacketsOf(other));
                return true;
            }
            ReplaceBy(part, cast, other, $"Never cast, but another spell with this name was: {other}");
        }
        else if (fights.CastByPlayer.Contains(cast.Spell))
            part.CantTell("Cast by the player who controls the creature");
        else if (fights.CastWhileControlled.Contains(cast.Spell))
            part.CantTell("Cast while a player controlled the creature: when is not compared, see sniff_events");
        else if (fights.SpellsAfterSurrender.Contains(cast.Spell))
            part.CantTell("Cast only after it gave up: a step of that scene");
        else if (cast.How != null && fights.EndlessChannels.Contains(cast.Spell))
            part.CantTell("It is a channel without an end, which it keeps up outside of fights: when is not compared. In a fight it stops to attack for it", fights.PacketsOf(cast.Spell));
        else if (fights.StepsOfReactions.FirstOrDefault(s => s.Spell == cast.Spell) is { Spell: > 0 } step)
            part.CantTell($"It always comes {step.After} after {spells.Named(step.First)}: the next step of that answer");
        else if (cast.How != null && fights.SpellsAfterLines.Contains(cast.Spell))
            part.CantTell("It always comes the same time after a line of its own, also outside of fights: the next step of what makes it speak", fights.PacketsOf(cast.Spell));
        else if (cast.How != null && fights.SpellsWithFeignedDeath.Contains(cast.Spell))
            part.CantTell("It comes only in the moment in which the creature begins to seem dead: a step of that scene", fights.PacketsOf(cast.Spell));
        else if (cast.How != null && fights.KeptAuras.Contains(cast.Spell))
            part.CantTell("Others of the entry had the aura already when they came into sight: it always has it, no matter which event gives it", fights.PacketsOf(cast.Spell));
        else if (cast.How != null && fights.StepsOfFights.FirstOrDefault(s => s.Spell == cast.Spell) is { Spell: > 0 } next)
            part.CantTell($"It always comes {next.After} after {spells.Named(next.First)}: the next step of that, and no timer", fights.PacketsOf(cast.Spell));
        else if (cast.How != null && fights.Ticks.FirstOrDefault(t => t.Spell == cast.Spell) is { Spell: > 0 } tick)
            part.CantTell($"It comes only while the creature channels {spells.Named(tick.Channel)}: a tick of that, and no timer", fights.PacketsOf(cast.Spell));
        else if (cast.How != null && fights.FollowingSpells.TryGetValue(cast.Spell, out var first))
            part.CantTell($"It always comes at once after {spells.Named(first)}: that spell casts it, or both belong to one event");
        else if (cast.How is { Target: CombatTarget.RandomEnemyButVictim })
            part.CantTell("Not seen, but it needs a second enemy, and nothing tells if there was one");
        else
            return cast.How != null && part.IsOnlyEffect(cast.Spell, cast.How.RepeatMin);
        return true;
    }

    /// <summary>What was cast in fights and has the name of the spell, but is not in the script.</summary>
    private uint? SameNamed(uint spell)
    {
        // (without the data of the client all spells have the same name)
        if (spells.SpellCount == 0 || spells.GetName(spell) is not { Length: > 0 } name)
            return null;
        foreach (var other in fights.Spells.Keys)
            if (other != spell && spells.GetName(other) == name && !script.Casts.Any(c => c.Spell == other))
                return other;
        return null;
    }

    internal static string OnlyBegun(int times) => $"It began to cast it {times.Times()}, but the end of the cast was never seen: it was interrupted, or out of sight. The times are not compared";

    private void VerifyUnseen(CheckedPart part, ScriptedCast cast)
    {
        var occasions = times.Occasions(cast);
        if (!fights.AllCasts.Contains(cast.Spell) && fights.BegunCasts.TryGet(cast.Spell, out var begun))
            part.Plausible(OnlyBegun(begun.Count), begun);
        else if (occasions >= EnoughOccasions && cast.Chance == Always && MeantBy(cast.Spell) is { } meant)
            ReplaceBy(part, cast, meant, $"Never cast, but {spells.Named(meant)} was, whose number is almost the same: it was typed wrong");
        else if (occasions >= EnoughOccasions && cast.Chance == Always && AlikeOf(cast.Spell) is { } alike)
            ReplaceBy(part, cast, alike, $"Never cast in {occasions.Times()} when it had to be, but {spells.Named(alike)} was, which the script lacks");
        else if (occasions >= EnoughOccasions && cast.Chance == Always)
            part.NotSeen($"It had to be cast at least {occasions} times in {times.FightsWithOccasion(cast)} fights, but never was");
        else
            part.CantTell(WhyUnseen(cast, occasions) + (fights.AllCasts.Contains(cast.Spell) ? ". It was cast outside of fights" : ""));
    }

    /// <returns>the only spell of the fights which the script lacks and whose number is almost the same, null = there is none</returns>
    private uint? MeantBy(uint spell)
    {
        if (spells.SpellCount == 0 || fights.AllCasts.Contains(spell))
            return null;
        var like = fights.Spells.Keys.Where(other => MistypedSpell.IsLike(spell, other) && !script.Casts.Any(c => c.Spell == other)).Take(2).ToList();
        return like.Count == 1 ? like[0] : null;
    }

    /// <returns>the only spell of the fights which the script lacks and whose name is nearly the same, null = there is none</returns>
    private uint? AlikeOf(uint spell)
    {
        if (spells.SpellCount == 0 || spells.GetName(spell) is not { Length: > 0 } name)
            return null;
        var alike = fights.Spells.Keys.Where(other => SpellNames.AreAlike(name, spells.GetName(other)) && !script.Casts.Any(c => c.Spell == other)).Take(2).ToList();
        return alike.Count == 1 ? alike[0] : null;
    }

    /// <summary>The right spell can be for somebody else, or at other times, too.</summary>
    private void ReplaceBy(CheckedPart part, ScriptedCast cast, uint other, string why)
    {
        var seen = fights.Spells[other];
        var problems = ProblemsOf(cast with { Spell = other }, seen, true);
        part.Differ($"{why}{string.Concat(problems.Select(p => $". {p.Text}"))}", fights.PacketsOf(other), TimesOf(seen),
            problems.Aggregate(ScriptFaults.Action, (all, problem) => all | problem.Fault), other);
    }

    private string WhyUnseen(ScriptedCast cast, int occasions) => cast.How switch
    {
        null => "Not seen, and nothing tells if it had to be",
        { Cast: CombatCast.LowHealth } when fights.Deaths > 0 => $"Not seen in {fights.Deaths} fights to the death: it had so little health then, but the last hit can have taken a lot",
        _ when occasions > 0 => $"Not seen. The timers wanted it at least {occasions.Times()}, " +
            $"but {(cast.Chance != Always ? "it has a chance" : "that is too few to tell")}",
        _ => "Not seen, the fights were too short or too few for it"
    };

    // ---- cast in fights ----------------------------------------------------------------------------

    private void VerifySeen(CheckedPart part, ScriptedCast cast, CombatObservation seen, bool isOnlyOne)
    {
        // (an event of a hurt friend can find the creature itself, too)
        if (cast.How is { Cast: CombatCast.LowHealth, Target: CombatTarget.Self } && seen.Sides is { OnItself: var onItself })
            seen = onItself;
        var packets = fights.PacketsOf(cast.Spell);
        if (!isOnlyOne && cast.How is { Cast: CombatCast.LowHealth } low && seen.Health.Count > 0 && seen.Health.Min() > low.HealthPct + HealthTolerance)
        {
            part.CantTell($"It was never cast below {seen.Health.Min():0}% health: the casts belong to the other events with the spell", packets);
            return;
        }

        if (!isOnlyOne && cast.How is { Cast: CombatCast.HurtFriend } friend && CastTimes.FriendHealthProblems(friend, seen).FirstOrDefault() is { Text: { } healthy })
        {
            part.CantTell($"{healthy}, or another event with the spell", packets);
            return;
        }

        var when = TimesOf(seen);
        var problems = ProblemsOf(cast, seen, isOnlyOne);
        if (problems.Count > 0)
            part.Differ(string.Join("; ", problems.Select(p => p.Text)), packets, when, problems.Aggregate(ScriptFaults.None, (all, problem) => all | problem.Fault));
        else if (times.WhyUnclear(cast, seen, isOnlyOne) is { } unclear)
            part.CantTell(unclear, packets, when);
        else if (cast is { Chance: Always, How: { RepeatMax: > 0 } endless } && seen.Stops(endless.RepeatMax))
            part.Plausible($"It stopped: a fight went on for {seen.LongestWithout.Seconds()} after its last cast. Rather it belongs to a phase of the fight, or to a condition", packets, when);
        else if (cast.How == null)
            part.CantTell(cast.InPhase == null ? "It was cast in fights, but when the script casts it is not compared" : ComparedInPhase, packets, when);
        else if (cast.InPhase != null)
            part.Confirm(ComparedInPhase, packets, when);
        else if (cast.How is { RepeatMax: > 0 } && seen.Repeat.Count == 0)
            part.Plausible(when.Count == 1 ? "Only one cast was seen: nothing tells if the times are right" : "The first cast. No fight had a second one, so nothing tells if the repeat time is right", packets, when);
        else
            VerifyTimer(part, isOnlyOne ? CastTimes.TooLongPause(cast, seen) ?? CastTimes.TooWide(cast, seen) : null, isOnlyOne && cast.How.RepeatMax > 0 ? FewPauses(seen.Repeat.Count) : null, packets, when);
    }

    /// <param name="part">gets the result</param>
    /// <param name="hint">about a timer which can be right, null = nothing to say</param>
    /// <param name="few">why the pauses tell little, null = there were enough</param>
    /// <param name="packets">of the casts</param>
    /// <param name="when">they came</param>
    private static void VerifyTimer(CheckedPart part, string? hint, string? few, IEnumerable<int> packets, SeenTimes when)
    {
        if (few != null)
            part.Plausible(hint ?? few, packets, when);
        else
            part.Confirm(hint, packets, when);
    }

    private const string ComparedInPhase = "It was cast in fights. The event has a phase: only the target and the shortest pauses are compared, not when the phase begins";

    private List<CastProblem> ProblemsOf(ScriptedCast cast, CombatObservation seen, bool isOnlyOne)
    {
        var problems = targets.Problems(cast.InPhase is { } inPhase ? cast with { How = inPhase } : cast, seen).ToList();
        // several events share the casts
        if (isOnlyOne)
            problems.AddRange(cast.InPhase is { } phase ? CastTimes.TooFastInPhase(phase, seen) : times.Problems(cast, seen));
        else if (times.WhyTooMany(cast) is { } tooMany)
            problems.Add(new CastProblem(ScriptFaults.Moment, tooMany));
        return problems;
    }

    internal static SeenTimes TimesOf(CombatObservation seen) => new()
    {
        Aims = seen.OnVictim + seen.OnOtherEnemy > 0 ? new SeenAims(seen.OnVictim, seen.OnVictimOfSeveral, seen.OnOtherEnemy) : null,
        Count = seen.OnSelf + seen.OnOthers,
        First = SeenRange.Of(seen.First), FirstCount = seen.First.Count,
        Repeat = SeenRange.Of(seen.Repeat), RepeatCount = seen.Repeat.Count, HighestHealth = seen.Health.DefaultIfEmpty().Max(),
        HealthPct = seen.Health.Count > 0 ? seen.Health.Take(ShownHealth).Select(h => (int)MathF.Round(h)).ToList() : null
    };
}

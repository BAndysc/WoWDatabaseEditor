using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

/// <content>The steps which only the script or only the sniff has.</content>
public sealed partial class SceneVerifier
{
    /// <summary>Another step which does the same, and took what happened in the sniff.</summary>
    private (ScriptedStep Twin, SceneStep Seen)? TwinOf(ScriptedStep step, long offset)
    {
        if (step.Kind is SceneStepKind.Move)
            return null;
        for (int i = 0; i < scripted.Count; ++i)
            if (matches[i] != -1 && scripted[i] is var other && other.Kind == step.Kind && other.Entry == step.Entry && (other.Ids.Any(step.Ids.Contains) || other.Texts.Any(step.Texts.Contains)) &&
                (IsInTime(step, seen[matches[i]], offset) || step.Kind == SceneStepKind.Talk && other.Place.Script != step.Place.Script && IsAbout(step, seen[matches[i]], offset)))
                return (other, seen[matches[i]]);
        return null;

        // nobody says the same again so soon
        static bool IsAbout(ScriptedStep step, SceneStep line, long offset) => line.Time >= step.Time.Min + offset - SameLineMs && line.Time <= step.Time.Max + offset + SameLineMs;
    }

    /// <returns>what tells about a step which the scene does not have, null = nothing</returns>
    private ActorMoment? MomentOf(ScriptedStep step, long offset)
    {
        var (from, until) = (step.Time.Min + offset - TimeTolerance, step.Time.Max + offset + TimeTolerance);
        return step.Kind switch
        {
            // the packet of the vehicle can be all that tells about it
            SceneStepKind.Cast => (step.Ids.Any(spells.IsBoarding) ? places?.MomentOf(step.Entry, ActorMomentKind.Ride, from, until) : null)
                ?? places?.SpawnAuraOf(step.Entry, step.Ids, from, until),
            SceneStepKind.Talk => places?.MomentOf(step.Entry, ActorMomentKind.UnclearLine, from, until),
            SceneStepKind.Turn => places?.MomentOf(step.Entry, ActorMomentKind.Turn, from, until),
            SceneStepKind.Attack => places?.MomentOf(step.Entry, ActorMomentKind.Fight, from, until),
            _ => null
        };
    }

    private SceneStepCheck Unmatched(SceneStepCheck check, ScriptedStep step, long offset)
    {
        if (MomentOf(step, offset) is { } moment)
            return moment.Kind != ActorMomentKind.UnclearLine ? check with { SeenAt = moment.TimeMs, Packet = moment.Packet }
                : check with { Result = VerificationResult.CantTell, SeenAt = moment.TimeMs, Packet = moment.Packet,
                    Why = "It says something then, but in a language which the player does not understand" };
        if (step.Kind == SceneStepKind.Cast && step.Ids.Any(spells.IsBoarding) && places?.ClosestMomentOf(step.Entry, ActorMomentKind.Ride, MiddleOf(step.Time) + offset) is { } ride &&
            ride.TimeMs - MiddleOf(step.Time) - offset is var late && Math.Abs(late) <= SameRideMs)
            return check with { Result = VerificationResult.Differs, SeenAt = ride.TimeMs, Packet = ride.Packet,
                Why = $"It gets on a vehicle {Math.Abs(late).Seconds()} {(late > 0 ? "later" : "earlier")} in the sniff: its seat tells that, the cast is not in the sniff" };
        // another step took the change, which has the flag of this one, too
        if (IsOfFlags(step.Kind) && seen.FirstOrDefault(s => IsSame(step, s) && IsInTime(step, s, offset)) is { } change)
            return check with { SeenAt = change.Time, Packet = change.Packet != 0 ? change.Packet : null };
        // the line is early or late, and the emote with it
        if (IsEmote(step.Kind) && LineWith(step) is { } moved && partsTaken.Add((moved, false)))
            return check with { SeenAt = moved.Time, Packet = moved.Packet != 0 ? moved.Packet : null };
        // an emote or a voice can be a part of the line
        if (seen.FirstOrDefault(s => s.Kind == SceneStepKind.Talk && s.Entry == step.Entry && IsInTime(step, s, offset) &&
                                     (IsEmote(step.Kind) && step.Ids.Contains(s.Id) || step.Kind == SceneStepKind.Sound && step.Ids.Contains(s.Voice)) &&
                                     !partsTaken.Contains((s, step.Kind == SceneStepKind.Sound))) is { } line && partsTaken.Add((line, step.Kind == SceneStepKind.Sound)))
            return check with { SeenAt = line.Time, Packet = line.Packet != 0 ? line.Packet : null };
        if (step.Lost == LostReason.None && IsDead(step, offset, out var dead))
            return check with { Result = VerificationResult.CantTell, Why = $"{dead} died before it in the sniff, nothing tells if it would be done" };
        if (step.Kind == SceneStepKind.Despawn && step.Runner is { } gone && places?.DeathOf(gone) is { } died && step.Time.Max + offset > died)
            return check with { Result = VerificationResult.CantTell, Why = $"{gone} died before it in the sniff" };
        if (WhyLost(step, offset) is { } lost)
            return check with { Result = VerificationResult.Differs, Why = lost };
        if (step.Kind == SceneStepKind.Despawn && !step.IsOptional && FindLater(step.Entry, step.Time.Max + offset + TimeTolerance) is { } later)
            return check with { Result = VerificationResult.Differs, Why = $"It is still there in the sniff: {Describe(later)}{(later.Packet != 0 ? $" (packet {later.Packet})" : "")}" };
        if (step.Kind == SceneStepKind.Summon && AppearsInstead(step, offset) is { } instead)
            return check with { Result = VerificationResult.Differs, Why = $"In the sniff {instead.Id} appears there, not {step.Ids[0]}", SeenAt = instead.Time,
                Packet = instead.Packet != 0 ? instead.Packet : null };
        if (step.Kind == SceneStepKind.Summon && !step.Ids.Any(actors.Contains))
            return check with { Result = VerificationResult.CantTell, Why = $"{step.Ids[0]} is not one of the actors: add it to compare when it comes" };
        if (step.Kind == SceneStepKind.SummonObject)
            return check with { Result = VerificationResult.CantTell, Why = $"The sniff doesn't show how the object {step.Ids[0]} appears: it can have been there already, or too far away" };
        if (!actors.Contains(step.Entry))
            return check with { Result = VerificationResult.CantTell, Why = $"{step.Entry} is not one of the actors: add it to compare what it does" };
        if (step.Kind == SceneStepKind.Talk && SaidInstead(step, offset) is { } said)
            return check with { Result = VerificationResult.Differs, Why = $"In the sniff {said.Entry} says it, not {step.Entry}", SeenAt = said.Time, Packet = said.Packet != 0 ? said.Packet : null };
        if (step.Kind == SceneStepKind.KillCredit && CreditInstead(step, offset) is { } credit)
            return check with { SeenAt = credit.TimeMs, Packet = credit.Packet, Result = VerificationResult.Differs, Why = WhyLater(step, credit, offset) };
        if (step.Time.Max + offset < -SceneBuilder.SameMomentMs || seen.Count == 0 ||
            step.Time.Max + offset > seen[^1].Time + TimeTolerance && places?.IsWatchedAt(step.Entry, step.Time.Max + offset + TimeTolerance) != true)
            return check with { Result = VerificationResult.CantTell, Why = "It comes before the first or after the last packet of the range: give a wider range to compare it" };
        if (step.Kind == SceneStepKind.KillCredit && places?.IsFoughtByStrangers(step.Entry) == true)
            return check with { Result = VerificationResult.CantTell, Why = "Other players fight it here, not the one who records the sniff: their client isn't told the credits of others. " +
                "Compare it with a play in which they fight it" };
        if (step.IsOptional)
            return check with { Result = VerificationResult.CantTell, Why = "Not in this play of the scene, but the script does it only sometimes" };
        if (IsState(step.Kind))
            return OtherStateAt(step, offset) is { } other
                ? check with { Result = VerificationResult.Differs, Why = $"It changes to something else in the sniff: {Describe(other)}", SeenAt = other.Time,
                    Packet = other.Packet != 0 ? other.Packet : null }
                : LastChange(step, offset) is { } last && !step.Ids.Contains(last.Id) && !(step.Kind == SceneStepKind.Faction && last.Id == 0)
                ? check with { Result = VerificationResult.Differs, Why = $"It has something else since before in the sniff: {Describe(last)}", SeenAt = last.Time, Packet = last.Packet != 0 ? last.Packet : null }
                : NextChange(step, offset) is { Previous: > 0 and var before } next && !step.Ids.Contains(before) && !IsReset(step)
                ? check with { Result = VerificationResult.Differs, Why = $"It was {before} at this time: that is what it has before its next change, {Describe(next)}", SeenAt = next.Time,
                    Packet = next.Packet != 0 ? next.Packet : null }
                : check with { Result = VerificationResult.CantTell, Why = step.Kind == SceneStepKind.RemoveAura
                    ? "The sniff does not show that a script ends the aura: it can have been gone already" : "The sniff shows only changes: it can have been so already" };
        if (step is { Kind: SceneStepKind.Move, Position: { } goal } && places?.IsAt(step.Entry, goal, MiddleOf(step.Time) + offset, PositionTolerance) == true)
            return check with { Result = VerificationResult.CantTell, Why = "It stands there already in the sniff, so there is nothing to see" };
        if (places?.LeftOut.FirstOrDefault(s => IsSame(step, s) && IsInTime(step, s, offset)) is { } known)
            return check with { Result = VerificationResult.CantTell, SeenAt = known.Time, Packet = known.Packet != 0 ? known.Packet : null,
                Why = "It happens in the sniff, but rather something else does it there than a script (see the notes of the scene)" };
        if (TwinOf(step, offset) is var (twin, once))
            return check with { Result = VerificationResult.Differs, Repeats = new RepeatedStep(twin.Place, step.Kind, once.Packet),
                Why = $"{twin.Place.Script}, row {twin.Place.Row} does the same at this time: it would happen twice, in the sniff it happened once" };
        if (step.Kind == SceneStepKind.Talk && step.LineType is not (CreatureTextType.Yell or CreatureTextType.BossEmote or CreatureTextType.BossWhisper) && places?.IsOutOfEarshot(step.Entry, MiddleOf(step.Time) + offset, ActorPlaces.SurelyHeardYards) == true)
            return check with { Result = VerificationResult.CantTell, Why = "The player who recorded the sniff was too far away to hear it" };
        return check with { Result = VerificationResult.NotSeen, Why = "It did not happen in the sniff, or it was something else (see 'missing')" };
    }

    /// <returns>the same credit at another time, which something else gives. null = there is none</returns>
    private SeenCredit? CreditInstead(ScriptedStep step, long offset)
    {
        var all = places?.Credits.Where(c => step.Ids.Contains(c.Creature) && !seen.Any(s => s.Kind == SceneStepKind.KillCredit && s.Packet == c.Packet)).ToList() ?? [];
        return all.Count > 0 ? all.MinBy(c => Math.Abs(c.TimeMs - offset - MiddleOf(step.Time))) : null;
    }

    private string WhyLater(ScriptedStep step, SeenCredit credit, long offset)
    {
        var by = credit.Spell is { } spell ? $", from the spell {spells.Named(spell)}" : "";
        var late = MiddleOf(step.Time) + offset - credit.TimeMs;
        return Math.Abs(late) <= TimeTolerance ? $"The player gets it at this time in the sniff{by}, so not from the script"
            : late > 0 ? $"The player gets it {late.Seconds()} earlier in the sniff{by}. In the script a player who leaves before that gets nothing" : $"The player gets it {(-late).Seconds()} later in the sniff{by}";
    }

    /// <returns>a change of the same state at the same time which nothing in the script does, null = none</returns>
    private SceneStep? OtherStateAt(ScriptedStep step, long offset)
    {
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && seen[i].Kind == step.Kind && seen[i].Entry == step.Entry && IsInTime(step, seen[i], offset))
                return seen[i];
        return null;
    }

    /// <returns>the last change of a value which the only actor of the entry had before the step, null = none, or it is a kind with several values at once</returns>
    private SceneStep? LastChange(ScriptedStep step, long offset)
    {
        if (step.Kind is not (SceneStepKind.Faction or SceneStepKind.StandState) || seen.Where(s => s.Entry == step.Entry).Select(s => s.Actor).Distinct().Skip(1).Any())
            return null;
        return seen.LastOrDefault(s => s.Kind == step.Kind && s.Entry == step.Entry && s.Time <= step.Time.Min + offset);
    }

    /// <summary>What it has then is only in the template.</summary>
    private static bool IsReset(ScriptedStep step) => step.Kind == SceneStepKind.Faction && step.Ids.Contains(0u);

    /// <returns>the first change of the same state after the step, null = none, or several actors have the entry</returns>
    private SceneStep? NextChange(ScriptedStep step, long offset)
    {
        SceneStep? next = null;
        string? actor = null;
        foreach (var other in seen)
        {
            if (other.Entry != step.Entry)
                continue;
            if (actor != null && other.Actor != actor)
                return null;
            actor = other.Actor;
            if (next == null && other.Kind == step.Kind && other.Time > step.Time.Max + offset)
                next = other;
        }
        return next;
    }

    /// <returns>another creature which appears then at the place of the summon, null = none</returns>
    private SceneStep? AppearsInstead(ScriptedStep summon, long offset)
    {
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && seen[i] is { Kind: SceneStepKind.Summon, Position: not null } appears && summon.Position != null
                && IsInTime(summon, appears, offset) && DistanceOf(summon, appears) <= SameMoveYards)
                return appears;
        return null;
    }

    /// <returns>the line of another actor, which nothing in the script lets it say. Two actors can have each other's lines. null = nobody says it</returns>
    private SceneStep? SaidInstead(ScriptedStep line, long offset)
    {
        SceneStep? closest = null;
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && seen[i].Kind == SceneStepKind.Talk && seen[i].Entry != line.Entry && line.Texts.Any(text => SceneText.IsSameLine(text, seen[i].Text))
                && (closest == null || Math.Abs(seen[i].Time - offset - MiddleOf(line.Time)) < Math.Abs(closest.Time - offset - MiddleOf(line.Time))))
                closest = seen[i];
        return closest;
    }

    /// <returns>the line in the sniff which has the emote, when the script says it together with the emote</returns>
    private SceneStep? LineWith(ScriptedStep emote)
    {
        for (int i = 0; i < scripted.Count; ++i)
            if (matches[i] != -1 && scripted[i] is { Kind: SceneStepKind.Talk } line && line.Entry == emote.Entry && line.Time == emote.Time && line.Place.Script == emote.Place.Script &&
                emote.Ids.Contains(seen[matches[i]].Id) && !partsTaken.Contains((seen[matches[i]], false)))
                return seen[matches[i]];
        return null;
    }

    /// <returns>what the only actor of the entry does after the time, null = nothing, or there are several actors</returns>
    private SceneStep? FindLater(uint entry, long time)
    {
        SceneStep? later = null;
        string? actor = null;
        foreach (var step in seen)
        {
            if (step.Entry != entry)
                continue;
            if (actor != null && step.Actor != actor)
                return null;
            actor = step.Actor;
            if (later == null && step.Time > time && step.Kind != SceneStepKind.Despawn)
                later = step;
        }
        return later;
    }

    /// <summary>It despawns on its own, when its time is over.</summary>
    private bool IsEndOfSummon(SceneStep step, long start) => step.Kind == SceneStepKind.Despawn
        && summons[step.Entry].Any(s => s.StaysMs != null && Math.Abs(s.LeavesAt + start - step.Time) <= TimeTolerance);

    /// <summary>All creatures of the entry have the script, and each starts it on its own: the script is compared with one of them, the others do the same at their own times.</summary>
    /// <returns>the indexes of what the others do in the sniff, and which step of the script it is</returns>
    private Dictionary<int, ScriptRow> DoneByTwins()
    {
        var done = new Dictionary<int, ScriptRow>();
        if (trigger is not { StartsEachOnItsOwn: true })
            return done;
        var twice = new HashSet<(string Actor, int Step)>();
        for (int i = 0; i < seen.Count; ++i)
            for (int step = 0; !isTaken[i] && seen[i].Actor is { } actor && step < scripted.Count; ++step)
                if (matches[step] != -1 && scripted[step].IsByAnother != true && seen[matches[step]] is { Actor: { } first } known && first != actor && known.Entry == seen[i].Entry
                    && IsSame(scripted[step], seen[i]) && twice.Add((actor, step)))
                {
                    done[i] = scripted[step].Place;
                    break;
                }
        return done;
    }

    /// <param name="others">the steps of the other scripts, and the ones which this script repeats</param>
    /// <param name="scenes">the other scripts</param>
    /// <param name="start">when the script starts in the scene</param>
    private List<MissingSceneStep> Missing(IReadOnlyList<ScriptedStep> others, IReadOnlyList<ScriptedScene> scenes, long start)
    {
        var missing = new List<MissingSceneStep>();
        var doneByTwins = DoneByTwins();
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && !seen[i].IsOfFight && !seen[i].IsLeftByRider && (!seen[i].IsSummonerUnknown || notSummoned.Contains(seen[i].Id)) && !IsEndOfSummon(seen[i], start))
                missing.Add(new MissingSceneStep
                {
                    Kind = seen[i].Kind,
                    What = notSummoned.Contains(seen[i].Id) && seen[i].Kind == SceneStepKind.Summon
                        ? $"{seen[i].Id} appears{(ScenePosition.Of(seen[i].Position) is { } place ? $" at {place}" : "")}. " +
                        "The database has no spawn there and nothing in the scripts summons it" : Describe(seen[i]) + (seen[i].Kind == SceneStepKind.Attack ? " the player (nothing is missing when its faction is hostile by then: it attacks on its own)" : ""),
                    SeenAt = seen[i].Time,
                        Packet = seen[i].Packet != 0 ? seen[i].Packet : null,
                    DoneBy = doneByTwins.TryGetValue(i, out var ofTwin) ? ofTwin : IsOfEveryScript(seen[i].Kind) ? DoneWithMore(seen[i], scenes) : others.Where(s => IsSame(s, seen[i]) || EndsOnWay(s, seen[i])).MinBy(s => DistanceOf(s, seen[i]))?.Place
                });
        for (int i = 0; i < scripted.Count; ++i)
            if (scripted[i].LineEmotes is { Count: 0 } && matches[i] != -1 && seen[matches[i]] is { Id: > 0 } line && !partsTaken.Contains((line, false)) && !HasEmoteAt(line, start))
                missing.Add(new MissingSceneStep
                {
                    What = $"{line.Entry}: Emote {line.Id} with the line '{Shorten(line.Text ?? "")}', its text in the database has none", SeenAt = line.Time, Packet = line.Packet != 0 ? line.Packet : null
                });
        // a pulse is one thing which the script lacks
        return missing.GroupBy(m => (m.What, m.DoneBy))
            .SelectMany(same => same.Count() is >= MinPulses and var times ? [same.First() with { Times = times }] : same.AsEnumerable()).OrderBy(m => m.SeenAt).ToList();
    }

    /// <summary>Every script turns and despawns somebody.</summary>
    private static bool IsOfEveryScript(SceneStepKind kind) => kind is SceneStepKind.Turn or SceneStepKind.Despawn;

    /// <returns>where a script does it which does also something else of what the creature did (of the scene, when it did nothing else), null = none</returns>
    private ScriptRow? DoneWithMore(SceneStep step, IReadOnlyList<ScriptedScene> scenes)
    {
        var proofs = seen.Where(s => !IsOfEveryScript(s.Kind)).ToList();
        if (proofs.Exists(IsOfSameActor))
            proofs.RemoveAll(s => !IsOfSameActor(s));
        foreach (var scene in scenes)
            if (scene.Steps.FirstOrDefault(s => IsSame(s, step)) is { } same && scene.Steps.Any(s => proofs.Exists(p => IsSame(s, p) || EndsOnWay(s, p))))
                return same.Place;
        return null;

        bool IsOfSameActor(SceneStep other) => other.Actor == step.Actor && other.Entry == step.Entry;
    }

    /// <summary>The script goes a way with the place where the move ends.</summary>
    private static bool EndsOnWay(ScriptedStep step, SceneStep move) => step is { Kind: SceneStepKind.Move, Route: { } way } && move.Kind == SceneStepKind.Move && step.Entry == move.Entry
        && ScenePosition.Of(move.Position) is { } end && way.Any(p => p.DistanceTo(end) <= SameMoveYards);

    private bool HasEmoteAt(SceneStep line, long start)
    {
        foreach (var step in scripted)
            if (IsEmote(step.Kind) && step.Entry == line.Entry && step.Ids.Contains(line.Id) && Math.Abs(MiddleOf(step.Time) + start - line.Time) <= TimeTolerance)
                return true;
        return false;
    }
}

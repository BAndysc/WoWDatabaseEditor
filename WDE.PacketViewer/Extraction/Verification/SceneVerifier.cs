using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares a script with a scene of a sniff: finds which steps are the same ones, then compares their times,
/// places and the rest.</summary>
public sealed partial class SceneVerifier
{
    /// <summary>The same step again and again.</summary>
    private const int MinPulses = 4;
    /// <summary>The timers of the servers are not exact, and the packets come late.</summary>
    internal const int TimeTolerance = 1000;
    /// <summary>Two scripts say the same line once each.</summary>
    private const int SameLineMs = 5000;
    /// <summary>Who gets on a vehicle so much earlier or later does the same.</summary>
    private const int SameRideMs = 15_000;
    /// <summary>A move to somewhere else is another move.</summary>
    private const float SameMoveYards = 10;
    private const float PositionTolerance = 2;
    /// <summary>In yards: the model of the creature adds a bit to a walk straight ahead.</summary>
    private const float AheadTolerance = 1;
    /// <summary>In yards: where a moving creature is, is not exact.</summary>
    private const float SearchTolerance = 5;
    /// <summary>So close to a path it is on it.</summary>
    private const float OnPathYards = 5;
    /// <summary>Radians.</summary>
    private const float FacingTolerance = 0.35f;
    /// <summary>One yard away counts as much as so many milliseconds when the steps are paired.</summary>
    private const int YardMs = 300;
    /// <summary>A part of the speed in the sniff.</summary>
    private const float SpeedTolerance = 0.25f;
    /// <summary>The scripts have round numbers for the speed and the height of jumps.</summary>
    private const float JumpTolerance = 1.5f, MinJumpDifference = 3;
    private const int ShownText = 80;

    private readonly record struct Pair(int Scripted, int Seen, float Cost);

    private readonly IReadOnlyList<ScriptedStep> scripted;
    private readonly IReadOnlyList<SceneStep> seen;
    private readonly IDbcSpellService spells;
    /// <summary>Starts the script, null = not known.</summary>
    private ScriptedTrigger? trigger;
    /// <summary>The index of the step of the sniff for each step of the script, -1 = none.</summary>
    private readonly int[] matches;
    private readonly bool[] isTaken;
    /// <summary>The lines whose emote or voice is one of the steps.</summary>
    private readonly HashSet<(SceneStep Line, bool IsVoice)> partsTaken = new();
    private readonly HashSet<uint> actors;
    /// <summary>The creature of the sniff which does what the one with the script does, null = not clear.</summary>
    private string? owner;
    private readonly ActorPlaces? places;
    /// <summary>Of the script and of the others.</summary>
    private readonly ILookup<uint, ScriptedSummon> summons;
    /// <summary>The creatures which appeared, and which no script summons.</summary>
    private readonly HashSet<uint> notSummoned;

    private SceneVerifier(IReadOnlyList<ScriptedStep> scripted, IReadOnlyList<SceneStep> seen, IEnumerable<uint> actors, IDbcSpellService spells,
        ActorPlaces? places, IEnumerable<ScriptedSummon> summons)
    {
        this.places = places;
        this.summons = summons.ToLookup(s => s.Entry);
        notSummoned = [.. seen.Where(s => s.NeedsSummon && !this.summons.Contains(s.Id)).Select(s => s.Id)];
        this.actors = [.. actors, .. seen.Select(s => s.Entry)];
        this.scripted = scripted;
        this.seen = seen;
        this.spells = spells;
        matches = new int[scripted.Count];
        Array.Fill(matches, -1);
        isTaken = new bool[seen.Count];
    }

    /// <param name="script">the script to check</param>
    /// <param name="others">scripts which can do the rest of the scene</param>
    /// <param name="seen">the steps of the scene in the sniff</param>
    /// <param name="actors">the entries whose steps were taken from the sniff, also the ones which did nothing</param>
    /// <param name="spells">for the names</param>
    /// <param name="places">where the actors are, null = not known</param>
    /// <param name="triggeredAt">when the thing happened which starts the script, null = not known</param>
    public static SceneVerification Verify(ScriptedScene script, IReadOnlyList<ScriptedScene> others, IReadOnlyList<SceneStep> seen, IEnumerable<uint> actors,
        IDbcSpellService spells, ActorPlaces? places = null, long? triggeredAt = null)
    {
        var verifier = new SceneVerifier(script.Steps.OrderBy(s => s.Time.Min).ToList(), seen, actors, spells, places, others.Prepend(script).SelectMany(s => s.Summons)) { trigger = script.Trigger };
        var start = verifier.FindStart(triggeredAt);
        verifier.Match(start);
        var checks = verifier.Check(start);
        if (places != null)
            checks.AddRange(verifier.FailedSearches(script.Searches, places, start));
        checks.AddRange(script.Failures.Select(f => new SceneStepCheck { Place = f.Place, What = f.What, At = f.Time, Result = VerificationResult.Differs, Why = f.Why }));
        // a script does not explain what it does too rarely itself
        var own = script.Steps.Select(s => (s.Place.Script, s.Place.Row)).ToHashSet();
        var repeated = script.Steps.Where(s => s.IsRepeated || script.Start is { Repeats: true });
        var missing = verifier.Missing(others.SelectMany(o => o.Steps).Where(s => !own.Contains((s.Place.Script, s.Place.Row))).Concat(repeated).ToList(), others, start);
        var confirmed = checks.Count(c => c.Result == VerificationResult.Confirmed);
        var compared = checks.Count(c => c.Result != VerificationResult.CantTell) + missing.Count(m => m.DoneBy == null);
        return new SceneVerification
        {
            Script = script.Name, Origin = script.Origin, StartedBy = script.Trigger, StartEvent = script.Start, StartedByScript = script.StartedByScript,
            Summoned = [.. verifier.summons.Select(s => s.Key)], NeverStarts = script.NeverStarts, Compared = compared, Confirmed = confirmed, StartsAt = start,
            StartSlackMs = SlackOf(script.Steps), SaysLine = verifier.SaysLine(), Steps = checks, Missing = missing,
            Notes = [.. script.Notes, .. verifier.LinesOfOtherTypes(), .. verifier.WideWaits(script.Travels)]
        };
    }

    /// <param name="script">to compare</param>
    /// <param name="seen">the steps of the scene in the sniff</param>
    /// <param name="triggeredAt">when the thing happened which starts the script, null = not known</param>
    /// <param name="spells">for the names</param>
    /// <returns>when the script starts, from the start of the scene</returns>
    public static long StartOf(ScriptedScene script, IReadOnlyList<SceneStep> seen, long? triggeredAt, IDbcSpellService spells) =>
        new SceneVerifier([.. script.Steps.OrderBy(s => s.Time.Min)], seen, [], spells, null, script.Summons) { trigger = script.Trigger }.FindStart(triggeredAt);

    private bool SaysLine()
    {
        for (int i = 0; i < scripted.Count; ++i)
            if (matches[i] != -1 && scripted[i].Kind == SceneStepKind.Talk && seen[matches[i]].Kind == SceneStepKind.Talk)
                return true;
        return false;
    }

    /// <summary>The first steps have random times: the start is known only so exactly.</summary>
    private static int SlackOf(IReadOnlyCollection<ScriptedStep> steps) => steps.Count == 0 ? 0 : steps.Max(s => s.Time.Max - s.Time.Min) / 2;

    /// <summary>The scripts of some cores only choose the line: how it is said is in the database.</summary>
    private IEnumerable<string> LinesOfOtherTypes()
    {
        for (int i = 0; i < scripted.Count; ++i)
            if (matches[i] != -1 && scripted[i].LineType is { } type && seen[matches[i]] is { ChatType: { } heard, Text: { } text } && (CreatureTextType)heard != type)
                yield return $"'{Shorten(text)}' is a {(CreatureTextType)heard} in the sniff, but a {type} in the database";
    }

    /// <summary>A random time so long that nearly every sniff fits it, in milliseconds.</summary>
    private const int WideWaitMs = 5000;

    /// <summary>The steps are in time with every random wait which is long enough.</summary>
    private IEnumerable<string> WideWaits(IReadOnlyList<EstimatedTravel> travels)
    {
        var widths = new Dictionary<string, int>();
        for (int i = 0; i < scripted.Count; ++i)
        {
            if (matches[i] == -1)
                continue;
            var step = scripted[i];
            // (the time on a path is only an estimate, that is no random wait of the script)
            var width = step.Time.Max - step.Time.Min - (int)travels.Where(t => t.Arrival.Min <= step.Time.Min).Sum(t => t.UnsureMs);
            var before = widths.GetValueOrDefault(step.Place.Script);
            widths[step.Place.Script] = Math.Max(before, width);
            if (width - before >= WideWaitMs)
                yield return $"{step.Place.Script}, row {step.Place.Row} waits a random time of up to {(width - before).Seconds()} more: " +
                    $"it comes {seen[matches[i]].Time} ms after the beginning of this scene, but nearly every time would be right. " +
                    "Compare the wait with other plays";
        }
    }

    private IEnumerable<SceneStepCheck> FailedSearches(IEnumerable<ScriptedSearch> searches, ActorPlaces places, long start)
    {
        // the other rows with the same search have the same problem
        var failed = new HashSet<(uint, uint, int)>();
        foreach (var search in searches)
            if (!failed.Contains((search.From, search.For, search.Yards)) && WhyNotFound(search, places, start) is { } why && failed.Add((search.From, search.For, search.Yards)))
                yield return new SceneStepCheck
                {
                    Place = search.Place, What = $"{search.From}: looks for {search.For} up to {search.Yards} yd away", At = search.Time, Result = VerificationResult.Differs, Why = why
                };
    }

    /// <summary>The script brings it itself: when the summon is late, the summon is wrong and not the search.</summary>
    private bool IsSummonedBefore(ScriptedSearch search) =>
        scripted.Any(s => s.Kind == SceneStepKind.Summon && s.Ids.Contains(search.For) && s.Time.Min <= search.Time.Max);

    private string? WhyNotFound(ScriptedSearch search, ActorPlaces places, long start)
    {
        if (places.SpawnOf(search.For) is { } spawn && search.Time.Max + start + TimeTolerance < spawn && !IsSummonedBefore(search))
            return $"It is not there yet, it spawns {(spawn - search.Time.Max - start).Seconds()} later in the sniff: the script does not find it";
        return places.DistanceOf(search.From, search.For, MiddleOf(search.Time) + start) is { } distance && distance > search.Yards + Math.Min(SearchTolerance, search.Yards)
            ? $"It is {distance:0} yd away in the sniff: the script does not find it" : null;
    }

    /// <summary>The creature which runs the script of the step died before it.</summary>
    private bool IsDead(ScriptedStep step, long offset, out uint runner)
    {
        runner = step.Runner ?? 0;
        // (what the event of the death does at once is done, and the timer of a despawn is not one of the script)
        return runner != 0 && places?.DeathOf(runner) is { } death && step.Time.Min + offset > death + TimeTolerance &&
               step.Kind != SceneStepKind.Despawn && !(trigger is { Kind: SceneTriggerKind.Death } && step.Time == default);
    }

    /// <param name="step">of the script</param>
    /// <param name="offset">when its script starts in the scene</param>
    private string? WhyLost(ScriptedStep step, long offset) => step.Lost switch
    {
        LostReason.None when IsDead(step, offset, out var runner) =>
            $"The script does not do it: {runner} is dead by then, and the dead run no script. Start it from the event of the death, or let another creature do it",
        LostReason.None when step is { StopsUnderControl: true, Runner: { } steered } && places?.IsControlled(steered, step.Time.Min + offset - TimeTolerance, step.Time.Max + offset + TimeTolerance) == true =>
            $"The script does not do it: a player controls {steered} then, and the server runs only events with the flag 'while charmed' (512)",
        LostReason.None when LeavesAt(step.Entry) is { } leaves && step.Time.Min > leaves + TimeTolerance =>
            $"The script does not do it: the summon {step.Entry} despawns {(step.Time.Min - leaves).Seconds()} before it, unless it fights",
        LostReason.SourceIsGone => "The script does not do it: its source has despawned before",
        LostReason.NoCondition => "The script does not do it: its condition does not exist, the server skips the step",
        LostReason.NoSuchSpawn => "The script does not do it: the database has no spawn with the guid of its buddy",
        LostReason.NoPlayer => "The script does not do it: it is for a player, and neither its source nor its target is one. The server skips the step",
        LostReason.OnlyInFight => "The script does not do it: its timed list goes on only in a fight, and nobody fights here (update type 1, use 2 = always)",
        LostReason.NoFighter => "Nobody gets it: with the creature itself as the target the credit is for the player who fought it. Give it to the one who started the script (target 7)",
        LostReason.ListIsRefused => "The script does not do it: the creature runs a timed list already, and the server refuses a second one",
        LostReason.Terminated => "The script does not do it: it is terminated before",
        _ => null
    };

    /// <returns>when the last summon of the entry goes in the script, null = it stays, or no script summons it</returns>
    private long? LeavesAt(uint entry)
    {
        if (!summons.Contains(entry))
            return null;
        var last = summons[entry].Max(s => s.LeavesAt);
        return last == long.MaxValue ? null : last;
    }

    private List<SceneStepCheck> Check(long start)
    {
        var checks = new List<SceneStepCheck>(scripted.Count);
        // each script has its own pauses: a wrong one moves only what comes after it in the same script, or in one which it starts later
        var offsets = new Dictionary<string, long>();
        var before = new Dictionary<string, int>();
        for (int i = 0; i < scripted.Count; ++i)
        {
            var step = scripted[i];
            if (!offsets.TryGetValue(step.Place.Script, out var offset))
                offset = offsets[step.Place.Script] = matches[i] == -1 ? start : OffsetOfNew(i, [start, .. offsets.Values, .. before.Values.Select(OffsetOf)]);
            var check = new SceneStepCheck { Place = step.Place, What = Describe(step), At = step.Time, Result = VerificationResult.Confirmed };
            if (step.Route is { } route)
            {
                checks.Add(CheckRoute(check, step, route, offset));
                continue;
            }
            if (matches[i] == -1)
            {
                checks.Add(Unmatched(check, step, offset));
                continue;
            }
            checks.Add(Compare(check, step, i, offset, before.TryGetValue(step.Place.Script, out var last) ? last : null, out var moved));
            if (moved is { } from)
                offsets[step.Place.Script] = from;
            before[step.Place.Script] = i;
        }
        return checks;
    }

    /// <summary>A script which another one starts is as late as that one.</summary>
    /// <param name="index">the first step of the script</param>
    /// <param name="known">the offsets of the other scripts, and of their last steps</param>
    private long OffsetOfNew(int index, IEnumerable<long> known) => known.MinBy(offset => IsInTime(scripted[index], seen[matches[index]], offset) ? 0 : LateBy(index, offset));

    /// <param name="check">what is known about the step</param>
    /// <param name="step">of the script, which has one in the sniff</param>
    /// <param name="index">of the step</param>
    /// <param name="offset">when its script starts in the scene</param>
    /// <param name="last">the step before it in the same script, null = it is the first one</param>
    /// <param name="moved">when the script starts for the steps after this one, null = no change</param>
    private SceneStepCheck Compare(SceneStepCheck check, ScriptedStep step, int index, long offset, int? last, out long? moved)
    {
        moved = null;
        var match = seen[matches[index]];
        var problems = Differences(step, match).ToList();
        if (WhyOtherActor(step, match, offset) is { } wrongActor)
            problems.Add(wrongActor);
        if (WhyLost(step, offset) is { } lost)
            problems.Add(lost);
        if (step.Kind == SceneStepKind.Summon && LeavesTooEarly(step, match) is { } early)
            problems.Add(early);
        string? stood = null;
        var timing = StepTiming.InTime;
        var drift = last is { } previous ? DriftOf(previous, offset) : 0;
        if (!IsInTime(step, match, offset) && !IsInTime(step, match, offset + drift))
        {
            var late = match.Time - offset - drift - MiddleOf(step.Time);
            var comes = $"It comes {Math.Abs(late).Seconds()} {(late > 0 ? "later" : "earlier")} in the sniff";
            if (late > 0 && late <= PausesBefore(match) + TimeTolerance)
                (stood, timing) = ($"{comes}: {match.Entry} stood on its way in between, e.g. to fight, and the script waits for it", StepTiming.HeldUp);
            else
            {
                problems.Insert(0, comes);
                timing = StepTiming.Wrong;
            }
            // the steps after it are late as well, only what is wrong with their own pauses counts for them
            var next = Enumerable.Range(index + 1, scripted.Count - index - 1).Where(n => matches[n] != -1 && scripted[n].Place.Script == step.Place.Script).Cast<int?>().FirstOrDefault();
            var from = OffsetOf(index);
            if (next is { } n && !IsInTime(scripted[n], seen[matches[n]], offset) && LateBy(n, from) < LateBy(n, offset))
                moved = from;
        }
        else if (last is { } before && WrongPause(before, index) is { } wrongPause)
        {
            problems.Insert(0, wrongPause);
            timing = StepTiming.Wrong;
        }

        check = check with { SeenAt = match.Time, Timing = timing, Packet = match.Packet != 0 ? match.Packet : null };
        if (problems.Count > 0 && IsGestureOf(step, match))
            problems.Add(OnlyGesture);
        if (problems.Count > 0)
            return check with { Result = VerificationResult.Differs, Why = string.Join("; ", problems) };
        if (step.TurnsTo == TurnTo.Home && match.Orientation is { } facing)
            return check with { Result = VerificationResult.CantTell, Why = $"It turns to {facing:0.##} in the sniff: right only when it looks there at its spawn" };
        if (notSummoned.Contains(step.Entry))
            return check with { Result = VerificationResult.CantTell, Why = $"It happens only when something summons {step.Entry} (see 'missing')" };
        return check with { Result = VerificationResult.Confirmed, Why = stood ?? (IsGestureOf(step, match) ? OnlyGesture : UnheardOf(step, match)) };
    }

    /// <summary>How long the creature stood on its ways before the step: what comes at a point of the way comes so much later.</summary>
    private long PausesBefore(SceneStep step) => seen.Where(s => s.Kind == SceneStepKind.Move && s.Entry == step.Entry && s.Number == step.Number && s.Time < step.Time).Sum(s => (long)s.PausesMs);

    /// <summary>The step was in time, but not exactly: the ones after it are late by the same time, which is no fault of their own.</summary>
    /// <returns>0 = it has a random time, or was not in time itself</returns>
    private long DriftOf(int index, long offset)
    {
        var (step, match) = (scripted[index], seen[matches[index]]);
        return step.Time.Min == step.Time.Max && IsInTime(step, match, offset) ? match.Time - offset - step.Time.Min : 0;
    }

    /// <summary>When the script had to start for the step to be in time.</summary>
    private long OffsetOf(int index) => seen[matches[index]].Time - MiddleOf(scripted[index].Time);

    private long LateBy(int index, long offset) => Math.Abs(seen[matches[index]].Time - offset - MiddleOf(scripted[index].Time));

    /// <summary>Everything after a random wait of a list comes later by the same time, so the pause between two steps is known better than the steps.</summary>
    /// <returns>null = nothing is wrong with it</returns>
    private string? WrongPause(int last, int next)
    {
        var (from, to) = (scripted[last].Time, scripted[next].Time);
        if (from.Min == from.Max || !ScriptedScene.IsList(scripted[next].Place.Script))
            return null;
        int least = Math.Min(to.Min - from.Min, to.Max - from.Max), most = Math.Max(to.Min - from.Min, to.Max - from.Max);
        var pause = seen[matches[next]].Time - seen[matches[last]].Time;
        return pause >= least - TimeTolerance && pause <= most + TimeTolerance ? null
            : $"It comes {pause.Seconds()} after the step before it in the sniff, in the script {new TimeRange(least, most)}";
    }

    /// <summary>One of several random lines: the others were heard as well, but not this one.</summary>
    /// <returns>null = all were heard, or only one of them</returns>
    private static string? UnheardOf(ScriptedStep step, SceneStep match)
    {
        if (step.Texts.Count < 2 || match.Others.Count == 0)
            return null;
        var unheard = step.Texts.Where(t => !match.Texts.Any(heard => SceneText.Same(t, heard))).ToList();
        return unheard.Count == 0 ? null : $"Never heard, though {match.Others.Count + 1} others of the random lines were: " +
            $"{string.Join(", ", unheard.Select(t => $"'{t}'"))}. It is a rare one, or a wrong text";
    }

    /// <returns>null = nothing tells that the summon is there longer than in the script</returns>
    private string? LeavesTooEarly(ScriptedStep summon, SceneStep seenSummon)
    {
        foreach (var scriptedSummon in summons[seenSummon.Id])
            if (scriptedSummon.StaysMs is { } stays && scriptedSummon.Time == summon.Time && seenSummon.Time + stays + TimeTolerance is var gone &&
                (FindLater(seenSummon.Id, gone)?.Time ?? places?.LastSeenOf(seenSummon.Id)) is { } later && later > gone)
                return $"The script lets {seenSummon.Id} go after {stays.Seconds()}, in the sniff it is still there {(later - seenSummon.Time).Seconds()} later";
        return null;
    }

    private static bool IsInTime(ScriptedStep step, SceneStep match, long offset) => match.Time >= step.Time.Min + offset - TimeTolerance && match.Time <= step.Time.Max + offset + TimeTolerance;

    private static IEnumerable<string> Differences(ScriptedStep step, SceneStep match)
    {
        if (DistanceOf(step, match) is > PositionTolerance and var distance)
            yield return $"It is {distance:0.#} yd away in the sniff, at {ScenePosition.Of(match.Position)}";
        if (step.Relative is { } relative && (relative.Direction == RelativeDirection.Up ? match.Rise : match.Distance) is { } went && MathF.Abs(relative.Yards - went) > AheadTolerance)
            yield return $"The script goes {relative}, in the sniff it goes {went:0.#} yd";
        if (step is { Kind: SceneStepKind.Move, Position: not null } && match.ToPlayer)
            yield return "In the sniff it goes to the point where the player stands, the script sends it to the same place each time";
        if (step.ToPlayer && !match.ToPlayer)
            yield return $"In the sniff it goes to {ScenePosition.Of(match.Position)}, and the player is somewhere else";
        if (step is { Kind: SceneStepKind.Move, Goal: { } goal } && match.Goal?.Target != goal)
            yield return $"In the sniff it goes to {(match.Goal is { } other ? $"the {SceneGoal.Describe(other.Target)}" : ScenePosition.Of(match.Position))}, not to the {SceneGoal.Describe(goal)}";
        if (step.ToHome && !match.ToHome)
            yield return $"In the sniff it goes to {ScenePosition.Of(match.Position)}, the script sends it back to its own place";
        if (step.Kind == SceneStepKind.Move && step.Runs is { } runs && runs != match.Runs)
            yield return match.Runs ? "It runs in the sniff" : "It walks in the sniff";
        if (step is { Kind: SceneStepKind.Move, Speed: { } speed } && match.StraightWay is { Speed: > 0 and var seenSpeed } && IsOtherSpeed(speed, seenSpeed))
            yield return $"It moves {seenSpeed:0.#} yd/s in the sniff, the script says {speed:0.#}";
        if (step.Kind == SceneStepKind.Move && match.Route is { } route)
            yield return $"It does not go straight in the sniff: on a path of {route.Points.Count} points, up to {route.Deviation:0} yd away from the straight line";
        if (step is { Kind: SceneStepKind.Cast, OnSelf: true } && !match.TargetsSelf)
            yield return $"It is cast on {(match.TargetsPlayer ? "the player" : match.TargetEntry?.ToString() ?? "something else")} in the sniff, the script casts it on the caster";
        if (step is { Kind: SceneStepKind.Cast, OnStarter: true } && match is { TargetsSelf: false, TargetsPlayer: false, TargetEntry: { } hit })
            yield return $"It is cast on {hit} in the sniff, the script casts it on the one who starts it";
        // (without such a variable nobody sees to whom it speaks)
        if (step.Kind == SceneStepKind.Talk && match.TargetsPlayer && (step.OnSelf == true || step.TargetEntry != null) && step.Texts.Any(SceneText.HasPlayerVariable))
            yield return "The line has a variable of the player ($n, $r, $g...), but the script says it to " +
                $"{step.TargetEntry?.ToString() ?? "the creature itself"}, in the sniff it is said to the player";
        if (step is { Kind: SceneStepKind.Cast or SceneStepKind.Turn, TargetEntry: { } wanted } && !match.TargetsSelf && match.TargetEntry != wanted
            && (match.TargetsPlayer || match.TargetEntry != null))
            yield return $"In the sniff it {(step.Kind == SceneStepKind.Cast ? "is cast on" : "turns to")} {(match.TargetsPlayer ? "the player" : match.TargetEntry)}, not {wanted}";
        if (step.TurnsTo is { } to && (match.TargetEntry != null && !match.TargetsSelf || match.TargetsPlayer != (to == TurnTo.Player)))
        {
            var where = match.TargetsPlayer ? "the player" : match.TargetEntry is { } other && !match.TargetsSelf ? $"{other}" : $"the orientation {match.Orientation:0.##}";
            yield return $"In the sniff it turns to {where}, not {(to == TurnTo.Player ? "to a player" : "back to where it looked at its spawn")}";
        }
        if (step.Jump is { } jump && match.Jump is { } seenJump)
        {
            if (IsMuchMore(jump.Horizontal, seenJump.Horizontal))
                yield return $"It jumps with {seenJump.Horizontal:0.#} yd/s in the sniff, the script says {jump.Horizontal:0.#}";
            if (IsMuchMore(jump.Height, seenJump.Height))
                yield return $"It jumps {seenJump.Height:0.#} yd high in the sniff, with the script {jump.Height:0.#} yd (a vertical speed of {seenJump.Vertical:0.#} is right)";
        }
        if (step.Kind is SceneStepKind.Turn or SceneStepKind.Summon && step.Orientation is { } a && match.Orientation is { } b && MathF.Abs(MathF.IEEERemainder(a - b, MathF.Tau)) > FacingTolerance)
            yield return $"It faces {b:0.##} in the sniff";
    }

    /// <summary>In yards per second.</summary>
    internal static bool IsOtherSpeed(float scripted, float seen) => MathF.Abs(scripted - seen) > seen * SpeedTolerance;

    /// <summary>One of them is more, and by so much that everybody sees it.</summary>
    private static bool IsMuchMore(float one, float other) => Math.Max(one, other) > Math.Min(one, other) * JumpTolerance && MathF.Abs(one - other) > MinJumpDifference;

    private static string Shorten(string text) => text.Length > ShownText ? text[..ShownText] + "..." : text;

    private string Describe(ScriptedStep step) => Describe(step.Entry, step.Kind, step.Ids, step.Texts, step.Position) + (step.Relative is { } relative ? $" {relative}" : step.ToPlayer ? " to the player" : step.ToHome ? " back to its place" : step.Goal is { } goal ? $" to the closest {SceneGoal.Describe(goal)}" : "") + step.Runs switch { true => ", runs", false => ", walks", _ => "" } + Describe(step.Equipment);

    private string Describe(SceneStep step) => Describe(step.Entry, step.Kind, step.Kind is SceneStepKind.Talk or SceneStepKind.Move or SceneStepKind.Jump or SceneStepKind.Teleport
        or SceneStepKind.Turn or SceneStepKind.Despawn or SceneStepKind.Attack or SceneStepKind.Equip ? [] : [step.Id],
        [.. step.Texts], ScenePosition.Of(step.Position)) + (step.Kind != SceneStepKind.Move ? "" : step.Runs ? ", runs" : ", walks") + Describe(step.Equipment);

    private static string Describe(EquipmentItems? held) => held is { } items ? $" {items.MainHand}, {items.OffHand}, {items.Ranged}" : "";

    private string Describe(uint entry, SceneStepKind kind, IReadOnlyList<uint> ids, IReadOnlyList<string> texts, ScenePosition? position) =>
        $"{entry}: {kind}" + (ids.Count > 0 ? " " + string.Join(" or ", ids.Select(id => kind is SceneStepKind.Cast or SceneStepKind.RemoveAura ? spells.Named(id) : id.ToString())) : "") +
        (texts.Count > 0 ? " " + string.Join(" or ", texts.Select(t => $"'{Shorten(t)}'")) : "") + (position is { } p ? $" to {p}" : "");
}

using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares a script with a scene of a sniff: finds which steps are the same ones, then compares their times,
/// places and the rest.</summary>
public sealed class SceneVerifier
{
    /// <summary>The same step again and again.</summary>
    private const int MinPulses = 4;
    /// <summary>The timers of the servers are not exact, and the packets come late.</summary>
    private const int TimeTolerance = 1000;
    /// <summary>Two scripts say the same line once each.</summary>
    private const int SameLineMs = 5000;
    /// <summary>A move to somewhere else is another move.</summary>
    private const float SameMoveYards = 10;
    private const float PositionTolerance = 2;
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
            checks.AddRange(FailedSearches(script.Searches, places, start));
        checks.AddRange(script.Failures.Select(f => new SceneStepCheck { Place = f.Place, What = f.What, At = f.Time, Result = VerificationResult.Differs, Why = f.Why }));
        // a script does not explain what it does too rarely itself
        var own = script.Steps.Select(s => (s.Place.Script, s.Place.Row)).ToHashSet();
        var missing = verifier.Missing(others.SelectMany(o => o.Steps).Where(s => !own.Contains((s.Place.Script, s.Place.Row))).ToList(), start);
        var confirmed = checks.Count(c => c.Result == VerificationResult.Confirmed);
        var compared = checks.Count(c => c.Result != VerificationResult.CantTell) + missing.Count(m => m.DoneBy == null);
        return new SceneVerification
        {
            Script = script.Name, Origin = script.Origin, StartedBy = script.Trigger, StartEvent = script.Start,
            Summoned = [.. verifier.summons.Select(s => s.Key)], NeverStarts = script.NeverStarts, Compared = compared, Confirmed = confirmed, StartsAt = start,
            StartSlackMs = SlackOf(script.Steps), Steps = checks, Missing = missing,
            Notes = [.. script.Notes, .. verifier.LinesOfOtherTypes(), .. verifier.WideWaits()]
        };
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
    private IEnumerable<string> WideWaits()
    {
        var widths = new Dictionary<string, int>();
        for (int i = 0; i < scripted.Count; ++i)
        {
            if (matches[i] == -1)
                continue;
            var step = scripted[i];
            var width = step.Time.Max - step.Time.Min;
            var before = widths.GetValueOrDefault(step.Place.Script);
            widths[step.Place.Script] = Math.Max(before, width);
            if (width - before >= WideWaitMs)
                yield return $"{step.Place.Script}, row {step.Place.Row} waits a random time of up to {(width - before).Seconds()} more: " +
                    $"it comes {seen[matches[i]].Time} ms after the beginning of this scene, but nearly every time would be right. " +
                    "Compare the wait with other plays";
        }
    }

    private static IEnumerable<SceneStepCheck> FailedSearches(IEnumerable<ScriptedSearch> searches, ActorPlaces places, long start)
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

    private static string? WhyNotFound(ScriptedSearch search, ActorPlaces places, long start)
    {
        if (places.SpawnOf(search.For) is { } spawn && search.Time.Max + start + TimeTolerance < spawn)
            return $"It is not there yet, it spawns {(spawn - search.Time.Max - start).Seconds()} later in the sniff: the script does not find it";
        return places.DistanceOf(search.From, search.For, MiddleOf(search.Time) + start) is { } distance && distance > search.Yards + Math.Min(SearchTolerance, search.Yards)
            ? $"It is {distance:0} yd away in the sniff: the script does not find it" : null;
    }

    private static long MiddleOf(TimeRange time) => ((long)time.Min + time.Max) / 2;

    /// <summary>There is no other one like it: it tells which moment of the script it is.</summary>
    private static bool IsDistinctive(SceneStepKind kind) => kind is SceneStepKind.Talk or SceneStepKind.Cast or SceneStepKind.Summon or SceneStepKind.Jump
        or SceneStepKind.Faction or SceneStepKind.Despawn or SceneStepKind.KillCredit;

    private static bool IsEmote(SceneStepKind kind) => kind is SceneStepKind.Emote or SceneStepKind.EmoteState;

    private static bool IsState(SceneStepKind kind) => kind is SceneStepKind.StandState or SceneStepKind.EmoteState or SceneStepKind.AnimKitState
        or SceneStepKind.AddNpcFlags or SceneStepKind.RemoveNpcFlags or SceneStepKind.Faction;

    private static bool IsSame(ScriptedStep script, SceneStep step)
    {
        // the sniff does not tell who gives it
        if (script.Kind == SceneStepKind.KillCredit)
            return step.Kind == SceneStepKind.KillCredit && script.Ids.Contains(step.Id);
        if (script.Entry != step.Entry && !step.IsSummonerUnknown || script.Kind != step.Kind && !(IsEmote(script.Kind) && IsEmote(step.Kind)))
            return false;
        if (script.Route != null) // they are not paired one by one
            return false;
        return script.Kind switch
        {
            SceneStepKind.Talk => script.Texts.Any(t => SceneText.Same(t, step.Text) || step.OtherTexts.Any(other => SceneText.Same(t, other))),
            SceneStepKind.Move or SceneStepKind.Jump => DistanceOf(script, step) <= SameMoveYards,
            SceneStepKind.AddNpcFlags or SceneStepKind.RemoveNpcFlags => script.Ids.Any(id => (id & step.Id) != 0),
            SceneStepKind.Turn or SceneStepKind.Despawn => true,
            _ => script.Ids.Contains(step.Id)
        };
    }

    private static float DistanceOf(ScriptedStep script, SceneStep step) => script.Position is { } a && ScenePosition.Of(step.Position) is { } b ? a.DistanceTo(b) : 0;

    /// <summary>The scene can start before or after the script: most of the steps tell when.</summary>
    /// <param name="triggeredAt">then the script starts, when one of the steps agrees</param>
    private long FindStart(long? triggeredAt)
    {
        var offsets = new List<long>();
        foreach (var onlyDistinctive in new[] { true, false })
        {
            foreach (var script in scripted)
                if (!onlyDistinctive || IsDistinctive(script.Kind))
                    offsets.AddRange(seen.Where(s => IsSame(script, s)).Select(s => s.Time - MiddleOf(script.Time)));
            if (offsets.Count > 0)
                break;
        }
        // nothing of the script can come before it starts
        if (triggeredAt is { } earliest && offsets.RemoveAll(o => o < earliest - TimeTolerance) > 0 && offsets.Count == 0)
            return earliest;
        if (offsets.Count == 0)
            return 0;
        if (triggeredAt is { } trigger && offsets.Exists(o => Math.Abs(o - trigger) <= TimeTolerance))
            offsets.RemoveAll(o => Math.Abs(o - trigger) > TimeTolerance);
        // the one with the most others around it, the closest ones count more; then the closest to the start
        return offsets.Distinct().OrderByDescending(o => offsets.Sum(other => Math.Max(0, TimeTolerance - Math.Abs(other - o)))).ThenBy(Math.Abs).First();
    }

    private void Match(long start)
    {
        MatchThose(IsDistinctive, step => start);
        // the rest goes with the closest step which is known already: the times before it can be wrong
        var anchors = Enumerable.Range(0, scripted.Count).Where(i => matches[i] != -1).Select(i =>
            (at: MiddleOf(scripted[i].Time), offset: seen[matches[i]].Time - MiddleOf(scripted[i].Time))).ToList();
        MatchThose(kind => !IsDistinctive(kind), step => anchors.Count == 0 ? start : anchors.MinBy(a => Math.Abs(a.at - MiddleOf(step.Time))).offset);
        for (int i = 0; i < scripted.Count; ++i)
            if (scripted[i].IsOfAll && matches[i] != -1)
                TakeSame(scripted[i], seen[matches[i]]);
        owner = FindOwner();
    }

    private string? FindOwner()
    {
        var own = Enumerable.Range(0, scripted.Count).Where(i => matches[i] != -1 && scripted[i] is { IsByAnother: false, IsOfAll: false })
            .Select(i => seen[matches[i]].Actor).OfType<string>().ToList();
        var most = own.GroupBy(a => a).MaxBy(g => g.Count());
        return most != null && most.Count() * 2 > own.Count ? most.Key : null;
    }

    /// <summary>The script has two creatures of one entry, and gives the step to the wrong one of them.</summary>
    private string? WhyOtherActor(ScriptedStep step, SceneStep match, long offset)
    {
        if (owner == null || step.IsOfAll || match.Actor is not { } actor || step.IsByAnother is not { } isByAnother || isByAnother != (actor == owner))
            return null;
        // the right one can do the same, then only the pair is wrong
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && seen[i].Actor is { } other && isByAnother != (other == owner) && IsSame(step, seen[i]) && IsInTime(step, seen[i], offset))
                return null;
        return isByAnother ? $"In the sniff the {step.Entry} with the script does it itself, not another one"
            : $"Another {step.Entry} does it in the sniff, not the one with the script: use it as the buddy or the target";
    }

    /// <summary>The others do the same in this moment, each once.</summary>
    private void TakeSame(ScriptedStep script, SceneStep first)
    {
        var done = new HashSet<string?> { first.Actor };
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && Math.Abs(seen[i].Time - first.Time) <= TimeTolerance && IsSame(script, seen[i]) && done.Add(seen[i].Actor))
                isTaken[i] = true;
    }

    private void MatchThose(Func<SceneStepKind, bool> isIt, Func<ScriptedStep, long> offsetOf)
    {
        var pairs = new List<Pair>();
        for (int i = 0; i < scripted.Count; ++i)
        {
            if (!isIt(scripted[i].Kind))
                continue;
            var expected = MiddleOf(scripted[i].Time) + offsetOf(scripted[i]);
            for (int j = 0; j < seen.Count; ++j)
                if (IsSame(scripted[i], seen[j]))
                    pairs.Add(new Pair(i, j, Math.Abs(seen[j].Time - expected) + DistanceOf(scripted[i], seen[j]) * YardMs));
        }
        foreach (var pair in pairs.OrderBy(p => p.Cost))
        {
            if (matches[pair.Scripted] != -1 || isTaken[pair.Seen])
                continue;
            matches[pair.Scripted] = pair.Seen;
            isTaken[pair.Seen] = true;
        }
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
                offset = offsets[step.Place.Script] = matches[i] == -1 ? start : offsets.Values.Prepend(start).Cast<long?>().FirstOrDefault(o => IsInTime(step, seen[matches[i]], o!.Value)) ?? start;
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
            var match = seen[matches[i]];
            var problems = Differences(step, match).ToList();
            if (WhyOtherActor(step, match, offset) is { } wrongActor)
                problems.Add(wrongActor);
            if (WhyLost(step, offset) is { } lost)
                problems.Add(lost);
            if (step.Kind == SceneStepKind.Summon && LeavesTooEarly(step, match) is { } early)
                problems.Add(early);
            if (!IsInTime(step, match, offset))
            {
                problems.Insert(0, $"It comes {Math.Abs(match.Time - offset - MiddleOf(step.Time)).Seconds()} {(match.Time - offset > MiddleOf(step.Time) ? "later" : "earlier")} in the sniff");
                // the steps after it are late as well: they are right, when this one is
                var next = Enumerable.Range(i + 1, scripted.Count - i - 1).Where(n => matches[n] != -1 && scripted[n].Place.Script == step.Place.Script).Cast<int?>().FirstOrDefault();
                var moved = match.Time - MiddleOf(step.Time);
                if (next is { } n && IsInTime(scripted[n], seen[matches[n]], moved) && !IsInTime(scripted[n], seen[matches[n]], offset))
                    offsets[step.Place.Script] = moved;
            }
            else if (before.TryGetValue(step.Place.Script, out var last) && WrongPause(last, i) is { } wrongPause)
                problems.Insert(0, wrongPause);
            before[step.Place.Script] = i;
            if (problems.Count == 0 && step.TurnsTo == TurnTo.Home && match.Orientation is { } facing)
            {
                checks.Add(check with { Result = VerificationResult.CantTell,
                    Why = $"It turns to {facing:0.##} in the sniff: right only when it looks there at its spawn", SeenAt = match.Time,
                    Packet = match.Packet != 0 ? match.Packet : null });
                continue;
            }
            if (problems.Count == 0 && notSummoned.Contains(step.Entry))
            {
                checks.Add(check with { Result = VerificationResult.CantTell, Why = $"It happens only when something summons {step.Entry} (see 'missing')",
                    SeenAt = match.Time, Packet = match.Packet != 0 ? match.Packet : null });
                continue;
            }
            checks.Add(check with
            {
                Result = problems.Count == 0 ? VerificationResult.Confirmed : VerificationResult.Differs, Why = problems.Count == 0 ? UnheardOf(step, match) : string.Join("; ", problems),
                SeenAt = match.Time, Packet = match.Packet != 0 ? match.Packet : null
            });
        }
        return checks;
    }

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

    private SceneStepCheck CheckRoute(SceneStepCheck check, ScriptedStep step, IReadOnlyList<ScenePosition> route, long offset)
    {
        SceneStep? first = null;
        var way = new List<ScenePosition>();
        var walker = FindWalker(step, route, offset);
        for (int i = 0; i < seen.Count; ++i)
        {
            var move = seen[i];
            if (!IsOnRoute(i, step, route, offset) || first != null && move.Actor != first.Actor || walker != null && move.Actor != walker || ScenePosition.Of(move.Position) is not { } to)
                continue;
            isTaken[i] = true;
            if (first == null)
                way.Add(move.Route?.From ?? route[0]);
            first ??= move;
            if (move.Route is { } walked)
                way.AddRange(walked.Points);
            else
                way.Add(to);
        }
        if (first == null)
            return Unmatched(check, step, offset);
        // when the scene goes on after the walk, all of it was seen
        var isSeenToTheEnd = step.Arrival.Max + offset + TimeTolerance < seen[^1].Time;
        var why = first.Route is { } sniffed && sniffed.DistanceFrom(route) is > SameMoveYards and var away ? $"It goes another way in the sniff, up to {away:0} yd from this one"
            : SceneRoute.FindDetour(route, way, isSeenToTheEnd) is { Yards: > SameMoveYards } detour ? $"It does not come to {detour.Place} in the sniff, that is {detour.Yards:0} yd off its way"
            : step.Speed is { } speed && first.Route is { Speed: > 0 and var seenSpeed } && MathF.Abs(speed - seenSpeed) > seenSpeed * SpeedTolerance
                ? $"It moves {seenSpeed:0.#} yd/s in the sniff, the script says {speed:0.#}"
            : step is { Runs: { } runs, Speed: null } && runs != first.Runs ? first.Runs ? "It runs in the sniff" : "It walks in the sniff" : null;
        return check with
        {
            Result = why != null ? VerificationResult.Differs : VerificationResult.Confirmed, Why = why,
            SeenAt = first.Time, Packet = first.Packet != 0 ? first.Packet : null
        };
    }

    private bool IsOnRoute(int index, ScriptedStep step, IReadOnlyList<ScenePosition> route, long offset) =>
        !isTaken[index] && seen[index] is { Kind: SceneStepKind.Move } move && move.Entry == step.Entry && ScenePosition.Of(move.Position) is { } to && !IsOfLaterRoute(step, move, to, offset) &&
        move.Time >= step.Time.Min + offset - TimeTolerance && move.Time <= step.Arrival.Max + offset + TimeTolerance && IsOn(route, to);

    /// <summary>Several creatures of the entry can go at the same time, on ways which are close: the one whose way is the closest.</summary>
    /// <returns>null = nobody, or the sniff does not tell who</returns>
    private string? FindWalker(ScriptedStep step, IReadOnlyList<ScenePosition> route, long offset)
    {
        string? walker = null;
        var closest = float.MaxValue;
        for (int i = 0; i < seen.Count; ++i)
        {
            if (!IsOnRoute(i, step, route, offset))
                continue;
            var move = seen[i];
            var away = move.Route?.DistanceFrom(route) ?? ScenePosition.Of(move.Position)?.DistanceTo(route[^1]) ?? 0;
            var cost = away * YardMs + Math.Abs(move.Time - offset - MiddleOf(step.Time));
            if (cost < closest)
                (closest, walker) = (cost, move.Actor);
        }
        return walker;
    }

    /// <summary>The creature goes on another path by then, and the place is on both. (paths which begin together are of several creatures)</summary>
    private bool IsOfLaterRoute(ScriptedStep step, SceneStep move, ScenePosition to, long offset)
    {
        foreach (var other in scripted)
            if (other.Route is { } route && other.Entry == step.Entry && other.Time.Min > step.Time.Min + TimeTolerance && other.Time.Min + offset - TimeTolerance <= move.Time && IsOn(route, to))
                return true;
        return false;
    }

    private static bool IsOn(IReadOnlyList<ScenePosition> route, ScenePosition place)
    {
        for (int i = 1; i < route.Count; ++i)
            if (place.DistanceTo(route[i - 1], route[i]) <= OnPathYards)
                return true;
        return false;
    }

    private static bool IsInTime(ScriptedStep step, SceneStep match, long offset) => match.Time >= step.Time.Min + offset - TimeTolerance && match.Time <= step.Time.Max + offset + TimeTolerance;

    private static IEnumerable<string> Differences(ScriptedStep step, SceneStep match)
    {
        if (DistanceOf(step, match) is > PositionTolerance and var distance)
            yield return $"It is {distance:0.#} yd away in the sniff, at {ScenePosition.Of(match.Position)}";
        if (step.Kind == SceneStepKind.Move && step.Runs is { } runs && runs != match.Runs)
            yield return match.Runs ? "It runs in the sniff" : "It walks in the sniff";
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

    /// <summary>One of them is more, and by so much that everybody sees it.</summary>
    private static bool IsMuchMore(float one, float other) => Math.Max(one, other) > Math.Min(one, other) * JumpTolerance && MathF.Abs(one - other) > MinJumpDifference;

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

    private SceneStepCheck Unmatched(SceneStepCheck check, ScriptedStep step, long offset)
    {
        // the packet of the vehicle can be all that tells about it
        if (step.Kind == SceneStepKind.Cast && step.Ids.Any(spells.IsBoarding) && places != null)
            foreach (var ride in places.RidesOf(step.Entry))
                if (ride.TimeMs >= step.Time.Min + offset - TimeTolerance && ride.TimeMs <= step.Time.Max + offset + TimeTolerance)
                    return check with { SeenAt = ride.TimeMs, Packet = ride.Packet };
        if (step.Kind == SceneStepKind.Cast && places != null)
            foreach (var aura in places.SpawnAurasOf(step.Entry))
                if (step.Ids.Contains(aura.Spell) && aura.TimeMs >= step.Time.Min + offset - TimeTolerance && aura.TimeMs <= step.Time.Max + offset + TimeTolerance)
                    return check with { SeenAt = aura.TimeMs, Packet = aura.Packet };
        if (step.Kind == SceneStepKind.Talk && places != null)
            foreach (var unclear in places.UnclearLinesOf(step.Entry))
                if (unclear.TimeMs >= step.Time.Min + offset - TimeTolerance && unclear.TimeMs <= step.Time.Max + offset + TimeTolerance)
                    return check with { Result = VerificationResult.CantTell,
                        Why = "It says something then, but in a language which the player does not understand", SeenAt = unclear.TimeMs, Packet = unclear.Packet };
        // the line is early or late, and the emote with it
        if (IsEmote(step.Kind) && LineWith(step) is { } moved && partsTaken.Add((moved, false)))
            return check with { SeenAt = moved.Time, Packet = moved.Packet != 0 ? moved.Packet : null };
        // an emote or a voice can be a part of the line
        if (seen.FirstOrDefault(s => s.Kind == SceneStepKind.Talk && s.Entry == step.Entry && IsInTime(step, s, offset) &&
                                     (IsEmote(step.Kind) && step.Ids.Contains(s.Id) || step.Kind == SceneStepKind.Sound && step.Ids.Contains(s.Voice)) &&
                                     !partsTaken.Contains((s, step.Kind == SceneStepKind.Sound))) is { } line && partsTaken.Add((line, step.Kind == SceneStepKind.Sound)))
            return check with { SeenAt = line.Time, Packet = line.Packet != 0 ? line.Packet : null };
        if (step.Kind == SceneStepKind.Cast && Enumerable.Range(0, scripted.Count).Any(i => matches[i] != -1 && scripted[i].Kind == SceneStepKind.Cast
            && scripted[i].Entry == step.Entry && scripted[i].Place.Script == step.Place.Script && scripted[i].Time == step.Time
            && scripted[i].Ids.Any(step.Ids.Contains)))
            return check with { Result = VerificationResult.CantTell, Why = "The same cast several times in one moment is compared once" };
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
        if (!actors.Contains(step.Entry))
            return check with { Result = VerificationResult.CantTell, Why = $"{step.Entry} is not one of the actors: add it to compare what it does" };
        if (step.IsOptional)
            return check with { Result = VerificationResult.CantTell, Why = "Not in this play of the scene, but the script does it only sometimes" };
        if (step.Time.Max + offset < -SceneBuilder.SameMomentMs || seen.Count == 0 || step.Time.Max + offset > seen[^1].Time + TimeTolerance)
            return check with { Result = VerificationResult.CantTell, Why = "It comes before the first or after the last packet of the range: give a wider range to compare it" };
        if (IsState(step.Kind))
            return OtherStateAt(step, offset) is { } other
                ? check with { Result = VerificationResult.Differs, Why = $"It changes to something else in the sniff: {Describe(other)}", SeenAt = other.Time,
                    Packet = other.Packet != 0 ? other.Packet : null }
                : check with { Result = VerificationResult.CantTell, Why = "The sniff shows only changes: it can have been so already" };
        if (TwinOf(step, offset) is var (twin, once))
            return check with { Result = VerificationResult.Differs, Repeats = new RepeatedStep(twin.Place, step.Kind, once.Packet),
                Why = $"{twin.Place.Script}, row {twin.Place.Row} does the same at this time: it would happen twice, in the sniff it happened once" };
        return check with { Result = VerificationResult.NotSeen, Why = "It did not happen in the sniff, or it was something else (see 'missing')" };
    }

    /// <returns>a change of the same state at the same time which nothing in the script does, null = none</returns>
    private SceneStep? OtherStateAt(ScriptedStep step, long offset)
    {
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && seen[i].Kind == step.Kind && seen[i].Entry == step.Entry && IsInTime(step, seen[i], offset))
                return seen[i];
        return null;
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

    private List<MissingSceneStep> Missing(IReadOnlyList<ScriptedStep> others, long start)
    {
        var missing = new List<MissingSceneStep>();
        for (int i = 0; i < seen.Count; ++i)
            if (!isTaken[i] && (!seen[i].IsSummonerUnknown || notSummoned.Contains(seen[i].Id)) && !IsEndOfSummon(seen[i], start))
                missing.Add(new MissingSceneStep
                {
                    Kind = seen[i].Kind,
                    What = notSummoned.Contains(seen[i].Id) && seen[i].Kind == SceneStepKind.Summon
                        ? $"{seen[i].Id} appears{(ScenePosition.Of(seen[i].Position) is { } place ? $" at {place}" : "")}. " +
                        "The database has no spawn there and nothing in the scripts summons it" : Describe(seen[i]), SeenAt = seen[i].Time,
                        Packet = seen[i].Packet != 0 ? seen[i].Packet : null,
                    // (every script turns and despawns somebody)
                    DoneBy = seen[i].Kind is SceneStepKind.Turn or SceneStepKind.Despawn ? null : others.Where(s => IsSame(s, seen[i])).MinBy(s => DistanceOf(s, seen[i]))?.Place
                });
        for (int i = 0; i < scripted.Count; ++i)
            if (scripted[i].HasLineEmote == false && matches[i] != -1 && seen[matches[i]] is { Id: > 0 } line && !partsTaken.Contains((line, false)) && !HasEmoteAt(line, start))
                missing.Add(new MissingSceneStep
                {
                    What = $"{line.Entry}: Emote {line.Id} with the line '{Shorten(line.Text ?? "")}', its broadcast_text has none", SeenAt = line.Time, Packet = line.Packet != 0 ? line.Packet : null
                });
        // a pulse is one thing which the script lacks
        return missing.GroupBy(m => (m.What, m.DoneBy))
            .SelectMany(same => same.Count() is >= MinPulses and var times ? [same.First() with { Times = times }] : same.AsEnumerable()).OrderBy(m => m.SeenAt).ToList();
    }

    private bool HasEmoteAt(SceneStep line, long start)
    {
        foreach (var step in scripted)
            if (IsEmote(step.Kind) && step.Entry == line.Entry && step.Ids.Contains(line.Id) && Math.Abs(MiddleOf(step.Time) + start - line.Time) <= TimeTolerance)
                return true;
        return false;
    }

    private static string Shorten(string text) => text.Length > ShownText ? text[..ShownText] + "..." : text;

    private string Describe(ScriptedStep step) => Describe(step.Entry, step.Kind, step.Ids, step.Texts, step.Position) + step.Runs switch { true => ", runs", false => ", walks", _ => "" };

    private string Describe(SceneStep step) => Describe(step.Entry, step.Kind, step.Kind is SceneStepKind.Talk or SceneStepKind.Move or SceneStepKind.Jump
        or SceneStepKind.Turn or SceneStepKind.Despawn ? [] : [step.Id],
        [.. step.Texts], ScenePosition.Of(step.Position)) + (step.Kind != SceneStepKind.Move ? "" : step.Runs ? ", runs" : ", walks");

    private string Describe(uint entry, SceneStepKind kind, IReadOnlyList<uint> ids, IReadOnlyList<string> texts, ScenePosition? position) =>
        $"{entry}: {kind}" + (ids.Count > 0 ? " " + string.Join(" or ", ids.Select(id => kind == SceneStepKind.Cast ? spells.Named(id) : id.ToString())) : "") +
        (texts.Count > 0 ? " " + string.Join(" or ", texts.Select(t => $"'{Shorten(t)}'")) : "") + (position is { } p ? $" to {p}" : "");
}

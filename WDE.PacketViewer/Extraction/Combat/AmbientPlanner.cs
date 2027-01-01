using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Names the repeated things for people.</summary>
internal sealed class AmbientNamer(IDbcSpellService spells, EmoteNames emotes)
{
    public string NameOf(uint emote) => emotes.Of([emote]);
    public string NameOf(IReadOnlyList<uint> all) => $"emotes {emotes.Of(all)}";

    public string NameOf(AmbientKey key, AmbientObservation seen) => key.Kind switch
    {
        AmbientKind.Spell => spells.Named(key.Spell),
        AmbientKind.Emotes => $"emotes {emotes.Of(seen.Emotes.Keys)}",
        _ => $"'{seen.Lines.MaxBy(l => l.Value.Count).Key}'" + (seen.Lines.Count > 1 ? $" and {seen.Lines.Count - 1} other line(s)" : "")
    };
}

/// <summary>What the script of a creature does outside of combat.</summary>
/// <param name="Actions">of the draft</param>
/// <param name="Notes">what the reader of the draft has to know, also why something is not in it</param>
internal readonly record struct AmbientPlan(List<AmbientAction> Actions, List<string> Notes);

/// <summary>Decides which of the repeated things of a creature are timers of its script.</summary>
internal sealed class AmbientPlanner
{
    private const int MaxTargetsTold = 5;
    /// <summary>After the spawn, or a fight.</summary>
    private static readonly TimeRange AfterBegin = new(1000, 1000);
    private const int MsPerMinute = 60_000;
    /// <summary>A channel which was kept up for less tells nothing.</summary>
    private const int LongMs = 10_000;
    /// <summary>So many of the longest and of the shortest pauses don't count: one of this number.</summary>
    private const int RareExtremes = 10;
    /// <summary>One of so many never did it: that is worth a question.</summary>
    private const int MuteShare = 3;

    private readonly AmbientRecord record;
    private readonly IReadOnlyList<KeyValuePair<AmbientKey, AmbientObservation>> repeated;
    private readonly AmbientNamer namer;
    private readonly IDbcSpellService spells;
    private readonly ICachedDatabaseProvider database;
    private readonly IReadOnlySet<uint> addonAuras;
    private readonly int spawnCount;
    /// <summary>A creature with so many spawns does many things, e.g. an invisible one for all purposes.</summary>
    private const int ManySpawns = 50;

    private readonly Dictionary<AmbientKey, AmbientObservation> isDrafted;
    /// <summary>Always so long after a spell.</summary>
    private readonly record struct NextStep(AmbientKey Key, int DelayMs, int Times);
    /// <summary>What always comes after a spell, by that one.</summary>
    private readonly ILookup<uint, NextStep> next;
    private readonly HashSet<AmbientKey> follows;
    /// <summary>Of the spells of which one timer casts a random one, by the first of them.</summary>
    private readonly Dictionary<uint, SpellChoice> choices;
    /// <summary>They are cast instead of the first one.</summary>
    private readonly HashSet<AmbientKey> others;

    private readonly IReadOnlyList<SniffedObject> creatures;

    private readonly AmbientPlan plan = new([], []);

    /// <param name="record">what was seen of the creature</param>
    /// <param name="repeated">what of it comes again and again</param>
    /// <param name="namer">for the notes</param>
    /// <param name="spells">for what the spells do</param>
    /// <param name="database">for the names of the targets</param>
    /// <param name="addonAuras">what the creature gets without a script</param>
    /// <param name="spawnCount">how many spawns of the creature the database has</param>
    /// <param name="creatures">of the entry, in the sniffs</param>
    public AmbientPlanner(AmbientRecord record, IReadOnlyList<KeyValuePair<AmbientKey, AmbientObservation>> repeated, AmbientNamer namer,
        IDbcSpellService spells, ICachedDatabaseProvider database, IReadOnlySet<uint> addonAuras, int spawnCount, IReadOnlyList<SniffedObject> creatures)
    {
        this.creatures = creatures;
        (this.record, this.repeated, this.namer, this.spells, this.database, this.addonAuras, this.spawnCount) = (record, repeated, namer, spells, database, addonAuras, spawnCount);
        isDrafted = repeated.Where(r => (record.IsOfEntry(r.Key, r.Value) || record.OnceAfterSpawn(r.Key, r.Value, spells) != null) && record.BuffDurationOf(r.Key, r.Value, spells) == null
            && !(r.Key.Kind == AmbientKind.Spell && record.Parts.ContainsKey(r.Key.Spell))).ToDictionary(r => r.Key, r => r.Value);
        // (a rare one of them can be too seldom for a timer of its own)
        foreach (var choice in record.Choices.Where(c => c.Spells.Count(IsDrafted) >= SpellChoices.EnoughFrequent))
            foreach (var rare in choice.Spells)
                if (record.Actions.TryGetValue(AmbientKey.Of(rare), out var seen))
                    isDrafted.TryAdd(AmbientKey.Of(rare), seen);
        next = record.Follows.Where(f => isDrafted.ContainsKey(f.Key) && IsDrafted(f.Value.First)).ToLookup(f => f.Value.First, f => new NextStep(f.Key, f.Value.DelayMs, f.Value.Times));
        follows = next.SelectMany(n => n).Select(n => n.Key).ToHashSet();
        choices = record.Choices.Where(c => c.Spells.All(s => IsDrafted(s) && !follows.Contains(AmbientKey.Of(s)) && !next.Contains(s))).ToDictionary(c => c.Spells[0]);
        others = choices.Values.SelectMany(c => c.Spells.Skip(1)).Select(AmbientKey.Of).ToHashSet();
    }

    private bool IsDrafted(uint spell) => isDrafted.ContainsKey(AmbientKey.Of(spell));

    public AmbientPlan Plan()
    {
        foreach (var answer in record.Answers.Values.Concat(record.AnswersToSeveral))
            AddAnswer(answer);
        foreach (var (answer, script) in record.AnswersOfCore)
            plan.Notes.Add($"Not in the draft: {spells.Named(answer.Reaction.Spell)}. It comes {answer.Reaction.Describe(spells.Named(script.Spell))}, and that spell has the script {script.Script} in the core: probably that one does it");
        foreach (var deed in record.DeedsOfOthers)
            plan.Notes.Add(deed.Describe(spells));
        if (record.EmotesOfHits is { } emotes)
            AddAnswer(emotes);
        if (record.LinesOfHits is { } lines)
            AddAnswer(lines);
        foreach (var (end, script) in record.EndsOfCore)
            plan.Notes.Add($"Not in the draft: it despawns {end.After} after {spells.Named(end.Hit)} hits it, and that spell has the script {script.Script} in the core: probably that one does it");
        foreach (var end in record.EndsOfHits)
            AddEnd(end);
        foreach (var channel in record.EndlessChannels)
            AddChannel(channel);
        foreach (var (key, seen) in repeated)
            if (record.BuffDurationOf(key, seen, spells) is { } duration)
                AddBuff(key, seen, duration);
            else if (WhyNotDrafted(key, seen) is { } reason)
                plan.Notes.Add($"Not in the draft: {namer.NameOf(key, seen)}. {reason}{WhatComesWith(key)}");
            else if (follows.Contains(key) || others.Contains(key))
                continue;
            else if (record.OnceAfterSpawn(key, seen, spells) is { } afterSpawn)
                AddOnce(key, seen, afterSpawn);
            // (one of two spells in turns, but no list can cast both)
            else if (seen.Intervals.Count == 0 && ChoiceOf(key) == null)
                plan.Notes.Add($"Not in the draft: {namer.NameOf(key, seen)}, {seen.Count.Times()}. No creature was seen doing it twice, so nobody knows its pauses");
            else
                AddTimer(key, seen);
        return plan;
    }

    private void AddAnswer(AmbientAnswer answer)
    {
        var (spell, to, _, count, _, hits, _) = answer.Reaction;
        var after = answer.Reaction.After;
        var when = $"{spells.Named(spell)}. It comes {answer.Reaction.Describe(spells.Named(to))} ({count} of {hits} times)";
        if (!answer.IsOfScript(spells))
        {
            plan.Notes.Add($"Not in the draft: {when}" + (answer.Reaction.IsChain
                ? ": one of them sets off the next one. An event of that hit does it, but it needs a cooldown or a condition (the creature does not have the aura yet), or it sets off itself for ever"
                : answer.IsOfSpell(spells) ? ": that spell casts it on its own" : answer.Reaction.GoesOn
                ? ", and then again and again: an event of that hit begins with it, and no timer" : ": an event of that hit casts it, and no timer"));
            return;
        }
        if (record.IsOfDeath(answer))
        {
            plan.Notes.Add($"Not in the draft: {when}, and the creature dies in the same moment ({answer.Seen.AtOwnDeath} times). One event does it, not both: the script of the death has it");
            return;
        }
        plan.Notes.Add($"{when}: the draft has an event of that hit{answer.Reaction.UnexplainedNote}{answer.Reaction.UnansweredNote}");
        var steps = record.StepsOfAnswers.Where(s => s.First == spell).OrderBy(s => s.After.Min).ToList();
        foreach (var step in steps)
            plan.Notes.Add($"{spells.Named(step.Spell)} always comes {step.After} after that ({step.Count} times): the same event does both");
        // (with more steps it is a scene)
        var gone = steps.Count == 0 && new SpellAnswer(to, after).IsAtOnce && answer.Seen.GoneAfterMs is { } ms ? (int)TimeRounding.Pause(ms) : (int?)null;
        if (gone != null)
            plan.Notes.Add($"Each time it despawned right after that, and the draft does it, too: the hit ends it");
        plan.Actions.Add(new AmbientAction
        {
            Kind = AmbientKind.Spell, Spell = spell, TargetEntry = AimOf(spell, answer.Seen), NeedsTarget = spells.NeedsTarget(spell), RepeatMin = 0, RepeatMax = 0,
            Answers = new SpellAnswer(to, new TimeRange(TimeRounding.Down(after.Min), TimeRounding.Up(after.Max)), answer.IsOnCaster),
            Then = [.. steps.Select(s => new AmbientFollower(s.Spell, (s.After.Min + s.After.Max) / 2, null, false))],
            DespawnsAfterMs = gone
        });
    }

    private void AddAnswer(EmoteAnswer answer)
    {
        plan.Notes.Add($"{namer.NameOf(AmbientKey.Emotes, answer.Seen)}: played at once when {spells.Named(answer.To)} of another creature hits it " +
                       $"({answer.Count} of {answer.Hits} hits, first in packet {answer.Seen.Packets[0]}): the draft has an event of that hit");
        plan.Actions.Add(new AmbientAction { Kind = AmbientKind.Emotes, Emotes = MostFrequent(answer.Seen.Emotes), EmoteTimes = answer.Seen.Emotes, Sound = answer.Seen.Sound, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(answer.To, default) });
    }

    private void AddAnswer(HitLines lines)
    {
        var answer = new SpellAnswer(lines.To, new TimeRange(TimeRounding.Down(lines.After.Min), TimeRounding.Up(lines.After.Max)));
        plan.Notes.Add($"It speaks {(answer.IsAtOnce ? "at once" : lines.After)} {(answer.IsAtOnce ? "when" : "after")} {spells.Named(lines.To)} hits it ({lines.Count} of {lines.Hits} hits, first in packet {lines.Packets[0]}): the draft has an event of that hit" +
                       (lines.StartsFight ? ". It attacks then as well, and in the fights which begin without that spell it says nothing: the event of the hit has to start the fight, too" : "") +
                       (lines.IsOfGroup ? ". Others answer the same spell with lines of their own" : "") +
                       (lines.IsMostlyAnswered ? "" : ". The other hits had no line: give the event a chance, or look if only the first hit of a creature makes it speak"));
        if (lines.Then is { } seen)
            plan.Notes.Add($"After the line it {string.Join(", ", Describe(seen))}, each time ({seen.Times} creatures). " +
                           (seen.WalksAfterMs == null ? "The draft does it, too" : "The draft does it, too, but not the walk: see sniff_scene_draft for where it goes"));
        plan.Actions.Add(new AmbientAction
        {
            Kind = AmbientKind.Lines, Line = lines.Line, RepeatMin = 0, RepeatMax = 0, Answers = answer, Stands = lines.Then?.Stands,
            DespawnsAfterMs = lines.Then?.Gone is { Middle: var ms } ? (int)TimeRounding.Pause(ms) : null
        });
    }

    private void AddEnd(HitEnd end)
    {
        var credit = end.Credit is { } entry && !spells.LeadsToCredit(end.Hit, entry) ? end.Credit : null;
        // (an answer to the same hit has the despawn already)
        if (plan.Actions.Find(a => a.Answers?.Hit == end.Hit && a.DespawnsAfterMs != null) is { } answer)
        {
            if (credit is { } missing && !spells.LeadsToCredit(answer.Spell, missing))
            {
                answer.Credit = missing;
                plan.Notes.Add($"The event of {spells.Named(end.Hit)} also gives the credit for {CreatureNamed(missing)}, which came in the same moment");
            }
            return;
        }
        plan.Notes.Add($"It despawned {end.After} after {spells.Named(end.Hit)} hit it ({end.Count} of {end.Hits} hits, first in packet {end.Packets[0]}): the draft has an event of that hit" +
                       (credit != null ? $". It also gives the credit for {CreatureNamed(credit.Value)}, which came in the same moment" : end.Credit is { } ofSpell ? $". The spell itself gives the credit for {CreatureNamed(ofSpell)}" : ""));
        plan.Actions.Add(new AmbientAction
        {
            Kind = AmbientKind.End, RepeatMin = 0, RepeatMax = 0, Answers = new SpellAnswer(end.Hit, default), Credit = credit, DespawnsAfterMs = (int)TimeRounding.Pause(end.After.Middle)
        });
    }

    private static IEnumerable<string> Describe(Aftermath seen)
    {
        if (seen.Stands is { } pose)
            yield return $"changes its stand state from {pose.From} to {pose.To}";
        if (seen.WalksAfterMs is { } walks)
            yield return $"walks off {(walks < SceneBuilder.SameMomentMs ? "at once" : $"after {((long)walks).Seconds()}")}";
        if (seen.Gone is { } gone)
            yield return $"despawns after {gone}";
    }

    private void AddChannel(EndlessChannel channel)
    {
        plan.Notes.Add($"{spells.Named(channel.Spell)}{(channel.Target is { } on ? $" on {CreatureNamed(on)}" : "")}: a channel without an end, {channel.Units.Count} creature(s) keep it up outside of fights " +
                       (channel.BeginsAtSpawn ? $"(it began {channel.Sights} of {channel.Sights} times as soon as they spawned, first in packet {channel.Packets[0]}). "
                           : $"(seen beginning {channel.Casts} times, and {channel.Sights} times when they came into sight, first in packet {channel.Packets[0]}). ") +
                       (channel.Repeat is { } again ? $"It was cast again every {again}" : "No creature cast it again" + (channel.KeptMs >= LongMs ? $", one kept it up for {channel.KeptMs.Seconds()}" : "") + (channel.BeginsAtSpawn ? ": the draft has an event of the spawn" : ": once is enough, and again when it is home after a fight")));
        // (what it does on itself is an aura: the scripts of the databases cast mostly the beams, five of six channels like this are in the addons)
        if (channel.Target == null)
        {
            plan.Notes.Add("Not in the draft: " + (addonAuras.Contains(channel.Spell) ? "creature_template_addon has it already"
                : "it belongs to the auras of creature_template_addon, or of creature_addon when only some spawns have it (sniff_extract_candidates, kind addon). Only a creature which stops it for something else needs a script for it"));
            return;
        }
        if (channel.After is { } before)
        {
            plan.Notes.Add($"Not in the draft: each time it began right after {spells.Named(before)}. One step does both, and nothing here tells when it comes: " +
                           "look where the creature was then (sniff_events), e.g. at an end of its path, where a script of the point does it");
            return;
        }
        if (channel.IsStopped)
        {
            plan.Notes.Add($"Not in the draft: it stopped after {channel.KeptMs.Seconds()} at most, though the spell has no end. It is a step of a scene or an answer to something: look at what comes right before it (sniff_events)");
            return;
        }
        if (!channel.IsOfMost)
        {
            plan.Notes.Add($"Not in the draft: only {channel.Units.Count} creatures channel {spells.Named(channel.Spell)}, {channel.Others} others of the entry don't. " +
                           $"Give it to the script of these spawns: {string.Join(", ", channel.Units.Take(MaxTargetsTold))}");
            // (a cast of its own would stop the channel)
            var ofOthers = isDrafted.Where(d => d.Key.Kind == AmbientKind.Spell && d.Key.Spell != channel.Spell && !d.Value.Units.Overlaps(channel.Units)).Select(d => d.Key.Spell).ToList();
            if (ofOthers.Count > 0)
                plan.Notes.Add(DraftQuestion.Of($"None of the {channel.Units.Count} creatures which channel {spells.Named(channel.Spell)} was seen casting {spells.Named(ofOthers)}, which the draft gives to the whole entry: it would stop their channel. " +
                    "These are two groups: give each spell to the spawns which cast it"));
            return;
        }
        if (channel.Others > 0)
            plan.Notes.Add($"{channel.Others} creature(s) of the entry were seen without {spells.Named(channel.Spell)}: look at them, they can need a script of their own");
        var findsTarget = spells.IsAroundCaster(channel.Spell);
        if (channel.Farther.Count > 0 && !findsTarget)
            plan.Notes.Add($"The draft takes the closest target, but {channel.Farther.Count} of {channel.Units.Count} creatures channel on one farther away: " +
                           $"{string.Join(", ", channel.Farther.Take(MaxTargetsTold).Select(f => $"{f.Unit} on {f.Target} ({f.Yards:0} yd, the closest is {f.ClosestYards:0} yd away)"))}. Their spawns need the guid of the target");
        if (channel.TargetYards == null && !findsTarget)
            plan.Notes.Add("How far away the target is was not seen: the draft looks for it near, check the distance to the spawn of the target");
        var walks = creatures.Any(c => channel.Units.Contains(c.GuidString) && (c.DatabaseCreature?.MovementType.HasPath() ?? false));
        if (walks)
            plan.Notes.Add("It walks a path while it channels: the channel must not stop it");
        plan.Actions.Add(new AmbientAction
        {
            WhileWalking = walks, Kind = AmbientKind.Spell, Spell = channel.Spell, First = AfterBegin, IsAtSpawn = channel.BeginsAtSpawn && channel.Repeat == null, TargetEntry = findsTarget ? null : channel.Target, TargetYards = channel.TargetYards, NeedsTarget = spells.NeedsTarget(channel.Spell),
            RepeatMin = TimeRounding.Down(channel.Repeat?.Min ?? 0), RepeatMax = TimeRounding.Up(channel.Repeat?.Max ?? 0)
        });
    }

    private static List<uint> MostFrequent(IReadOnlyDictionary<uint, int> emotes) => [.. emotes.OrderByDescending(e => e.Value).Select(e => e.Key)];

    private void AddBuff(AmbientKey key, AmbientObservation seen, int duration)
    {
        if (record.IsOnlyOfSpawn(seen, duration))
        {
            plan.Notes.Add($"Not in the draft: {namer.NameOf(key, seen)}. All {seen.Count} casts came in the moment of a spawn, and nobody saw one of the creatures for the {((long)duration).Seconds()} which it lasts: " +
                           "it belongs to the auras of creature_template_addon, no timer casts it again");
            return;
        }
        plan.Actions.Add(new AmbientAction { Kind = key.Kind, Spell = key.Spell, First = AfterBegin, RepeatMin = duration, RepeatMax = duration });
        plan.Notes.Add($"{namer.NameOf(key, seen)}: {seen.Units.Count} creatures cast it on themselves, {(seen.Intervals.Count == 0 ? "once each" : $"and again after {TimeRange.Of(seen.Intervals)}")}. " +
                       $"It is a buff of {duration / MsPerMinute} minutes, the draft casts it at once and again when it is over");
    }

    /// <summary>What follows a spell without an event of its own has none either.</summary>
    private string WhatComesWith(AmbientKey key) => key.Kind == AmbientKind.Spell && next.Contains(key.Spell)
        ? $". The same for what always follows it: {string.Join(", ", next[key.Spell].Select(n => $"{namer.NameOf(n.Key, isDrafted[n.Key])} after {n.DelayMs.Seconds()}"))}"
        : "";

    /// <returns>null = it has a timer</returns>
    private string? WhyNotDrafted(AmbientKey key, AmbientObservation seen)
    {
        if (record.OnceAfterSpawn(key, seen, spells) != null)
            return null;
        if (key.Kind == AmbientKind.Spell && seen.OnlyRenewsItsAura(spells, key.Spell))
            return seen.AuraKept.Count > 1
                ? $"It casts it on itself again and again after something took the aura away ({seen.AuraKept.Count} times): a step of what it does then, and no timer. See sniff_events for the whole order"
                : $"It casts it on itself again, {seen.Count} times with pauses of {TimeRange.Of(seen.Intervals)}, but the aura has no end: the server only renews it. " +
                   "It belongs to the auras of the creature (addon), and no timer casts it";
        if (!record.IsOfEntry(key, seen))
            return record.CauseOfFew(key, seen) is { } cause
                ? $"It comes {(cause.DelayMs == 0 ? "with" : $"about {cause.DelayMs.Seconds()} after")} {spells.Named(cause.First)} ({cause.Times} times), and only those which cast that do it: a step of what starts that spell"
                : $"Only {seen.UnitsAlike} of {record.UnitsWithTimeFor(seen)} creatures did it, " +
                   $"so it belongs to some spawns or to something near them{WhoDoesIt(key, seen)}{TimesOfFew(key, seen)}";
        if (key.Kind == AmbientKind.Spell && record.EndlessChannels.Count == 0 && spells.NeedsChannel(key.Spell))
            return $"{seen.Count} times by {seen.Units.Count.Creatures()} with pauses of {TimeRange.Of(seen.Intervals)}. It goes to where a channel of the caster is, " +
                   "and none was seen: a script would cast nothing, the server chose the place in another way";
        if (seen.UnitsAlike == 1 && spawnCount >= ManySpawns)
            return $"Only one creature did it, and the database has {spawnCount} spawns: with a script of the entry all of them would do it. A script of this spawn is right";
        if (ChoiceOf(key) == null && !others.Contains(key) && seen.FindDifferentTimers() is { } timers)
            return $"The creatures have different timers: {Describe(timers.Fast)}, but {Describe(timers.Slow)}. One timer for all fits none of them: give each spawn a script of its own";
        if (seen.IsFarewell)
            return $"{seen.BeforeDespawn} creatures did it right before they despawned (first in packet {seen.Packets[0]}): a step of what makes them leave, and no timer";
        if (seen.AfterDeath is { } after)
            return $"It always came {after} after a creature died ({seen.SinceDeath.Count} of {seen.Count} times): something which happens at the death starts it, and no timer";
        if (key.Kind == AmbientKind.Spell && seen.AnswersPlayers)
            return $"{seen.AtHitsOfPlayers} of {seen.Count} casts came in the moment in which a spell of a player hit it: {spells.Named(seen.HitsOfPlayers.Keys)}. " +
                   "Events of these hits cast it, and no timer";
        if (key.Kind == AmbientKind.Emotes && seen.HasRunsOfEmotes)
            return $"Each one comes many times in a row before a creature plays another one, {seen.Count} times by {seen.Units.Count.Creatures()}: a random choice each time would mix them. " +
                   "Rather a timer for each, one at a time: look what makes them change, e.g. a stop of the path";
        if (key.Kind == AmbientKind.Emotes && seen.IsNoTimerOfEmotes)
            return $"{seen.Count} times with pauses of {TimeRange.Of(seen.Intervals)}: rather gestures of a talk (sniff_scene_draft) or a reaction to something, no timer";
        if (key.Kind == AmbientKind.Spell && record.Parts.TryGetValue(key.Spell, out var part))
            return $"It comes only in the same moment as {spells.Named(part.First)} ({part.Times} of {seen.Count} times), which is cast alone, too: " +
                   "the event of that one casts both now and then, a timer of its own would tear them apart";
        if (!follows.Contains(key) && !others.Contains(key) && ChoiceOf(key) == null && record.StepAfter(key) is { } step)
            return $"{step.Times} of {seen.Count} times it comes about {step.DelayMs.Seconds()} after {spells.Named(step.First)}, which is cast without it, too: " +
                   "a step of one of the things which begin with that spell, and no timer. One list does all of it: see sniff_events for the whole order";
        if (ChoiceOf(key) == null && !others.Contains(key) && seen.Stops)
            return $"{seen.Count} times by {seen.Units.Count.Creatures()} with pauses of {TimeRange.Of(seen.Intervals)}, " +
                   $"but then nothing for up to {seen.LongestSilence.Seconds()}: something starts it, and no timer. See sniff_events for what comes before";
        return null;
    }

    /// <summary>The end of a note about something which only some do.</summary>
    private string WhoDoesIt(AmbientKey key, AmbientObservation seen)
    {
        if (seen.EmoteSets is { Count: > 1 } sets)
            return $". They play different ones, so each group needs a script of its own: {string.Join("; ", sets.Select(set => $"{namer.NameOf(set.Emotes)} ({ScriptOwners.Of(creatures, set.Units).DescribeNames(spell => spells.Named(spell))})"))}";
        return ScriptOwners.Of(creatures, seen.DoingTheSame.ToHashSet(), key.Spell).Describe(spell => spells.Named(spell)) is { Length: > 0 } owners ? owners : ": a script of the spawns, or a condition";
    }

    /// <summary>With fewer pauses their times say little.</summary>
    private const int EnoughPausesOfFew = 4;

    /// <summary>The entry gets no event of it, but the scripts of the spawns need the times.</summary>
    /// <returns>empty = they have no timer</returns>
    private string TimesOfFew(AmbientKey key, AmbientObservation seen)
    {
        if (seen.Intervals.Count < EnoughPausesOfFew || seen.Stops || seen.FindDifferentTimers() != null || key.Kind == AmbientKind.Emotes && seen.IsNoTimerOfEmotes)
            return "";
        var timer = seen.RegularPauses is { } regular ? Rounded(regular) : TimerOf(seen.Intervals);
        if (timer.Max > timer.Min * AmbientObservation.MaxSpread)
            return "";
        var on = key.Kind == AmbientKind.Spell && AimOf(key.Spell, seen) is { } target ? $", on {CreatureNamed(target)}" : "";
        return $". Those do it every {timer}{on}";
    }

    private static string Describe(IReadOnlyList<UnitTimer> units) =>
        $"{string.Join(", ", units.Take(MaxTargetsTold).Select(u => u.Unit))} mostly every {DifferentTimers.RangeOf(units)}";

    private SpellChoice? ChoiceOf(AmbientKey key) => key.Kind == AmbientKind.Spell ? choices.GetValueOrDefault(key.Spell) : null;

    private static TimeRange Rounded(TimeRange time) => new(TimeRounding.Down(time.Min), TimeRounding.Up(time.Max));

    private void AddOnce(AmbientKey key, AmbientObservation seen, TimeRange afterSpawn)
    {
        plan.Actions.Add(new AmbientAction
        {
            Kind = key.Kind, Spell = key.Spell, First = Rounded(afterSpawn), RepeatMin = 0, RepeatMax = 0,
            TargetEntry = AimOf(key.Spell, seen), TargetYards = seen.TargetYards, NeedsTarget = spells.NeedsTarget(key.Spell), Then = FollowersOf(key)
        });
        plan.Notes.Add($"{namer.NameOf(key, seen)}: once {afterSpawn} after the spawn, {seen.Count} times by {seen.Units.Count.Creatures()}" +
                       (seen.MostFrequentTarget is { } on ? $", on {CreatureNamed(on)}" : ""));
    }

    /// <summary>What comes after a spell, in the order of time.</summary>
    private AmbientFollower AgainAfter(AmbientKey key, AmbientObservation seen, int delayMs) => key.Kind == AmbientKind.Emotes ? AmbientFollower.OfEmote(seen.Emotes.Keys.First(), delayMs)
        : new AmbientFollower(key.Spell, delayMs, TargetOf(key.Spell), spells.NeedsTarget(key.Spell)) { TargetYards = YardsOf(key.Spell) };

    private List<AmbientFollower> FollowersOf(AmbientKey key)
    {
        var after = key.Kind == AmbientKind.Spell ? next[key.Spell].OrderBy(n => n.DelayMs).ToList() : [];
        foreach (var (step, delay, times) in after)
            plan.Notes.Add($"{namer.NameOf(step, isDrafted[step])} always comes {delay.Seconds()} after {spells.Named(key.Spell)} ({times} times): one event does both");
        return [.. after.Select(n => n.Key.Kind == AmbientKind.Emotes ? AmbientFollower.OfEmote(isDrafted[n.Key].Emotes.Keys.First(), (int)TimeRounding.Pause(n.DelayMs))
            : new AmbientFollower(n.Key.Spell, (int)TimeRounding.Pause(n.DelayMs), TargetOf(n.Key.Spell), spells.NeedsTarget(n.Key.Spell)) { TargetYards = YardsOf(n.Key.Spell) })];
    }

    /// <summary>When a script has to take the aura of the spell away again.</summary>
    /// <param name="spell">which the creature casts on itself</param>
    /// <param name="beforeMs">the next step</param>
    /// <returns>after the cast, null = never</returns>
    private AuraEnd? EndOfAura(uint spell, int beforeMs)
    {
        if (isDrafted[AmbientKey.Of(spell)] is not { AuraEnds: { } ends } seen || CombatTimes.Median(seen.AuraKept) is var kept && kept >= beforeMs)
            return null;
        plan.Notes.Add($"{spells.Named(spell)}: the aura has no end of its own, but it was gone {ends} after the cast ({seen.AuraKept.Count} of {seen.Count} times): the draft removes it then");
        var between = new TimeRange((int)TimeRounding.Pause(ends.Min), (int)TimeRounding.Pause(Math.Min(ends.Max, beforeMs)));
        return new AuraEnd((int)TimeRounding.Pause(kept), between.Max > between.Min ? between : null);
    }

    /// <param name="UsualMs">after the cast</param>
    /// <param name="Between">null = always at the usual time</param>
    private readonly record struct AuraEnd(int UsualMs, TimeRange? Between);

    /// <summary>The same casts in the same order again and again: one list does all of them.</summary>
    private void AddRound(SpellChoice choice)
    {
        var pause = (int)TimeRounding.Pause(CombatTimes.Median(choice.Pauses));
        var length = pause * choice.Round.Count;
        var first = choice.Round[0];
        var steps = choice.Round.Skip(1).Select((spell, i) => new AmbientFollower(spell, pause * (i + 1), TargetOf(spell), spells.NeedsTarget(spell)) { TargetYards = YardsOf(spell) }).ToList();
        for (int i = 0; i < choice.Round.Count; ++i)
            if (EndOfAura(choice.Round[i], pause) is { } kept)
                steps.Add(AmbientFollower.OfAuraEnd(choice.Round[i], pause * i + kept.UsualMs));
        plan.Actions.Add(new AmbientAction
        {
            Kind = AmbientKind.Spell, Spell = first, TargetEntry = TargetOf(first), TargetYards = YardsOf(first), NeedsTarget = spells.NeedsTarget(first), First = AfterBegin, RepeatMin = length, RepeatMax = length,
            Then = [.. steps.OrderBy(s => s.DelayMs)]
        });
        plan.Notes.Add($"{string.Join(", ", choice.Round.Select(s => spells.Named(s)))}: they come in this order again and again, one every {TimeRange.Of(choice.Pauses)}: one list casts all of them");
    }

    private void AddTimer(AmbientKey key, AmbientObservation seen)
    {
        var choice = ChoiceOf(key);
        if (choice is { Round.Count: > 0 })
        {
            AddRound(choice);
            return;
        }
        var rounds = choice == null && record.TogetherOf(key) == null && (key.Kind == AmbientKind.Spell || key.Kind == AmbientKind.Emotes && seen.Emotes.Count == 1) ? seen.FindRounds() : null;
        var regular = choice == null && rounds == null ? seen.RegularPauses : null;
        var (min, max) = regular is { } pauses ? new TimeRange(TimeRounding.Down(pauses.Min), TimeRounding.Up(pauses.Max)) : TimerOf(choice?.Pauses ?? seen.Intervals);
        if (rounds is { Cycle: var cycle } round)
        {
            (min, max) = (TimeRounding.Down(cycle.Min), TimeRounding.Up(cycle.Max));
            plan.Notes.Add($"{namer.NameOf(key, seen)} comes in rounds: {round.Times.Times()}, {round.Between} between them, then a rest of {round.Rest} ({round.Seen} whole rounds were seen, some are longer or shorter). " +
                           "One event does a whole round");
        }
        // a timer is not that irregular: something else starts the action
        if (max > min * AmbientObservation.MaxSpread && choice == null)
        {
            plan.Notes.Add($"{namer.NameOf(key, seen)} is not in the draft: {seen.Count.Times()} with pauses of {new TimeRange(min, max)}, which are too different for a timer. Rather a scene (sniff_scene_draft), or a reaction to something");
            return;
        }
        if (choice != null)
            plan.Notes.Add($"{string.Join(" or ", choice.Spells.Select(s => spells.Named(s)))}: " +
                           $"one of them comes every {new TimeRange(min, max)}, each alone has no regular pauses. So one timer casts a random one");
        var after = FollowersOf(key);
        if (rounds is { } steps)
            after = [.. after.Concat(Enumerable.Range(1, steps.Times - 1).Select(step => AgainAfter(key, seen, steps.DelayOf(step)))).OrderBy(a => a.DelayMs)];
        if (key.Kind == AmbientKind.Spell && choice == null && EndOfAura(key.Spell, min) is { } kept)
            after = [.. after.Append(AmbientFollower.OfAuraEnd(key.Spell, kept.UsualMs, kept.Between)).OrderBy(a => a.DelayMs)];
        var together = record.TogetherOf(key);
        if (together != null && plan.Actions.Find(a => a.Together == together) is { } partner)
        {
            (min, max) = (partner.RepeatMin, partner.RepeatMax);
            plan.Notes.Add($"{namer.NameOf(key, seen)} always comes in the same moment as {(partner.Kind == AmbientKind.Spell ? spells.Named(partner.Spell) : partner.Kind == AmbientKind.Emotes ? "the emotes" : "the lines")}: one event does both");
        }
        // (a random one of several spells is cast by a list)
        var takesAny = key.Kind == AmbientKind.Spell && choice == null && (seen.Scattered?.IsAnyOfSeveral ?? seen.TakesAnyTarget(unit => creatures.Any(c => c.GuidString == unit && c.Moves == 0)));
        if (takesAny && seen.Scattered == null)
            plan.Notes.Add($"{namer.NameOf(key, seen)}: the same creature cast it on one {CreatureNamed(seen.MostFrequentTarget!.Value)} and then on another, though it stood: a random one of them and not the closest");
        var approach = !takesAny && choice == null && together == null ? ApproachOf(key, seen) : null;
        var emotes = seen.EmotesOfTimer;
        if (key.Kind == AmbientKind.Emotes && seen.Emotes.Where(e => e.Value == 1 && !emotes.ContainsKey(e.Key)).Select(e => e.Key).ToList() is { Count: > 0 } strays)
            plan.Notes.Add($"{namer.NameOf(strays)}: seen only once, beside {emotes.Values.Sum()} others. Not in the draft: rather of a talk, or an answer");
        plan.Actions.Add(new AmbientAction
        {
            Together = together, TakesAnyTarget = takesAny, Approach = approach,
            Kind = key.Kind, Spell = key.Spell, Line = key.Kind == AmbientKind.Lines ? LineOf(seen) : null,
            Emotes = MostFrequent(emotes), EmoteTimes = emotes, Sound = seen.Sound,
            TargetEntry = key.Kind == AmbientKind.Spell ? AimOf(key.Spell, seen) : seen.MostFrequentTarget, TargetYards = seen.Scattered?.Yards.Max ?? seen.TargetYards,
            NeedsTarget = key.Kind == AmbientKind.Spell && (seen.Scattered != null || spells.NeedsTarget(key.Spell)), RepeatMin = min, RepeatMax = max,
            OrElse = choice == null ? [] : [.. choice.Spells.Skip(1).Select(s => new AmbientSpell(s, TargetOf(s), spells.NeedsTarget(s)) { TargetYards = YardsOf(s) })],
            // (when it is later than the pauses, something else held it up)
            First = seen.FirstAfterSpawn is { } first && first.Max <= max ? Rounded(first) : null,
            Then = after
        });
        if (seen.Sound is { } sound)
            plan.Notes.Add($"{namer.NameOf(key, seen)}: the sound {sound} comes with it ({seen.Sounds[sound]} of {seen.Count} times), the same event plays it");
        foreach (var held in seen.Held.Find(emotes))
            plan.Notes.Add(DraftQuestion.Of($"For the emote {namer.NameOf(held.Emote)} it takes {held.DescribeItems()} into its hands and puts it away after {((long)held.KeptMs).Seconds()} " +
                                            $"({held.Times} of {held.Of} times). The draft plays only the emote: a timed list which changes the equipment, plays it and changes the equipment back does all"));
        if (regular is { } usual)
            plan.Notes.Add($"{namer.NameOf(key, seen)}: {seen.Intervals.Count(pause => pause > usual.Max)} of {seen.Intervals.Count} pauses were longer than the " +
                           $"timer, up to {seen.Intervals.Max().Seconds()}. The creature was busy then, or a condition stops it");
        TellWho(key, seen, key.Kind == AmbientKind.Spell && spells.IsAroundCaster(key.Spell));
    }

    /// <summary>Whether it goes to its target first. One with a path meets its targets there.</summary>
    /// <returns>null = it casts where it is</returns>
    private AmbientApproach? ApproachOf(AmbientKey key, AmbientObservation seen)
    {
        if (key.Kind != AmbientKind.Spell || seen is not { ApproachYards: { } yards, MostFrequentTarget: { } target } || creatures.Any(c => c.DatabaseCreature?.MovementType.HasPath() ?? false))
            return null;
        plan.Notes.Add($"{namer.NameOf(key, seen)}: it goes to {CreatureNamed(target)} first and casts when it is {yards:0.#} yd away ({seen.YardsAtArrival.Count} of these walks were seen)");
        return new AmbientApproach(target, yards);
    }

    private float? YardsOf(uint spell) => isDrafted[AmbientKey.Of(spell)] is var seen && seen.Scattered is { } scattered ? scattered.Yards.Max : seen.TargetYards;

    private uint? TargetOf(uint spell) => AimOf(spell, isDrafted[AmbientKey.Of(spell)]);

    /// <summary>A creature which the script names, but none is near, prevents the cast. So it is only named when the spell does not find it.</summary>
    private uint? AimOf(uint spell, AmbientObservation seen) => spells.IsAroundCaster(spell) ? null : seen.Scattered?.Target ?? seen.MostFrequentTarget;

    /// <summary>The most frequent line, with the others.</summary>
    private SceneStep LineOf(AmbientObservation seen) => SceneStep.Saying(record.Entry, seen.Lines.Values.OrderByDescending(l => l.Count).Select(l => l.First));

    /// <summary>Tells how often it was seen, of which creatures and on which targets.</summary>
    /// <param name="key">what it is</param>
    /// <param name="seen">the action</param>
    /// <param name="findsTarget">the spell chooses its targets, and not the script</param>
    private void TellWho(AmbientKey key, AmbientObservation seen, bool findsTarget)
    {
        var (what, target) = (namer.NameOf(key, seen), seen.MostFrequentTarget);
        // (one which was not seen doing it can have waited just then)
        if ((record.UnitsWithTimeFor(seen) - seen.UnitsAlike) * MuteShare >= record.UnitsWithTimeFor(seen))
        {
            plan.Notes.Add(DraftQuestion.Of($"{what}: only {seen.UnitsAlike} of {record.UnitsWithTimeFor(seen)} creatures did it, though the others were in sight for long enough. With a script of the entry all of them do it" +
                                            ScriptOwners.Of(creatures, seen.DoingTheSame.ToHashSet(), key.Spell).Describe(spell => spells.Named(spell))));
        }
        if (seen.FindOneGesture() is { } gesture)
            plan.Notes.Add(DraftQuestion.Of($"{gesture.Units.Count} of the {seen.Units.Count} creatures play only {namer.NameOf(gesture.Emote)} again and again, and the draft is for the others. They need a script of their own" +
                                            ScriptOwners.Of(creatures, gesture.Units).Describe(spell => spells.Named(spell))));
        plan.Notes.Add($"{what}: {seen.Count} times by {seen.Units.Count.Creatures()}, every {TimeRange.Of(seen.Intervals)}" + (target is { } on ? $", on {CreatureNamed(on)}" : ""));
        if (seen.KillsTarget && target is { } victim && key.Kind == AmbientKind.Spell && spells.Exists(key.Spell) && !spells.Damages(key.Spell))
            plan.Notes.Add($"{what}: {CreatureNamed(victim)} died within {((long)AmbientObserver.DiesAfterMs).Seconds()} after {seen.TargetsDied} of the {seen.Count} casts. The spell has no damage of its own: " +
                           "when nothing else kills it on the server, its script has to end it at the hit");
        if (seen.TimesOfAll is { } always)
            plan.Notes.Add($"{what}: each creature did it exactly {always} times from its spawn to its despawn, and then nothing for at least {seen.SilentAfter.Min().Seconds()}. " +
                           $"The timer of the draft never stops: a list of {always} steps which begins at the spawn is closer to it");
        if (seen.UnitsWithOwnLines() is { Count: > 0 } different)
            plan.Notes.Add($"{what}: the creatures {string.Join(", ", different.Take(MaxTargetsTold))} have no line in common, " +
                           "with the draft each of them says all. Give each spawn a script with its own lines, or keep them apart with a condition");
        if (seen.Scattered is { } scattered)
        {
            plan.Notes.Add(scattered.Describe(what, CreatureNamed(scattered.Target)));
            if (SeenAim.Of(seen.Aimed, creatures) is { InFront: >= MostlyInFront and var inFront })
                plan.Notes.Add($"{what}: {inFront} % of the casts went to the front. When such creatures stand behind the caster as well, the draft hits them, too: give the spawns scripts with a target of their own then");
        }
        else if (target == null && SeenAim.Of(seen.Aimed, creatures) is { } aim)
            plan.Notes.Add(DraftQuestion.Of(aim.Describe(what)));
        else if (seen.TargetEntries.Count > 1)
        {
            var targets = seen.TargetEntries.OrderByDescending(t => t.Value).Take(MaxTargetsTold).Select(t => $"{CreatureNamed(t.Key)} ({t.Value} times)");
            plan.Notes.Add($"{what}: {(findsTarget ? "the spell finds its targets, in the sniff they" : $"the draft casts it on {target?.ToString() ?? "itself"}, but the targets")} were {string.Join(", ", targets)}");
        }
    }

    /// <summary>In percent of the casts.</summary>
    private const int MostlyInFront = 80;

    private string CreatureNamed(uint entry) => $"{entry} {database.GetCachedCreatureTemplate(entry)?.Name}";

    /// <summary>With fewer pauses nobody knows the usual one.</summary>
    private const int EnoughForUsual = 10;
    /// <summary>Pauses so close to each other are the same one, in percent.</summary>
    private const int SamePausePercent = 15;
    /// <summary>In percent of the pauses.</summary>
    private const int MostlySame = 80;

    /// <summary>Without the rare extremes: an action which was not seen makes one interval twice as long.</summary>
    public static TimeRange TimerOf(IReadOnlyCollection<int> intervals)
    {
        var sorted = intervals.Order().ToList();
        // nearly always the same pause: the others are of a creature which was disturbed, or did something twice
        if (sorted.Count >= EnoughForUsual && sorted[sorted.Count / 2] is var middle && sorted.Where(ms => Math.Abs(ms - middle) * 100L <= middle * (long)SamePausePercent).ToList() is var usual
            && Amounts.IsAtLeast(usual.Count, sorted.Count, MostlySame))
            sorted = usual;
        var cut = sorted.Count / RareExtremes;
        return new TimeRange(Math.Max(TimeRounding.Down(sorted[cut]), AmbientObserver.MinInterval), Math.Max(TimeRounding.Up(sorted[^(1 + cut)]), AmbientObserver.MinInterval));
    }
}

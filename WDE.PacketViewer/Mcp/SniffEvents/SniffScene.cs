using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What the actors do in a packet range.</summary>
/// <param name="Actors">their guids, the main one first</param>
/// <param name="Objects">all objects of the sniff by the guid</param>
/// <param name="Steps">in the order of time</param>
/// <param name="Appeared">the actors which came, nothing tells if a script has to summon them</param>
/// <param name="Places">where the actors are</param>
/// <param name="Events">of the whole sniff</param>
/// <param name="StartMs">in the time of the sniff</param>
public sealed record SniffScene(List<string> Actors, IReadOnlyDictionary<string, SniffObjectInfo> Objects, List<SceneStep> Steps,
    IReadOnlyList<SceneStep> Appeared, ActorPlaces Places, IReadOnlyList<SniffEvent> Events, long StartMs)
{
    private const int MaxShown = 10;

    public uint MainEntry => Objects[Actors[0]].Entry;

    /// <summary>The spells of the actors.</summary>
    public IEnumerable<uint> Casts => Steps.Where(s => s.Kind == SceneStepKind.Cast).Select(s => s.Id);

    /// <summary>The scripts which can do the scene, the most similar one first.</summary>
    public async Task<IReadOnlyList<SceneVerification>> Compare(ISniffSceneReader reader, ISniffScriptReader? creatures, SceneScripts scripts, IDbcSpellService spells)
    {
        var entries = Steps.Select(s => s.Entry).Distinct().ToList();
        var texts = Steps.Where(s => !string.IsNullOrEmpty(s.Text)).Select(s => s.Text!).Distinct().ToList();
        var hits = SpellHits.Of(Events, Actors, Objects);
        var sent = PlayerEvents.Of(Events, spells);
        // the script can belong to any actor: it starts the others
        var leaders = new Dictionary<ScriptedScene, string>();
        var scenes = new List<ScriptedScene>();
        foreach (var leader in LeadersOf(scripts))
        {
            var entry = Objects[leader].Entry;
            var content = new SceneContent(entry, entries, texts) { Spells = spells, Hits = hits, Places = Places, Steps = Steps, SummonerEntry = Objects.SummonerOf(entry), SummonedTogether = SummonedWith(leader), NeverFights = !Events.Any(e => e.IsFightOf(entry)), Events = sent,
                StartOf = script => SceneVerifier.StartOf(script, Steps, TriggeredAt(script, leader) - StartMs, spells) };
            foreach (var scene in await reader.Read(scripts, content))
                if (scenes.All(s => s.Name != scene.Name) && leaders.TryAdd(scene, leader))
                    scenes.Add(scene);
        }
        var own = new List<ScriptedScene>();
        if (creatures != null && scenes.Count > 0)
            foreach (var entry in entries)
                own.Add(ScriptedScene.OfCreature(entry, await creatures.ReadCreature(entry, entry, scripts.Drafts)));
        return scenes.Select(s => Verify(s, [.. scenes.Where(other => other != s), .. own], spells,
            TriggeredAt(s, leaders[s]) - StartMs) with { Leader = leaders[s] })
            // (what the other actors do somewhere else says nothing about the scene)
            .Where(r => r.Leader == Actors[0] || r.Matched > 0)
            // (several objects can have the same script: the right one is the one which was used)
            .OrderByDescending(r => r.SaysLine).ThenByDescending(r => r.Matched).ThenByDescending(r => r.Score).ThenByDescending(r => WithTrigger(r).Trigger is { Result: VerificationResult.Confirmed }).ToList();
    }

    private HashSet<uint> SummonedWith(string leader)
    {
        if (Objects[leader] is not { CreatedBySpell: > 0 } main)
            return [];
        var spawnMs = AppearsAt(main);
        // (each can have its own spell, and its own packet)
        return [.. Actors.Select(a => Objects[a]).Where(o => o.Entry != main.Entry && o.CreatedBySpell is > 0 && Math.Abs(AppearsAt(o) - spawnMs) <= SceneBuilder.SameMomentMs).Select(o => o.Entry)];

        long AppearsAt(SniffObjectInfo actor) => Events.FirstOfPacket(actor.FirstPacket) is var first && first < Events.Count ? Events[first].TimeMs : long.MaxValue;
    }

    /// <summary>When the start of the script happened: rather as long before the scene as the script waits.</summary>
    private long? TriggeredAt(ScriptedScene script, string leader)
    {
        if (script.Trigger is not { } trigger)
            return null;
        var waits = script.Steps.Count > 0 ? script.Steps.Min(s => s.Time.Middle) : 0;
        return (waits > 0 ? TriggerCheck.TimeOf(trigger, Events, leader, StartMs - waits) : null) ?? TriggerCheck.TimeOf(trigger, Events, leader, StartMs);
    }

    /// <summary>One actor of each entry, the main one first. When the script is given it is the one who has it.</summary>
    private IEnumerable<string> LeadersOf(SceneScripts scripts)
    {
        if (scripts is { DbScript: null, SmartScript: null })
            return Actors.DistinctBy(a => Objects[a].Entry);
        return [scripts.SmartScript is { ScriptType: SmartScriptType.Creature, EntryOrGuid: > 0 and var entry } && Actors.Find(a => Objects[a].Entry == entry) is { } owner ? owner : Actors[0]];
    }

    /// <param name="script">to compare with the scene</param>
    /// <param name="others">scripts which can do what this one lacks</param>
    /// <param name="spells">for the names</param>
    /// <param name="triggeredAt">when the start of the script happened, from the first step. null = not known</param>
    public SceneVerification Verify(ScriptedScene script, IReadOnlyList<ScriptedScene> others, IDbcSpellService spells, long? triggeredAt) =>
        SceneVerifier.Verify(script, others, [.. Steps.Where(s => s.Kind != SceneStepKind.PlayerCast).Concat(Appeared).OrderBy(s => s.Time)], Actors.Select(a => Objects[a].Entry), spells, Places, triggeredAt);

    /// <summary>The result with what the sniff tells about the start of the script.</summary>
    public SceneVerification WithTrigger(SceneVerification result) => result.NeverStarts is { } never
        ? result.With(new TriggerCheck { Script = result.StartedBy?.ToString() ?? "nothing", Result = VerificationResult.Differs, Why = never })
        : result.StartedBy is { } trigger ? result.With(TriggerCheck.Of(trigger, Events, result.Leader ?? Actors[0], StartMs + result.StartsAt, result.StartSlackMs)
            .WhenAllComesBefore(trigger, Events, result.Leader ?? Actors[0], Actors.ToHashSet(), StartMs, StartMs + result.StartsAt, StartMs + result.Steps.Max(s => s.SeenAt)))
        : result.StartEvent?.Check(Events, result.Leader ?? Actors[0], StartMs + result.StartsAt) is { } wrong ? result.With(wrong)
        : result;

    /// <param name="sniff">the events</param>
    /// <param name="actorNames">full guids, their last digits, or entries when only one creature of the entry acts</param>
    /// <param name="fromPacket">the first packet</param>
    /// <param name="toPacket">the last packet</param>
    /// <param name="spells">of the client</param>
    /// <param name="notes">what the reader of the scene has to know is added</param>
    /// <param name="database">tells which creatures are there without a script</param>
    /// <param name="hitScripts">null = the core has none</param>
    public static async Task<SniffScene> Load(SniffEventCollector sniff, IReadOnlyList<string> actorNames, int fromPacket, int toPacket, IDbcSpellService spells,
        IDatabaseProvider database, IHitScriptsProvider? hitScripts, List<string> notes)
    {
        if (actorNames.Count == 0)
            throw new McpToolException("Give the guids of the actors");
        var actors = actorNames.Select(a => ActorOfEntry(sniff, a, fromPacket, toPacket) ?? SniffQueryHelpers.ResolveGuid(sniff, a)).ToList();
        var objects = sniff.ObjectsByGuid();
        if (actors.FirstOrDefault(a => !objects.ContainsKey(a)) is { } missing)
            throw new McpToolException(uint.TryParse(missing, out var entry) && objects.Values.Where(o => o.Entry == entry && o.IsCreature).Take(MaxShown)
                .Select(o => $"{o.Guid} (packets {o.FirstPacket} - {o.LastPacket})").ToList() is { Count: > 0 } ofEntry
                ? $"No creature {entry} does anything in the packets {fromPacket} - {toPacket}. In the sniff are {string.Join(", ", ofEntry)}" : $"'{missing}' is not in the sniff");
        List<string> things = [.. actors.Where(a => !objects[a].IsCreature)];
        actors.RemoveAll(things.Contains);
        if (actors.Count == 0)
            throw new McpToolException($"'{things[0]}' is a {objects[things[0]].ObjectType}, only creatures can be actors");
        if (things.Count > 0)
            notes.Add($"Only creatures can be actors, {string.Join(", ", things.Select(t => $"{objects[t].ObjectType} {objects[t].Entry}"))} {(things.Count == 1 ? "is" : "are")} left out: the draft tells what the actors do with them");
        if (SceneBuilder.RemoveRepeatingActors(actors, sniff.Events, fromPacket, toPacket) is > 0 and var removed)
            notes.Add($"{removed} other creatures of the same entry do the same later in this range (a reaction of each of them): only the first one is taken");
        var startLines = StartLines.FindAfterDeath(sniff, actors[0], objects[actors[0]].Entry) ?? StartLines.Find(sniff.Events, actors[0], objects[actors[0]].Entry);
        if (startLines != null)
            actors.RemoveAll(startLines.Actors.Contains);
        var steps = SceneBuilder.Build(sniff, actors.ToHashSet(), objects, fromPacket, toPacket, spells, actors[0]);
        List<LeftOutSteps> habits = [.. SceneGestures.Remove(steps, sniff.Events, fromPacket, toPacket), .. SceneChatter.Remove(steps, sniff.Events, actors[0], fromPacket, toPacket)];
        if (habits.Count > 0 && steps is [{ Time: > 0, Packet: var first }, ..])
        {
            // (all times count from the first step)
            steps = SceneBuilder.Build(sniff, actors.ToHashSet(), objects, fromPacket = first, toPacket, spells, actors[0]);
            SceneGestures.Remove(steps, sniff.Events, fromPacket, toPacket);
            SceneChatter.Remove(steps, sniff.Events, actors[0], fromPacket, toPacket);
        }
        // before anything else is left out: that can be the first step
        var start = steps.Count > 0 ? SceneBuilder.StartOf(sniff.Events, steps) : 0;
        var onlyHit = steps.Count == 0 ? DummyOrders.OfHit(actors[0], objects[actors[0]].Entry, sniff.Events, fromPacket, toPacket, spells, notes) : null;
        if (onlyHit is { } ofHit)
            (steps, start) = ofHit;
        List<SceneStep> seen = [.. steps];
        if (startLines is { Lines.Count: > 0 } && steps.Find(s => s.Kind == SceneStepKind.Talk && s.Actor == actors[0]) is { } line)
        {
            line.AddOthers(startLines.Lines.Select(SpokenLine.Of));
            notes.Add($"{startLines.Actors.Count} other creatures {line.Entry} say one line {startLines.What}, too, but not always the same one: " +
                $"the draft says a random one of the {line.Others.Count + 1} lines");
        }
        foreach (var cast in sniff.Events.Where(e => e is { ByPlayer: true, Triggered: not true, Type: SniffEventType.SpellCast, Spell: > 0 }
            && e.Packet >= fromPacket && e.Packet <= toPacket && actors.Contains(e.Guid!)).DistinctBy(e => e.Spell))
            notes.Add($"Left out: {spells.Named(cast.Spell!.Value)} (packet {cast.Packet}) is cast by the player who controls {cast.Entry}");
        foreach (var reward in QuestRewardSpells.Find(sniff.Events, objects, fromPacket, toPacket))
            if (steps.RemoveAll(s => s.Kind == SceneStepKind.Cast && s.Packet == reward.Packet) > 0)
                notes.Add($"Left out: {spells.Named(reward.Spell)} on the player (packet {reward.Packet}) comes with the reward of the quest {reward.Quest}. " +
                    "The server casts it when it is the RewardSpell of the quest, a script must not");
        var ofSpells = await SpellScriptCredits.Load(hitScripts, sniff.Events, fromPacket, toPacket, objects);
        if (steps.Count > 0 || onlyHit != null)
        {
            KillCredits.Add(steps, start, actors, objects, sniff.Events, fromPacket, toPacket, spells,
                await KillCredits.FindShared(sniff.Events, fromPacket, toPacket, database), ofSpells, notes);
            QuestCompletions.Add(steps, start, actors, sniff.Events, fromPacket, toPacket, notes);
        }
        if (steps.Count > 0)
            new SceneAttacks(sniff.Events, sniff.Melee, objects).Add(steps, actors, start, toPacket);
        foreach (var left in (IEnumerable<LeftOutSteps>)[.. habits, .. SceneFights.RemoveMoves(steps, sniff.Events, start), .. SceneFights.RemoveFlags(steps, sniff.Events, start),
            .. SceneFights.RemoveEmoteStates(steps, sniff.Events, start),
            .. ScenePets.RemoveMoves(steps, sniff.Events, start, objects),
            .. SceneFear.RemoveMoves(steps, sniff.Events, start, spells), .. SceneFollowers.RemoveMoves(steps, sniff.Events, objects, fromPacket, toPacket, sniff.PlayerTrack), .. SceneTurns.RemoveOnTheWay(steps), .. SceneTurns.RemoveBeforeDespawn(steps),
            .. SceneDeaths.RemoveCorpses(steps, sniff.Events, start), .. SceneTeleports.RemoveOfSpells(steps, sniff.Events, start, spells)])
            notes.Add($"Left out: {left.Count} {left.What} of {left.Entry} (from packet {left.FirstPacket}), {left.Why}");
        notes.AddRange(SummonedTwins.Remove(steps, actors, objects, sniff.EventsByGuid, spells));
        SceneFights.MarkCasts(steps, sniff.Events, start, spells);
        foreach (var jump in SceneJumps.RemoveOfSpells(steps, sniff.Events, start, spells))
            notes.Add($"Left out: the jump of {jump.Entry} (packet {jump.Packet}), {spells.Named(jump.Spell)} makes it");
        await FindSummons(objects[actors[0]].Entry, steps, objects, spells, database);
        SummonsByPlayer.Add(steps, start, actors, objects, sniff.Events, spells, notes);
        DummyOrders.Add(steps, start, sniff.Events, spells, notes);
        notes.AddRange(DummyOrders.NotesOf(steps, start, sniff.Events, spells));
        if (steps.Count > 0)
            await new SceneObjects(sniff.Events, objects, spells, database).Add(steps, actors, start, toPacket);
        var places = new ActorPlaces(sniff.Events, actors, objects, start)
        {
            EndMs = sniff.Events.TimeOfPacket(toPacket) - start, LeftOut = [.. seen.Except(steps)],
            Player = sniff.PlayerTrack, Credits = KillCredits.Find(sniff.Events, start, fromPacket, toPacket, spells, ofSpells),
            FoughtByStrangers = sniff.PlayerGuid is { } player ? StrangerFights.Find(sniff.Events, sniff.Melee, actors, objects, Utils.GuidExtensions.ToHexString(ref player)) : new HashSet<string>()
        };
        foreach (var step in steps.Where(s => s is { TargetEntry: not null, TargetsSelf: false }))
            step.ToTarget = places.DistanceOf(step.Entry, step.TargetEntry!.Value, step.Time) ?? ActorWay.DistanceToClosest(sniff.EventsByGuid, step.Actor ?? actors[0],
                objects.Where(o => o.Value.Entry == step.TargetEntry && o.Value.ObjectType != UniversalHighGuid.Player).Select(o => o.Key), start + step.Time);
        var end = steps.Count > 0 ? steps.Max(s => s.Time + s.MovesMs) : 0;
        foreach (var step in steps.Where(s => s.Actor != actors[0]))
        {
            float? FarthestUntil(long time) => places.FarthestOf(objects[actors[0]].Entry, step.Entry, Math.Max(0, places.SpawnOf(step.Entry) ?? 0), time);
            step.FromMain = FarthestUntil(step.Time);
            step.FromMainAtEnd = FarthestUntil(end);
        }
        var drafted = steps.Where(s => !s.IsSummonerUnknown || s.NeedsSummon).ToList();
        SceneDeaths.Mark(drafted, sniff.Events, start);
        SceneAnswers.Mark(drafted, sniff.Events, start, actors, objects);
        SceneRides.Mark(drafted, sniff.Events, objects);
        LastWays.Mark(drafted, objects);
        SceneRespawns.Mark(drafted, sniff.Events, objects);
        SceneArrivals.Mark(drafted, sniff.Events, actors, objects);
        foreach (var step in drafted)
            step.WhileControlled = step.Actor is { } actor && objects.GetValueOrDefault(actor)?.Controlled.Exists(c => c.Contains(start + step.Time)) == true;
        return new SniffScene(actors, objects, drafted,
            [.. steps.Where(s => s.IsSummonerUnknown && !s.NeedsSummon), .. FindSpawns(sniff, actors, objects, steps, start, toPacket)], places, sniff.Events,
            start);
    }

    /// <summary>The spawns of the actors which are no steps: they came by a spell, or just before the scene.</summary>
    private static IEnumerable<SceneStep> FindSpawns(SniffEventCollector sniff, List<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        List<SceneStep> steps, long start, int toPacket)
    {
        var known = steps.Select(s => s.SummonedActor).OfType<string>().ToHashSet();
        for (int i = sniff.Events.FirstAt(start - SceneTrigger.MaxDelay); i < sniff.Events.Count && sniff.Events[i].Packet <= toPacket; ++i)
            if (sniff.Events[i] is { Type: SniffEventType.Spawn, Guid: { } guid, Entry: { } entry } e && actors.Contains(guid) && known.Add(guid))
                yield return new SceneStep
                {
                    Kind = SceneStepKind.Summon, Entry = objects[actors[0]].Entry, Actor = actors[0], Time = e.TimeMs - start, Packet = e.Packet, Id = entry,
                    SummonedActor = guid, Position = e.Position, TargetsSelf = true,
                    IsSummonerUnknown = true
                };
    }

    /// <summary>Actors which came by a spell that no script casts: then nobody is there for their steps.</summary>
    /// <param name="scripts">the compared ones</param>
    /// <param name="spells">for the names</param>
    public IEnumerable<string> NotSummoned(IReadOnlyList<SceneVerification> scripts, IDbcSpellService spells)
    {
        var summoned = scripts.SelectMany(s => s.Summoned).ToHashSet();
        foreach (var together in Appeared.Where(s => s.SummonedActor != Actors[0] && !summoned.Contains(s.Id) && Objects[s.SummonedActor!].CreatedBySpell > 0).DistinctBy(s => s.Id).GroupBy(s => s.Time))
        {
            var summons = together.Select(s => $"{s.Id} (by {spells.Named(Objects[s.SummonedActor!].CreatedBySpell!.Value)})");
            yield return $"No script here summons {string.Join(", ", summons)}, seen at {together.Key} ms (packet {together.First().Packet}). " +
                         "Their steps happen only when something else casts it, e.g. the quest: check it on your own";
        }
    }

    /// <summary>A creature which is not in the database appears there only when somebody summons it.</summary>
    /// <param name="mainEntry">it would start the scene again with every summon of itself</param>
    /// <param name="steps">of the scene</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="spells">of the client</param>
    /// <param name="database">with the spawns</param>
    private static async Task FindSummons(uint mainEntry, IReadOnlyList<SceneStep> steps, IReadOnlyDictionary<string, SniffObjectInfo> objects, IDbcSpellService spells, IDatabaseProvider database)
    {
        foreach (var step in steps.Where(s => s.IsSummonerUnknown && s.Id != mainEntry))
        {
            if (objects[step.SummonedActor!] is not { IsPassenger: false } summoned || ScenePosition.Of(step.Position) is not { } place ||
                steps.Any(s => s.Kind == SceneStepKind.Cast && s.Time <= step.Time && step.Time - s.Time <= SceneTrigger.MaxDelay && spells.SummonedBy(s.Id).Contains(step.Id)))
                continue;
            step.NeedsSummon = !await SummonFinder.IsInDatabase(database, step.Id, summoned.Map, place);
        }
    }

    /// <returns>null = it is no entry of a creature which acts in the packets</returns>
    private static string? ActorOfEntry(SniffEventCollector sniff, string name, int fromPacket, int toPacket)
    {
        if (!uint.TryParse(name, out var entry))
            return null;
        var acting = sniff.Events.Where(e => e.Entry == entry && e.IsOfCreature && e.Guid != null && e.Packet >= fromPacket && e.Packet <= toPacket && SceneBuilder.IsStep(e))
            .GroupBy(e => e.Guid!).Select(g => (Guid: g.Key, Steps: g.Count())).ToList();
        return acting.Count switch
        {
            0 => sniff.ObjectsByGuid().Where(o => o.Value is { IsCreature: true } info && info.Entry == entry).Select(o => o.Key).FirstOrDefault(guid => DummyOrders.HitOn(guid, sniff.Events, fromPacket, toPacket) != null),
            1 => acting[0].Guid,
            _ => throw new McpToolException($"{acting.Count} creatures {entry} act in these packets, give their guids: " +
                                            string.Join(", ", acting.OrderByDescending(a => a.Steps).Take(MaxShown).Select(a => $"{a.Guid} ({a.Steps} steps)")))
        };
    }
}

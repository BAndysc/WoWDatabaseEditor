using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Finds what starts a scene: something the player did, a spawn, or a timer.</summary>
internal sealed class SceneStartFinder(IDatabaseProvider database, IDbcSpellService spells)
{
    private const int MaxPlays = 10;

    /// <summary>What starts the scene. The steps before it are left out.</summary>
    public async Task<SceneTrigger?> Find(DraftedScene scene)
    {
        var (events, input, steps, notes) = (scene.Sniff.Events, scene.Input, scene.Steps, scene.Notes);
        var firstLine = events.FirstOrDefault(e => e.Packet >= input.FromPacket && e.Packet <= input.ToPacket && e.Type == SniffEventType.Chat && e.Guid != null && scene.Actors.Contains(e.Guid));
        // who is summoned by the scene does not start it
        var starters = scene.Actors.Except(SceneNotes.SummonedBy(steps, scene.Actors, scene.Content.Objects, spells)).ToHashSet();
        // (long before the first line there are other steps)
        // (each time when one of them dies: that is no coincidence)
        var waitedFor = firstLine?.Guid == scene.MainActor ? new DeathAnswerFinder([scene.Sniff]).DeathBefore(scene.MainEntry, 0, firstLine.Packet) : null;
        if ((waitedFor != null ? SceneTrigger.OfDeath(waitedFor) : SceneTrigger.Closer(FindBefore(firstLine?.TimeMs ?? scene.StartMs), FindBefore(scene.StartMs), scene.MainEntry)) is not { } trigger)
            return null;
        // (the others already act while the player casts what summons the main actor: its script begins when it is there)
        if (trigger.Kind == SceneTriggerKind.UseItem && scene.Content.Objects[scene.MainActor].CreatedBySpell == trigger.Id && scene.Content.Places.SpawnOf(scene.MainEntry) is { } appears
            && scene.StartMs + appears > trigger.TimeMs && FindBefore(scene.StartMs + appears) is { Kind: SceneTriggerKind.Spawn } summoned && summoned.Entry == scene.MainEntry)
            trigger = summoned;
        // the player does something all the time: what starts a scene is there in most of the plays
        if (waitedFor == null && scene.Plays.Count > 1 && !scene.NeedsPlayer &&
            scene.Plays.Count(p => FindBefore(p.TimeMs)?.IsSameAs(trigger) == true) * 2 <= scene.Plays.Count)
            return null;
        if (waitedFor == null && trigger is { Kind: SceneTriggerKind.Death, Entry: { } dead } && !scene.Actors.Any(a => scene.Content.Objects[a].Entry == dead) && scene.Plays.Count <= 1 && trigger.CountOtherDeaths(events) is > 0 and var otherDeaths)
        {
            scene.StartsWithSignal = true;
            notes.Add($"{trigger.Description} right before the scene, but {otherDeaths} others of them died without it: rather a coincidence, the draft does not start with it");
            return null;
        }
        trigger = trigger with { FromMain = DistanceToMain(scene, trigger.Guid, trigger.TimeMs) };
        if (trigger is { FromMain: > FarthestSignal and var yards } && trigger.Entry != scene.MainEntry)
        {
            notes.Add(DraftQuestion.Of($"{trigger.Description} {yards:0} yards away from {scene.MainEntry}: no script finds the closest {scene.MainEntry} from there. Start the scene with something closer, or let the script look for its spawn guid"));
        }
        trigger = await WithGiver(trigger, scene.MainEntry);
        var acting = steps.Select(s => s.Entry).ToHashSet();
        var isSummon = trigger.Kind == SceneTriggerKind.UseItem && spells.SummonedBy(trigger.Id).Any(acting.Contains);
        if (waitedFor == null && scene.Plays.Count <= 1 && !isSummon && !trigger.IsAnsweredAtOnce(steps, scene.StartMs) && !await trigger.IsAbout(acting, database))
        {
            if (trigger.Entry != scene.MainEntry && FirstCast() is { } cast && StartsWithout(cast.Id) is >= EnoughStartsWithout and var without)
            {
                notes.Add($"{trigger.Description} right before the scene, but {without} other times {scene.MainEntry} began with {spells.Named(cast.Id)} without that: a coincidence, the draft does not start with it. Look at the others for what starts it");
                return null;
            }
            notes.Add($"Nothing in the sniff links '{trigger.Description}' with the scene, it can be a coincidence: check that the scene has something to do with it before you use this start");
        }
        var delay = scene.StartMs - trigger.TimeMs;
        // what the actors did before it has another reason
        if (delay < -SceneBuilder.SameMomentMs && steps.Where(s => s.Time < -delay).ToList() is { Count: > 0 } before)
        {
            scene.Earlier = EarlierAnswer.Find(events, scene.MainActor, scene.StartMs, before);
            steps.RemoveAll(s => s.Time < -delay);
            notes.Add($"The first {(before.Count == 1 ? "step" : $"{before.Count} steps")} of the timeline happened before {trigger.Description} (packet range from {input.FromPacket}): " +
                      (scene.Earlier is { } earlier ? $"that answers something else, {earlier.Trigger.Description}, so the draft has another event for it" : "the draft starts with the first one after it"));
        }
        if (trigger is { Kind: SceneTriggerKind.Spawn, Before: { } chance } && !scene.Content.Objects[scene.MainActor].SummonedByPlayer && SceneSpawns.CountWithoutCause(events, trigger) is > 0 and var others)
        {
            notes.Add($"{chance.Description} right before the spawn, but {others} others of {trigger.Entry} appeared at the same place without that: a coincidence, the draft doesn't summon it then. Rather a timer of something invisible " +
                      "brings them, or they are a spawn of the database with a long respawn time: compare the times of the spawns with sniff_events");
            trigger = trigger with { Before = null, Description = trigger.Cause };
        }
        if (trigger.Kind == SceneTriggerKind.Spawn && trigger.Entry == scene.MainEntry && SceneSpawns.Count(events, scene.MainEntry, steps) is { Silent: > 0 and var silent } spawns)
        {
            if (spawns.IsOnlyOfSome)
            {
                scene.StartsWithSignal = true;
                notes.Add(DraftQuestion.Of($"{silent} other creatures {scene.MainEntry} were spawned without the scene, only {spawns.Playing} played it: the draft starts with a signal and not with the spawn. " +
                    $"What summons this one has to send it {(delay > 0 ? $"{delay.Seconds()} after the summon" : "right after the summon")}" + (trigger.Before is { } action ? $" ({action.Description} right before it)" : "")));
                return null;
            }
            notes.Add($"{silent} other creatures {scene.MainEntry} were spawned without the scene, but with the draft every one starts it: " +
                "use the script of a spawn, a condition, or let the event which spawns it start the relay");
        }
        if (delay > 0)
            MeasureAt(scene, -delay);
        var quest = SceneQuests.OnlyOne(events, trigger.Before ?? trigger, input.ToPacket);
        var summon = trigger is { Kind: SceneTriggerKind.Spawn, Before: { } cause } && trigger.Entry == scene.MainEntry
            ? await SummonFinder.Find(scene, trigger, (await WithGiver(cause, scene.MainEntry)) with { Quest = quest }, database, spells) : null;
        if (trigger is { Kind: SceneTriggerKind.Spawn, Before: null } && trigger.Entry == scene.MainEntry && summon == null && DeathWith(trigger.TimeMs) is { } enemy)
            notes.Add($"In the moment in which {scene.MainEntry} appears {enemy.Entry} dies (packet {enemy.Packet}): its death can be what summons it, when all of its group are dead. Nothing in the draft does that");
        if (trigger is { Kind: SceneTriggerKind.Spawn, Before: null } && trigger.Entry == scene.MainEntry && summon == null && SceneSpawns.PausesAtPlace(events, scene.MainActor) is { Count: > 0 } pauses
            && !(await database.GetSpawnsOfCreatureAsync(scene.MainEntry)).Any())
            notes.Add($"The database has no spawn of {scene.MainEntry}. In the sniff {pauses.Count + 1} of them came to this place, {TimeRange.Of(pauses)} after each other (longer when some were out of sight): " +
                      $"somebody who is always there, e.g. an invisible creature, has to summon it on such a timer, or it gets a spawn with that respawn time");
        if (trigger is { Kind: SceneTriggerKind.Death, Entry: { } waited } && waited != scene.MainEntry && SpawnSummon.Find(scene.Content.Objects.Values.ToList(), scene.MainEntry, waited) is { } brought
            && !(await database.GetSpawnsOfCreatureAsync(waited)).Any())
        {
            scene.Summons = brought;
            notes.Add($"The database has no spawn of {waited}: {spells.Named(brought.Spell)} makes it, and {brought.Together} of {brought.All} stood next to a {scene.MainEntry}. Nobody was seen casting it, " +
                      $"so rather {scene.MainEntry} does it when it spawns, before a player comes: the draft has an event for that. Check who really casts it");
        }
        return trigger with
        {
            Quest = quest, Summon = summon, DelayMs = Math.Abs(delay) < SceneBuilder.SameMomentMs ? 0 : delay,
            IsOfSummon = trigger.Entry == scene.MainEntry && scene.Content.Objects[scene.MainActor].IsSummon,
            SummonedByPlayer = SceneTrigger.IsSummonOfPlayer(scene.Content.Objects[scene.MainActor], events, trigger.TimeMs)
        };

        // an enemy next to it
        SniffEvent? DeathWith(long time)
        {
            for (int i = events.FirstAt(time - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= time + SceneBuilder.SameMomentMs; ++i)
                if (events[i] is { Type: SniffEventType.Death, IsOfCreature: true, Guid: { } guid } death && !starters.Contains(guid) && DistanceToMain(scene, guid, time) <= NextTo)
                    return death;
            return null;
        }

        SceneStep? FirstCast() => steps.Find(s => s.Entry == scene.MainEntry && s.Kind is SceneStepKind.Cast && s.Time <= SceneBuilder.SameMomentMs);

        // (most of the times when the creatures of the entry cast it. Another object or area trigger can do the same for another spawn)
        int StartsWithout(uint spell)
        {
            var times = events.Where(e => e.Type == SniffEventType.SpellCast && e.Spell == spell && e.Entry == scene.MainEntry && e is { Triggered: not true, ByPlayer: not true }).Select(e => e.TimeMs).ToList();
            var without = times.Count(time => FindBefore(time)?.Kind != trigger.Kind);
            return without * 2 > times.Count ? without : 0;
        }

        SceneTrigger? FindBefore(long start) => SceneTrigger.Find(events, scene.MainActor, starters, start, e => DistanceToMain(scene, null, e.TimeMs) > FarthestSignal);
    }

    /// <summary>Fewer can have another reason.</summary>
    private const int EnoughStartsWithout = 3;
    /// <summary>In yards. Farther away others die for other reasons.</summary>
    private const float NextTo = 40;
    /// <summary>In yards. A script does not find a creature which is farther away.</summary>
    private const float FarthestSignal = 200;

    /// <summary>The packets of quests and area triggers have no place: it is the one of the player.</summary>
    /// <param name="scene">of the main actor</param>
    /// <param name="guid">of who does it, null = the player</param>
    /// <param name="timeMs">of the sniff</param>
    private static float? DistanceToMain(DraftedScene scene, string? guid, long timeMs)
    {
        var events = scene.Sniff.Events;
        var at = guid == null ? null : ActorWay.PlaceOf(events, guid, timeMs);
        return (at ?? scene.Sniff.PlayerTrack.PlaceAt(timeMs)) is { } from && ActorWay.PlaceOf(events, scene.MainActor, Math.Max(timeMs, scene.StartMs)) is { } to
            ? from.DistanceTo(to) : null;
    }

    private const int MaxShownStarts = 3;

    /// <summary>The creatures can answer the same spell in several ways: tells what decides.</summary>
    /// <param name="scene">gets the notes</param>
    /// <param name="trigger">of the draft, null = none was found</param>
    /// <returns>the start, with the aura on which it depends</returns>
    public SceneTrigger? CompareWithOtherHits(DraftedScene scene, SceneTrigger? trigger)
    {
        if (trigger is not { Kind: SceneTriggerKind.UseItem, HitsMainActor: true })
            return trigger;
        var results = HitResults.Of(scene.Sniff.Events, scene.Content.Objects, scene.MainEntry, trigger.Id);
        var hasCredit = scene.Steps.Any(s => s.Kind == SceneStepKind.KillCredit && s.Entry == scene.MainEntry);
        scene.Notes.AddRange(results.Describe(scene.MainEntry, trigger.Id, hasCredit, spells));
        if (results.AuraOfCredit is { } aura)
            return hasCredit ? trigger with { WhileAura = aura } : trigger;
        if (HitOutcomes.Of(scene.Sniff.Events, scene.Content.Objects, scene.MainEntry, trigger.Id) is { IsChoice: true } outcomes)
            scene.Notes.Add(DraftQuestion.Of($"After the spell {trigger.Id} of the player {scene.MainEntry} does not always do the same: {outcomes.Describe()}. " +
                "The draft has only this scene: draft the other one, too, and let the script choose a random one"));
        return trigger;
    }

    /// <summary>One play can't tell a start from a coincidence, or a pause from something which happened by chance after that time: the other plays can.</summary>
    /// <param name="scene">gets a note when another event has a better pause</param>
    /// <param name="trigger">of the draft, null = none was found</param>
    public void CompareWithOtherPlays(DraftedScene scene, SceneTrigger? trigger)
    {
        if (trigger != null)
            foreach (var variants in SceneLineVariants.Find(scene.Sniff.Events, scene.MainEntry, scene.Steps, trigger, scene.StartMs))
            {
                variants.Merge();
                scene.Notes.Add(variants.Note);
            }
        // (the health tells when it gives up, and not the time)
        if (trigger?.Kind == SceneTriggerKind.LowHealth || scene.Steps.Find(s => s.Kind == SceneStepKind.Talk && s.Entry == scene.MainEntry && !string.IsNullOrEmpty(s.Text)) is not { Text: { } line })
            return;
        var events = scene.Sniff.Events;
        var plays = ScenePlaysStart.PlaysOf(events, scene.MainEntry, line);
        // the ones of this scene first
        plays = [.. plays.OrderBy(p => Math.Abs(p - scene.StartMs))];
        var pauses = trigger == null ? null : ScenePlaysStart.PausesOf(events, trigger, plays);
        if (pauses is { } same && ScenePlaysStart.IsConstant(same) || ScenePlaysStart.Find(events, scene.MainEntry, plays) is not { Count: > 0 } starts)
            return;
        var start = trigger == null ? "no start was found for the draft" : pauses is { } others ? $"the start of the draft ({trigger.Cause}) is {others} before it, another time in each play" : $"the start of the draft ({trigger.Cause}) is not before each of them";
        scene.Notes.Insert(0, DraftQuestion.Of($"'{line}' is said in {plays.Count} plays, and {start}. These come with the same pause: " +
            string.Join("; ", starts.Take(MaxShownStarts).Select(s => $"{Describe(s.Example)} (packet {s.Example.Packet}), {s.After} before {s.Plays} of the {plays.Count} plays")) + ". Start the scene with one of them"));
    }

    private string Describe(SniffEvent e)
    {
        var who = e.ObjectType == UniversalHighGuid.Player ? "the player" : $"{e.Entry}";
        return SceneTrigger.Of(e)?.Cause ?? e.Type switch
        {
            SniffEventType.SpellCast => $"{who} casts {spells.Named(e.Spell ?? 0)}",
            SniffEventType.Chat => $"{who} says '{e.Text}'",
            SniffEventType.Death => $"{who} dies",
            SniffEventType.VehicleEnter => $"{who} gets on a vehicle",
            SniffEventType.VehicleExit => $"{who} leaves a vehicle",
            _ => $"{who}: {e.Type.ToName()}"
        };
    }

    /// <summary>The script sends its signals when it starts: the others can be farther away then than at their first steps.</summary>
    private static void MeasureAt(DraftedScene scene, long time)
    {
        foreach (var step in scene.Steps.Where(s => s.Entry != scene.MainEntry))
            if (scene.Content.Places.DistanceOf(scene.MainEntry, step.Entry, time) is { } distance)
            {
                step.FromMain = Math.Max(step.FromMain ?? 0, distance);
                step.FromMainAtEnd = Math.Max(step.FromMainAtEnd ?? 0, distance);
            }
    }

    /// <summary>Actors of the main entry for whom the scene starts once more: all of them have the same script.</summary>
    public static IReadOnlyList<SceneNotes.OwnStart> OtherPlaysOfMain(DraftedScene scene, SceneTrigger? trigger) =>
        [.. SceneNotes.OfOwnStarts(scene.Sniff.Events, scene.Steps, scene.Content.Actors, trigger, scene.StartMs).Where(own => own.Entry == scene.MainEntry)];

    /// <summary>A script can't belong to a creature which is not there when the scene starts.</summary>
    /// <returns>the guid of the actor which gets the trigger, null = the main actor is right</returns>
    public static string? LeaderInsteadOfMain(DraftedScene scene, SceneTrigger? trigger) =>
        trigger is { Entry: { } starter, IsGameObject: false } && starter != scene.MainEntry && scene.Content.Places.SpawnOf(scene.MainEntry) is { } spawn && spawn + scene.StartMs > trigger.TimeMs &&
        scene.Content.Places.SpawnOf(starter) == null ? scene.Content.Actors.FirstOrDefault(a => scene.Content.Objects[a].Entry == starter) : null;

    /// <summary>The player takes or finishes them in the packets of the scene, and the database knows who has them: none of the actors.</summary>
    public async Task<IReadOnlySet<uint>> FindQuestsOfOthers(DraftedScene scene)
    {
        var actors = scene.Content.Actors.Select(a => scene.Content.Objects[a].Entry).ToHashSet();
        var quests = new HashSet<uint>();
        foreach (var e in scene.Sniff.Events)
            if (e.Packet >= scene.Input.FromPacket && e.Packet <= scene.Input.ToPacket && e is { Type: SniffEventType.QuestAccept or SniffEventType.QuestReward, Guid: null, Quest: { } quest }
                && !quests.Contains(quest))
            {
                var givers = e.Type == SniffEventType.QuestReward ? await database.GetQuestEnders(quest) : await database.GetQuestStarters(quest);
                if (givers.Count > 0 && !givers.Any(g => g.Type == QuestRelationObjectType.Creature && actors.Contains(g.Entry)))
                    quests.Add(quest);
            }
        return quests;
    }

    /// <summary>The packet of a quest has no quest giver.</summary>
    private async Task<SceneTrigger> WithGiver(SceneTrigger trigger, uint mainEntry)
    {
        if (trigger is not { Entry: null, Kind: SceneTriggerKind.QuestReward or SceneTriggerKind.QuestAccept })
            return trigger;
        var givers = trigger.Kind == SceneTriggerKind.QuestReward ? await database.GetQuestEnders(trigger.Id) : await database.GetQuestStarters(trigger.Id);
        return (givers.FirstOrDefault(g => g.Type == QuestRelationObjectType.Creature && g.Entry == mainEntry) ?? givers.FirstOrDefault()) is { } giver
            ? trigger with { Entry = giver.Entry, IsGameObject = giver.Type == QuestRelationObjectType.GameObject } : trigger;
    }

    /// <returns>null = it is played once, or a timer can't start it</returns>
    public static SceneRepeat? FindRepeat(DraftedScene scene, SceneTrigger? trigger)
    {
        SceneRepeat? repeat = null;
        if (scene.Plays.Count > 1)
        {
            var pauses = PlayPauses.Of(scene.MainActor, [.. scene.Plays.Select(p => p.TimeMs)], scene.Sniff.Events);
            // (what is said on the way can come from a timer, but the draft has the way of one play)
            var places = scene.Steps.Any(s => s.Kind == SceneStepKind.Move && s.Entry == scene.MainEntry) ? PlacesOf(scene) : [];
            repeat = places.Count > 1 || !pauses.IsSeen ? null : pauses.Repeat;
            if (places.Count > 1)
                scene.Notes.Add($"The scene is played at {places.Count} different places: {string.Join("; ", places)}. A timer would send it to the same place from everywhere: " +
                                "find out what starts it there, e.g. a waypoint of its path. The moves of the draft are the ones of this play");
            scene.Notes.Add($"The scene is played {scene.Plays.Count} times, it starts at packets {string.Join(", ", scene.Plays.Take(MaxPlays).Select(p => p.Packet))}, {pauses.Describe()}: " +
                            (trigger == null && repeat != null && !scene.NeedsPlayer ? "the draft starts it with a timer. " : "") + "Compare the plays, one can have a step the others don't have");
        }
        if (scene.StartsWithSignal)
            return null;
        if (trigger != null || !scene.NeedsPlayer)
            return repeat;
        scene.Notes.Add("Something in the scene happens to the player, but what the player did to start it was not found: start the script with an event which has the player as its target");
        return null;
    }

    /// <summary>Closer than this it is the same place, in yards.</summary>
    private const float SamePlaceYards = 10;

    /// <returns>where the main actor is at the start of the plays, each place once</returns>
    private static List<ScenePosition> PlacesOf(DraftedScene scene)
    {
        var places = new List<ScenePosition>();
        var starts = scene.Plays.Select(p => p.TimeMs).ToList();
        ScenePosition? last = null;
        var next = 0;
        foreach (var e in scene.Sniff.Events)
        {
            for (; next < starts.Count && e.TimeMs > starts[next]; ++next)
                if (last is { } place && !places.Any(p => p.DistanceTo(place) < SamePlaceYards))
                    places.Add(place);
            if (next == starts.Count)
                break;
            if (e.Guid == scene.MainActor && ScenePosition.Of(e.From ?? e.Position) is { } at)
                last = at;
        }
        return places;
    }
}

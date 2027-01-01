using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>Sorts suggestions into stories: all of a quest, all of a scene, what is left of a creature. Each suggestion is in one of them.</summary>
public sealed class StoryBuilder(IStoryDatabase database)
{
    private sealed record Sniff(int Index, IReadOnlyList<SniffEvent> Events, IReadOnlyDictionary<string, SniffObjectInfo> Objects, QuestScenes Scenes)
    {
        public FightTimes Fights { get; } = new(Events, Objects.Values);
        public StepReveals Reveals { get; } = new(Events);
    }

    private readonly List<SniffStory> stories = [], known = [];
    private readonly HashSet<SniffCandidate> left = [];

    /// <param name="sniffs">which were compared</param>
    /// <param name="candidates">what was found in them</param>
    /// <param name="database">of what the stories are about</param>
    public static StoriesOfSniffs Build(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffCandidate> candidates, IStoryDatabase database) =>
        new StoryBuilder(database).Build([.. sniffs.Select((sniff, i) =>
        {
            var related = RelatedSceneFinder.Of(sniff);
            return new Sniff(i, sniff.Events, sniff.Objects.Values.DistinctBy(o => o.Guid).ToDictionary(o => o.Guid),
                new QuestScenes(sniff.Events, e => related.Find(e.Packet, e.TimeMs, e.Guid, out _), sniff.PlayerGuid is { } player ? player.ToHexString() : null));
        })], candidates);

    /// <param name="events">of one sniff</param>
    /// <param name="objects">of it</param>
    /// <param name="findScene">what belongs to an action of the player</param>
    /// <param name="candidates">to sort</param>
    internal StoriesOfSniffs Build(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo> objects, Func<SniffEvent, RelatedScene?> findScene, IReadOnlyList<SniffCandidate> candidates) =>
        Build([new Sniff(0, events, objects.ToDictionary(o => o.Guid), new QuestScenes(events, findScene))], candidates);

    private StoriesOfSniffs Build(IReadOnlyList<Sniff> sniffs, IReadOnlyList<SniffCandidate> candidates)
    {
        left.UnionWith(candidates);
        AddQuests(sniffs, candidates);
        AddScenes(sniffs, candidates);
        AddRest(candidates);
        return new StoriesOfSniffs(stories, known);
    }

    private void AddQuests(IReadOnlyList<Sniff> sniffs, IReadOnlyList<SniffCandidate> candidates)
    {
        var scenes = sniffs.Select(sniff => sniff.Scenes.Find()).ToList();
        var starts = scenes.Select(ofSniff => (IReadOnlySet<long>)ofSniff.Select(s => s.Trigger.TimeMs).ToHashSet()).ToList();
        var quests = sniffs.SelectMany(sniff => sniff.Scenes.Quests).Concat(candidates.Select(c => c.Quest).OfType<uint>()).Distinct().ToList();
        // the chapters first, for all quests: who takes part in one of them isn't only the target of another quest
        var chapters = quests.ToDictionary(quest => quest, _ => new List<StoryChapter>());
        foreach (var quest in quests)
        {
            var own = Take(candidates, c => c.Quest == quest ? "it is of the quest" : null);
            if (own.Count > 0)
                chapters[quest].Add(new StoryChapter("The quest itself", [], own));
        }
        var revealed = new List<RevealedBy>();
        foreach (var quest in quests)
            foreach (var sniff in sniffs)
                foreach (var scene in scenes[sniff.Index].Where(s => s.Quest == quest))
                {
                    var facts = StoryFacts.Of(sniff.Events, sniff.Objects, scene, database, scenes[sniff.Index]);
                    var reveals = sniff.Reveals.Of(scene, scenes[sniff.Index]);
                    if (reveals.Count > 0)
                        facts.Add($"Come into sight right after it: {StoryFacts.Join(reveals.OrderBy(r => r.Key.IsGameObject).ThenByDescending(r => r.Value).Select(r => $"{database.Object(r.Key.Entry, r.Key.IsGameObject)} ×{r.Value}"))}");
                    var parts = TakeOf(candidates, sniff, scene.Actors, scene.Ranges, new StartOfChapter(scene.Step, scene.Trigger, starts[sniff.Index]));
                    if (scene.Ride is { } ride)
                        parts.AddRange(Take(candidates, c => c.Details is SpellTargetExtractor.SeenTargets seen && ride.Casts.ContainsKey(seen.Spell) ? "it is cast from there" : null));
                    if (WholeScene.Of(sniff.Index, sniff.Events, sniff.Objects, sniff.Fights, scene, [.. scenes[sniff.Index].Where(s => s != scene && s.Quest == quest)], [.. scenes[sniff.Index].Where(s => s.Step == QuestStep.Action).Select(s => s.Trigger)], TitleOf(scene), [.. parts.Select(p => p.Candidate)], database) is { } whole)
                        parts = [new StoryPart(whole.Candidate, "it is all of the scene at once"), .. parts.Where(p => !whole.Replaces.Contains(p.Candidate))];
                    if (reveals.Count > 0)
                        revealed.Add(new RevealedBy(reveals, parts));
                    if (facts.Count > 0 || parts.Count > 0)
                        chapters[quest].Add(new StoryChapter(TitleOf(scene), scene.Why.Length > 0 ? [.. facts, $"Of this quest: {scene.Why}"] : facts, parts)
                        {
                            At = new PacketOfSniff(sniff.Index, scene.Trigger.Packet),
                            Seen = scene.FirstActors.Count > 0 ? new SniffSceneRange(sniff.Index, scene.Ranges[0].From, scene.Ranges[0].To, scene.FirstActors) : null
                        });
                }
        foreach (var quest in quests)
            foreach (var (sniff, target) in sniffs.SelectMany(s => s.Events.Where(e => e.Type == SniffEventType.QuestKillCredit && e.Quest == quest && WantedBy(e) is > 0).Select(e => (s.Index, e))).DistinctBy(t => WantedBy(t.e)))
            {
                var parts = TakeTarget(candidates, new LootSource(WantedBy(target)!.Value, target is { Entry: not null, IsOfCreature: false }), "the quest wants it");
                if (target.Entry == null)
                    parts.AddRange(TakeGivers(candidates, sniffs[sniff], [.. sniffs[sniff].Events.Where(e => e.Type == SniffEventType.QuestKillCredit && e.Quest == quest && WantedBy(e) == WantedBy(target)).Select(e => e.TimeMs)]));
                List<string> facts = target is { Entry: not null, IsOfCreature: false } ? ["Using the object gives the credit: the server does that on its own, no script is needed for it"] : [];
                if (parts.Count > 0)
                    chapters[quest].Add(new StoryChapter($"Objective: {database.Object(WantedBy(target)!.Value, target is { Entry: not null, IsOfCreature: false })}", facts, parts) { At = new PacketOfSniff(sniff, target.Packet) });
            }
        foreach (var sniff in sniffs)
            foreach (var item in QuestItems.Find(sniff.Events, sniff.Objects).DistinctBy(i => i.Quest))
            {
                List<StoryPart> parts = [.. item.Dead.SelectMany(dead => TakeTarget(candidates, new LootSource(dead, false), "it leaves the item")),
                    .. item.Sources.SelectMany(source => TakeTarget(candidates, source, "it has the item of the quest"))];
                List<string> facts = item.Dead.Count == 0 ? [] : [$"{StoryFacts.Join(item.Sources.Select(NameOf))} appears where {StoryFacts.Join(item.Dead.Select(dead => database.Object(dead, false)))} dies"];
                if ((parts.Count > 0 || facts.Count > 0) && chapters.TryGetValue(item.Quest, out var ofQuest))
                    ofQuest.Add(new StoryChapter($"Collecting {database.Item(item.Item)} from {StoryFacts.Join(item.Sources.Select(NameOf))}", facts, parts) { At = new PacketOfSniff(sniff.Index, item.Packet) });
            }
        // (who is wanted by a quest is rather of that one)
        foreach (var (things, parts) in revealed)
            parts.AddRange(Take(candidates, c => c is { Scene: null, Entry: { } entry } && !IsOfOneSpawn(c) && things.ContainsKey(new StepReveals.Thing(entry, c.IsGameObject)) ? "players see it only since this step" : null));
        foreach (var ofQuest in chapters.Values)
            KeepWithItsStep(ofQuest);
        foreach (var quest in quests)
        {
            var hasNews = chapters[quest].Any(c => c.Parts.Count > 0);
            // nothing to do and nothing to know: only somebody who gives a quest
            List<StoryChapter> ofStory = hasNews ? chapters[quest] : [.. chapters[quest].Where(c => c is { Seen: not null, Facts.Count: > 0 })];
            if (ofStory.Count > 0)
                (hasNews ? stories : known).Add(new SniffStory(StoryKind.Quest, $"quest:{quest}", database.Quest(quest), [.. ofStory.Select(WithOtherSpawns)]) { Quest = quest });
        }
    }

    /// <summary>The answer to a spell of the player belongs to the step in which it is cast, and not to the quest as a whole.</summary>
    private static void KeepWithItsStep(List<StoryChapter> chapters)
    {
        if (chapters is not [{ At: null } own, ..])
            return;
        var left = own.Parts.Where(p => p.Candidate.Scene?.StartedBySpell == null || !chapters.Skip(1).Any(c => c.Parts.Any(other => other.Candidate == p.Candidate))).ToList();
        if (left.Count == 0)
            chapters.RemoveAt(0);
        else if (left.Count < own.Parts.Count)
            chapters[0] = own with { Parts = left };
    }

    private string NameOf(LootSource source) => database.Object(source.Entry, source.IsGameObject);

    /// <summary>All of a creature or an object which a quest needs, and who waits for its death.</summary>
    /// <param name="candidates">all of them</param>
    /// <param name="target">which the player looks for</param>
    /// <param name="why">it is of the quest</param>
    private List<StoryPart> TakeTarget(IReadOnlyList<SniffCandidate> candidates, LootSource target, string why)
    {
        var parts = Take(candidates, c => c.Entry == target.Entry && c.IsGameObject == target.IsGameObject && !IsOfOneSpawn(c) ? why : null);
        var kind = target.IsGameObject ? SpellTargetKind.GameObject : SpellTargetKind.Creature;
        parts.AddRange(Take(candidates, c => c.Details is SpellTargetExtractor.SeenTargets seen && seen.Targets.Any(t => t.Kind == kind && t.Entry == target.Entry) ? "the spell has to find it" : null));
        if (target.IsGameObject)
            return parts;
        var waiting = Take(candidates, c => c.Scene?.StartedByDeathOf == target.Entry ? "it waits for the death" : null);
        var entries = waiting.Select(p => p.Candidate.Entry).OfType<uint>().ToHashSet();
        return [.. parts, .. waiting, .. Take(candidates, c => c is { IsGameObject: false, Entry: { } entry } && entries.Contains(entry) && !IsOfOneSpawn(c) ? "it is of the creature which waits for the death" : null)];
    }

    /// <summary>Only the spawns which were seen to take part are of the chapter, the others of the same creature are missing just as well.</summary>
    private StoryChapter WithOtherSpawns(StoryChapter chapter)
    {
        List<string> facts = [.. chapter.Facts];
        foreach (var entry in chapter.Parts.Where(p => p.Candidate is { Kind: SpawnExtractor.KindName, IsGameObject: false }).Select(p => p.Candidate.Entry).OfType<uint>().Distinct())
            if (left.Count(c => c is { Kind: SpawnExtractor.KindName, IsGameObject: false } && c.Entry == entry) is > 0 and var others)
                facts.Add($"{others} more {(others == 1 ? "spawn" : "spawns")} of {database.Object(entry, false)} {(others == 1 ? "is" : "are")} missing in the database, see the suggestions of the creature");
        return facts.Count == chapter.Facts.Count ? chapter : chapter with { Facts = facts };
    }

    /// <summary>A script gives the credit: the scene of its creature begins in the same moment.</summary>
    /// <param name="candidates">all of them</param>
    /// <param name="sniff">with the credits</param>
    /// <param name="credits">the times of all with the same target</param>
    private List<StoryPart> TakeGivers(IReadOnlyList<SniffCandidate> candidates, Sniff sniff, IReadOnlyList<long> credits)
    {
        var scenes = Take(candidates, c => c.Scene is { } scene && scene.Sniff == sniff.Index && sniff.Events.FirstOfPacket(scene.FromPacket) is var first && first < sniff.Events.Count
            && credits.Any(time => Math.Abs(time - sniff.Events[first].TimeMs) <= SceneBuilder.SameMomentMs) ? "it gives the credit" : null);
        var givers = scenes.Select(s => s.Candidate.Entry).OfType<uint>().ToHashSet();
        return [.. scenes, .. Take(candidates, c => c is { IsGameObject: false, Entry: { } entry } && givers.Contains(entry) && !IsOfOneSpawn(c) ? "it is of the creature which gives the credit" : null)];
    }

    /// <param name="Things">which come into sight with a step</param>
    /// <param name="Parts">of its chapter</param>
    private readonly record struct RevealedBy(IReadOnlyDictionary<StepReveals.Thing, int> Things, List<StoryPart> Parts);

    /// <summary>What the quest counts. The packet has no victim when a script gives the credit.</summary>
    private static uint? WantedBy(SniffEvent credit) => credit.Entry ?? credit.Id;

    private string TitleOf(QuestScene scene)
    {
        var trigger = scene.Trigger;
        var who = trigger.Entry is { } entry ? database.Object(entry, !trigger.IsOfCreature) : null;
        var title = (scene.Step, trigger.Type) switch
        {
            (QuestStep.Accept, _) => who == null ? "Accepting it" : $"Accepting it from {who}",
            (QuestStep.TurnIn, _) => who == null ? "Turning it in" : $"Turning it in to {who}",
            (_, SniffEventType.PlayerSpellClick) => $"Click on {who ?? "a creature"}",
            (_, SniffEventType.PlayerUseGameobject) => $"Using {who ?? "an object"}",
            (_, SniffEventType.PlayerUseItem) => trigger.Spell is { } spell ? $"Using an item: {database.Spell(spell)}" : "Using an item",
            (_, SniffEventType.GossipSelect) => $"Talking to {who ?? "a creature"}{(trigger.Text is { Length: > 0 } option ? $": \"{option}\"" : "")}",
            _ => $"Entering the area trigger {trigger.Id}"
        };
        return scene.Times > 1 ? $"{title}, {scene.Times} times" : title;
    }

    private void AddScenes(IReadOnlyList<Sniff> sniffs, IReadOnlyList<SniffCandidate> candidates)
    {
        foreach (var candidate in candidates)
        {
            if (candidate.Scene is not { } scene || !left.Contains(candidate))
                continue;
            var parts = TakeOf(candidates, sniffs[scene.Sniff], scene.Actors.ToHashSet(), [(scene.FromPacket, scene.ToPacket)]);
            stories.Add(new SniffStory(StoryKind.Scene, candidate.Id, candidate.Title, [new StoryChapter("The scene", [], parts) { At = new PacketOfSniff(scene.Sniff, scene.FromPacket) }]));
        }
    }

    private void AddRest(IReadOnlyList<SniffCandidate> candidates)
    {
        foreach (var group in candidates.Where(left.Contains).GroupBy(c => c.Entry is > 0 ? (c.Entry, c.IsGameObject, Kind: null) : (Entry: (uint?)null, IsGameObject: false, Kind: (string?)c.Kind)))
        {
            var parts = group.Select(c => new StoryPart(c, "")).ToList();
            var name = group.Key.Entry is { } entry ? database.Object(entry, group.Key.IsGameObject) : database.Kind(group.Key.Kind!);
            var isCreature = group.Key is { Entry: not null, IsGameObject: false };
            var id = group.Key.Entry is { } id1 ? $"{(isCreature ? "creature" : "object")}:{id1}" : $"kind:{group.Key.Kind}";
            stories.Add(new SniffStory(isCreature ? StoryKind.Creature : StoryKind.World, id, name, [new StoryChapter(name, [], parts)]));
        }
    }

    /// <summary>It says something of a place, not of all which have the entry.</summary>
    private static bool IsOfOneSpawn(SniffCandidate candidate) => candidate.DatabaseGuid != null || candidate.Preview is SniffPreview.Spawn;

    /// <param name="Step">of the quest</param>
    /// <param name="Trigger">what the player does first</param>
    /// <param name="All">the times of the triggers of all chapters</param>
    private readonly record struct StartOfChapter(QuestStep Step, SniffEvent Trigger, IReadOnlySet<long> All)
    {
        /// <summary>The scene is known to begin with another chapter, even if the packets are close.</summary>
        public bool IsOfAnother(SniffSceneRange scene) => scene.StartedAtMs is { } start && start != Trigger.TimeMs && All.Contains(start);

        /// <summary>A talk which was over when the player accepted the quest is no answer to that.</summary>
        public bool IsTooLateFor(SniffSceneRange scene, IReadOnlyList<SniffEvent> events) => Step == QuestStep.Accept && events.FirstOfPacket(scene.ToPacket + 1) - 1 is >= 0 and var last
            && events[last].TimeMs < Trigger.TimeMs - SceneBuilder.SameMomentMs;
    }

    /// <summary>What hits one of the actors then.</summary>
    private static HashSet<uint> SpellsOn(IReadOnlyList<SniffEvent> events, (int From, int To) range, IReadOnlySet<string> actors)
    {
        var spells = new HashSet<uint>();
        for (int i = events.FirstOfPacket(range.From); i < events.Count && events[i].Packet <= range.To; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast, Spell: { } spell } cast && actors.Any(cast.IsOn))
                spells.Add(spell);
        return spells;
    }

    /// <summary>The suggestions about those who take part in a scene.</summary>
    private List<StoryPart> TakeOf(IReadOnlyList<SniffCandidate> candidates, Sniff sniff, IReadOnlySet<string> actors, IReadOnlyList<(int From, int To)> ranges, StartOfChapter? start = null)
    {
        var entries = actors.Select(guid => sniff.Objects.GetValueOrDefault(guid)).OfType<SniffObjectInfo>().Select(o => (o.Entry, IsGameObject: !o.IsCreature)).ToHashSet();
        // (the first of the times)
        var cast = start == null ? [] : SpellsOn(sniff.Events, ranges[0], actors);
        return Take(candidates, c =>
        {
            if (c.Scene is { StartedBySpell: { } spell } && start != null && c.Entry is { } hit && entries.Contains((hit, false)) && (spell == start.Value.Trigger.Spell || cast.Contains(spell)))
                return "it starts with that spell";
            // where one of them walks when nothing happens hides what matters
            if (c.Kind == RandomMovementExtractor.CandidateKind && IsOfOneSpawn(c))
                return null;
            if (c.Scene is { } known && (start?.IsOfAnother(known) == true || known.Sniff == sniff.Index && start?.IsTooLateFor(known, sniff.Events) == true))
                return null;
            if (c.Scene is { } scene)
                return scene.Sniff == sniff.Index && ranges.Any(r => scene.FromPacket <= r.To && scene.ToPacket >= r.From) && scene.Actors.Any(actors.Contains) ? "it is played then" : null;
            if (c.SniffGuids.Exists(actors.Contains))
                return "it takes part";
            return !IsOfOneSpawn(c) && c.Entry is { } entry && entries.Contains((entry, c.IsGameObject)) ? "it is of a creature or an object which takes part" : null;
        });
    }

    /// <param name="candidates">all of them</param>
    /// <param name="findReason">why the suggestion is wanted, null = it is not</param>
    private List<StoryPart> Take(IReadOnlyList<SniffCandidate> candidates, Func<SniffCandidate, string?> findReason)
    {
        var parts = new List<StoryPart>();
        foreach (var candidate in candidates)
            if (!candidate.IsOnlyOfLooks && left.Contains(candidate) && findReason(candidate) is { } why)
            {
                left.Remove(candidate);
                parts.Add(new StoryPart(candidate, why));
            }
        return parts;
    }
}

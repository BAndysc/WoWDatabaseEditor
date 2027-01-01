using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Takes a scene out of a sniff, with all what the sniffs tell about its actors.</summary>
internal sealed class SceneLoader(IDocumentManager documentManager, SniffEventIndexService index, ICachedDatabaseProvider database, IDbcSpellService spells, IHitScriptsProvider? hitScripts)
{
    // Emotes.dbc
    private const uint EmoteTalk = 1, EmoteExclamation = 5, EmoteQuestion = 6;

    /// <summary>The scene of the packets, with the lines which only other plays have.</summary>
    public async Task<DraftedScene> Load(SniffSceneDraftInput input, CancellationToken token)
    {
        var sniff = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var notes = new List<string>();
        var content = await SniffScene.Load(sniff, input.Actors, input.FromPacket, input.ToPacket, spells, database, hitScripts, notes);
        if (input.Skip is { Count: > 0 } skip)
            content.Steps.RemoveAll(s => skip.Contains(s.Kind));
        if (content.Steps.Count == 0)
            throw new McpToolException(notes.Count == 0 ? "The actors do nothing in this packet range"
                : $"Nothing of what the actors do in this packet range is a step of a scene. {string.Join(". ", notes)}");
        if (!input.WithFightCasts)
            RemoveFightCasts(content.Steps, notes);
        var ofMainActor = SceneBuilder.SceneOf(sniff.Events, content.Actors[0], input.FromPacket, input.ToPacket);
        var plays = SceneBuilder.FindPlays(ofMainActor, sniff.Events, content.Actors[0]);
        if (SceneBuilder.RemoveOtherQuests(plays, ofMainActor, sniff.Events) is { Count: > 0 } ofOtherQuests)
            notes.Add($"{content.MainEntry} begins in the same way for other quests ({string.Join(", ", ofOtherQuests.GroupBy(p => p.Quest).Select(g => $"{g.Key} at packet {g.First().Packet}"))}): " +
                      "those are scenes of their own, their lines are not of this one");
        if (plays.Count > 1 && SceneFollowers.SaysOnce(ofMainActor, sniff.Events, content.Objects[content.Actors[0]]))
        {
            notes.Add($"{content.MainEntry} is a companion of the player and says each line of the scene only once: " +
                "something near the player starts it (a place, a creature, an area), and not a timer");
            plays.RemoveAll(p => !p.IsScene);
        }
        var scene = new DraftedScene(input, sniff, content, plays, notes);
        if (input.Skip?.Contains(SceneStepKind.Talk) != true)
            await AddUnheardLines(scene, ofMainActor, token);
        return scene;
    }

    private void RemoveFightCasts(List<SceneStep> steps, List<string> notes)
    {
        var casts = steps.Where(s => s.IsOfFight).ToList();
        if (casts.Count == 0 || casts.Count == steps.Count)
            return;
        foreach (var ofActor in casts.GroupBy(s => s.Entry))
            notes.Add($"Left out: {ofActor.Key} casts {spells.Named(ofActor.Select(s => s.Id).Distinct())} in its fight (from packet {ofActor.First().Packet}). " +
                "The script of its fights does it (sniff_creature_draft). Draft again with withFightCasts when they are steps of the scene");
        steps.RemoveAll(s => s.IsOfFight);
    }

    /// <summary>Lines which the player of this play did not hear, from the other plays in this and in other sniffs.</summary>
    private async Task AddUnheardLines(DraftedScene scene, IReadOnlyList<SniffEvent> ofMainActor, CancellationToken token)
    {
        if (ofMainActor.Count == 0)
            return;
        var entries = scene.Content.Actors.Select(a => scene.Content.Objects[a].Entry).ToHashSet();
        var told = new HashSet<string>();
        foreach (var play in scene.Plays)
            AddFrom(play, scene.Sniff, "");
        foreach (var other in scene.Input.OtherDocumentIndexes ?? [])
        {
            if (other == scene.Input.DocumentIndex)
                continue;
            var otherSniff = await SniffQueryHelpers.Load(documentManager, index, other, token);
            int playsThere = 0;
            foreach (var guid in otherSniff.Objects.Values.Where(o => o.Entry == scene.MainEntry).Select(o => o.Guid).Distinct())
            {
                var playsOfGuid = SceneBuilder.FindPlays(ofMainActor, otherSniff.Events, guid);
                SceneBuilder.RemoveOtherQuests(playsOfGuid, ofMainActor, scene.Sniff.Events);
                foreach (var play in playsOfGuid)
                {
                    playsThere++;
                    AddFrom(play, otherSniff, $" of document {other}");
                }
            }
            scene.Notes.Add($"Document {other} has the scene {playsThere} times");
        }
        scene.Notes.AddRange(SceneRandomGestures.Merge(scene.Steps, scene.StartMs, scene.Plays, scene.Sniff.Events));
        foreach (var entry in entries)
            if (scene.Steps.Count(s => s.Entry == entry && s is { Kind: SceneStepKind.Emote, Id: EmoteTalk or EmoteExclamation or EmoteQuestion, OtherEmotes.Count: 0 }) > scene.Steps
                .Count(s => s.Entry == entry && s.Kind == SceneStepKind.Talk))
                scene.Notes.Add($"{entry} makes more gestures of talking than it says lines: " + (scene.Steps.Exists(s => s.Entry != entry && s.Kind == SceneStepKind.Talk)
                    ? "a talk without words, or its lines are missing in the sniff. The others were heard, so it isn't the distance: look for its answers in broadcast_text, next to the ids of their lines"
                    : "the player was too far away to hear it? Another sniff may have the lines (otherDocumentIndexes)"));

        void AddFrom(SceneBuilder.ScenePlay play, SniffEventCollector sniff, string where)
        {
            var notSaid = new List<SniffEvent>();
            foreach (var line in SceneBuilder.AddUnheardLines(scene.Steps, scene.StartMs, play, sniff.Events, entries, scene.MainEntry, scene.Content.Places, notSaid))
                scene.Notes.Add($"'{line.Lines.Last().Text}' is from the play at packet {play.Packet}{where}");
            foreach (var ofEntry in notSaid.Where(l => told.Add(l.Text!)).GroupBy(l => l.Entry, (entry, lines) => (Entry: entry, Lines: lines.ToList())))
                scene.Notes.Add($"Left out: {ofEntry.Lines.Count.Lines()} of {ofEntry.Entry} which {(ofEntry.Lines.Count == 1 ? "is" : "are")} said only in the play at packet {play.Packet}{where}, here the player was near enough to hear " +
                                $"{(ofEntry.Lines.Count == 1 ? "it" : "them")}: {ofEntry.Lines.First(ShownItems.InNote, l => $"'{l.Text}' (packet {l.Packet})", ", ")}. A scene can end in different ways, e.g. won or lost: then each end needs its own event");
        }
    }

    /// <summary>The closest creature of an entry can't be told apart from the others: such actors are started by their spawn.</summary>
    public async Task FindSpawns(DraftedScene scene, IReadOnlyList<SceneStep> sameEntry, CancellationToken token)
    {
        foreach (var actors in sameEntry.GroupBy(s => s.Entry))
        {
            var context = await SniffExtractionContext.Create([scene.Sniff], database, spells, null, actors.Key, false, token);
            var spawns = context.Creatures.Where(c => c.DatabaseGuid.HasValue).ToDictionary(c => c.GuidString, c => c.DatabaseGuid!.Value);
            // (a line of another play has only the number)
            foreach (var actor in actors)
                if (spawns.TryGetValue(actor.Actor!, out var spawn))
                    foreach (var step in scene.Steps)
                        if (step.Entry == actor.Entry && step.Number == actor.Number)
                            step.SpawnGuid = spawn;
            scene.Notes.Add($"Several actors have the entry {actors.Key}, each has its own part: " +
                      string.Join(", ", actors.Select(a => $"#{a.Number} = {(a.SpawnGuid is { } guid ? $"spawn {guid}" : a.Actor)}")));
            if (actors.Key == scene.MainEntry)
                scene.Notes.Add($"Every creature {scene.MainEntry} would start the scene: give the script to the guid of the main actor, or add a condition");
        }
    }

    /// <summary>A creature with a row in the database isn't summoned, it respawns.</summary>
    /// <param name="scene">of the draft</param>
    /// <param name="trigger">which was found</param>
    /// <param name="token">to stop it</param>
    public async Task<SceneTrigger?> WithSpawn(DraftedScene scene, SceneTrigger? trigger, CancellationToken token)
    {
        if (trigger is not { Kind: SceneTriggerKind.Spawn, Summon: null, IsOfSummon: false } || trigger.Entry != scene.MainEntry)
            return trigger;
        var context = await SniffExtractionContext.Create([scene.Sniff], database, spells, null, scene.MainEntry, false, token);
        return trigger with { IsOfDatabaseSpawn = context.Creatures.Any(c => c.GuidString == trigger.Guid && c.DatabaseGuid.HasValue) };
    }

    /// <param name="scene">with the steps of the draft</param>
    /// <param name="sameEntry">the first steps of actors which share an entry</param>
    /// <returns>questions about the ones which a script can't tell apart</returns>
    public static IEnumerable<string> QuestionsOfSeveral(DraftedScene scene, IReadOnlyList<SceneStep> sameEntry)
    {
        foreach (var actors in sameEntry.GroupBy(s => s.Entry))
            if (actors.Any(a => a.SpawnGuid == null && (a.Entry != scene.MainEntry || a.Number != 1)) && !AnswerTheSame(scene.Steps, actors.Key))
                yield return DraftQuestion.Of($"some of the actors {actors.Key} are not spawns of the database (summons?). The draft takes the closest creature of the entry for each of them, so one gets the parts of all: give each its own target, or one script to all");
    }

    /// <summary>Each one which is hit does the same on its own.</summary>
    private static bool AnswerTheSame(IEnumerable<SceneStep> steps, uint entry)
    {
        var parts = steps.Where(s => s.Entry == entry).GroupBy(s => s.Actor, (_, own) => own.Select(s => (s.Kind, s.Id, s.Text, s.Hit?.Spell)).ToList()).ToList();
        return parts.TrueForAll(part => part.TrueForAll(s => s.Spell != null) && part.SequenceEqual(parts[0]));
    }
}

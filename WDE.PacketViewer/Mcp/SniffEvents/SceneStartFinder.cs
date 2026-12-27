using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Finds what starts a scene: something the player did, a spawn, or a timer.</summary>
internal sealed class SceneStartFinder(IDatabaseProvider database, IDbcSpellService spells)
{
    private const int MaxPlays = 10;
    private const int MsPerSecond = 1000;

    /// <summary>What starts the scene. The steps before it are left out.</summary>
    public async Task<SceneTrigger?> Find(DraftedScene scene)
    {
        var (events, input, steps, notes) = (scene.Sniff.Events, scene.Input, scene.Steps, scene.Notes);
        var firstLine = events.FirstOrDefault(e => e.Packet >= input.FromPacket && e.Packet <= input.ToPacket && e.Type == SniffEventType.Chat && e.Guid != null && scene.Actors.Contains(e.Guid));
        // who is summoned by the scene does not start it
        var starters = scene.Actors.Except(steps.Select(s => s.SummonedActor).OfType<string>()).ToHashSet();
        // (long before the first line there are other steps)
        if ((SceneTrigger.Find(events, scene.MainActor, starters, firstLine?.TimeMs ?? scene.StartMs) ?? SceneTrigger.Find(events, scene.MainActor, starters, scene.StartMs)) is not { } trigger)
            return null;
        // the player does something all the time: what starts a scene is there in most of the plays
        if (scene.Plays.Count > 1 && !scene.NeedsPlayer &&
            scene.Plays.Count(p => SceneTrigger.Find(events, scene.MainActor, starters, p.TimeMs)?.Description == trigger.Description) * 2 <= scene.Plays.Count)
            return null;
        trigger = await WithGiver(trigger, scene.MainEntry);
        var acting = steps.Select(s => s.Entry).ToHashSet();
        var isSummon = trigger.Kind == SceneTriggerKind.UseItem && spells.SummonedBy(trigger.Id).Any(acting.Contains);
        if (scene.Plays.Count <= 1 && !isSummon && !await trigger.IsAbout(acting, database))
            notes.Add($"Nothing in the sniff links '{trigger.Description}' with the scene, it can be a coincidence: check that the scene has something to do with it before you use this start");
        var delay = scene.StartMs - trigger.TimeMs;
        // what the actors did before it has another reason
        if (delay < -SceneBuilder.SameMomentMs && steps.RemoveAll(s => s.Time < -delay) is > 0 and var before)
            notes.Add($"The first {before} steps of the timeline happened before {trigger.Description} (packet range from {input.FromPacket}): the draft starts with the first one after it");
        if (trigger.Kind == SceneTriggerKind.Spawn && trigger.Entry == scene.MainEntry && CountSilentSpawns(events, scene.MainEntry, steps) is > 0 and var silent)
            notes.Add($"{silent} other creatures {scene.MainEntry} were spawned without the scene, but with the draft every one starts it: " +
                "use the script of a spawn, a condition, or let the event which spawns it start the relay");
        return trigger with
        {
            DelayMs = Math.Abs(delay) < SceneBuilder.SameMomentMs ? 0 : delay, SummonedByPlayer = SceneTrigger.IsSummonOfPlayer(scene.Content.Objects[scene.MainActor], events, trigger.TimeMs)
        };
    }

    /// <summary>A script can't belong to a creature which is not there when the scene starts.</summary>
    /// <returns>the guid of the actor which gets the trigger, null = the main actor is right</returns>
    public static string? LeaderInsteadOfMain(DraftedScene scene, SceneTrigger? trigger) =>
        trigger is { Entry: { } starter, IsGameObject: false } && starter != scene.MainEntry && scene.Content.Places.SpawnOf(scene.MainEntry) is { } spawn && spawn + scene.StartMs > trigger.TimeMs &&
        scene.Content.Places.SpawnOf(starter) == null ? scene.Content.Actors.FirstOrDefault(a => scene.Content.Objects[a].Entry == starter) : null;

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
            var pauses = scene.Plays.Zip(scene.Plays.Skip(1), (a, b) => (int)(b.TimeMs - a.TimeMs)).ToList();
            var (min, max) = (pauses.Min() / MsPerSecond, pauses.Max() / MsPerSecond);
            repeat = new SceneRepeat(min * MsPerSecond, (pauses.Max() + MsPerSecond - 1) / MsPerSecond * MsPerSecond);
            scene.Notes.Add($"The scene is played {scene.Plays.Count} times, it starts at packets {string.Join(", ", scene.Plays.Take(MaxPlays).Select(p => p.Packet))}, every {min} - {max} s: " +
                            (trigger == null && !scene.NeedsPlayer ? "the draft starts it with a timer. " : "") + "Compare the plays, one can have a step the others don't have");
        }
        if (trigger != null || !scene.NeedsPlayer)
            return repeat;
        scene.Notes.Add("Something in the scene happens to the player, but what the player did to start it was not found: start the script with an event which has the player as its target");
        return null;
    }

    /// <summary>The creatures which appear in sight and don't say what the main actor says.</summary>
    private static int CountSilentSpawns(IReadOnlyList<SniffEvent> events, uint entry, IReadOnlyList<SceneStep> steps)
    {
        var lines = steps.Where(s => s.Entry == entry).SelectMany(s => s.Texts).ToHashSet();
        if (lines.Count == 0)
            return 0;
        var spawned = new HashSet<string>();
        foreach (var e in events)
            if (e.Entry != entry || e.Guid == null)
                continue;
            else if (e.Type == SniffEventType.Spawn)
                spawned.Add(e.Guid);
            else if (e is { Type: SniffEventType.Chat, Text: { } text } && lines.Contains(text))
                spawned.Remove(e.Guid);
        return spawned.Count;
    }
}

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using static WDE.PacketViewer.Extraction.Drafts.SmartDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Writes a scene as a script per creature: they all start at the same moment, so the pauses count from the start of the scene.</summary>
internal sealed class SmartSceneWriter(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneTrigger? trigger, SceneRepeat? repeat,
    IDatabaseProvider database, SmartScriptsInUse inUse, ISmartScriptDialect dialect, List<string> notes)
{
    /// <summary>In points: it does not die.</summary>
    private const int LeastHealth = 1;

    /// <summary>The event of the trigger, null = the creatures and objects have none for it.</summary>
    private readonly SmartEvent? triggerEvent = trigger == null ? null : EventOf(trigger);
    /// <summary>When the summoned actors are there. The others start with the main actor.</summary>
    private readonly Dictionary<(uint Entry, int Number), long> summons = new();

    /// <summary>The main actor has the event of the trigger.</summary>
    private bool IsStartedByTrigger => triggerEvent != null && (trigger!.Kind == SceneTriggerKind.UseItem || trigger.Entry == mainEntry && !trigger.IsGameObject);

    /// <summary>Something else than the main actor gets the event of the trigger, it starts the main actor.</summary>
    private bool IsStartedByAnother => triggerEvent != null && !IsStartedByTrigger && trigger!.Kind != SceneTriggerKind.UseItem &&
                                       (trigger.Entry != null || trigger.Kind == SceneTriggerKind.AreaTrigger);

    public async Task<IReadOnlyList<SniffScriptDraft>> Write()
    {
        // the actors of another scene of these creatures must not start with this one
        var used = new Dictionary<uint, SmartScriptUse>();
        foreach (var entry in steps.Select(s => s.Entry).Append(mainEntry).Distinct())
            used[entry] = await inUse.Of(entry);
        var lastSignal = used.Values.Max(u => u.LastSignal);

        foreach (var step in steps)
            if (step.Kind == SceneStepKind.Summon && step.SummonedNumber != 0)
                summons.TryAdd((step.Id, step.SummonedNumber), step.Time);
        var others = steps.Where(s => s.Entry != mainEntry || s.Number != 1).DistinctBy(s => (s.Entry, s.Number)).OrderBy(s => s.Number).ToList();

        // the one who starts the main actor, when it is an actor of the scene, too
        var starter = IsStartedByAnother && trigger is { IsGameObject: false, Entry: { } triggered } ? others.Find(o => o.Entry == triggered) : null;
        var startsMain = IsStartedByAnother ? triggerEvent! with { Actions = [SetData(mainEntry, lastSignal + 1, yards: starter?.SearchDistance ?? SceneStep.UsualSearch)] } : null;
        var isStartedInScene = starter != null;
        TellStart(lastSignal);

        var scene = new SmartSceneContext(dialect, new SmartScenePaths(database, dialect, notes), others, lastSignal, notes);
        var newTexts = new List<CreatureTextRow>();
        var scripts = new List<SniffScriptDraft>();
        var broadcastTexts = await SceneBroadcastTexts.Find(database, steps);
        foreach (var ofEntry in steps.GroupBy(s => s.Entry).OrderBy(g => g.Key != mainEntry))
        {
            var texts = new SmartCreatureTexts(ofEntry.Key, await database.GetCreatureTextsByEntryAsync(ofEntry.Key), used[ofEntry.Key].NextGroup, broadcastTexts, newTexts);
            var events = new List<SmartEvent>();
            if (isStartedInScene && trigger!.Entry == ofEntry.Key)
                events.Add(startsMain!);
            // the actors of one entry have one script, each has its own event
            foreach (var actor in ofEntry.GroupBy(s => s.Number).OrderBy(g => g.Key))
                await AddActor(events, scene, texts, ofEntry.Key, actor);
            scripts.Add(Draft(ofEntry.Key, events));
            await inUse.AddNotes(ofEntry.Key, SmartScriptType.Creature, notes);
        }
        if (startsMain != null && !isStartedInScene)
        {
            var (type, entry) = trigger!.Kind == SceneTriggerKind.AreaTrigger ? (SmartScriptType.AreaTrigger, trigger.Id)
                : (trigger.IsGameObject ? SmartScriptType.GameObject : SmartScriptType.Creature, trigger.Entry!.Value);
            scripts.Add(Draft(entry, [startsMain], type));
            await inUse.AddNotes(entry, type, notes);
        }
        if (newTexts.Count > 0)
            scripts.Insert(0, SmartCreatureTexts.Insert(newTexts, notes));
        return [.. scene.Paths.Drafts, .. scripts];
    }

    private void TellStart(long lastSignal)
    {
        var signal = $"'data set {StartData} {lastSignal + 1}'";
        if (trigger != null)
        {
            var hasEvent = IsStartedByTrigger || IsStartedByAnother;
            notes.Add($"Right before the scene: {trigger.Description}" + (hasEvent ? ". The draft starts with it, check that it is the real trigger"
                : $". The draft can't start with it, it starts with {signal}: set it from the real trigger"));
            if (trigger.Kind == SceneTriggerKind.Spawn && hasEvent)
                notes.Add("'Just summoned' is only for summons: a creature with a row in the creature table needs 'on respawn' (11)");
        }
        else if (repeat == null)
            notes.Add($"The scene starts with {signal}: set it from the real trigger, or replace the event");
    }

    private async Task AddActor(List<SmartEvent> events, SmartSceneContext scene, SmartCreatureTexts texts, uint entry, IGrouping<int, SceneStep> actor)
    {
        var isMain = entry == mainEntry && actor.Key == 1;
        // the main actor starts the others, as soon as they are there
        var toStart = new Queue<SceneStep>(isMain ? scene.Others.Where(o => !summons.ContainsKey((o.Entry, o.Number))).OrderBy(o => o.AppearedAt ?? long.MinValue) : []);
        var startsAt = summons.TryGetValue((entry, actor.Key), out var summoned) ? summoned : actor.First().AppearedAt ?? -(trigger?.DelayMs ?? 0);
        var actions = await new SmartActorWriter(scene, texts, PlayerFor(isMain), startsAt, toStart).Write(actor);

        if (isMain && IsStartedByTrigger)
        {
            if (trigger!.Kind == SceneTriggerKind.LowHealth)
            {
                events.Add(new SmartEvent { Id = SmartEventType.Respawn, Actions = [Action(SmartActionType.SetInvincibilityHealth, null, [LeastHealth])] });
                notes.Add(SceneNotes.PreventsDeath);
            }
            if (trigger.Kind == SceneTriggerKind.Death && actor.Any(s => s.Time > SceneBuilder.SameMomentMs))
                notes.Add($"{entry} is dead when the scene starts, and the AI of a dead creature stops: its steps which come later never run. Let another actor or a summoned trigger do them");
            events.Add(triggerEvent! with { Flags = trigger.Kind == SceneTriggerKind.LowHealth ? SmartEventFlags.NotRepeatable : null, Actions = actions });
        }
        else if (isMain && trigger == null && repeat != null)
            events.Add(new SmartEvent { Id = SmartEventType.UpdateOutOfCombat, Params = [repeat.Min, repeat.Max, repeat.Min, repeat.Max], Actions = actions });
        else
            events.Add(new SmartEvent { Id = SmartEventType.DataSet, Params = [StartData, scene.LastSignal + actor.Key], Actions = actions });
    }

    /// <summary>The player who started the scene, not another one who stands closer.</summary>
    private SmartTarget PlayerFor(bool isMain) => trigger switch
    {
        { Kind: not (SceneTriggerKind.Spawn or SceneTriggerKind.LowHealth) } when isMain && IsStartedByTrigger => new SmartTarget(SmartTargetType.Invoker),
        { Kind: SceneTriggerKind.Spawn, SummonedByPlayer: true } when isMain => new SmartTarget(SmartTargetType.OwnerOrSummoner),
        _ => new SmartTarget(SmartTargetType.ClosestPlayer, [SceneStep.UsualSearch])
    };

    private static SmartEvent? EventOf(SceneTrigger trigger) => trigger.Kind switch
    {
        SceneTriggerKind.Spawn => new SmartEvent { Id = SmartEventType.JustSummoned },
        SceneTriggerKind.QuestAccept => new SmartEvent { Id = SmartEventType.AcceptedQuest, Params = [trigger.Id] },
        SceneTriggerKind.QuestReward => new SmartEvent { Id = SmartEventType.RewardQuest, Params = [trigger.Id] },
        SceneTriggerKind.GossipSelect => new SmartEvent { Id = SmartEventType.GossipSelect, Params = [trigger.Id, trigger.Option] },
        SceneTriggerKind.UseGameObject => new SmartEvent { Id = SmartEventType.GossipHello, Params = [0] },
        SceneTriggerKind.SpellClick => new SmartEvent { Id = SmartEventType.SpellClick },
        SceneTriggerKind.UseItem when trigger.HitsMainActor => new SmartEvent { Id = SmartEventType.SpellHit, Params = [trigger.Id] },
        SceneTriggerKind.AreaTrigger => new SmartEvent { Id = SmartEventType.AreaTrigger, Params = [0] },
        SceneTriggerKind.Death => new SmartEvent { Id = SmartEventType.Death },
        SceneTriggerKind.LowHealth => new SmartEvent { Id = SmartEventType.Health, Params = [0, trigger.HealthPct] },
        _ => null
    };
}

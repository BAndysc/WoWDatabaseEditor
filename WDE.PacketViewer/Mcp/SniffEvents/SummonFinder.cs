using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Finds which creatures are only there when a script summons them.</summary>
internal static class SummonFinder
{
    /// <summary>A spawn of the database so far away can have walked there.</summary>
    private const float SpawnYards = 100;

    /// <summary>The database spawns such a creature close to the place.</summary>
    public static async Task<bool> IsInDatabase(IDatabaseProvider database, uint entry, int? map, ScenePosition place) =>
        (await database.GetSpawnsOfCreatureAsync(entry)).Any(c => c.Map == map && place.DistanceTo(new ScenePosition(c.X, c.Y, c.Z)) <= SpawnYards);

    /// <summary>Who summons the main actor of the scene, when a script of what the player did before has to do it.</summary>
    /// <param name="scene">whose main actor is spawned</param>
    /// <param name="spawn">the start of the scene</param>
    /// <param name="cause">what the player did before it</param>
    /// <param name="database">with the spawns and the quests</param>
    /// <param name="spells">of the client</param>
    /// <returns>null = something else spawns it, or no script belongs to the cause</returns>
    public static async Task<SceneSummon?> Find(DraftedScene scene, SceneTrigger spawn, SceneTrigger cause, IDatabaseProvider database, IDbcSpellService spells)
    {
        var objects = scene.Content.Objects;
        var summoned = objects[scene.MainActor];
        if (summoned.CreatedBySpell is > 0 and var creates && cause is { Kind: SceneTriggerKind.GossipSelect, Entry: { } speaker, IsGameObject: false })
            return await FindCast(scene, spawn, cause, creates, speaker, database, spells);
        if (summoned is { SummonedByPlayer: true } or { CreatedBySpell: > 0 } or { IsPassenger: true } || ScenePosition.Of(summoned.FirstPosition) is not { } place ||
            summoned.SummonedBy is { } summoner && objects.GetValueOrDefault(summoner)?.Entry != cause.Entry)
            return null;
        var sent = cause.Kind == SceneTriggerKind.UseItem ? spells.EventOf(cause.Id) : null;
        var hasScript = cause.Kind switch
        {
            SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward => await database.GetQuestTemplate(cause.Id) != null,
            SceneTriggerKind.GossipSelect or SceneTriggerKind.UseGameObject or SceneTriggerKind.SpellClick => cause.Entry != null,
            SceneTriggerKind.AreaTrigger => true,
            SceneTriggerKind.UseItem => sent != null,
            _ => false
        };
        if (!hasScript || await IsInDatabase(database, summoned.Entry, summoned.Map, place) &&
            !CalledSpawns.Find(scene.Sniff.Events, new HashSet<uint> { summoned.Entry }, cause, sent != null).ContainsKey(summoned.Entry))
            return null;
        // (the time of a corpse is no time for the living one: another player needs longer for the fight)
        var leavesOnItsOwn = scene.Steps.Any(s => s.Kind == SceneStepKind.Despawn && s.Actor == scene.MainActor) ||
            scene.Sniff.Events.Any(e => e.Type == SniffEventType.Death && e.Guid == scene.MainActor);
        // (the event of a spell comes with the end of its cast)
        var startMs = sent == null ? cause.TimeMs : LastCast(scene.Sniff.Events, cause.Id, spawn.TimeMs) ?? cause.TimeMs;
        return new SceneSummon(cause, sent, new SceneStep
        {
            Kind = SceneStepKind.Summon, Entry = cause.Entry ?? 0, Id = summoned.Entry, Time = spawn.TimeMs - startMs, SummonedActor = scene.MainActor,
            Position = summoned.FirstPosition, Orientation = summoned.FirstOrientation, TargetsSelf = true,
            StaysMs = leavesOnItsOwn ? null : SceneStepReader.StayOf(spawn.TimeMs, scene.Sniff.Events.LastOrDefault(e => e.Type == SniffEventType.Despawn && e.Guid == scene.MainActor)?.TimeMs),
            FromMain = objects.Values.Where(o => o.Entry == cause.Entry).Select(o => ScenePosition.Of(o.FirstPosition)?.DistanceTo(place)).Min()
        });
    }

    /// <summary>The player casts the spell only because the option was selected: the script of the gossip has to make the player do it.</summary>
    /// <returns>null = somebody else casts it, or the database does it already</returns>
    private static async Task<SceneSummon?> FindCast(DraftedScene scene, SceneTrigger spawn, SceneTrigger cause, uint spell, uint speaker, IDatabaseProvider database, IDbcSpellService spells)
    {
        if (LastCast(scene.Sniff.Events, spell, spawn.TimeMs) is not { } castMs || castMs < cause.TimeMs)
            return null;
        if (await IsCastBySmartScript(database, spell))
            return null;
        scene.Notes.Add($"The player casts {spells.Named(spell)}, which summons {scene.MainEntry}, right after {cause.Description}: the draft makes the player do it with the script of {speaker}");
        return new SceneSummon(cause, null, new SceneStep { Kind = SceneStepKind.PlayerCast, Entry = speaker, Id = spell, Time = castMs - cause.TimeMs, TargetsPlayer = true });
    }

    private static async Task<bool> IsCastBySmartScript(IDatabaseProvider database, uint spell)
    {
        SmartActionType[] casts = [SmartActionType.Cast, SmartActionType.SelfCast, SmartActionType.CrossCast, SmartActionType.InvokerCast];
        return (await database.FindSmartScriptLinesBy(casts.Select(action => (IDatabaseProvider.SmartLinePropertyType.Action, (int)action, 1, (long)spell)))).Count > 0;
    }

    private static long? LastCast(IReadOnlyList<SniffEvent> events, uint spell, long beforeMs)
    {
        for (int i = events.FirstAt(beforeMs + 1) - 1; i >= 0 && beforeMs - events[i].TimeMs <= SceneTrigger.MaxDelay; --i)
            if (SceneTrigger.IsSpellOfPlayer(events[i]) && events[i].Spell == spell)
                return events[i].TimeMs;
        return null;
    }
}

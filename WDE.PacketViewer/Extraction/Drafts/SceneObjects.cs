using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds the objects which only a script of the scene can make appear.</summary>
/// <param name="events">of the whole sniff</param>
/// <param name="objects">all of the sniff by the guid</param>
/// <param name="spells">of the client</param>
/// <param name="database">with the spawns</param>
public sealed class SceneObjects(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, IDbcSpellService spells, IDatabaseProvider database)
{
    /// <summary>In yards: farther away from all actors it belongs to something else.</summary>
    public const float NearActors = 40;
    /// <summary>In yards: a spawn of the database so close is the object.</summary>
    private const float SamePlace = 3;

    /// <summary>A step for each object, in the order of time.</summary>
    /// <param name="steps">of the scene, the new ones are added</param>
    /// <param name="actors">the guids, the main one first</param>
    /// <param name="start">when the scene starts in the sniff</param>
    /// <param name="toPacket">the last packet</param>
    public async Task Add(List<SceneStep> steps, IReadOnlyList<string> actors, long start, int toPacket)
    {
        var added = false;
        for (int i = events.FirstAt(start); i < events.Count && events[i].Packet <= toPacket; ++i)
        {
            if (events[i] is not { Type: SniffEventType.Spawn, ObjectType: UniversalHighGuid.GameObject, Guid: { } guid } e || objects.GetValueOrDefault(guid) is not { FirstPosition: not null } info)
                continue;
            SceneStep? step = null;
            var maker = MakerOf(e, info);
            if (maker == 0 && info.SummonedBy is { } owner && actors.Contains(owner))
                step = StepOf(e, info, owner, null, start);
            else if (maker == null && IsNear(info, actors))
                step = await StepOf(e, info, SceneStandIn.Of(steps, actors[0], e.TimeMs - start, actor => IsGoneBefore(actor, i)), start);
            if (step == null)
                continue;
            steps.Add(step);
            added = true;
        }
        if (!added)
            return;
        var inOrder = steps.OrderBy(s => s.Time).ToList();
        steps.Clear();
        steps.AddRange(inOrder);
    }

    /// <summary>Whether it is dead or away when the event comes.</summary>
    private bool IsGoneBefore(string actor, int index)
    {
        for (int i = index - 1; i >= 0; --i)
            if (events[i].Guid == actor && events[i].Type is SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Death or SniffEventType.Despawn)
                return events[i].Type is SniffEventType.Death or SniffEventType.Despawn;
        return false;
    }

    private bool IsNear(SniffObjectInfo info, IReadOnlyList<string> actors) => ScenePosition.Of(info.FirstPosition) is { } place && actors.Any(a =>
        objects[a] is { } actor && actor.Map == info.Map && ScenePosition.Of(actor.FirstPosition)?.DistanceTo(place) < NearActors);

    /// <summary>The spell which made the object appear.</summary>
    /// <returns>null = none, 0 = somebody made it, but the sniff doesn't tell with which spell</returns>
    private uint? MakerOf(SniffEvent spawn, SniffObjectInfo info)
    {
        for (int i = events.FirstAt(spawn.TimeMs + 1) - 1; i >= 0 && spawn.TimeMs - events[i].TimeMs <= SceneTrigger.MaxDelay; --i)
            if (events[i] is { Type: SniffEventType.SpellCast, Spell: { } spell } && spells.ObjectsOf(spell).Contains(info.Entry))
                return spell;
        return info.CreatedBySpell ?? (info.SummonedBy != null ? 0 : null);
    }

    /// <returns>null = the server spawns it on its own</returns>
    private async Task<SceneStep?> StepOf(SniffEvent spawn, SniffObjectInfo info, string mainActor, long start)
    {
        var place = ScenePosition.Of(info.FirstPosition)!.Value;
        var known = await database.GetGameObjectsByEntryAsync(info.Entry);
        var here = known.Where(o => o.Map == info.Map && place.DistanceTo(new ScenePosition(o.X, o.Y, o.Z)) <= SamePlace).ToList();
        // the spawns of the database are not complete: one which respawns somewhere else can do it here, too
        if (here.Count > 0 ? here.TrueForAll(o => !o.WaitsForScript) : known.Any(o => !o.WaitsForScript) && !await IsDecoration(info.Entry))
            return null;
        var step = StepOf(spawn, info, mainActor, here.Find(o => o.WaitsForScript)?.Guid, start);
        step.ToTarget = ScenePosition.Of(objects[mainActor].FirstPosition)?.DistanceTo(place);
        return step;
    }

    /// <param name="spawn">the event</param>
    /// <param name="info">the object</param>
    /// <param name="actor">the guid of the one who makes it appear</param>
    /// <param name="waiting">the spawn of the database which waits for the script, null = none</param>
    /// <param name="start">when the scene starts in the sniff</param>
    private SceneStep StepOf(SniffEvent spawn, SniffObjectInfo info, string actor, uint? waiting, long start)
    {
        var gone = events.Skip(events.FirstAt(spawn.TimeMs)).FirstOrDefault(e => e.Guid == info.Guid && e.Type is SniffEventType.Despawn or SniffEventType.OutOfRange);
        return new SceneStep
        {
            Kind = SceneStepKind.SummonObject, Entry = objects[actor].Entry, Actor = actor, Time = spawn.TimeMs - start, Packet = spawn.Packet, Id = info.Entry,
            SummonedActor = info.Guid, Position = info.FirstPosition, Orientation = info.FirstOrientation, TargetsSelf = true,
            ObjectSpawn = waiting,
            StaysMs = SceneStepReader.StayOf(spawn.TimeMs, gone?.Type == SniffEventType.Despawn ? gone.TimeMs : null)
        };
    }

    /// <summary>Nobody can use it up, so it never respawns.</summary>
    private async Task<bool> IsDecoration(uint entry) => (await database.GetGameObjectTemplate(entry))?.Type == GameobjectType.Generic;

    /// <summary>What appears or goes away close to the actors, and is no step.</summary>
    /// <param name="steps">of the scene</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the draft starts in the sniff</param>
    public IEnumerable<string> NotesOf(IReadOnlyList<SceneStep> steps, IReadOnlyList<string> actors, int fromPacket, int toPacket, long startMs)
    {
        var known = steps.Where(s => s.Kind == SceneStepKind.SummonObject).Select(s => s.SummonedActor).ToHashSet();
        var inScene = events.Where(e => e.Packet >= fromPacket && e.Packet <= toPacket && e is { ObjectType: UniversalHighGuid.GameObject, Guid: not null } && !known.Contains(e.Guid)).ToList();
        // (its end belongs to how it appeared)
        var appeared = inScene.Where(e => e.Type == SniffEventType.Spawn).Select(e => e.Guid).ToHashSet();
        var casts = steps.Where(s => s.Kind == SceneStepKind.Cast).Select(s => s.Id).ToHashSet();
        var others = from e in inScene
            where e.Type == SniffEventType.Spawn || e.Type == SniffEventType.Despawn && !appeared.Contains(e.Guid)
            let info = objects.GetValueOrDefault(e.Guid!)
            where info != null && IsNear(info, actors)
            let maker = e.Type == SniffEventType.Spawn ? MakerOf(e, info) : null
            where maker is null or 0 || !casts.Contains(maker.Value)
            group e by (e.Entry, e.Type, maker);
        foreach (var same in others.Take(MaxShown))
        {
            var first = same.First();
            yield return $"The object {same.Key.Entry} close to the actors {(same.Key.Type == SniffEventType.Spawn ? "appears" : "disappears")}{(same.Count() > 1 ? $" ({same.Count()} of them)" : "")} " +
                $"at {first.TimeMs - startMs} ms (packet {first.Packet}): {(same.Key.maker is > 0 and var spell ? $"the spell {spells.Named(spell)} does it, which the draft doesn't cast" : "it is not in the draft")}";
        }
    }

    private const int MaxShown = 10;
}

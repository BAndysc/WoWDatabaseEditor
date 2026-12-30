using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The parts of which the drafts of SmartScripts are made.</summary>
internal static class SmartDrafts
{
    /// <summary>Parameters of the action.</summary>
    public const int MaxRandomEmotes = 6;

    /// <summary>The data id of the event which starts an actor.</summary>
    public const int StartData = 1;

    public static readonly SmartTarget Self = new(SmartTargetType.Self);
    public static readonly SmartTarget Invoker = new(SmartTargetType.Invoker);

    public static SmartTarget Closest(uint entry, int yards = SceneStep.UsualSearch) => new(SmartTargetType.ClosestCreature, [entry, yards]);

    /// <param name="target">a creature or an object</param>
    /// <param name="yards">how far away it can be</param>
    public static SmartTarget Closest(SpellTargetEntry target, int yards) => target.Kind == SpellTargetKind.GameObject ? new(SmartTargetType.ClosestGameObject, [target.Entry, yards]) : Closest(target.Entry, yards);

    /// <summary>A cast on one of the creatures of the entry around, each time a random one.</summary>
    public static SmartAction CastOnAny(uint spell, uint entry, int yards = SceneStep.UsualSearch) =>
        Action(SmartActionType.Cast, new SmartTarget(SmartTargetType.CreatureDistance, [entry, yards]), [spell, 0, 0, OneTarget]);

    /// <summary>The most targets of a cast.</summary>
    private const int OneTarget = 1;

    // actions like talk are done by the source and accept no target at all
    public static SmartAction Action(SmartActionType id, SmartTarget? target, ScriptParameters parameters) => new(id, parameters) { Source = Self, Target = target };

    /// <summary>The actions which only exist in the editor have no source and no target.</summary>
    public static SmartAction Meta(SmartActionType id, ScriptParameters parameters) => new(id, parameters);

    /// <summary>Starts an actor: each of an entry has its own number.</summary>
    public static SmartAction SetData(uint entry, long signal, uint? spawnGuid = null, int yards = SceneStep.UsualSearch) => new(SmartActionType.SetData, [StartData, signal])
    {
        Source = spawnGuid is { } guid ? new SmartTarget(SmartTargetType.CreatureGuid, [guid, entry]) : Closest(entry, yards)
    };

    /// <summary>The creature starts another event of its own script.</summary>
    public static SmartAction SetDataOfItself(long signal) => new(SmartActionType.SetData, [StartData, signal]) { Source = Self };

    /// <summary>Starts all creatures of the entry around.</summary>
    public static SmartAction SetDataOfAll(uint entry, long signal, int yards) => new(SmartActionType.SetData, [StartData, signal]) { Source = new SmartTarget(SmartTargetType.CreatureDistance, [entry, yards]) };

    /// <param name="summon">a step with a position</param>
    public static SmartAction Summon(SceneStep summon) => Action(SmartActionType.Summon, SmartTarget.At(summon.Position![0], summon.Position[1], summon.Position[2], summon.Orientation ?? 0),
        [summon.Id, (long)SmartSummonType.TimedOrDeadDespawn, summon.StaysMs ?? SceneStep.UsualStayMs]);

    /// <param name="summon">of an object</param>
    public static SmartAction SummonObject(SceneStep summon)
    {
        var stays = (summon.StaysMs ?? SceneStep.UsualStayMs) / Amounts.MsPerSecond;
        return summon.ObjectSpawn is { } spawn
            ? new SmartAction(SmartActionType.RespawnObject, [stays]) { Source = new SmartTarget(SmartTargetType.GameObjectGuid, [spawn, summon.Id]) }
            : Action(SmartActionType.SummonObject, SmartTarget.At(summon.Position![0], summon.Position[1], summon.Position[2], summon.Orientation ?? 0), [summon.Id, stays]);
    }

    /// <summary>The actions after it run one after another, with pauses between them.</summary>
    public static SmartAction BeginList() => Meta(SmartActionType.BeginInlineActionList, [(long)SmartActionListTimer.Always, 0]);

    /// <summary>Some cores add and remove the bits of the state.</summary>
    /// <param name="to">0 = it stands</param>
    /// <param name="from">the state before, 0 = it stood</param>
    public static IEnumerable<SmartAction> StandState(uint to, uint from)
    {
        if (from != 0)
            yield return Action(SmartActionType.RemoveUnitBytes1, null, [from, 0]);
        if (to != 0)
            yield return Action(SmartActionType.SetUnitBytes1, null, [to, 0]);
    }

    public static SmartAction Pause(long milliseconds) => Meta(SmartActionType.After, [milliseconds, milliseconds]);

    public static SniffScriptDraft Draft(uint entry, IEnumerable<SmartEvent> events, SmartScriptType type = SmartScriptType.Creature) =>
        new() { Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(entry, type, new SmartScript(events.ToList())) };
}

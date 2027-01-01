using WDE.Common.Database;
using System.Linq;
using System.Threading.Tasks;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Verification;

public partial class SmartScriptSceneReader
{
    private sealed partial class Expansion
    {
        /// <summary>A bit for each hand.</summary>
        private const int AllHands = 0b111;

        /// <returns>null = nothing which a sniff can show</returns>
        private async Task<ScriptedStep?> Read(SmartAction action, SmartActor actor)
        {
            var step = new ScriptedStep { Place = default, Entry = actor.Entry, IsByAnother = library.IsByAnother(actor), Time = default, Kind = default };
            var id = (uint)action.Params[0];
            uint? on = action.Target is { Id: not (SmartTargetType.None or SmartTargetType.Self or SmartTargetType.Position) }
                && action.Target.ActorOf(actor) is { Entry: not 0 } creature ? creature.Entry : null;
            // the one who jumps can carry the place, or a target which is nobody
            var at = action.Target is { Id: SmartTargetType.Position } or { Id: SmartTargetType.None, X: not (null or 0) } ? action.Target
                : action.Source is { X: not (null or 0) } ? action.Source : null;
            ScenePosition? position = at == null ? null : new ScenePosition((float)(at.X ?? 0), (float)(at.Y ?? 0), (float)(at.Z ?? 0));
            ScriptedStep UnitFlags(uint flags, bool adds) => step with { Kind = adds ? SceneStepKind.AddUnitFlags : SceneStepKind.RemoveUnitFlags, Ids = [flags] };
            switch (action.Id)
            {
                case SmartActionType.Talk:
                    var lines = await library.LinesOf(actor.Entry, action.Params[0]);
                    return step with
                    {
                        Kind = SceneStepKind.Talk, Texts = [.. lines.Select(l => l.Text)], LineEmotes = lines.Count == 0 ? null : [.. lines.Select(l => l.Emote).Where(e => e != 0).Distinct()],
                        LineType = lines.Select(l => l.Type).Distinct().ToList() is [{ } type] ? type : null
                    };
                case SmartActionType.Emote:
                    return step with { Kind = SceneStepKind.Emote, Ids = [id] };
                case SmartActionType.RandomEmote:
                    return step with { Kind = SceneStepKind.Emote, Ids = [.. action.Params.Where(p => p != 0).Select(p => (uint)p).Distinct()] };
                case SmartActionType.SetEmoteState:
                    return step with { Kind = SceneStepKind.EmoteState, Ids = [id] };
                case SmartActionType.Sound:
                    return step with { Kind = SceneStepKind.Sound, Ids = [id] };
                case SmartActionType.PlayAnimKit when (SmartAnimKitType)action.Params[1] is SmartAnimKitType.OneShot or SmartAnimKitType.Ai:
                    return step with { Kind = (SmartAnimKitType)action.Params[1] == SmartAnimKitType.OneShot ? SceneStepKind.AnimKit : SceneStepKind.AnimKitState, Ids = [id] };
                case SmartActionType.Cast or SmartActionType.SelfCast or SmartActionType.CrossCast:
                    return step with
                    {
                        Kind = SceneStepKind.Cast, Ids = [id], TargetEntry = on,
                        OnSelf = action.Id == SmartActionType.SelfCast || action.Id == SmartActionType.Cast
                            && action.Source is null or { Id: SmartTargetType.None or SmartTargetType.Self } && action.Target is { Id: SmartTargetType.Self }
                            ? true : null
                    };
                case SmartActionType.Summon when position.HasValue:
                    return step with { Kind = SceneStepKind.Summon, Ids = [id], Position = position, Orientation = at!.O is not (null or 0) and var facing ? (float)facing : null };
                // (a mask leaves the other hands as they are)
                case SmartActionType.Equip:
                    return step with { Kind = SceneStepKind.Equip, Equipment = id == 0 && action.Params[1] is 0 or AllHands
                        ? new EquipmentItems((uint)action.Params[2], (uint)action.Params[3], (uint)action.Params[4]) : null };
                case SmartActionType.SummonObject:
                    return step with { Kind = SceneStepKind.SummonObject, Ids = [id], Position = position };
                case SmartActionType.RespawnObject when ReceiverOf(action).GameObjectOf() is { } respawned:
                    return step with { Kind = SceneStepKind.SummonObject, Ids = [respawned] };
                case SmartActionType.MoveToPosition when position.HasValue:
                    return step with { Kind = SceneStepKind.Move, Position = position, Runs = runs.TryGetValue(actor, out var run) ? run : null,
                        Orientation = at!.O is not (null or 0) ? (float)at.O : null };
                case SmartActionType.MoveToPosition when on == null && action.Target?.Id is SmartTargetType.Invoker or SmartTargetType.ClosestPlayer or SmartTargetType.Stored or SmartTargetType.OwnerOrSummoner:
                    return step with { Kind = SceneStepKind.Move, ToPlayer = true, Runs = runs.TryGetValue(actor, out var goes) ? goes : null };
                case SmartActionType.MoveToPosition when GoalOf(action.Target, on) is { } goal:
                    return step with { Kind = SceneStepKind.Move, Goal = goal, Runs = runs.TryGetValue(actor, out var hurries) ? hurries : null };
                case SmartActionType.Evade:
                    return step with { Kind = SceneStepKind.Move, ToHome = true };
                case SmartActionType.MoveForward or SmartActionType.MoveOffset when library.ReadRelativeMove(action) is { } relative:
                    return step with { Kind = SceneStepKind.Move, Relative = relative, Runs = runs.TryGetValue(actor, out var isRunning) ? isRunning : null };
                case SmartActionType.Jump when position.HasValue:
                    return step with { Kind = SceneStepKind.Jump, Position = position, Jump = library.SpeedOfJump(action) };
                case SmartActionType.Teleport when position.HasValue && action.Source is null or { Id: not SmartTargetType.Invoker }:
                    return step with { Kind = SceneStepKind.Teleport, Position = position };
                case SmartActionType.SetOrientation:
                    return step with
                    {
                        Kind = SceneStepKind.Turn, TargetEntry = on, Goal = GoalOf(action.Target, null), Orientation = action.Target is { Id: SmartTargetType.Position, O: { } o } ? (float)o : null,
                        TurnsTo = action.Target?.Id switch
                        {
                            SmartTargetType.Self => TurnTo.Home,
                            SmartTargetType.Invoker or SmartTargetType.ClosestPlayer => TurnTo.Player,
                            _ => null
                        }
                    };
                // it stands up, or it is only before the next state
                case SmartActionType.RemoveUnitBytes1 when action.Params[1] == 0:
                    return step with { Kind = SceneStepKind.StandState, Ids = [0], IsOptional = true };
                case SmartActionType.SetUnitBytes1 when action.Params[1] == 0:
                    return step with { Kind = SceneStepKind.StandState, Ids = [id] };
                case SmartActionType.SetNpcFlags:
                    return step with { Kind = SceneStepKind.AddNpcFlags, Ids = [id], IsOptional = true };
                case SmartActionType.AddNpcFlags:
                    return step with { Kind = SceneStepKind.AddNpcFlags, Ids = [id] };
                case SmartActionType.RemoveNpcFlags:
                    return step with { Kind = SceneStepKind.RemoveNpcFlags, Ids = [id] };
                case SmartActionType.SetUnitFlags or SmartActionType.RemoveUnitFlags when action.Params[1] == 0:
                    return UnitFlags(id, action.Id == SmartActionType.SetUnitFlags);
                case SmartActionType.SetImmuneToPlayers:
                    return UnitFlags((uint)GameDefines.UnitFlags.ImmuneToPc, id != 0);
                case SmartActionType.SetImmuneToCreatures:
                    return UnitFlags((uint)GameDefines.UnitFlags.ImmuneToNpc, id != 0);
                case SmartActionType.SetUninteractible:
                    return UnitFlags((uint)GameDefines.UnitFlags.Uninteractible, id != 0);
                case SmartActionType.SetFaction:
                    return step with { Kind = SceneStepKind.Faction, Ids = [id] };
                case SmartActionType.Follow:
                    return step with { Kind = SceneStepKind.Follow };
                case SmartActionType.UpdateTemplate:
                    return step with { Kind = SceneStepKind.UpdateTemplate, Ids = [id] };
                case SmartActionType.CallKilledMonster:
                    return step with { Kind = SceneStepKind.KillCredit, Ids = [id] };
                case SmartActionType.CallEventHappens or SmartActionType.CallGroupEventHappens or SmartActionType.CompleteQuest:
                    return step with { Kind = SceneStepKind.CompleteQuest, Ids = [id] };
                case SmartActionType.RemoveAura when id != 0:
                    return step with { Kind = SceneStepKind.RemoveAura, Ids = [id] };
                case SmartActionType.AttackStart:
                    return step with { Kind = SceneStepKind.Attack, TargetEntry = on };
                case SmartActionType.Despawn:
                    return step with { Kind = SceneStepKind.Despawn };
                default:
                    return null;
            }
        }

        /// <param name="target">of the action</param>
        /// <param name="creature">the entry of a creature, null = it is none</param>
        /// <returns>null = it is no thing of an entry</returns>
        private static SpellTargetEntry? GoalOf(SmartTarget? target, uint? creature) => target.GameObjectOf() is { } entry ? new SpellTargetEntry(SpellTargetKind.GameObject, entry)
            : creature is { } other ? new SpellTargetEntry(SpellTargetKind.Creature, other) : null;
    }
}

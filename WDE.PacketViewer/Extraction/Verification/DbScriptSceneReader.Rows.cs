using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Verification;

public partial class DbScriptSceneReader
{
    /// <summary>The rows of a dbscript.</summary>
    private sealed partial class Expansion
    {
        public async Task Add(DbScriptReference script, Actors actors, TimeRange start, bool isOptional, int depth)
        {
            var name = NameOf(script);
            if (depth > MaxDepth || scene.Steps.Count > MaxSteps)
            {
                scene.Notes.Add($"{name} is started after too many others, it is left out");
                return;
            }
            var rows = drafts.GetValueOrDefault(script) ?? (await reader.tools.TryReadExisting<DbScriptContent>(allDrafts, ScriptTools.DbScriptGet, script))?.Rows;
            if (rows == null)
            {
                NotFound.Add(script);
                scene.Notes.Add($"{name} does not exist");
                return;
            }
            Scripts++;
            Started.Add(script);
            var isTerminated = false;
            var isRefused = false;
            var time = start;
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (row.Kind == DbScriptRowKind.Wait)
                    time = time.Later((int)(row.Milliseconds ?? 0));
                else if (row.Kind == DbScriptRowKind.If && row.ConditionId is { } condition && !await reader.executor.ExistsCondition(condition))
                    isRefused = true;
                else if (row.Kind == DbScriptRowKind.If)
                {
                    isRefused = false;
                    scene.Notes.Add($"{name} has steps which run only under the condition {row.ConditionId}: the sniff can't tell if it is right, check that it holds in the scene");
                }
                else if (row.Command == DbScriptCommand.TerminateScript && !isTerminated)
                {
                    var hasSearch = row[DbScriptParameters.SearchCreature] != 0 || row[DbScriptParameters.PoolId] != 0 || row.Buddy != null;
                    if (hasSearch || row.InIf == true)
                    {
                        isOptional = true;
                        scene.Notes.Add($"{name} can end at row {i}: the sniff can't tell if the reason is right");
                    }
                    else // it ends when nothing was found, or only then when something was
                        isTerminated = row[DbScriptParameters.SearchCondition] == 0;
                }
                else if (row.Kind == DbScriptRowKind.Step)
                    await AddStep(row, new ScriptRow(name, i), actors, time, isOptional || row.InIf == true,
                        isTerminated ? LostReason.Terminated : row.InIf == true && isRefused ? LostReason.NoCondition : LostReason.None, depth);
            }
        }

        private async Task AddStep(DbScriptRow row, ScriptRow place, Actors actors, TimeRange time, bool isOptional, LostReason lost, int depth)
        {
            var source = Resolve(row.Source ?? DbScriptObject.OriginalSource, row, actors);
            var target = Resolve(row.Target ?? DbScriptObject.OriginalTarget, row, actors);
            var areSame = AreSame(row, actors);
            if (row is { Buddy: { Mode: DbScriptBuddyMode.NearestByEntry, IsGameObject: not true, SearchValue: > 0 } buddy }
                && (row.Source == DbScriptObject.Buddy || row.Target == DbScriptObject.Buddy))
                scene.Searches.Add(new ScriptedSearch(place, actors.Source.Entry != 0 ? actors.Source.Entry : actors.Target.Entry, (uint)buddy.Entry, (int)buddy.SearchValue, time));
            if (row.Command == DbScriptCommand.StartRelay)
            {
                if (lost != LostReason.None)
                    return;
                var template = (long)row[DbScriptParameters.RandomTemplate];
                var relays = template != 0 ? await reader.executor.TargetsOf(allDrafts, RandomTemplate.Relay, template) : [(long)row[DbScriptParameters.Relay]];
                foreach (var relay in relays)
                    await Add(new DbScriptReference(DbScriptTable.Relay, relay), new Actors(source, target, areSame), time, isOptional || relays.Count > 1, depth + 1);
                return;
            }
            if (row.Command == DbScriptCommand.SendAiEvent)
            {
                if (lost == LostReason.None && source.Entry != 0)
                    await SendAiEvent((long)row[DbScriptParameters.AiEvent], row[DbScriptParameters.Radius] > 0, source, target, time, isOptional, depth);
                return;
            }
            if (row.Command == DbScriptCommand.SetRun)
            {
                runs[source] = row[DbScriptParameters.Run] != 0;
                return;
            }
            if (row is { Command: DbScriptCommand.SetMovement, Variant: DbScriptParameters.WaypointVariant or DbScriptParameters.SplineVariant
                or DbScriptParameters.LinearVariant } && source.Entry != 0)
            {
                if ((DbScriptForcedMovement)row[DbScriptParameters.ForcedMovement] is var forced and (DbScriptForcedMovement.Walk or DbScriptForcedMovement.Run))
                    runs[source] = forced == DbScriptForcedMovement.Run;
                var isShared = ((DbScriptMovementFlags)row[DbScriptParameters.Flags]).HasFlag(DbScriptMovementFlags.WaypointPath);
                await Follow(new CreaturePath(isShared ? null : source.Entry, (long)row[DbScriptParameters.PathId]), new Actors(source, target, areSame), time, isOptional, depth,
                    row.Variant == DbScriptParameters.SplineVariant ? (float)row[DbScriptParameters.Speed] : null);
                return;
            }
            // the target of the command is the one who does it
            var actor = row.Command == DbScriptCommand.Despawn ? target : source;
            if (actor.Entry == 0 && row.Command is not (DbScriptCommand.KillCredit or DbScriptCommand.QuestExplored or DbScriptCommand.RespawnObject))
            {
                // (what the player does is no step)
                if (lost == LostReason.None && row.Command == DbScriptCommand.Summon)
                    await Summon(actor, (uint)row[DbScriptParameters.Creature], StayOf(row), time, isOptional, depth);
                else if (lost == LostReason.None && await Read(row, actor, target) is { Kind: SceneStepKind.Cast } cast)
                    foreach (var spell in cast.Ids)
                        await SummonBySpell(actor, spell, time, isOptional || cast.Ids.Count > 1, depth);
                return;
            }
            if (await Read(row, actor, target) is not { } step)
            {
                scene.Notes.Add($"Not compared: {row.CommandName ?? row.Command?.ToString()}{(row.Variant != null ? $" ({row.Variant})" : "")}");
                return;
            }
            if (lost == LostReason.None && IsLost(row, actors, time))
                lost = LostReason.SourceIsGone;
            if (lost == LostReason.None && !await HasSpawn(row))
                lost = LostReason.NoSuchSpawn;
            if (lost == LostReason.None && row.Command is DbScriptCommand.KillCredit or DbScriptCommand.QuestExplored && !source.CanBePlayer && !target.CanBePlayer)
                lost = LostReason.NoPlayer;
            // (a buddy can be another creature of the entry)
            if (step.Kind == SceneStepKind.Despawn && !isOptional && lost == LostReason.None && row.Target != DbScriptObject.Buddy)
                gone.TryAdd(actor, time.Max + (long)row[DbScriptParameters.DespawnDelay]);
            if (step is { Kind: SceneStepKind.Move or SceneStepKind.Jump or SceneStepKind.Teleport, Position: { } position })
                places[actor] = position;
            scene.Steps.Add(WithTarget(step, target, areSame) with
            {
                Place = place, Entry = actor.Entry != 0 ? actor.Entry : mainEntry, IsOptional = isOptional, Lost = lost,
                IsOfAll = row.Buddy?.AllEligible == true && (row.Command == DbScriptCommand.Despawn ? row.Target : row.Source) == DbScriptObject.Buddy,
                Time = step.Kind == SceneStepKind.Despawn ? time.Later((int)row[DbScriptParameters.DespawnDelay]) : time
            });
            if (lost != LostReason.None)
                return;
            if (step is { Kind: SceneStepKind.Move, Goal: { } goal })
            {
                places.Remove(actor);
                var arrival = ways.NextArrival(actor.Entry, goal, time, scene);
                if (row[DbScriptParameters.Relay] is > 0 and var next)
                    await Add(new DbScriptReference(DbScriptTable.Relay, (long)next), new Actors(source, target, areSame), arrival, isOptional, depth + 1);
            }
            else if (step.Kind == SceneStepKind.Summon)
                await Summon(source, step.Ids[0], StayOf(row), time, isOptional, depth);
            else if (step.Kind == SceneStepKind.Cast)
                foreach (var spell in step.Ids)
                {
                    await SummonBySpell(source, spell, time, isOptional || step.Ids.Count > 1, depth);
                    await Hit(source, areSame ? source : target, spell, time, isOptional || step.Ids.Count > 1, depth);
                }
        }

        /// <returns>null = the summoned one stays</returns>
        private static int? StayOf(DbScriptRow summon) => (int)summon[DbScriptParameters.DespawnDelay] is > 0 and var stays ? stays : null;

        /// <summary>The server looks for the source again in every step, and for a buddy around it. A player who is the target can take
        /// its place, but only to find a buddy.</summary>
        private bool IsLost(DbScriptRow row, Actors actors, TimeRange time)
        {
            var source = row.Source ?? DbScriptObject.OriginalSource;
            if (!gone.TryGetValue(source == DbScriptObject.OriginalTarget ? actors.Target : actors.Source, out var since) || time.Min <= since)
                return false;
            return source != DbScriptObject.Buddy || row.Buddy?.Mode != DbScriptBuddyMode.ByGuid && actors.AreSame;
        }

        private async Task<bool> HasSpawn(DbScriptRow row) =>
            row.Buddy is not { Mode: DbScriptBuddyMode.ByGuid, IsGameObject: not true } buddy || row.Source != DbScriptObject.Buddy && row.Target != DbScriptObject.Buddy ||
            await reader.database.GetCreatureByGuidAsync((uint)buddy.Entry, (uint)buddy.SearchValue) != null;

        /// <returns>the entry of the object which the row respawns, null = the script starts with it, or the database doesn't have it</returns>
        private async Task<uint?> ObjectOf(DbScriptRow row) =>
            row[DbScriptParameters.GameObject] is > 0 and var guid ? (await reader.database.GetGameObjectByGuidAsync(0, (uint)guid))?.Entry
            : row.Buddy is { IsGameObject: true } buddy ? (uint)buddy.Entry : null;

        /// <summary>The buddy can be another creature of the same entry: it is itself only when it is both.</summary>
        private static bool AreSame(DbScriptRow row, Actors actors)
        {
            var (source, target) = (row.Source ?? DbScriptObject.OriginalSource, row.Target ?? DbScriptObject.OriginalTarget);
            return source == target || actors.AreSame && source != DbScriptObject.Buddy && target != DbScriptObject.Buddy;
        }

        /// <summary>A spell can choose its target on its own, then the one of the row says nothing.</summary>
        private ScriptedStep WithTarget(ScriptedStep step, Actor target, bool areSame)
        {
            if (step.Kind is not (SceneStepKind.Talk or SceneStepKind.Cast or SceneStepKind.Attack))
                return step;
            if (areSame)
                return step with { OnSelf = true };
            if (step.Kind == SceneStepKind.Cast && !(spells != null && step.Ids.All(spells.NeedsTarget)))
                return step;
            return target.Entry != 0 ? step with { TargetEntry = target.Entry } : step with { OnStarter = target.CanBePlayer };
        }

        /// <returns>null = the target of the row is not the closest of an entry</returns>
        private static SpellTargetEntry? ThingOf(DbScriptRow row) => row is { Target: DbScriptObject.Buddy, Buddy: { Mode: DbScriptBuddyMode.NearestByEntry } buddy }
            ? new SpellTargetEntry(buddy.IsGameObject == true ? SpellTargetKind.GameObject : SpellTargetKind.Creature, (uint)buddy.Entry) : null;

        private bool? IsByAnother(Actor actor) => actor.Entry == mainEntry ? actor.IsAnother : null;

        private async Task<ScriptedStep?> Read(DbScriptRow row, Actor actor, Actor target)
        {
            var step = new ScriptedStep { Place = default, Entry = actor.Entry, IsByAnother = IsByAnother(actor), Time = default, Kind = default };
            ScenePosition Position() => new((float)row[DbScriptParameters.X], (float)row[DbScriptParameters.Y], (float)row[DbScriptParameters.Z]);
            uint Id(string parameter) => (uint)row[parameter];
            uint[] OneOf(string first, Func<int, string> others) =>
                [.. Enumerable.Range(1, DbScriptParameters.MaxRandom).Select(others).Prepend(first).Select(Id).Where(id => id != 0).DefaultIfEmpty(0u).Distinct()];
            switch (row.Command)
            {
                case DbScriptCommand.Talk:
                    var texts = await reader.TextsOf(row, scene, allDrafts);
                    var line = await reader.OnlyTextOf(row);
                    return texts.Count == 0 ? null : step with { Kind = SceneStepKind.Talk, Texts = texts,
                        LineEmotes = line == null ? null : line.EmoteId1 != 0 ? [line.EmoteId1] : [], LineType = line == null ? null : ((MangosChatType)line.ChatTypeId).InPackets };
                case DbScriptCommand.Emote:
                    return step with { Kind = SceneStepKind.Emote, Ids = OneOf(DbScriptParameters.Emote, DbScriptParameters.RandomEmote) };
                case DbScriptCommand.Move when row.Variant == null && Position() == default:
                    return step with { Kind = SceneStepKind.Turn, Orientation = (float)row[DbScriptParameters.O] };
                case DbScriptCommand.Move when row.Variant == null:
                    return step with
                    {
                        Kind = SceneStepKind.Move, Position = Position(), Runs = runs.GetValueOrDefault(actor),
                        Orientation = row[DbScriptParameters.O] is not 0 and var o ? (float)o : null
                    };
                case DbScriptCommand.Move when row.Variant == DbScriptParameters.TeleportVariant:
                    return step with { Kind = SceneStepKind.Teleport, Position = Position() };
                case DbScriptCommand.MoveDynamic when row[DbScriptParameters.MaxDistance] == 0 && target.CanBePlayer:
                    return step with { Kind = SceneStepKind.Move, ToPlayer = true, Runs = runs.GetValueOrDefault(actor) };
                case DbScriptCommand.MoveDynamic when row[DbScriptParameters.MaxDistance] == 0 && ThingOf(row) is { } goal:
                    return step with { Kind = SceneStepKind.Move, Goal = goal, Runs = runs.GetValueOrDefault(actor) };
                case DbScriptCommand.SetMovement when row.Variant == DbScriptParameters.JumpVariant:
                    return step with
                    {
                        Kind = SceneStepKind.Jump, Position = Position(),
                        Jump = row[DbScriptParameters.Speed] is > 0 and var speed && row[DbScriptParameters.VerticalSpeed] is > 0 and var up ? JumpSpeed.WithVertical((float)speed, (float)up) : null
                    };
                case DbScriptCommand.Summon:
                    return step with { Kind = SceneStepKind.Summon, Ids = [Id(DbScriptParameters.Creature)], Position = Position(),
                        Orientation = row[DbScriptParameters.O] is not 0 and var facing ? (float)facing : null };
                case DbScriptCommand.Equip:
                    return step with
                    {
                        Kind = SceneStepKind.Equip,
                        Equipment = row.Variant == DbScriptParameters.UsualEquipmentVariant ? null : new EquipmentItems(Id(DbScriptParameters.MainHand), Id(DbScriptParameters.OffHand), Id(DbScriptParameters.Ranged))
                    };
                case DbScriptCommand.RespawnObject:
                    return await ObjectOf(row) is { } respawned ? step with { Kind = SceneStepKind.SummonObject, Ids = [respawned] } : null;
                case DbScriptCommand.Cast or DbScriptCommand.CastWithValues:
                    return step with { Kind = SceneStepKind.Cast, Ids = OneOf(DbScriptParameters.Spell, DbScriptParameters.RandomSpell) };
                case DbScriptCommand.RemoveAura when row[DbScriptParameters.Mode] == 0:
                    return step with { Kind = SceneStepKind.RemoveAura, Ids = [Id(DbScriptParameters.Spell)] };
                case DbScriptCommand.Sound when row.Variant == null:
                    return step with { Kind = SceneStepKind.Sound, Ids = [Id(DbScriptParameters.Sound)] };
                case DbScriptCommand.AttackStart:
                    return step with { Kind = SceneStepKind.Attack };
                case DbScriptCommand.Despawn:
                    return step with { Kind = SceneStepKind.Despawn };
                case DbScriptCommand.KillCredit:
                    return step with { Kind = SceneStepKind.KillCredit, Ids = [Id(DbScriptParameters.Creature)] };
                case DbScriptCommand.QuestExplored:
                    return step with { Kind = SceneStepKind.CompleteQuest, Ids = [Id(DbScriptParameters.Quest)] };
                case DbScriptCommand.Faction:
                    return step with { Kind = SceneStepKind.Faction, Ids = [Id(DbScriptParameters.Faction)] };
                case DbScriptCommand.UpdateTemplate:
                    return step with { Kind = SceneStepKind.UpdateTemplate, Ids = [Id(DbScriptParameters.NewCreature)] };
                case DbScriptCommand.StandState:
                    return step with { Kind = SceneStepKind.StandState, Ids = [Id(DbScriptParameters.StandState)] };
                case DbScriptCommand.NpcFlags:
                    return step with
                    {
                        Kind = (DbScriptFlagsMode)row[DbScriptParameters.Mode] == DbScriptFlagsMode.Remove ? SceneStepKind.RemoveNpcFlags : SceneStepKind.AddNpcFlags,
                        Ids = [Id(DbScriptParameters.NpcFlags)]
                    };
                case DbScriptCommand.UnitFlags when (DbScriptFlagsMode)row[DbScriptParameters.Mode] is DbScriptFlagsMode.Add or DbScriptFlagsMode.Remove:
                    return step with
                    {
                        Kind = (DbScriptFlagsMode)row[DbScriptParameters.Mode] == DbScriptFlagsMode.Remove ? SceneStepKind.RemoveUnitFlags : SceneStepKind.AddUnitFlags,
                        Ids = [Id(DbScriptParameters.UnitFlags)]
                    };
                case DbScriptCommand.Face when row.Variant != DbScriptParameters.ResetFacingVariant && row[DbScriptParameters.ResetFacing] == 0:
                    return step with { Kind = SceneStepKind.Turn, Goal = ThingOf(row) };
                default:
                    return null;
            }
        }

        private Actor Resolve(DbScriptObject who, DbScriptRow row, Actors actors) => who switch
        {
            DbScriptObject.OriginalSource => actors.Source,
            DbScriptObject.OriginalTarget => actors.Target,
            _ => row.Buddy is { IsGameObject: not true } buddy ? new Actor((uint)buddy.Entry, buddy.Mode == DbScriptBuddyMode.ByGuid ? buddy.SearchValue : null,
                // who looks for a buddy does not find itself, anybody else can find each of them
                IsAnother: buddy.Entry != mainEntry ? false : actors.Source is { IsAnother: not null } source && source.Entry == mainEntry ? true : null) : default
        };
    }
}

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using static WDE.PacketViewer.Extraction.Drafts.SmartDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptDraftWriter : ISniffScriptDraftWriter
{
    /// <summary>Of the flee action: it says that it runs away.</summary>
    private const int WithEmote = 1;
    private const int FriendDistance = 40;
    /// <summary>How many spells one query asks for.</summary>
    private const int SpellsAtOnce = 50;
    /// <summary>The draft of the fights can add texts of its own, both are joined later.</summary>
    private const int GroupsOfCombat = 3;

    private readonly IDatabaseProvider database;
    private readonly SmartScriptsInUse inUse;
    private readonly ISmartScriptDialect dialect;

    public SmartScriptDraftWriter(IDatabaseProvider database, IMcpToolCaller tools, ISmartScriptDialect dialect)
    {
        this.dialect = dialect;
        this.database = database;
        inUse = new SmartScriptsInUse(database, tools);
    }

    public bool CanWalkAhead => true;
    public bool TellsDeaths => true;
    public bool PlaysEmotesOfPartner => true;
    public bool TellsDeathsOfSummons => dialect.TellsDeathsOfSummons;
    public bool HasEventInQuestFlags => dialect.HasEventInQuestFlags;

    public async Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        var events = new List<SmartEvent>();
        var newTexts = new List<CreatureTextRow>();
        var spellLines = spells.SelectMany(s => s.Later is { } later ? [.. s.Lines, later.Line] : s.Lines).ToList();
        SmartCreatureTexts? texts = null;
        if (lines.Count > 0 || spellLines.Count > 0)
        {
            var spoken = lines.Where(l => l.Line.Text != null).ToList();
            texts = new SmartCreatureTexts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await inUse.Of(entry)).NextGroup,
                await SceneBroadcastTexts.Find(database, spoken.Select(l => l.Line).Concat(spellLines)), newTexts);
            foreach (var line in spoken)
                events.Add(new SmartEvent
                {
                    Id = line.When switch { CombatCast.Death => SmartEventType.Death, CombatCast.Spawn => IsForPlayer(line.Line) ? SmartEventType.JustSummoned : SmartEventType.Respawn,
                        CombatCast.Timed => SmartEventType.UpdateInCombat, _ => SmartEventType.Aggro },
                    Chance = line.Chance, Params = ParametersOf(line.Timer), Actions = [.. WaitFor(line.After), Action(SmartActionType.Talk, null, [texts.GroupOf(line.Line, out _)])]
                });
            foreach (var flee in lines.Where(l => l.When == CombatCast.LowHealth))
                events.Add(new SmartEvent
                {
                    Id = SmartEventType.Health, Flags = SmartEventFlags.NotRepeatable, Params = [0, flee.HealthPct, 0, 0], Actions = [Action(SmartActionType.FleeForAssist, null, [WithEmote])]
                });
        }
        IEnumerable<SmartAction> LinesOf(IEnumerable<CombatSpell> cast) => cast.SelectMany(s => s.Lines).Select(line => Action(SmartActionType.Talk, null, [texts!.GroupOf(line, out _)]));
        IReadOnlyList<SmartAction> ActionsOf(IReadOnlyList<CombatSpell> cast) => cast.FirstOrDefault(s => s.Later != null)?.Later is { } later
            ? [Meta(SmartActionType.BeginInlineActionList, [(long)SmartActionListTimer.Always, 0]), .. cast.Select(Cast), .. LinesOf(cast),
                Meta(SmartActionType.After, [later.After.Min, later.After.Max]), Action(SmartActionType.Talk, null, [texts!.GroupOf(later.Line, out _)])]
            : [.. cast.Select(Cast), .. LinesOf(cast)];
        events.InsertRange(0, spells.Where(s => s.Cast == CombatCast.Aggro).GroupBy(s => (s.Chance, s.OnlyIn)).OrderByDescending(g => g.Key.Chance)
            .Select(onAggro => dialect.Only(new SmartEvent { Id = SmartEventType.Aggro, Chance = onAggro.Key.Chance == CombatSpell.Always ? null
                : onAggro.Key.Chance, Actions = ActionsOf([.. onAggro]) }, onAggro.Key.OnlyIn)).ToList());
        // the same event = cast together. (two timers which are alike only because little was seen would cast both in the same moment)
        foreach (var together in spells.Where(s => s.Cast is not (CombatCast.Aggro or CombatCast.Death or CombatCast.Spawn))
                     .GroupBy(s => s with { Spell = s.Cast is CombatCast.LowHealth ? 0 : s.Spell, Target = default, CastFlags = 0, IsMainSpell = false, Reach = 0,
                         NeedsNoAura = false, OnlyPlayers = false, Lines = [], Later = null }))
        {
            var spell = together.Key;
            var (id, parameters) = EventOf(spell);
            // no time to the next one means again at once
            events.Add(dialect.Only(new SmartEvent { Id = id, Chance = spell.Chance == CombatSpell.Always ? null : spell.Chance,
                Flags = spell.RepeatMax > 0 ? SmartEventFlags.None : SmartEventFlags.NotRepeatable, Params = parameters,
                Actions = ActionsOf([.. together]) }, spell.OnlyIn));
        }
        if (spells.Where(s => s.Cast == CombatCast.Spawn).Select(Cast).ToList() is { Count: > 0 } atSpawn)
            events.Add(new SmartEvent { Id = SmartEventType.Respawn, Actions = atSpawn });
        // the dead cast only what is triggered, and have no victim
        foreach (var onDeath in spells.Where(s => s.Cast == CombatCast.Death).GroupBy(s => s.Chance))
            events.Add(new SmartEvent
            {
                Id = SmartEventType.Death, Chance = onDeath.Key == CombatSpell.Always ? null : onDeath.Key,
                Actions = [.. onDeath.Select(s => Action(SmartActionType.Cast, s.OnCreature is { } creature ? Closest(creature)
                        : s.Target == CombatTarget.Self ? Self : new SmartTarget(SmartTargetType.Invoker),
                    [s.Spell, (long)SmartCastFlags.Triggered]))]
            });
        return newTexts.Count > 0 ? [await SmartCreatureTexts.Insert(database, newTexts, notes), Draft(entry, events)] : [Draft(entry, events)];
    }

    /// <summary>The core sends a whisper only to the one who caused the event, and takes the name in a text from there. Nobody caused a respawn, a summon has its summoner.</summary>
    internal static bool IsForPlayer(SceneStep line) => line.Lines.Any(l => (CreatureTextType?)l.ChatType is CreatureTextType.Whisper or CreatureTextType.BossWhisper || SceneText.HasPlayerVariable(l.Text));

    private static IEnumerable<SmartAction> WaitFor(TimeRange? pause) => pause is { } after
        ? [Meta(SmartActionType.BeginInlineActionList, [(long)SmartActionListTimer.Always, 0]), Meta(SmartActionType.After, [after.Min, after.Max])] : [];

    private static ScriptParameters ParametersOf(LineTimer? timer)
    {
        if (timer == null)
            return default;
        var times = CombatTimes.TimesOf(timer);
        return [times.First.Min, times.First.Max, times.Repeat.Min, times.Repeat.Max];
    }

    private (SmartEventType id, ScriptParameters parameters) EventOf(CombatSpell spell) => spell.Cast switch
    {
        CombatCast.LowHealth => (SmartEventType.Health, [0, spell.HealthPct, spell.RepeatMin, spell.RepeatMax]),
        CombatCast.Range => (SmartEventType.Range, dialect.Range(spell)),
        CombatCast.HurtFriend => (SmartEventType.FriendlyHealth, dialect.FriendlyHealth(spell)),
        CombatCast.FriendWithoutBuff => (SmartEventType.FriendlyMissingBuff, [spell.Spell, FriendDistance, spell.RepeatMin, spell.RepeatMax]),
        _ => (SmartEventType.UpdateInCombat, [spell.FirstMin, spell.FirstMax, spell.RepeatMin, spell.RepeatMax])
    };

    private static SmartAction Cast(CombatSpell spell) => Action(SmartActionType.Cast, new SmartTarget(spell.Target switch
    {
        CombatTarget.Self => SmartTargetType.Self,
        CombatTarget.Friend => SmartTargetType.Invoker,
        CombatTarget.RandomEnemy => SmartTargetType.Random,
        CombatTarget.RandomEnemyButVictim => SmartTargetType.RandomNotTop,
        _ => SmartTargetType.Victim
    }), [spell.Spell, spell.CastFlags | (int)((spell.IsMainSpell ? SmartCastFlags.CombatMove : 0) | (spell.NeedsNoAura ? SmartCastFlags.AuraNotPresent : 0))]);

    public async Task<ILookup<uint, CombatPrecedent>> PrecedentsOf(IReadOnlyCollection<uint> spells)
    {
        var result = new List<CombatPrecedent>();
        foreach (var some in spells.Chunk(SpellsAtOnce))
            foreach (var line in await database.FindSmartScriptLinesBy(some.Select(spell => (IDatabaseProvider.SmartLinePropertyType.Action, (int)SmartActionType.Cast, 1, (long)spell)).ToList()))
                if (line.ScriptSourceType == (int)SmartScriptType.Creature && line.EntryOrGuid > 0 && ToPrecedent(line) is { } cast)
                    result.Add(new CombatPrecedent((uint)line.EntryOrGuid, cast));
        return result.ToLookup(p => p.Cast.Spell);
    }

    private CombatSpell? ToPrecedent(ISmartScriptLine line)
    {
        ScriptParameters e = [line.EventParam1, line.EventParam2, line.EventParam3, line.EventParam4, line.EventParam5, line.EventParam6];
        return ScriptedSpells.Read((SmartEventType)line.EventType, (SmartEventFlags)line.EventFlags, e, [line.ActionParam1, line.ActionParam2], (SmartTargetType)line.TargetType, dialect)
            is { } cast ? cast with { OnlyIn = line.Difficulties is { Count: > 0 } listed ? DungeonModesExtensions
                .FromDifficulties(listed.Select(id => (long)id)) : DungeonModesExtensions.FromEventFlags((int)line.EventFlags) } : null;
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Ambient(uint entry, IReadOnlyList<AmbientAction> actions, List<string> notes)
    {
        var newTexts = new List<CreatureTextRow>();
        var texts = actions.Any(a => a.Line != null)
            ? new SmartCreatureTexts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await inUse.Of(entry)).NextGroup,
                await SceneBroadcastTexts.Find(database, actions.Select(a => a.Line).OfType<SceneStep>()), newTexts, GroupsOfCombat)
            : null;
        var script = await new SmartAmbientWriter(entry, database, texts, dialect).Write(actions);
        return newTexts.Count > 0 ? [await SmartCreatureTexts.Insert(database, newTexts, notes), .. script] : script;
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> AtStops(uint entry, IReadOnlyList<PathWithStops> paths, List<string> notes)
    {
        var known = new List<PathPointEvent>(await PathPointEventsOf((int)entry));
        foreach (var path in paths)
            known.AddRange(await PathPointEventsOf(-(int)path.Spawn));
        var newTexts = new List<CreatureTextRow>();
        var texts = new SmartCreatureTexts(entry, await database.GetCreatureTextsByEntryAsync(entry), (await inUse.Of(entry)).NextGroup,
            await SceneBroadcastTexts.Find(database, paths.SelectMany(p => p.Stops).SelectMany(s => s.Stop.Steps)), newTexts);
        var scene = new SmartSceneContext(dialect, new SmartScenePaths(database, dialect, notes), [], 0, notes);
        var events = new List<SmartEvent>();
        foreach (var path in paths)
            foreach (var stop in path.Stops)
                foreach (var visit in stop.Stop.Steps.Count > 0 ? stop.Visits : [])
                    if (visit.Points.Where(p => known.Exists(e => e.IsAt(p, path.Path.Id))).ToList() is [var point, ..] && known.Where(e => visit.Points.Any(p => e.IsAt(p, path.Path.Id))).ToList() is var there)
                        notes.Add(NoteOfKnown(point, path.Path.Id, stop.Stop, there));
                    else
                        events.Add(new SmartEvent
                        {
                            Id = dialect.PathPointReached, Params = [visit.First, path.Path.Id],
                            Actions = await new SmartActorWriter(scene, texts, ClosestPlayer, 0, []).Write(stop.Stop.Steps)
                        });
        return events.Count == 0 ? [] : newTexts.Count > 0 ? [await SmartCreatureTexts.Insert(database, newTexts, notes), Draft(entry, events)] : [Draft(entry, events)];
    }

    public SniffScriptDraft ChangePoint(SpawnPath path, uint point, PathPointChange change) => SniffScriptDraft.ChangePoint(dialect.PointColumns, [path.Id, point], change);

    /// <summary>The parameters of an event for a point of a path, 0 = any.</summary>
    /// <param name="Point">the number of the point</param>
    /// <param name="Path">the id of the path</param>
    /// <param name="Emote">which it plays once, 0 = none</param>
    private readonly record struct PathPointEvent(long Point, long Path, long Emote)
    {
        public bool IsAt(uint point, uint path) => (Point == 0 || Point == point) && (Path == 0 || Path == path);
    }

    private async Task<IEnumerable<PathPointEvent>> PathPointEventsOf(int entryOrGuid) =>
        from line in await database.GetScriptForAsync((uint)System.Math.Max(entryOrGuid, 0), entryOrGuid, SmartScriptType.Creature)
        where line.EventType == (int)dialect.PathPointReached
        select new PathPointEvent(line.EventParam1, line.EventParam2, line.ActionType == (int)SmartActionType.Emote ? line.ActionParam1 : 0);

    private static string NoteOfKnown(uint point, uint path, PathStop stop, IReadOnlyList<PathPointEvent> known)
    {
        var note = $"Not in the draft: the script has an event for the point {point} of the path {path} already. In the sniff it does there: {stop.DescribeSteps()}";
        return stop.Steps.FirstOrDefault(s => s.Kind == SceneStepKind.EmoteState && s.Id != 0 && known.Any(e => e.Emote == s.Id)) is { } held
            ? DraftQuestion.Of($"the event for the point {point} of the path {path} plays the emote {held.Id} once (action {(int)SmartActionType.Emote}), but the sniff shows it as a state, which is kept until the next one: " +
                               $"set it with the action {(int)SmartActionType.SetEmoteState}. {note}") : note;
    }

    private static readonly SmartTarget ClosestPlayer = new(SmartTargetType.ClosestPlayer, [SceneStep.UsualSearch]);

    public Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes, IReadOnlyList<SniffScriptDraft>? before = null) =>
        new SmartSceneWriter(mainEntry, dialect.KeepsWalkersActive ? SceneActivity.Keep(steps, canSummonActive: false) : steps, trigger, repeat, database, inUse, dialect, notes).Write();
}
